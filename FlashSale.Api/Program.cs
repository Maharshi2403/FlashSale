using Inventory.InventorySchema;
using Endpoints;
using OrderChanel.ServiceChannel;
using OrderEngine.DisruptorEngine;
using Model.ServicesHandler;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Services.NotificationHandler;
using Sustainsys.Saml2;
using Sustainsys.Saml2.AspNetCore2;
using Sustainsys.Saml2.Metadata;

var builder = WebApplication.CreateBuilder(args);

var saml = builder.Configuration.GetSection("Saml");

builder.Services.AddSingleton<InventorySchema>();
builder.Services.AddSingleton<OrderCancellation>();

builder.Services.AddSingleton<ServiceHandler, OrderWriter>();
builder.Services.AddSingleton<ServiceHandler>(services =>
    services.GetRequiredService<NotificationHandler>());
builder.Services.AddHttpClient<NotificationHandler>(client =>
{
    client.BaseAddress = new Uri(
        builder.Configuration["Brevo:BaseUrl"] ?? "https://api.brevo.com/v3/");
});

// The UI (or a reverse proxy in production) forwards /api, /auth and /Saml2 to this
// API, so trust X-Forwarded-* from loopback to see the browser's https scheme and host.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost;
});

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.Cookie.Name = "flashsale.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;

        // The SPA starts sign-in explicitly via /auth/login, so API calls get status codes, not redirects.
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    })
    .AddSaml2(options =>
    {
        options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.SPOptions.EntityId = new EntityId(saml["SpEntityId"]);
        options.SPOptions.PublicOrigin = new Uri(saml["PublicOrigin"]!);
        options.SPOptions.ReturnUrl = new Uri(options.SPOptions.PublicOrigin, "/");

        options.IdentityProviders.Add(
            new IdentityProvider(new EntityId(saml["IdpEntityId"]), options.SPOptions)
            {
                MetadataLocation = saml["IdpMetadataUrl"],
                LoadMetadata = true,
            });

        // The IdP's "name" attribute is a display name, not a stable key. Keep it as display_name
        // and make the NameID (Auth0 user_id) the username that orders are stored under.
        options.Notifications.AcsCommandResultCreated = (result, _) =>
        {
            var identity = result.Principal.Identities.First();
            foreach (var nameClaim in identity.FindAll(ClaimTypes.Name).ToList())
            {
                identity.RemoveClaim(nameClaim);
                identity.AddClaim(new Claim("display_name", nameClaim.Value));
            }

            var nameId = identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (nameId is not null)
                identity.AddClaim(new Claim(ClaimTypes.Name, nameId));
        };
    });

var adminUsers = builder.Configuration.GetSection("Admin:Users").Get<string[]>() ?? [];

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    options.AddPolicy(AdminEndpoints.Policy, policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context => AdminEndpoints.IsAdmin(context.User, adminUsers)));
});

builder.Services.AddSingleton<ServiceChannel>();

builder.Services.AddSingleton<DisruptorEngine>(on =>
{
    var Inventory = on.GetRequiredService<InventorySchema>();
    var channel = on.GetRequiredService<ServiceChannel>();

    return new DisruptorEngine(
        Inventory,
        channel,
        4096
    );
});


var app = builder.Build();
app.UseForwardedHeaders();

app.UseAuthentication();
app.UseAuthorization();

// Cookie auth makes the API CSRF-able; require a header a cross-site form post cannot send.
app.Use(async (context, next) =>
{
    var request = context.Request;
    if (!HttpMethods.IsGet(request.Method) &&
        !HttpMethods.IsHead(request.Method) &&
        !HttpMethods.IsOptions(request.Method) &&
        (request.Path.StartsWithSegments("/api") || request.Path.StartsWithSegments("/auth")) &&
        request.Headers["X-CSRF"] != "1")
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("Missing X-CSRF header.");
        return;
    }

    await next();
});

app.MapAuthEndpoints();
app.MapOrderEndpoints();
app.MapAdminEndpoints();

var disruptor = app.Services.GetRequiredService<DisruptorEngine>();
disruptor.Start();

app.Run();
