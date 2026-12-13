using Ardalis.Result;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Workslip.Application.ModuleAccess;

namespace Workslip.Application.Organizations;

public interface IShopAccountService
{
    Task<ShopAccountOpenResult> OpenAsync(string? cvr, string? companyName, string? email, CancellationToken cancellationToken);
}

public sealed record ShopAccountOpenResult(bool Ready, string? Email, int Status)
{
    public static ShopAccountOpenResult Opened(string email) => new(true, email, 200);

    public static ShopAccountOpenResult NotReady(int status) => new(false, null, status);
}

public static class ShopAccountSecret
{
    public static bool IsConfigured(string? secret) =>
        secret is { Length: >= 16 and <= 200 }
        && secret.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static bool Matches(string? presented, string configured)
    {
        if (!IsConfigured(configured) || string.IsNullOrEmpty(presented))
            return false;
        var left = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(presented));
        var right = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(configured));
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(left, right);
    }
}

/// <summary>
/// Opens the organisation a paid shop order is allowed to use: work slips, time and customers.
/// KLS, inventory and automations are left out of the allowlist. The checkout email is invited.
/// The same CVR and email can be asked again until the invitation has been stored.
/// </summary>
public sealed class ShopAccountService(
    IShopAccountRepository repository,
    IOrganizationService organizations,
    IValidator<CreateOrganizationRequest> validator,
    ILogger<ShopAccountService> logger) : IShopAccountService
{
    public static readonly string[] CoreModules =
    [
        WorkslipModuleKey.Foundation.Value,
        WorkslipModuleKey.WorkManagement.Value,
        WorkslipModuleKey.TimeEconomics.Value,
    ];

    public async Task<ShopAccountOpenResult> OpenAsync(
        string? cvr,
        string? companyName,
        string? email,
        CancellationToken cancellationToken)
    {
        var number = OrganizationRequestValidator.NormalizeCvr(cvr ?? "");
        var name = (companyName ?? "").Trim();
        if (name.Length > 200)
            name = name[..200].TrimEnd();
        var normalizedEmail = (email ?? "").Trim().ToLowerInvariant();
        if (!IsEmail(normalizedEmail) || name.Length == 0)
            return ShopAccountOpenResult.NotReady(400);

        var request = new CreateOrganizationRequest(name, number, name, normalizedEmail, null);
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return ShopAccountOpenResult.NotReady(400);

        var existing = await repository.FindByCvrAsync(number, cancellationToken);
        if (existing is null)
        {
            if (await repository.FindEmailOwnerAsync(normalizedEmail, cancellationToken) is not null)
                return ShopAccountOpenResult.NotReady(409);

            OrganizationOnboardingResponse? created;
            try
            {
                created = await repository.CreateWithModulesAsync(request, number, CoreModules, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Shop account create failed. Cvr: {Cvr}.", number);
                return ShopAccountOpenResult.NotReady(503);
            }

            existing = created is null
                ? await repository.FindByCvrAsync(number, cancellationToken)
                : new ShopAccountOrganization(created.Organization.Id, normalizedEmail, false);
            if (existing is null)
                return ShopAccountOpenResult.NotReady(503);
        }

        if (!string.Equals(existing.AdminEmail?.Trim(), normalizedEmail, StringComparison.OrdinalIgnoreCase))
            return ShopAccountOpenResult.NotReady(409);
        if (existing.InvitationSent)
            return ShopAccountOpenResult.Opened(normalizedEmail);

        try
        {
            var invited = await organizations.UpsertAdminAsync(
                existing.Id,
                new UpsertOrganizationAdminRequest(normalizedEmail, name, null),
                cancellationToken);
            if (invited.IsSuccess)
                return ShopAccountOpenResult.Opened(normalizedEmail);
            var status = invited.Status == ResultStatus.Conflict ? 409 : 503;
            return ShopAccountOpenResult.NotReady(status);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Shop account invite failed. Cvr: {Cvr}.", number);
            return ShopAccountOpenResult.NotReady(503);
        }
    }

    private static bool IsEmail(string email)
    {
        if (email.Length is < 3 or > 320 || email.Contains(' '))
            return false;
        var at = email.IndexOf('@');
        return at > 0 && email.IndexOf('@', at + 1) < 0 && email[(at + 1)..].Contains('.');
    }
}
