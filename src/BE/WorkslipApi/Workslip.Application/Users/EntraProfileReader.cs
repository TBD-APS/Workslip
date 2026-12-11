using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;
using Workslip.Application.Auth.Authy;

namespace Workslip.Application.Users;

/// <summary>
/// Reads one person's display name and e-mail address from Microsoft Graph by
/// Entra object id, with the API's existing Graph identity (ADR 0001 already
/// grants it <c>User.ReadWrite.All</c>, which covers this read). No new Graph
/// permission is used.
/// </summary>
public sealed class EntraProfileReader(
    GraphServiceClient graphClient,
    IConfiguration configuration,
    ILogger<EntraProfileReader> logger) : IEntraProfileReader
{
    private const string GuestMarker = "#EXT#";

    public async Task<EntraProfile> ReadAsync(string entraObjectId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration["Azure:AdOAuth:ClientId"]))
        {
            // Without an Entra registration there is no directory to read, and no
            // name or e-mail may be invented for a real person.
            logger.LogWarning("Entra profile cannot be read because Entra is not configured.");
            return new EntraProfile(EntraProfileStatus.Unavailable, null, null, null);
        }

        try
        {
            var user = await graphClient.Users[entraObjectId].GetAsync(
                request => request.QueryParameters.Select = ["id", "displayName", "mail", "otherMails", "userPrincipalName"],
                cancellationToken);
            if (user is null)
            {
                return new EntraProfile(EntraProfileStatus.NotFound, null, null, null);
            }

            var email = FirstAddress(user.Mail)
                ?? user.OtherMails?.Select(FirstAddress).FirstOrDefault(value => value is not null)
                ?? (user.UserPrincipalName?.Contains(GuestMarker, StringComparison.OrdinalIgnoreCase) == true
                    ? null
                    : FirstAddress(user.UserPrincipalName));
            var entraEmail = FirstAddress(user.Mail) ?? user.UserPrincipalName;
            return new EntraProfile(EntraProfileStatus.Found, email, user.DisplayName, entraEmail);
        }
        catch (ODataError error) when (error.ResponseStatusCode == 404)
        {
            return new EntraProfile(EntraProfileStatus.NotFound, null, null, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The exception type only: a Graph error message can quote the request.
            logger.LogWarning("Entra profile read failed. ExceptionType={ExceptionType}.", exception.GetType().Name);
            return new EntraProfile(EntraProfileStatus.Unavailable, null, null, null);
        }
    }

    private static string? FirstAddress(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains('@') ? value.Trim() : null;
}
