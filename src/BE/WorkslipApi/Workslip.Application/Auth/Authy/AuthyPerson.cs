using System.Globalization;
using System.Security.Claims;
using System.Text.Json;

namespace Workslip.Application.Auth.Authy;

/// <summary>One <c>authy_roles</c> entry: a role in one Authy organization.</summary>
public sealed record AuthyRoleGrant(Guid AuthyOrganizationId, string Role, Guid? FilialId);

/// <summary>
/// A workforce person read from an Authy access token whose signature, issuer,
/// audience and lifetime were already validated.
/// </summary>
/// <remarks>
/// The structure follows Boney.App's <c>AuthyIdentity</c> (TBD-APS/boney
/// <c>src/Boney.App/Authy/AuthyIdentity.cs</c>) with one deliberate difference:
/// a role value Workslip does not know (for example <c>dispatcher</c>) is kept
/// as data instead of rejecting the whole token. Workslip then refuses that role
/// only in the organization where it is held, so a person who is a dispatcher in
/// one company is not locked out of another company where they are an employee.
/// Boney.App itself is not consumed: its registration replaces the host's default
/// authentication scheme and policy, which Workslip's combined Local/Entra scheme
/// cannot give up.
/// </remarks>
public sealed record AuthyPerson(Guid ObjectId, bool Superadmin, long AccessVersion, IReadOnlyList<AuthyRoleGrant> Grants)
{
    private const int MaxGrants = 1000;
    private const int MaxTokenLifetimeSeconds = 900;
    private const int AllowedIssuedAtSkewSeconds = 30;

    public static bool TryRead(ClaimsPrincipal? principal, DateTimeOffset now, out AuthyPerson person)
    {
        person = new AuthyPerson(Guid.Empty, false, 0, []);
        if (principal?.Identity?.IsAuthenticated != true
            || !Guid.TryParseExact(Single(principal, "sub"), "D", out var objectId)
            || objectId == Guid.Empty
            || Single(principal, "iss") != AuthyLoginSettings.Issuer
            // Machine (authy_kind=machine) and public-account (authy_kind=public)
            // tokens never sign a person into Workslip.
            || principal.FindAll("authy_kind").Any()
            || Single(principal, "authy_superadmin") is not ("true" or "false" or "True" or "False")
            || !long.TryParse(Single(principal, "iat"), NumberStyles.None, CultureInfo.InvariantCulture, out var issued)
            || !long.TryParse(Single(principal, "exp"), NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            || !long.TryParse(Single(principal, "authy_access_version"), NumberStyles.None, CultureInfo.InvariantCulture, out var accessVersion)
            || accessVersion < 1
            || issued < 0
            || expires <= issued
            || expires - issued > MaxTokenLifetimeSeconds
            || issued > now.ToUnixTimeSeconds() + AllowedIssuedAtSkewSeconds)
        {
            return false;
        }

        var grants = new List<AuthyRoleGrant>();
        var organizations = new HashSet<Guid>();
        var claims = principal.FindAll("authy_roles").ToArray();
        // IdentityModel expands a non-empty JSON array into one JSON claim per
        // object. An empty array may be represented by no claims at all.
        if (claims.Length > MaxGrants)
        {
            return false;
        }

        try
        {
            // Deserializing to JsonElement yields a detached element: nothing to dispose.
            foreach (var root in claims.Select(claim => JsonSerializer.Deserialize<JsonElement>(claim.Value)))
            {
                if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in root.EnumerateArray())
                    {
                        if (!TryAdd(item, grants, organizations))
                        {
                            return false;
                        }
                    }
                }
                else if (!TryAdd(root, grants, organizations))
                {
                    return false;
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }

        var superadmin = string.Equals(Single(principal, "authy_superadmin"), "true", StringComparison.OrdinalIgnoreCase);
        person = new AuthyPerson(objectId, superadmin, accessVersion, grants);
        return true;
    }

    private static bool TryAdd(JsonElement item, List<AuthyRoleGrant> grants, HashSet<Guid> organizations)
    {
        if (grants.Count >= MaxGrants || item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var properties = item.EnumerateObject().ToArray();
        if (properties.Any(property => property.Name is not ("org" or "role" or "filial"))
            || properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length
            || !item.TryGetProperty("org", out var org)
            || org.ValueKind != JsonValueKind.String
            || !Guid.TryParseExact(org.GetString(), "D", out var organization)
            || organization == Guid.Empty
            || !organizations.Add(organization)
            || !item.TryGetProperty("role", out var role)
            || role.ValueKind != JsonValueKind.String
            || !IsRoleName(role.GetString()))
        {
            return false;
        }

        Guid? filial = null;
        if (item.TryGetProperty("filial", out var branch))
        {
            if (branch.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(branch.GetString(), "D", out var filialId)
                || filialId == Guid.Empty)
            {
                return false;
            }

            filial = filialId;
        }

        grants.Add(new AuthyRoleGrant(organization, role.GetString()!, filial));
        return true;
    }

    // A role is a short lower-case word. Its meaning is decided by AuthyRoleMap,
    // so an unknown but well-formed role is data, not a malformed token.
    private static bool IsRoleName(string? value) =>
        value is { Length: > 0 and <= 40 } && value.All(character => character is >= 'a' and <= 'z' or '_');

    private static string? Single(ClaimsPrincipal principal, string name)
    {
        var claims = principal.FindAll(name).Take(2).ToArray();
        return claims.Length == 1 ? claims[0].Value : null;
    }
}

/// <summary>
/// The only Authy role translation Workslip makes. Everything else, including
/// Authy's own superadmin flag, grants nothing in Workslip.
/// </summary>
public static class AuthyRoleMap
{
    public static string? ToWorkslipRole(string authyRole) => authyRole switch
    {
        "admin" => Workslip.Domain.Roles.Admin,
        "employee" => Workslip.Domain.Roles.User,
        _ => null
    };
}
