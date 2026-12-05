using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Sustainsys.Saml2.AspNetCore2;

namespace Endpoints;

public sealed record SessionResponse(string Username, string? Email, string? DisplayName, bool IsAdmin);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/auth").WithTags("Auth");

        // Full-page navigation target: redirects the browser to Okta, then back to returnUrl.
        auth.MapGet("/login", (string? returnUrl) =>
                Results.Challenge(
                    new AuthenticationProperties { RedirectUri = IsLocalUrl(returnUrl) ? returnUrl : "/" },
                    [Saml2Defaults.Scheme]))
            .AllowAnonymous();

        auth.MapGet("/me", async (ClaimsPrincipal user, IAuthorizationService authorization) =>
                user.Identity?.IsAuthenticated == true
                    ? Results.Ok(new SessionResponse(
                        user.Identity.Name!,
                        user.FindFirstValue("email") ?? user.FindFirstValue(ClaimTypes.Email),
                        FormatDisplayName(user),
                        (await authorization.AuthorizeAsync(user, AdminEndpoints.Policy)).Succeeded))
                    : Results.Unauthorized())
            .AllowAnonymous();

        // Ends the FlashSale session only; the Okta session stays alive, as SAML single
        // logout needs an SP signing certificate registered with Okta.
        auth.MapPost("/logout", async (HttpContext context) =>
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.NoContent();
            })
            .AllowAnonymous();
    }

    private static string? FormatDisplayName(ClaimsPrincipal user)
    {
        var name = $"{user.FindFirstValue(ClaimTypes.GivenName)} {user.FindFirstValue(ClaimTypes.Surname)}".Trim();
        return name.Length > 0 ? name : user.FindFirstValue("display_name");
    }

    private static bool IsLocalUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        url[0] == '/' &&
        (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
}
