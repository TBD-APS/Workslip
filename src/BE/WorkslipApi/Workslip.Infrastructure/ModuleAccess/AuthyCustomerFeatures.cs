using System.Security.Cryptography;
using System.Text;
using Ardalis.Result;
using Boney.FeatureFlags;
using Boney.Integration;
using Microsoft.Extensions.Configuration;
using Workslip.Application.ModuleAccess;

namespace Workslip.Infrastructure.ModuleAccess;

/// <summary>The only customer-feature transport. Original Boney SDKs own the
/// signed machine exchange, feature token validation and scope enforcement.
/// This adapter owns explicit Workslip-to-Authy mapping and protected file I/O.</summary>
public sealed class AuthyCustomerFeatures : IWorkslipCustomerFeatures, IDisposable
{
    public const string PowerBiReporting = "power-bi-reporting";
    private sealed record Binding(Guid Organization, AuthyMachineRegistration Machine, string KeyFile);
    private readonly IReadOnlyDictionary<Guid, Binding> bindings;
    private readonly string? clientId;
    private readonly AuthyProductFeatureClient? reader;
    private readonly AuthyMachineTokenExchange tokens;

    public AuthyCustomerFeatures(IConfiguration configuration,
        HttpMessageHandler? tokenHandler = null, HttpMessageHandler? featuresHandler = null)
    {
        bindings = new Dictionary<Guid, Binding>();
        tokens = tokenHandler is null ? new() : new(tokenHandler);
        try
        {
            var section = configuration.GetSection("CustomerFeatures");
            if (!section.Exists()) return;
            var supported = new HashSet<string>(["ClientId", "Organizations"], StringComparer.OrdinalIgnoreCase);
            if (section.GetChildren().Any(child => !supported.Contains(child.Key)) || !Canonical(section["ClientId"]))
                throw new ArgumentException("An explicit product registration is required.");
            clientId = section["ClientId"];
            var mapped = new Dictionary<Guid, Binding>();
            foreach (var row in section.GetSection("Organizations").GetChildren())
            {
                var fields = new HashSet<string>(["Organization", "AuthyOrganization", "MachineClientId", "Audience", "ConnectionId", "PrivateKeyFile"], StringComparer.OrdinalIgnoreCase);
                var machine = row["MachineClientId"]; var file = row["PrivateKeyFile"];
                if (mapped.Count >= 256 || !Canonical(row["Organization"]) || !Canonical(row["AuthyOrganization"]) ||
                    !Canonical(row["Audience"]) || !Canonical(row["ConnectionId"]) ||
                    row.GetChildren().Any(child => !fields.Contains(child.Key)) ||
                    machine is not { Length: > 3 and <= 64 } || !machine.StartsWith("mc_", StringComparison.Ordinal) ||
                    machine.Skip(3).Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_') ||
                    file is null || !Path.IsPathFullyQualified(file))
                    throw new ArgumentException("An explicit native organization and customer metadata connection are required.");
                mapped.Add(Guid.Parse(row["Organization"]!), new(Guid.Parse(row["AuthyOrganization"]!),
                    new(machine, row["Audience"]!, Guid.Parse(row["ConnectionId"]!)), file));
            }
            if (mapped.Count == 0) throw new ArgumentException("A complete native customer mapping is required.");
            var featureBinding = new AuthyFeatureBinding(new Uri("https://authy.mrsoftware.dk"), clientId!, "workslip", false);
            reader = featuresHandler is null ? new(featureBinding) : new(featureBinding, featuresHandler);
            bindings = mapped;
        }
        catch (Exception error) when (error is ArgumentException or ProductFeatureConfigurationException or InvalidOperationException)
        {
            // A missing/partial optional registration must not prevent native
            // sign-in, Foundation, repair paths or ordinary time/job work.
            // No fallback customer, reader or all-enabled response is created.
            bindings = new Dictionary<Guid, Binding>();
            clientId = null;
        }
    }

    public async ValueTask<Result<WorkslipCustomerFeatureSnapshot>> ReadAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (reader is null || clientId is null || !bindings.TryGetValue(organizationId, out var binding))
            return Result<WorkslipCustomerFeatureSnapshot>.Error("customer_features_unavailable");
        try
        {
            var credential = await tokens.AcquireAsync(binding.Machine, new KeyFileSigner(binding.KeyFile), cancellationToken);
            var current = await reader.AvailabilityAsync(binding.Organization, credential.Value, cancellationToken);
            if (current.Scope != new ProductFeatureScope("workslip", binding.Organization.ToString("D")) ||
                current.Features.Count != 1 || current.Features[0].Key != PowerBiReporting ||
                current.Features[0].Dependencies.Count != 0 || current.Features[0].CustomImplementation)
                return Result<WorkslipCustomerFeatureSnapshot>.Error("customer_features_unavailable");
            return Result<WorkslipCustomerFeatureSnapshot>.Success(new(organizationId, current.Version,
                current.Features[0].Enabled,
                $"https://authy.mrsoftware.dk/apps/{clientId}/organizations/{binding.Organization:D}/features"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is ProductFeatureConfigurationException or AuthyMachineExchangeException or
            IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or HttpRequestException or OperationCanceledException)
        {
            return Result<WorkslipCustomerFeatureSnapshot>.Error("customer_features_unavailable");
        }
    }

    public void Dispose() { reader?.Dispose(); tokens.Dispose(); }
    private static bool Canonical(string? value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty && id.ToString("D") == value;

    private sealed class KeyFileSigner(string file) : IAuthyMachineAssertionSigner
    {
        public async ValueTask<byte[]> SignDigestAsync(ReadOnlyMemory<byte> digest, CancellationToken cancellationToken)
        {
            if (digest.Length != 32) throw new CryptographicException();
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            var bytes = new byte[16385]; var length = 0;
            try
            {
                while (length < bytes.Length)
                {
                    var count = await stream.ReadAsync(bytes.AsMemory(length), cancellationToken);
                    if (count == 0) break;
                    length += count;
                }
                if (length == 0 || length == bytes.Length) throw new CryptographicException();
                using var key = ECDsa.Create();
                key.ImportFromPem(new UTF8Encoding(false, true).GetString(bytes, 0, length));
                if (key.KeySize != 256 || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
                    throw new CryptographicException();
                cancellationToken.ThrowIfCancellationRequested();
                return key.SignHash(digest.Span, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }
}
