using Ardalis.Result;
using Microsoft.Extensions.Logging;
using Workslip.Domain;
using Workslip.Domain.Models;

namespace Workslip.Application.Auth.Authy;

public interface IAuthyLoginService
{
    AuthyClientConfiguration GetClientConfiguration();

    Task<Result<AuthyCodeExchangeResponse>> ExchangeCodeAsync(AuthyCodeExchangeRequest request, CancellationToken cancellationToken);

    Task<Result<AuthyLoginDecision>> LoginAsync(AuthyLoginRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Admits a person to Workslip from their Authy organization role (ADR 0022).
/// </summary>
/// <remarks>
/// Order matters: the token signature/issuer/audience/lifetime are checked first,
/// then Authy is asked whether the access is still current, and only then is any
/// Workslip row read or written. An Authy outage is never answered from the token
/// alone. Logs carry decisions and Workslip ids, never tokens, e-mail addresses
/// or names.
/// </remarks>
public sealed class AuthyLoginService(
    AuthyLoginSettings settings,
    IAuthyTokenValidator tokens,
    IAuthyAccessProbe access,
    IAuthyCodeExchange codes,
    IAuthyUserStore users,
    IEntraProfileReader profiles,
    IUserClaimsCacheInvalidator claimsCache,
    TimeProvider time,
    ILogger<AuthyLoginService> logger) : IAuthyLoginService
{
    private const int MaxTokenLength = 8192;
    private const int MaxCodeLength = 2048;

    public AuthyClientConfiguration GetClientConfiguration() =>
        settings.Enabled
            ? new AuthyClientConfiguration(
                true,
                settings.ClientId,
                settings.AuthorizationEndpoint.AbsoluteUri,
                settings.RedirectUri!.AbsoluteUri)
            : new AuthyClientConfiguration(false, null, null, null);

    public async Task<Result<AuthyCodeExchangeResponse>> ExchangeCodeAsync(
        AuthyCodeExchangeRequest request,
        CancellationToken cancellationToken)
    {
        if (!settings.Enabled)
        {
            return Result<AuthyCodeExchangeResponse>.NotFound(AuthyLoginErrors.Disabled);
        }

        if (!IsPlainValue(request.Code, MaxCodeLength) || !IsPkceVerifier(request.CodeVerifier))
        {
            return Result<AuthyCodeExchangeResponse>.Invalid(new ValidationError
            {
                Identifier = AuthyLoginErrors.InvalidRequest,
                ErrorMessage = AuthyLoginErrors.InvalidRequest
            });
        }

        var exchange = await codes.ExchangeAsync(request.Code, request.CodeVerifier, cancellationToken);
        switch (exchange.Status)
        {
            case AuthyCodeExchangeStatus.Exchanged when exchange.AccessToken is not null:
                return Result<AuthyCodeExchangeResponse>.Success(
                    new AuthyCodeExchangeResponse(exchange.AccessToken, exchange.ExpiresIn));
            case AuthyCodeExchangeStatus.InvalidGrant:
                logger.LogInformation("Authy login refused: Authy did not accept the authorization code.");
                return Result<AuthyCodeExchangeResponse>.Unauthorized(AuthyLoginErrors.InvalidGrant);
            default:
                logger.LogWarning("Authy login unavailable: the authorization code could not be exchanged.");
                return Result<AuthyCodeExchangeResponse>.Unavailable(AuthyLoginErrors.Unavailable);
        }
    }

    public async Task<Result<AuthyLoginDecision>> LoginAsync(AuthyLoginRequest request, CancellationToken cancellationToken)
    {
        if (!settings.Enabled)
        {
            return Result<AuthyLoginDecision>.NotFound(AuthyLoginErrors.Disabled);
        }

        var token = request.AccessToken;
        if (!IsPlainValue(token, MaxTokenLength))
        {
            return Refuse(AuthyLoginErrors.TokenInvalid, "the request carried no usable Authy token");
        }

        var check = await tokens.ValidateAsync(token, cancellationToken);
        if (check.Status == AuthyTokenStatus.Unavailable)
        {
            logger.LogWarning("Authy login unavailable: Authy's signing keys could not be read.");
            return Result<AuthyLoginDecision>.Unavailable(AuthyLoginErrors.Unavailable);
        }

        if (check.Status != AuthyTokenStatus.Valid
            || !AuthyPerson.TryRead(check.Principal, time.GetUtcNow(), out var person))
        {
            return Refuse(AuthyLoginErrors.TokenInvalid, "the Authy token failed validation");
        }

        // Current access, every time. A positive answer is never cached and an
        // unavailable Authy never falls back to the (up to 15 minutes old) token.
        var state = await access.CheckAsync(token, cancellationToken);
        if (state == AuthyAccessState.Unavailable)
        {
            logger.LogWarning("Authy login unavailable: Authy introspection did not answer.");
            return Result<AuthyLoginDecision>.Unavailable(AuthyLoginErrors.Unavailable);
        }

        if (state != AuthyAccessState.Active)
        {
            return Refuse(AuthyLoginErrors.AccessInactive, "Authy reports the access as no longer current");
        }

        var mapped = person.Grants
            .Where(grant => settings.Organizations.ContainsKey(grant.AuthyOrganizationId))
            .Select(grant => new MappedGrant(
                settings.Organizations[grant.AuthyOrganizationId],
                AuthyRoleMap.ToWorkslipRole(grant.Role)))
            .ToList();

        if (mapped.Count == 0)
        {
            logger.LogInformation(
                "Authy login refused: no role in a mapped organization. AuthyRoleCount={AuthyRoleCount}.",
                person.Grants.Count);
            return Result<AuthyLoginDecision>.Unauthorized(AuthyLoginErrors.NoWorkslipAccess);
        }

        var entraObjectId = person.ObjectId.ToString("D");
        var existingUsers = await users.FindByEntraIdAsync(entraObjectId, cancellationToken);
        if (existingUsers.Count > 1)
        {
            logger.LogWarning("Authy login refused: more than one Workslip user carries the same Entra object id.");
            return Result<AuthyLoginDecision>.Conflict(AuthyLoginErrors.IdentityAmbiguous);
        }

        var existing = existingUsers.FirstOrDefault();
        var selection = await SelectOrganizationAsync(request.OrganizationId, existing, mapped, cancellationToken);
        if (!selection.IsSuccess || selection.Value.User is null && selection.Value.Choices.Count > 0)
        {
            return selection;
        }

        var target = selection.Value.User!;
        return existing is null
            ? await CreateUserAsync(entraObjectId, target.OrganizationId, target.Role, cancellationToken)
            : await AdmitExistingAsync(existing, target.OrganizationId, target.Role, cancellationToken);
    }

    /// <summary>
    /// Picks the Workslip organization and role. The returned decision carries a
    /// placeholder user (organization and role only) or the choices to show.
    /// </summary>
    private async Task<Result<AuthyLoginDecision>> SelectOrganizationAsync(
        Guid? requestedOrganization,
        UserDataRow? existing,
        IReadOnlyList<MappedGrant> mapped,
        CancellationToken cancellationToken)
    {
        if (requestedOrganization is Guid chosen)
        {
            var match = mapped.FirstOrDefault(grant => grant.WorkslipOrganizationId == chosen);
            if (match is null)
            {
                logger.LogInformation(
                    "Authy login refused: the chosen organization has no Authy role. OrganizationId={OrganizationId}.",
                    chosen);
                return Result<AuthyLoginDecision>.Unauthorized(AuthyLoginErrors.NoWorkslipAccess);
            }

            return Target(match);
        }

        // A person who already has a Workslip user can only ever enter its own
        // organization, so there is nothing to choose.
        if (existing is not null)
        {
            var own = mapped.FirstOrDefault(grant => grant.WorkslipOrganizationId == existing.OrganizationId);
            if (own is not null)
            {
                return Target(own);
            }

            logger.LogWarning(
                "Authy login refused: the Workslip user belongs to an organization the Authy roles do not cover. UserId={UserId}.",
                existing.Id);
            return Result<AuthyLoginDecision>.Forbidden(AuthyLoginErrors.OtherOrganization);
        }

        var allowed = mapped.Where(grant => grant.WorkslipRole is not null).ToList();
        if (allowed.Count == 0)
        {
            logger.LogInformation(
                "Authy login refused: the Authy role in the mapped organization does not admit to Workslip. MappedRoleCount={MappedRoleCount}.",
                mapped.Count);
            return Result<AuthyLoginDecision>.Unauthorized(AuthyLoginErrors.RoleNotAllowed);
        }

        if (allowed.Count == 1)
        {
            return Target(allowed[0]);
        }

        var organizations = await users.GetOrganizationsAsync(
            allowed.Select(grant => grant.WorkslipOrganizationId).ToArray(),
            cancellationToken);
        if (organizations.Count == 0)
        {
            logger.LogWarning("Authy login refused: no mapped Workslip organization exists.");
            return Result<AuthyLoginDecision>.Unauthorized(AuthyLoginErrors.NoWorkslipAccess);
        }

        if (organizations.Count == 1)
        {
            return Target(allowed.First(grant => grant.WorkslipOrganizationId == organizations[0].OrganizationId));
        }

        logger.LogInformation(
            "Authy login needs an organization choice. ChoiceCount={ChoiceCount}.",
            organizations.Count);
        return Result<AuthyLoginDecision>.Success(AuthyLoginDecision.Choose(organizations));

        Result<AuthyLoginDecision> Target(MappedGrant grant)
        {
            if (grant.WorkslipRole is null)
            {
                logger.LogInformation(
                    "Authy login refused: the Authy role does not admit to Workslip. OrganizationId={OrganizationId}.",
                    grant.WorkslipOrganizationId);
                return Result<AuthyLoginDecision>.Unauthorized(AuthyLoginErrors.RoleNotAllowed);
            }

            return Result<AuthyLoginDecision>.Success(AuthyLoginDecision.SignIn(new AuthUserInfo(
                Guid.Empty,
                grant.WorkslipOrganizationId,
                string.Empty,
                string.Empty,
                grant.WorkslipRole)));
        }
    }

    private async Task<Result<AuthyLoginDecision>> AdmitExistingAsync(
        UserDataRow existing,
        Guid organizationId,
        string authyRole,
        CancellationToken cancellationToken)
    {
        if (existing.OrganizationId != organizationId)
        {
            logger.LogWarning(
                "Authy login refused: Workslip never moves a user to another organization. UserId={UserId}.",
                existing.Id);
            return Result<AuthyLoginDecision>.Forbidden(AuthyLoginErrors.OtherOrganization);
        }

        var role = existing.Role;
        if (string.Equals(existing.Role, Roles.Superadmin, StringComparison.OrdinalIgnoreCase))
        {
            // Authy never grants or removes Workslip Superadmin.
            logger.LogInformation(
                "Authy login admitted a Workslip Superadmin; the native role is unchanged. UserId={UserId} OrganizationId={OrganizationId}.",
                existing.Id,
                organizationId);
        }
        else if (!string.Equals(existing.Role, authyRole, StringComparison.Ordinal))
        {
            var updated = await users.SetRoleAsync(
                existing.Id,
                organizationId,
                authyRole,
                time.GetUtcNow(),
                cancellationToken);
            if (!updated)
            {
                logger.LogWarning(
                    "Authy login refused: the Workslip user changed while its role was being set. UserId={UserId}.",
                    existing.Id);
                return Result<AuthyLoginDecision>.Unauthorized(AuthyLoginErrors.NoWorkslipAccess);
            }

            claimsCache.Invalidate(existing.EntraId, existing.Email, existing.EntraEmail);
            role = authyRole;
            logger.LogInformation(
                "Authy login set the Workslip role from Authy. UserId={UserId} OrganizationId={OrganizationId} PreviousRole={PreviousRole} Role={Role}.",
                existing.Id,
                organizationId,
                existing.Role,
                authyRole);
        }
        else
        {
            logger.LogInformation(
                "Authy login admitted an existing Workslip user. UserId={UserId} OrganizationId={OrganizationId} Role={Role}.",
                existing.Id,
                organizationId,
                role);
        }

        return Result<AuthyLoginDecision>.Success(AuthyLoginDecision.SignIn(new AuthUserInfo(
            existing.Id,
            existing.OrganizationId,
            existing.Email,
            existing.DisplayName,
            role)));
    }

    private async Task<Result<AuthyLoginDecision>> CreateUserAsync(
        string entraObjectId,
        Guid organizationId,
        string role,
        CancellationToken cancellationToken)
    {
        var organizations = await users.GetOrganizationsAsync([organizationId], cancellationToken);
        if (organizations.Count == 0)
        {
            logger.LogWarning(
                "Authy login refused: the mapped Workslip organization does not exist. OrganizationId={OrganizationId}.",
                organizationId);
            return Result<AuthyLoginDecision>.Unauthorized(AuthyLoginErrors.NoWorkslipAccess);
        }

        // The Authy token carries no name or e-mail. Workslip reads both from
        // Microsoft Graph with the API identity it already uses for users.
        var profile = await profiles.ReadAsync(entraObjectId, cancellationToken);
        if (profile.Status == EntraProfileStatus.Unavailable)
        {
            logger.LogWarning("Authy login unavailable: the Microsoft profile could not be read.");
            return Result<AuthyLoginDecision>.Unavailable(AuthyLoginErrors.Unavailable);
        }

        var email = profile.Email?.Trim().ToLowerInvariant();
        var displayName = profile.DisplayName?.Trim();
        if (profile.Status != EntraProfileStatus.Found
            || string.IsNullOrWhiteSpace(email)
            || string.IsNullOrWhiteSpace(displayName))
        {
            return Refuse(AuthyLoginErrors.ProfileMissing, "the Microsoft profile has no e-mail address or name");
        }

        var now = time.GetUtcNow();
        var user = new UserDataRow
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Email = email,
            DisplayName = displayName.Length > 200 ? displayName[..200] : displayName,
            EntraId = entraObjectId,
            EntraEmail = string.IsNullOrWhiteSpace(profile.EntraEmail) ? email : profile.EntraEmail.Trim(),
            Phone = string.Empty,
            Role = role,
            UserKind = UserKinds.Member,
            CreatedAt = now,
            UpdatedAt = now
        };

        var created = await users.CreateAsync(user, cancellationToken);
        switch (created.Status)
        {
            case AuthyUserCreateStatus.Created:
                logger.LogInformation(
                    "Authy login created a Workslip user. UserId={UserId} OrganizationId={OrganizationId} Role={Role}.",
                    user.Id,
                    organizationId,
                    role);
                return Result<AuthyLoginDecision>.Success(AuthyLoginDecision.SignIn(new AuthUserInfo(
                    user.Id,
                    user.OrganizationId,
                    user.Email,
                    user.DisplayName,
                    user.Role)));
            case AuthyUserCreateStatus.AlreadyExists when created.User is not null:
                // A parallel Authy login created the same person a moment ago.
                return await AdmitExistingAsync(created.User, organizationId, role, cancellationToken);
            case AuthyUserCreateStatus.Busy:
                logger.LogWarning(
                    "Authy login could not create the Workslip user: a simultaneous write held the lock. OrganizationId={OrganizationId}.",
                    organizationId);
                return Result<AuthyLoginDecision>.Unavailable(AuthyLoginErrors.Unavailable);
            default:
                logger.LogWarning(
                    "Authy login refused: another Workslip user already has this e-mail address. OrganizationId={OrganizationId}.",
                    organizationId);
                return Result<AuthyLoginDecision>.Conflict(AuthyLoginErrors.EmailInUse);
        }
    }

    private Result<AuthyLoginDecision> Refuse(string code, string reason)
    {
        logger.LogInformation("Authy login refused: {Reason}. Code={Code}.", reason, code);
        return Result<AuthyLoginDecision>.Unauthorized(code);
    }

    private static bool IsPlainValue(string? value, int maxLength) =>
        value is { Length: > 0 } && value.Length <= maxLength && !value.Any(char.IsControl) && !value.Any(char.IsWhiteSpace);

    private static bool IsPkceVerifier(string? value) =>
        value is { Length: >= 43 and <= 128 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~');

    private sealed record MappedGrant(Guid WorkslipOrganizationId, string? WorkslipRole);
}
