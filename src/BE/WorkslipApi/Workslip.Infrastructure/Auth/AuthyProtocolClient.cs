using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Workslip.Application.Auth.Authy;

namespace Workslip.Infrastructure.Auth;

/// <summary>
/// Authy's published signing keys (discovery + JWKS), cached and refreshed by
/// IdentityModel's configuration manager. One instance per process.
/// </summary>
public sealed class AuthySigningKeys
{
    private readonly ConfigurationManager<OpenIdConnectConfiguration>? manager;

    public AuthySigningKeys(AuthyLoginSettings settings, IHttpClientFactory httpClientFactory)
        : this(settings, httpClientFactory.CreateClient(AuthyProtocolClient.HttpClientName))
    {
    }

    internal AuthySigningKeys(AuthyLoginSettings settings, HttpClient httpClient)
    {
        if (!settings.Enabled)
        {
            return;
        }

        manager = new ConfigurationManager<OpenIdConnectConfiguration>(
            new Uri(settings.Authority, "/.well-known/openid-configuration").AbsoluteUri,
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(httpClient)
            {
                // Only the Development loopback provider is plain HTTP; see AuthyLoginSettings.
                RequireHttps = settings.Authority.Scheme == Uri.UriSchemeHttps
            });
    }

    public async Task<ICollection<SecurityKey>> GetAsync(CancellationToken cancellationToken)
    {
        if (manager is null)
        {
            throw new InvalidOperationException("Authy login is not configured.");
        }

        var configuration = await manager.GetConfigurationAsync(cancellationToken);
        // Keys are trusted only from a discovery document that names Authy itself.
        if (!string.Equals(configuration.Issuer, AuthyLoginSettings.Issuer, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Authy discovery names another issuer.");
        }

        return configuration.SigningKeys;
    }

    public void RequestRefresh() => manager?.RequestRefresh();
}

/// <summary>
/// Workslip's client for Authy's token endpoints: JWT validation against the
/// published keys, <c>/introspect</c> and the authorization-code <c>/token</c>
/// exchange of the public Workslip client (no client secret).
/// </summary>
/// <remarks>
/// Modelled on Boney.App's <c>AuthyAccessProbe</c> and <c>AuthyTokenRelay</c>
/// (TBD-APS/boney <c>src/Boney.App/Authy/</c>). Provider response bodies and
/// tokens are never logged.
/// </remarks>
public sealed class AuthyProtocolClient(
    HttpClient http,
    AuthyLoginSettings settings,
    AuthySigningKeys signingKeys,
    ILogger<AuthyProtocolClient> logger) : IAuthyTokenValidator, IAuthyAccessProbe, IAuthyCodeExchange
{
    public const string HttpClientName = "authy-login";
    private const int MaxIntrospectionBytes = 1024;
    private const int MaxTokenResponseBytes = 131072;
    private const int MaxAccessTokenSeconds = 900;

    public async Task<AuthyTokenCheck> ValidateAsync(string accessToken, CancellationToken cancellationToken)
    {
        if (!settings.Enabled)
        {
            return AuthyTokenCheck.Invalid;
        }

        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        if (!handler.CanReadToken(accessToken))
        {
            return AuthyTokenCheck.Invalid;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            ICollection<SecurityKey> keys;
            try
            {
                keys = await signingKeys.GetAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Authy signing keys could not be read. ExceptionType={ExceptionType}.", exception.GetType().Name);
                return AuthyTokenCheck.Unavailable;
            }

            var result = await handler.ValidateTokenAsync(accessToken, Parameters(keys));
            if (result.IsValid)
            {
                return new AuthyTokenCheck(AuthyTokenStatus.Valid, new ClaimsPrincipal(result.ClaimsIdentity));
            }

            // A key Authy has rotated in since the last read: refresh once, then decide.
            if (attempt == 0 && result.Exception is SecurityTokenSignatureKeyNotFoundException)
            {
                signingKeys.RequestRefresh();
                continue;
            }

            logger.LogInformation(
                "Authy token rejected. Reason={Reason}.",
                result.Exception?.GetType().Name ?? "unknown");
            return AuthyTokenCheck.Invalid;
        }

        return AuthyTokenCheck.Invalid;
    }

    public async Task<AuthyAccessState> CheckAsync(string accessToken, CancellationToken cancellationToken)
    {
        if (!settings.Enabled)
        {
            return AuthyAccessState.Unavailable;
        }

        try
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = settings.ClientId,
                ["token"] = accessToken
            });
            using var response = await http.PostAsync(new Uri(settings.Authority, "/introspect"), body, cancellationToken);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxIntrospectionBytes)
            {
                return AuthyAccessState.Unavailable;
            }

            var bytes = await ReadBoundedAsync(response, MaxIntrospectionBytes, cancellationToken);
            if (bytes is null)
            {
                return AuthyAccessState.Unavailable;
            }

            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Count() != 1
                || !root.TryGetProperty("active", out var active))
            {
                return AuthyAccessState.Unavailable;
            }

            return active.ValueKind switch
            {
                JsonValueKind.True => AuthyAccessState.Active,
                JsonValueKind.False => AuthyAccessState.Inactive,
                _ => AuthyAccessState.Unavailable
            };
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            logger.LogWarning("Authy introspection failed. ExceptionType={ExceptionType}.", exception.GetType().Name);
            return AuthyAccessState.Unavailable;
        }
    }

    public async Task<AuthyCodeExchangeResult> ExchangeAsync(string code, string codeVerifier, CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.RedirectUri is null)
        {
            return new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.Unavailable, null, 0);
        }

        try
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = settings.ClientId,
                ["redirect_uri"] = settings.RedirectUri.AbsoluteUri,
                ["code"] = code,
                ["code_verifier"] = codeVerifier
            });
            using var response = await http.PostAsync(new Uri(settings.Authority, "/token"), body, cancellationToken);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                return new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.InvalidGrant, null, 0);
            }

            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxTokenResponseBytes)
            {
                return new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.Unavailable, null, 0);
            }

            var bytes = await ReadBoundedAsync(response, MaxTokenResponseBytes, cancellationToken);
            if (bytes is null)
            {
                return new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.Unavailable, null, 0);
            }

            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("access_token", out var token)
                || token.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(token.GetString())
                || !root.TryGetProperty("expires_in", out var expiry)
                || !expiry.TryGetInt32(out var seconds)
                || seconds is < 1 or > MaxAccessTokenSeconds
                || !root.TryGetProperty("token_type", out var type)
                || type.ValueKind != JsonValueKind.String
                || !string.Equals(type.GetString(), "Bearer", StringComparison.OrdinalIgnoreCase))
            {
                return new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.Unavailable, null, 0);
            }

            // Authy's refresh token is dropped here on purpose: after login the
            // person holds a Workslip session, not an Authy one.
            return new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.Exchanged, token.GetString(), seconds);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            logger.LogWarning("Authy code exchange failed. ExceptionType={ExceptionType}.", exception.GetType().Name);
            return new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.Unavailable, null, 0);
        }
    }

    private TokenValidationParameters Parameters(ICollection<SecurityKey> keys) => new()
    {
        ValidateIssuer = true,
        ValidIssuer = AuthyLoginSettings.Issuer,
        ValidateAudience = true,
        ValidAudience = settings.ClientId,
        ValidateIssuerSigningKey = true,
        IssuerSigningKeys = keys,
        RequireSignedTokens = true,
        ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.Zero
    };

    private static async Task<byte[]?> ReadBoundedAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[maxBytes + 1];
        var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        return size > maxBytes ? null : buffer[..size];
    }

    private static bool IsTransportFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException
        || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested;
}
