using System.Security.Claims;
using Workslip.Domain.Models;

namespace Workslip.Application.Auth.Authy;

/// <summary>What the browser needs to start the Authy sign-in, or <c>Enabled=false</c>.</summary>
public sealed record AuthyClientConfiguration(
    bool Enabled,
    string? ClientId,
    string? AuthorizationEndpoint,
    string? RedirectUri);

/// <summary>The authorization code and PKCE verifier from the Authy callback.</summary>
public sealed record AuthyCodeExchangeRequest(string Code, string CodeVerifier);

/// <summary>The Authy access token, returned to the browser for the following login call only.</summary>
public sealed record AuthyCodeExchangeResponse(string AccessToken, int ExpiresIn);

/// <summary>
/// Sign in with an Authy access token. <see cref="OrganizationId"/> is the
/// Workslip organization the person chose, needed only when Authy gives them a
/// role in more than one mapped organization.
/// </summary>
public sealed record AuthyLoginRequest(string AccessToken, Guid? OrganizationId);

public sealed record AuthyOrganizationChoice(Guid OrganizationId, string Name);

/// <summary>Either a Workslip user to start a session for, or the organizations to choose from.</summary>
public sealed record AuthyLoginDecision(AuthUserInfo? User, IReadOnlyList<AuthyOrganizationChoice> Choices)
{
    public static AuthyLoginDecision SignIn(AuthUserInfo user) => new(user, []);

    public static AuthyLoginDecision Choose(IReadOnlyList<AuthyOrganizationChoice> choices) => new(null, choices);
}

/// <summary>
/// Refusal codes. The API turns each into a status code and a plain Danish message;
/// the codes themselves are the stable contract with the browser.
/// </summary>
public static class AuthyLoginErrors
{
    public const string Disabled = "authy_login_disabled";
    public const string InvalidRequest = "authy_invalid_request";
    public const string InvalidGrant = "authy_invalid_grant";
    public const string TokenInvalid = "authy_token_invalid";
    public const string AccessInactive = "authy_access_inactive";
    public const string Unavailable = "authy_unavailable";
    public const string NoWorkslipAccess = "authy_no_workslip_access";
    public const string RoleNotAllowed = "authy_role_not_allowed";
    public const string OrganizationChoiceRequired = "authy_organization_choice_required";
    public const string OtherOrganization = "authy_other_organization";
    public const string EmailInUse = "authy_email_in_use";
    public const string ProfileMissing = "authy_profile_missing";
    public const string IdentityAmbiguous = "authy_identity_ambiguous";
}

public enum AuthyTokenStatus
{
    Valid,
    Invalid,
    Unavailable
}

public sealed record AuthyTokenCheck(AuthyTokenStatus Status, ClaimsPrincipal? Principal)
{
    public static AuthyTokenCheck Invalid { get; } = new(AuthyTokenStatus.Invalid, null);

    public static AuthyTokenCheck Unavailable { get; } = new(AuthyTokenStatus.Unavailable, null);
}

public enum AuthyAccessState
{
    Active,
    Inactive,
    Unavailable
}

public enum AuthyCodeExchangeStatus
{
    Exchanged,
    InvalidGrant,
    Unavailable
}

public sealed record AuthyCodeExchangeResult(AuthyCodeExchangeStatus Status, string? AccessToken, int ExpiresIn);

/// <summary>Signature (JWKS), issuer, audience and lifetime validation of an Authy access token.</summary>
public interface IAuthyTokenValidator
{
    Task<AuthyTokenCheck> ValidateAsync(string accessToken, CancellationToken cancellationToken);
}

/// <summary>Authy's <c>/introspect</c>: is this token's access still current?</summary>
public interface IAuthyAccessProbe
{
    Task<AuthyAccessState> CheckAsync(string accessToken, CancellationToken cancellationToken);
}

/// <summary>Authy's <c>/token</c> for the authorization-code grant of the public Workslip client.</summary>
public interface IAuthyCodeExchange
{
    Task<AuthyCodeExchangeResult> ExchangeAsync(string code, string codeVerifier, CancellationToken cancellationToken);
}

public enum AuthyUserCreateStatus
{
    Created,
    AlreadyExists,
    /// <summary>A simultaneous write won the database lock; the person can try again.</summary>
    Busy,
    EmailInUse
}

public sealed record AuthyUserCreateResult(AuthyUserCreateStatus Status, UserDataRow? User);

/// <summary>
/// The narrow, unscoped user access Authy admission needs. The request has no
/// signed-in Workslip actor yet, so the actor-scoped <c>IUserRepository</c>
/// writes cannot be used.
/// </summary>
public interface IAuthyUserStore
{
    /// <summary>Users whose Entra object id is exactly <paramref name="entraObjectId"/> (at most two are read).</summary>
    Task<IReadOnlyList<UserDataRow>> FindByEntraIdAsync(string entraObjectId, CancellationToken cancellationToken);

    /// <summary>Creates the user unless the Entra id or e-mail is already taken, atomically.</summary>
    Task<AuthyUserCreateResult> CreateAsync(UserDataRow user, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the role of a non-Superadmin user in its own organization. Returns
    /// <see langword="false"/> when no such row exists (a Superadmin row is never changed).
    /// </summary>
    Task<bool> SetRoleAsync(Guid userId, Guid organizationId, string role, DateTimeOffset updatedAt, CancellationToken cancellationToken);

    Task<IReadOnlyList<AuthyOrganizationChoice>> GetOrganizationsAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken);
}

public enum EntraProfileStatus
{
    Found,
    NotFound,
    Unavailable
}

public sealed record EntraProfile(EntraProfileStatus Status, string? Email, string? DisplayName, string? EntraEmail);

/// <summary>Reads a person's name and e-mail from Microsoft Graph by Entra object id.</summary>
public interface IEntraProfileReader
{
    Task<EntraProfile> ReadAsync(string entraObjectId, CancellationToken cancellationToken);
}
