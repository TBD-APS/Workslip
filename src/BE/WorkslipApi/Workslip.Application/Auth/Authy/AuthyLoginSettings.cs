using Microsoft.Extensions.Configuration;

namespace Workslip.Application.Auth.Authy;

/// <summary>
/// The explicit "Log ind med Authy" registration. Everything is read from the
/// <c>AuthyLogin</c> configuration section; nothing is inferred from an e-mail
/// address, an Entra tenant or an organization name.
/// </summary>
/// <remarks>
/// A missing section leaves Authy login off. A partial or malformed section also
/// leaves it off (and <see cref="Problem"/> says why) instead of stopping the API:
/// the Microsoft and one-time-code logins must keep working when the optional
/// Authy registration is wrong.
/// </remarks>
public sealed class AuthyLoginSettings
{
    public const string SectionName = "AuthyLogin";

    /// <summary>The only issuer Workslip trusts. Tokens are compared byte for byte.</summary>
    public const string Issuer = "https://authy.mrsoftware.dk";

    private static readonly HashSet<string> SectionKeys =
        new(["ClientId", "RedirectUri", "Authority", "Organizations"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> OrganizationKeys =
        new(["AuthyOrganizationId", "WorkslipOrganizationId"], StringComparer.OrdinalIgnoreCase);

    private AuthyLoginSettings(
        bool enabled,
        string? problem,
        string clientId,
        Uri? redirectUri,
        Uri authority,
        IReadOnlyDictionary<Guid, Guid> organizations)
    {
        Enabled = enabled;
        Problem = problem;
        ClientId = clientId;
        RedirectUri = redirectUri;
        Authority = authority;
        Organizations = organizations;
    }

    public bool Enabled { get; }

    /// <summary>Why a present section was rejected. Never contains a configured value.</summary>
    public string? Problem { get; }

    public string ClientId { get; }

    public Uri? RedirectUri { get; }

    /// <summary>
    /// Where Workslip calls Authy. Always the issuer, except that Development may
    /// point at a loopback test provider; the tokens must still carry <see cref="Issuer"/>.
    /// </summary>
    public Uri Authority { get; }

    /// <summary>Authy organization id to Workslip organization id.</summary>
    public IReadOnlyDictionary<Guid, Guid> Organizations { get; }

    public static AuthyLoginSettings Disabled { get; } = new(
        false, null, string.Empty, null, new Uri(Issuer), new Dictionary<Guid, Guid>());

    public Uri AuthorizationEndpoint => new(Authority, "/authorize");

    public static AuthyLoginSettings Read(IConfiguration configuration, bool isDevelopment)
    {
        var section = configuration.GetSection(SectionName);
        if (!section.Exists())
        {
            return Disabled;
        }

        if (section.GetChildren().Any(child => !SectionKeys.Contains(child.Key)))
        {
            return Rejected("AuthyLogin contains an unknown setting.");
        }

        var clientId = section["ClientId"];
        if (!IsCanonicalGuid(clientId))
        {
            return Rejected("AuthyLogin:ClientId must be the registered Workslip client id.");
        }

        if (!TryReadAddress(section["RedirectUri"], isDevelopment, out var redirectUri)
            || redirectUri.Query.Length != 0
            || redirectUri.Fragment.Length != 0)
        {
            return Rejected("AuthyLogin:RedirectUri must be the exact registered HTTPS callback.");
        }

        var authority = new Uri(Issuer);
        var configuredAuthority = section["Authority"];
        if (!string.IsNullOrWhiteSpace(configuredAuthority))
        {
            if (!TryReadAddress(configuredAuthority, isDevelopment, out var candidate)
                || candidate.AbsolutePath != "/"
                || candidate.Query.Length != 0
                || candidate.Fragment.Length != 0
                || (candidate.GetLeftPart(UriPartial.Authority) != Issuer && !(isDevelopment && candidate.IsLoopback)))
            {
                return Rejected("AuthyLogin:Authority must be the Authy issuer; only Development can use a loopback provider.");
            }

            authority = candidate;
        }

        var organizations = new Dictionary<Guid, Guid>();
        foreach (var row in section.GetSection("Organizations").GetChildren())
        {
            if (row.GetChildren().Any(child => !OrganizationKeys.Contains(child.Key))
                || !IsCanonicalGuid(row["AuthyOrganizationId"])
                || !IsCanonicalGuid(row["WorkslipOrganizationId"]))
            {
                return Rejected("Every AuthyLogin:Organizations row needs AuthyOrganizationId and WorkslipOrganizationId.");
            }

            var authyOrganization = Guid.Parse(row["AuthyOrganizationId"]!);
            var workslipOrganization = Guid.Parse(row["WorkslipOrganizationId"]!);
            if (organizations.ContainsKey(authyOrganization)
                || organizations.ContainsValue(workslipOrganization)
                || organizations.Count >= 256)
            {
                return Rejected("AuthyLogin:Organizations must map each organization once.");
            }

            organizations.Add(authyOrganization, workslipOrganization);
        }

        if (organizations.Count == 0)
        {
            return Rejected("AuthyLogin needs at least one explicit organization mapping.");
        }

        return new AuthyLoginSettings(true, null, clientId!, redirectUri, authority, organizations);
    }

    private static AuthyLoginSettings Rejected(string problem) =>
        new(false, problem, string.Empty, null, new Uri(Issuer), new Dictionary<Guid, Guid>());

    private static bool IsCanonicalGuid(string? value) =>
        Guid.TryParseExact(value, "D", out var parsed)
        && parsed != Guid.Empty
        && string.Equals(parsed.ToString("D"), value, StringComparison.Ordinal);

    private static bool TryReadAddress(string? value, bool isDevelopment, out Uri address)
    {
        address = null!;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate)
            || candidate.UserInfo.Length != 0
            || (candidate.Scheme != Uri.UriSchemeHttps
                && !(isDevelopment && candidate.IsLoopback && candidate.Scheme == Uri.UriSchemeHttp)))
        {
            return false;
        }

        address = candidate;
        return true;
    }
}
