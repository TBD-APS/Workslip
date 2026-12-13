using Workslip.Api.Helpers;
using Workslip.Api.ViewModels;
using Workslip.Application.Auth;
using Workslip.Application.ModuleAccess;
using Workslip.Application.Auth.Authy;
using Workslip.Application.Invitations;
using Workslip.Application.Users;
using ArdalisResult = Ardalis.Result;

namespace Workslip.Api.Endpoints;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("auth");

        group.MapGet("/me", async (IAuthService service, CancellationToken cancellationToken) =>
        {
            try
            {
                var me = await service.GetCurrentUserAsync(cancellationToken);
                return Results.Ok(UserViewModelBuilder.ToUser(me));
            }
            catch (UnauthorizedAccessException)
            {
                return Results.Unauthorized();
            }
        })
        .Produces<UserViewModel>()
        .Produces(StatusCodes.Status401Unauthorized)
        .RequireAuthorization(AuthPolicies.RequireReadAccess);

        group.MapGet("/modules", async (IWorkslipModuleAccess access, CancellationToken cancellationToken) =>
        {
            var modules = await access.GetEnabledModulesAsync(cancellationToken);
            return Results.Ok(new
            {
                modules = modules.Select(module => module.Value).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            });
        }).RequireAuthorization(AuthPolicies.RequireReadAccess);

        group.MapPatch("/me", async (UpdateUserRequest request, IAuthService service, HttpContext httpContext, CancellationToken cancellationToken) =>
        {
            HttpCacheHeaders.SetNoStore(httpContext);
            var result = await service.UpdateCurrentUserAsync(request, cancellationToken);
            return ResultExtensions.ToHttpResult(result, UserViewModelBuilder.ToUser);
        }).Produces<UserViewModel>().RequireAuthorization(AuthPolicies.RequireUser);

        group.MapPost("/send-code", async (SendCodeRequest request, IAuthService service, CancellationToken cancellationToken) =>
        {
            await service.SendLoginCodeAsync(request, cancellationToken);
            return Results.Ok(new { message = "Hvis e-mailen findes, er en kode sendt." });
        });

        group.MapPost("/verify-code/{code}", async (string code, SendCodeRequest request, IAuthService service, IRefreshSessionService sessions, IConfiguration configuration, HttpContext context, CancellationToken cancellationToken) =>
        {
            var result = await service.VerifyLoginCodeAsync(new VerifyCodeRequest(request.Email, code), cancellationToken);
            return await CompleteLoginAsync(result, sessions, configuration, context, cancellationToken);
        }).Produces<AuthTokenResponse>();

        group.MapPost("/entra-enroll", async (EntraEnrollRequest request, IInvitationService service, IRefreshSessionService sessions, IConfiguration configuration, HttpContext context, CancellationToken cancellationToken) =>
        {
            var result = await service.CompleteEnrollmentAsync(request, cancellationToken);
            return await CompleteLoginAsync(result, sessions, configuration, context, cancellationToken);
        })
        .Produces<AuthTokenResponse>()
        .RequireAuthorization(policy => policy.AddAuthenticationSchemes("EntraJwt").RequireAuthenticatedUser());

        group.MapPost("/entra-login", async (IAuthService service, IRefreshSessionService sessions, IConfiguration configuration, HttpContext context, CancellationToken cancellationToken) =>
        {
            var result = await service.CompleteEntraLoginAsync(cancellationToken);
            return await CompleteLoginAsync(result, sessions, configuration, context, cancellationToken);
        })
        .Produces<AuthTokenResponse>()
        .RequireAuthorization(policy => policy.AddAuthenticationSchemes("EntraJwt").RequireAuthenticatedUser());

        group.MapGet("/authy/config", (IAuthyLoginService service, HttpContext context) =>
        {
            HttpCacheHeaders.SetNoStore(context);
            return Results.Ok(service.GetClientConfiguration());
        })
        .Produces<AuthyClientConfiguration>()
        .AllowAnonymous();

        group.MapPost("/authy/token", async (AuthyCodeExchangeRequest request, IAuthyLoginService service, HttpContext context, CancellationToken cancellationToken) =>
        {
            HttpCacheHeaders.SetNoStore(context);
            var result = await service.ExchangeCodeAsync(request, cancellationToken);
            return result.IsSuccess ? Results.Ok(result.Value) : AuthyRefusal(result);
        })
        .Produces<AuthyCodeExchangeResponse>()
        .Produces<AuthyLoginProblem>(StatusCodes.Status400BadRequest)
        .Produces<AuthyLoginProblem>(StatusCodes.Status401Unauthorized)
        .Produces<AuthyLoginProblem>(StatusCodes.Status404NotFound)
        .Produces<AuthyLoginProblem>(StatusCodes.Status503ServiceUnavailable)
        .AllowAnonymous()
        .RequireRateLimiting("auth-session");

        group.MapPost("/authy-login", async (AuthyLoginRequest request, IAuthyLoginService service, IRefreshSessionService sessions, IConfiguration configuration, HttpContext context, CancellationToken cancellationToken) =>
        {
            HttpCacheHeaders.SetNoStore(context);
            var result = await service.LoginAsync(request, cancellationToken);
            if (!result.IsSuccess)
            {
                return AuthyRefusal(result);
            }

            if (result.Value.User is null)
            {
                return Results.Conflict(new AuthyLoginProblem(
                    AuthyLoginErrors.OrganizationChoiceRequired,
                    AuthyMessage(AuthyLoginErrors.OrganizationChoiceRequired),
                    result.Value.Choices));
            }

            return await CompleteLoginAsync(
                ArdalisResult.Result<AuthUserInfo>.Success(result.Value.User),
                sessions,
                configuration,
                context,
                cancellationToken);
        })
        .Produces<AuthTokenResponse>()
        .Produces<AuthyLoginProblem>(StatusCodes.Status401Unauthorized)
        .Produces<AuthyLoginProblem>(StatusCodes.Status403Forbidden)
        .Produces<AuthyLoginProblem>(StatusCodes.Status404NotFound)
        .Produces<AuthyLoginProblem>(StatusCodes.Status409Conflict)
        .Produces<AuthyLoginProblem>(StatusCodes.Status503ServiceUnavailable)
        .AllowAnonymous()
        .RequireRateLimiting("auth-session");

        group.MapPost("/refresh", async (IRefreshSessionService sessions, IConfiguration configuration, HttpContext context, CancellationToken cancellationToken) =>
        {
            HttpCacheHeaders.SetNoStore(context);
            if (!RefreshSessionCookie.HasTrustedOrigin(context.Request, configuration))
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Untrusted request origin");
            }

            var result = await sessions.RefreshAsync(RefreshSessionCookie.Read(context.Request), cancellationToken);
            if (result.IsSuccess)
            {
                RefreshSessionCookie.Write(context, result.Value.RefreshToken, result.Value.ExpiresAt);
                return Results.Ok(JwtHelper.GenerateToken(result.Value.User, configuration));
            }

            if (result.Status == ArdalisResult.ResultStatus.Conflict)
            {
                return Results.Conflict(new
                {
                    error = "refresh_race",
                    message = "En anden forespørgsel fornyede sessionen. Prøv igen."
                });
            }

            RefreshSessionCookie.Clear(context);
            return Results.Unauthorized();
        })
        .Produces<AuthTokenResponse>()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status409Conflict)
        .RequireRateLimiting("auth-session");

        group.MapPost("/logout", async (IRefreshSessionService sessions, IConfiguration configuration, HttpContext context, CancellationToken cancellationToken) =>
        {
            HttpCacheHeaders.SetNoStore(context);
            if (!RefreshSessionCookie.HasTrustedOrigin(context.Request, configuration))
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Untrusted request origin");
            }

            await sessions.RevokeAsync(RefreshSessionCookie.Read(context.Request), cancellationToken);
            RefreshSessionCookie.Clear(context);
            return Results.NoContent();
        })
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status403Forbidden)
        .RequireRateLimiting("auth-session");

        group.MapGet("/invites", async (IInvitationService service, CancellationToken cancellationToken) =>
        {
            var result = await service.GetOrganizationInvitesAsync(cancellationToken);
            return ResultExtensions.ToHttpResult(result);
        }).RequireAuthorization(AuthPolicies.RequireAdmin);

        group.MapDelete("/invites/{inviteId:guid}", async (Guid inviteId, IInvitationStatusService service, CancellationToken cancellationToken) =>
        {
            var result = await service.ClearAsync(inviteId, cancellationToken);
            return ResultExtensions.ToHttpResult(result);
        }).RequireAuthorization(AuthPolicies.RequireAdmin);

        group.MapPost("/invite", async (InviteUsersRequest request, IInvitationService service, CancellationToken cancellationToken) =>
        {
            var result = await service.InviteUsersAsync(request, cancellationToken);
            return ResultExtensions.ToHttpResult(result);
        })
        .Produces<InviteUsersResponse>()
        .RequireAuthorization(AuthPolicies.RequireAdmin);

        group.MapPost("/invite/{token}/open", async (string token, IInvitationService service, CancellationToken cancellationToken) =>
        {
            var result = await service.MarkOpenedAsync(token, cancellationToken);
            return ResultExtensions.ToHttpResult(result);
        });

        return app;
    }

    private static Microsoft.AspNetCore.Http.IResult AuthyRefusal(ArdalisResult.IResult result)
    {
        var code = result.Errors.FirstOrDefault()
            ?? result.ValidationErrors.FirstOrDefault()?.Identifier
            ?? AuthyLoginErrors.TokenInvalid;
        var status = result.Status switch
        {
            ArdalisResult.ResultStatus.NotFound => StatusCodes.Status404NotFound,
            ArdalisResult.ResultStatus.Invalid => StatusCodes.Status400BadRequest,
            ArdalisResult.ResultStatus.Forbidden => StatusCodes.Status403Forbidden,
            ArdalisResult.ResultStatus.Conflict => StatusCodes.Status409Conflict,
            ArdalisResult.ResultStatus.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status401Unauthorized
        };
        return Results.Json(new AuthyLoginProblem(code, AuthyMessage(code), null), statusCode: status);
    }

    // Plain Danish for the person at the login screen. The code is the stable contract.
    private static string AuthyMessage(string code) => code switch
    {
        AuthyLoginErrors.Disabled => "Log ind med Authy er ikke slået til.",
        AuthyLoginErrors.InvalidRequest => "Svaret fra Authy var ufuldstændigt. Prøv igen.",
        AuthyLoginErrors.InvalidGrant => "Login med Authy udløb. Prøv igen.",
        AuthyLoginErrors.AccessInactive => "Din adgang i Authy er ændret. Log ind igen.",
        AuthyLoginErrors.Unavailable => "Authy svarer ikke lige nu. Prøv igen om lidt, eller log ind med Microsoft.",
        AuthyLoginErrors.NoWorkslipAccess => "Du har ikke adgang til Workslip i Authy. Bed din administrator om en rolle.",
        AuthyLoginErrors.RoleNotAllowed => "Din rolle i Authy giver ikke adgang til Workslip. Bed din administrator om rollen Administrator eller Medarbejder.",
        AuthyLoginErrors.OrganizationChoiceRequired => "Vælg den virksomhed, du vil logge ind i.",
        AuthyLoginErrors.OtherOrganization => "Din Workslip-bruger hører til en anden virksomhed. Kontakt support.",
        AuthyLoginErrors.EmailInUse => "Der findes allerede en Workslip-bruger med din e-mail. Bed din administrator om at koble den til din Microsoft-konto.",
        AuthyLoginErrors.ProfileMissing => "Vi kunne ikke hente dit navn og din e-mail fra Microsoft. Kontakt support.",
        AuthyLoginErrors.IdentityAmbiguous => "Din konto er koblet til flere Workslip-brugere. Kontakt support.",
        _ => "Vi kunne ikke bekræfte dit Authy-login. Prøv igen."
    };

    private static async Task<Microsoft.AspNetCore.Http.IResult> CompleteLoginAsync(
        ArdalisResult.Result<AuthUserInfo> login,
        IRefreshSessionService sessions,
        IConfiguration configuration,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        HttpCacheHeaders.SetNoStore(context);
        if (!login.IsSuccess)
        {
            return ResultExtensions.ToHttpResult(login, user => JwtHelper.GenerateToken(user, configuration));
        }

        await sessions.RevokeAsync(RefreshSessionCookie.Read(context.Request), cancellationToken);
        var grant = await sessions.StartAsync(login.Value, cancellationToken);
        RefreshSessionCookie.Write(context, grant.RefreshToken, grant.ExpiresAt);
        return Results.Ok(JwtHelper.GenerateToken(grant.User, configuration));
    }
}

/// <summary>An Authy login refusal, or the organization choice when <see cref="Organizations"/> is set.</summary>
public sealed record AuthyLoginProblem(
    string Error,
    string Message,
    IReadOnlyList<AuthyOrganizationChoice>? Organizations);
