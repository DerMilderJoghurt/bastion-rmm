using System.Threading.RateLimiting;
using Bastion.Server;
using Bastion.Server.Agents;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<BastionOptions>(builder.Configuration.GetSection(BastionOptions.SectionName));

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default fehlt.");
builder.Services.AddDbContext<BastionDbContext>(o => o.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());

builder.Services.AddDataProtection()
    .SetApplicationName("BastionRMM")
    .PersistKeysToDbContext<BastionDbContext>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/login";
        o.Cookie.Name = "bastion.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
    })
    .AddScheme<AuthenticationSchemeOptions, AgentAuthenticationHandler>(AgentAuthenticationHandler.SchemeName, null);

builder.Services.AddAuthorizationBuilder()
    // Standard: alles erfordert einen angemeldeten Admin, Ausnahmen werden explizit freigegeben.
    .SetFallbackPolicy(new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser().Build());

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(RateLimits.Registration, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(RateLimits.Login, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddSignalR(o =>
{
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
    o.MaximumReceiveMessageSize = 256 * 1024;
});
builder.Services.AddSingleton<AgentConnectionTracker>();
builder.Services.AddRazorPages();
builder.Services.AddHealthChecks().AddDbContextCheck<BastionDbContext>();

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // Falls doch ein Reverse Proxy davor steht. Netzwerke in Produktion einschränken.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

await DatabaseMigrator.MigrateAsync(app.Services, app.Logger);

if (string.IsNullOrEmpty(app.Configuration["Bastion:Admin:Password"]))
    app.Logger.LogWarning("Bastion:Admin:Password ist nicht gesetzt. Anmeldung an der Weboberfläche ist nicht möglich.");
if (string.IsNullOrEmpty(app.Configuration["Bastion:EnrollmentToken"]))
    app.Logger.LogWarning("Bastion:EnrollmentToken ist nicht gesetzt. Neue Agents können sich nicht registrieren.");

if (app.Configuration.GetValue<bool>("Bastion:TrustForwardedHeaders"))
    app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/error");

app.UseStaticFiles();
app.UseWebSockets();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/healthz").AllowAnonymous();
app.MapAgentEndpoints();
app.MapRazorPages();

app.MapPost("/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

app.Run();
