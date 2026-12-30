using Bastion.Server.Recent;
using System.Threading.RateLimiting;
using Bastion.Server;
using Bastion.Server.Agents;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Geo;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Bastion.Server.Search;
using Bastion.Server.Users;
using Bastion.Server.Tls;
using Bastion.Server.Topology;
using Bastion.Server.Upkeep;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

// Beim Update aus der Oberfläche tauscht ein zweiter, kurzlebiger Container aus demselben Image den ersten aus. Er braucht weder Webserver noch Datenbank.
if (args is [Bastion.Server.Upkeep.Updater.UpdaterProgram.Argument, var updaterData]) { await Bastion.Server.Upkeep.Updater.UpdaterProgram.RunAsync(updaterData); return; }

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<BastionOptions>(builder.Configuration.GetSection(BastionOptions.SectionName));
var demo = DemoMode.From(builder.Configuration);
builder.Services.AddSingleton(demo);

// ---- Kestrel: HTTP und HTTPS. Ohne eigenes Zertifikat wird ein selbstsigniertes erzeugt. ----
var tls = builder.Configuration.GetSection(TlsOptions.SectionName).Get<TlsOptions>() ?? new TlsOptions();

// Kompatibilität mit älteren Compose-Dateien: ASPNETCORE_Kestrel__Certificates__Default__* und
// ASPNETCORE_HTTPS_PORTS/URLS übernehmen wir als Pfade, lassen Kestrel aber nicht selbst danach greifen.
// Sonst stürzt der Server ab, wenn die Datei fehlt, obwohl ein selbstsigniertes Zertifikat bereitsteht.
var legacyCertPath = builder.Configuration["Kestrel:Certificates:Default:Path"];
var legacyKeyPath = builder.Configuration["Kestrel:Certificates:Default:KeyPath"];
if (!string.IsNullOrEmpty(legacyCertPath) && builder.Configuration["Bastion:Tls:CertificatePath"] is null)
    tls.CertificatePath = legacyCertPath;
if (!string.IsNullOrEmpty(legacyKeyPath) && builder.Configuration["Bastion:Tls:KeyPath"] is null)
    tls.KeyPath = legacyKeyPath;
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Kestrel:Certificates:Default:Path"] = "",
    ["Kestrel:Certificates:Default:KeyPath"] = "",
    ["Kestrel:Certificates:Default:Password"] = "",
    ["HTTPS_PORTS"] = "",
    ["HTTP_PORTS"] = "",
    ["URLS"] = "",
});
// Dieselben Zeilen wie in der Ausgabe des Containers, für Einstellungen → „Wartung“. In der Demo stehen dort erfundene.
var serverLogs = new ServerLogs(demo.Enabled ? DemoServerLog.Folder : Path.Combine(tls.DataDirectory, BackupContent.LogFolder));
if (!demo.Enabled) builder.Logging.AddProvider(serverLogs);
builder.Services.AddSingleton(serverLogs);
// „Über …“ → „Fehler-Protokoll“ (ab 0.98.0). In der Demo stehen dort erfundene Einträge.
var errorLog = new Bastion.Server.Errors.ErrorLog(off: demo.Enabled);
builder.Services.AddSingleton(errorLog);
builder.Logging.AddProvider(new Bastion.Server.Errors.ErrorLogProvider(errorLog));
builder.Services.AddSingleton<Bastion.Server.Errors.ErrorLogWriter>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Errors.ErrorLogWriter>());
builder.Services.AddSingleton<Bastion.Server.Errors.ErrorHubFilter>();
builder.Services.AddSingleton<PostgresLog>();
if (demo.Enabled) builder.Services.AddHostedService<DemoServerLog>(); else builder.Services.AddHostedService(sp => sp.GetRequiredService<PostgresLog>());
using var startupLoggerFactory = LoggerFactory.Create(l => { l.AddConsole(); if (!demo.Enabled) l.AddProvider(serverLogs); });
var connectionString = DatabaseConnection.Build(builder.Configuration);
// Eine Sicherung kommt vor allem anderen zurück, auch das Zertifikat steckt darin.
if (!demo.Enabled) await StartupRestore.RunAsync(tls, connectionString, TimeProvider.System, startupLoggerFactory.CreateLogger("Bastion.Restore"));
var certificates = new CertificateProvider(tls, startupLoggerFactory.CreateLogger("Bastion.Tls"));
builder.Services.AddSingleton(certificates);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.ListenAnyIP(tls.HttpPort);
    if (tls.Enabled)
    {
        certificates.GetCertificate(); // beim Start laden bzw. erzeugen, damit der Fingerabdruck im Log steht
        // Überladung mit fertigen Optionen: liest keine Zertifikate aus der Konfiguration. Das Zertifikat wechselt im Betrieb und geht mit seinen Zwischenzertifikaten raus.
        kestrel.ListenAnyIP(tls.HttpsPort, listen => listen.UseHttps(new TlsHandshakeCallbackOptions
        {
            OnConnection = _ => ValueTask.FromResult(new System.Net.Security.SslServerAuthenticationOptions { ServerCertificateContext = certificates.GetContext() }),
        }));
    }
});

builder.Services.AddDbContext<BastionDbContext>(o => o.UseNpgsql(connectionString).UseSnakeCaseNamingConvention().AddInterceptors(new CleanTextInterceptor())
    // Archivierte Geräte fehlen absichtlich auch dort, wo ein Eintrag eins braucht.
    .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning)));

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
        o.AccessDeniedPath = "/forbidden";
        // Wie lange eine Anmeldung gilt, entscheidet der Server (LoginSessions). Länger als 400 Tage behält kein Browser ein Cookie.
        o.ExpireTimeSpan = TimeSpan.FromDays(400);
        o.SlidingExpiration = true;
        o.Events.OnValidatePrincipal = UserService.ValidateAsync;
        o.Events.OnRedirectToAccessDenied = c => RightsView.DenyAsync(c.HttpContext, "/forbidden");
    })
    // Zwischenschritt nach richtigem Passwort, bis der zweite Faktor bestätigt ist.
    .AddCookie(UserService.TwoFactorScheme, o =>
    {
        o.LoginPath = "/login";
        o.Cookie.Name = "bastion.2fa";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(5);
        o.SlidingExpiration = false;
        o.Events.OnValidatePrincipal = UserService.ValidateAsync;
    })
    .AddScheme<AuthenticationSchemeOptions, AgentAuthenticationHandler>(AgentAuthenticationHandler.SchemeName, null);

builder.Services.AddAuthorizationBuilder()
    // Standard: alles erfordert einen angemeldeten Admin, Ausnahmen werden explizit freigegeben.
    .SetFallbackPolicy(new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser().Build());

builder.Services.AddRateLimiter(o =>
{
    // Eine öffentliche Demo bekommt auch ungebetene Besucher. Von Hand schafft das niemand.
    if (demo.Enabled)
        o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => HttpMethods.IsGet(ctx.Request.Method)
            ? RateLimitPartition.GetFixedWindowLimiter("get " + ctx.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions { PermitLimit = 3000, Window = TimeSpan.FromMinutes(1) })
            : RateLimitPartition.GetFixedWindowLimiter("post " + ctx.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(RateLimits.Registration, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
    // Anmeldung: nur Formular-Absendungen zählen (Seitenaufrufe nicht). Zusätzlich sperrt sich ein Konto
    // nach 5 Fehlversuchen für 15 Minuten.
    o.AddPolicy(RateLimits.Login, ctx => HttpMethods.IsGet(ctx.Request.Method)
        ? RateLimitPartition.GetNoLimiter("get")
        : RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(RateLimits.McpToken, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(RateLimits.McpRegister, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(RateLimits.Download, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(RateLimits.Hook, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(RateLimits.Install, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddSignalR(o =>
{
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
    // Inventar mit Software-Liste (Linux: oft über 1000 Pakete) passt so in eine Nachricht.
    o.MaximumReceiveMessageSize = 8 * 1024 * 1024;
    o.AddFilter<Bastion.Server.Errors.ErrorHubFilter>();
    o.AddFilter<RemovedAgentFilter>();
}).AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new Bastion.Shared.Contracts.CleanTextConverter()));
builder.Services.AddSingleton<AgentConnectionTracker>();
builder.Services.AddSingleton<OfflineSettings>();
builder.Services.AddSingleton<Bastion.Server.Certificates.CertificateSettings>();
builder.Services.AddSingleton<Bastion.Server.Certificates.CertificateBoard>();
builder.Services.AddSingleton<Bastion.Server.Search.SettingsIndex>();
builder.Services.AddScoped<Bastion.Server.Search.SettingsHints>();
builder.Services.AddSingleton<RebootRules>();
builder.Services.AddSingleton<InventorySettings>();
builder.Services.AddSingleton<InventorySync>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<InventorySync>());
builder.Services.AddSingleton<AvailabilityWindow>();
builder.Services.AddSingleton<Bastion.Server.Checks.StartDelay>();
builder.Services.AddSingleton<LogRetention>();
builder.Services.AddSingleton<AgentLogs>();
builder.Services.AddSingleton<PublicIpSettings>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.KnownDevices>();
builder.Services.AddSingleton<Bastion.Server.ServerRoles.Services.ServiceView>();
builder.Services.AddSingleton<Bastion.Server.ServerRoles.Services.ServiceChains>();
builder.Services.AddScoped<Bastion.Server.ServerRoles.Services.ServiceRelay>();
builder.Services.AddSingleton<Bastion.Server.Topology.Dependencies>();
builder.Services.AddScoped<Bastion.Server.Checks.PackagedChecks>();
builder.Services.AddSingleton<Bastion.Server.Customers.MaintenanceService>();
builder.Services.AddHostedService<Bastion.Server.Customers.MaintenanceClock>();
builder.Services.AddSingleton<Bastion.Server.Packages.PackageGuard>();
builder.Services.AddSingleton<Bastion.Server.Patching.PatchGuard>();
builder.Services.AddSingleton<Bastion.Server.Patching.PatchService>();
builder.Services.AddHostedService<Bastion.Server.Patching.PatchClock>();
builder.Services.AddSingleton<Bastion.Server.Packages.PackageService>();
builder.Services.AddHostedService<Bastion.Server.Packages.PackageClock>();
builder.Services.AddSingleton<Bastion.Server.Packages.PackageKiosk>();
builder.Services.AddSingleton<Bastion.Server.OwnPackages.OwnSettings>();
builder.Services.AddSingleton<Bastion.Server.OwnPackages.OwnOrders>();
builder.Services.AddSingleton<Bastion.Server.OwnPackages.OwnUploads>();
builder.Services.AddSingleton<Bastion.Server.OwnPackages.OwnDownloads>();
builder.Services.AddScoped<Bastion.Server.OwnPackages.OwnPackageService>();
builder.Services.AddScoped<Bastion.Server.OwnPackages.OwnStoreService>();
builder.Services.AddSingleton<Bastion.Server.OwnPackages.OwnFiles>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.OwnPackages.OwnFiles>());
builder.Services.AddSingleton<Bastion.Server.Packages.CatalogPlan>();
builder.Services.AddSingleton<Bastion.Server.Packages.PackageCatalog>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Packages.PackageCatalog>());
builder.Services.AddHttpClient(Bastion.Server.Packages.PackageCatalog.HttpClientName, Bastion.Server.Packages.PackageCatalog.Configure);
builder.Services.AddScoped<Bastion.Server.Blocks.BlockService>();
builder.Services.AddSingleton<Bastion.Server.Blocks.BlockNeighbours>();
builder.Services.AddSingleton<Bastion.Server.Jobs.JobSettings>();
builder.Services.AddSingleton<Bastion.Server.Jobs.JobService>();
builder.Services.AddSingleton<Bastion.Server.Baselines.BaselineService>();
builder.Services.AddHostedService(s => s.GetRequiredService<Bastion.Server.Baselines.BaselineService>());
builder.Services.AddHostedService<Bastion.Server.Jobs.JobClock>();
builder.Services.AddSingleton<BitLockerKeys>();
builder.Services.AddSingleton<BitLockerControl>();
builder.Services.AddSingleton<ConfigBackups>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ConfigBackups>());
builder.Services.AddSingleton<InterfaceSettings>();
builder.Services.AddSingleton<WindowPosts>();
builder.Services.AddScoped<WindowHome>();
builder.Services.AddSingleton<Bastion.Server.Chat.ChatRules>();
builder.Services.AddSingleton<Bastion.Server.Chat.ChatStore>();
builder.Services.AddSingleton<Bastion.Server.Chat.ChatLive>();
builder.Services.AddSingleton<Bastion.Server.Chat.ChatService>();
builder.Services.AddSingleton<Bastion.Server.Chat.ChatTargets>();
builder.Services.AddSingleton<Bastion.Server.Notices.NoticeService>();
builder.Services.AddSingleton<Bastion.Server.AdminPasswords.PasswordRules>();
builder.Services.AddSingleton<Bastion.Server.AdminPasswords.PasswordVault>();
builder.Services.AddSingleton<Bastion.Server.LocalGroups.GroupRules>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.DeviceCategories>();
builder.Services.AddSingleton<Bastion.Server.Assignments.ScheduleZones>();
builder.Services.AddSingleton<Bastion.Server.Assignments.AvailabilityRules>();
builder.Services.AddSingleton<ServiceExclusions>();
builder.Services.AddSingleton<Bastion.Server.LocalGroups.LocalGroupService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.LocalGroups.LocalGroupService>());
builder.Services.AddSingleton<Bastion.Server.AdminPasswords.AdminPasswordService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.AdminPasswords.AdminPasswordService>());
builder.Services.AddSingleton<Bastion.Server.Defender.DefenderRules>();
builder.Services.AddSingleton<Bastion.Server.Defender.DefenderEnforcer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Defender.DefenderEnforcer>());
builder.Services.AddSingleton<Bastion.Server.Remote.RemoteRules>();
builder.Services.AddScoped<Bastion.Server.Remote.RemoteGate>();
builder.Services.AddSingleton<Bastion.Server.RustDesk.RustDeskVersions>();
builder.Services.AddSingleton<Bastion.Server.RustDesk.RustDeskService>();
builder.Services.AddSingleton<Bastion.Server.RustDesk.RustDeskUpdates>();
if (!demo.Enabled) builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.RustDesk.RustDeskUpdates>());
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.NetworkDeviceSecrets>();
builder.Services.AddSingleton<SshFiles>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.SshRunner>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.SshReader>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.MikroTik.RosClient>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.Vmware.VimClient>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.Vmware.VimActions>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.Vmware.VmwareService>();
builder.Services.AddScoped<Bastion.Server.NetworkDevices.Vmware.VmwareReports>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.MikroTik.RosBackups>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.MikroTik.RosChanges>();
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.MikroTik.RosFlows>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.NetworkDevices.MikroTik.RosFlows>());
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.MikroTik.RosRuns>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.NetworkDevices.MikroTik.RosRuns>());
builder.Services.AddScoped<Bastion.Server.NetworkDevices.MikroTik.RosAdopt>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.NetworkDevices.MikroTik.RosChanges>());
builder.Services.AddSingleton<Bastion.Server.Firewalls.OpnReader>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Firewalls.OpnReader>());
builder.Services.AddSingleton<Bastion.Server.Firewalls.OpnChanges>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Firewalls.OpnChanges>());
builder.Services.AddSingleton<Bastion.Server.Firewalls.OpnFlows>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Firewalls.OpnFlows>());
builder.Services.AddSingleton<Bastion.Server.Firewalls.OpnRuns>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Firewalls.OpnRuns>());
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.NetworkDeviceMonitor>();
foreach (var sensor in typeof(Bastion.Server.Checks.Server.IServerSensor).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t != typeof(Bastion.Server.Checks.Server.PackageSensor) && t.IsAssignableTo(typeof(Bastion.Server.Checks.Server.IServerSensor))))
    builder.Services.AddSingleton(typeof(Bastion.Server.Checks.Server.IServerSensor), sensor);
builder.Services.AddSingleton<Bastion.Server.Sensors.ServerSensors>();
builder.Services.AddSingleton<Bastion.Server.Snmp.SnmpTraps>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Snmp.SnmpTraps>());
builder.Services.AddSingleton<Bastion.Server.Checks.Server.ServerCheckService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Checks.Server.ServerCheckService>());
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.AgentPortMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.NetworkDevices.AgentPortMonitor>());
builder.Services.AddSingleton<Bastion.Server.NetworkDevices.RouterControl>();
builder.Services.AddScoped<Bastion.Server.NetworkDevices.NetworkDeviceService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.NetworkDevices.NetworkDeviceMonitor>());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AgentPackageCatalog>();
builder.Services.AddSingleton<AgentDownloadLinks>();
builder.Services.AddSingleton<Bastion.Server.Customers.SiteTokens>();
builder.Services.AddScoped<Bastion.Server.Customers.InstallTokens>();
builder.Services.AddSingleton<RemoteSessionStore>();
builder.Services.AddSingleton<SignOutSettings>();
builder.Services.AddSingleton<TwoFactorSettings>();
builder.Services.AddSingleton<LoginRules>();
builder.Services.AddSingleton<LoginAlerts>();
builder.Services.AddSingleton<Bastion.Server.SignIn.ProviderStore>();
builder.Services.AddSingleton<Bastion.Server.Ai.AiStore>();
builder.Services.AddSingleton<Bastion.Server.Ai.AiNames>();
builder.Services.AddSingleton<Bastion.Server.Ai.AiClient>();
builder.Services.AddSingleton<Bastion.Server.Ai.AiMeter>();
builder.Services.AddSingleton<Bastion.Server.Ai.AiRuns>();
builder.Services.AddSingleton<Bastion.Server.Ai.AiChats>();
// Ohne Weiterleitung: Sonst ginge der Schlüssel an eine andere Adresse mit.
builder.Services.AddHttpClient(Bastion.Server.Ai.AiClient.HttpClientName, Bastion.Server.Ai.AiClient.Configure).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddSingleton<Bastion.Server.SignIn.SignInWays>();
builder.Services.AddSingleton<Bastion.Server.SignIn.SignInStates>();
// Ohne Log des HttpClient: In Antworten und Adressen stehen Codes und Tokens.
builder.Services.AddHttpClient(Bastion.Server.SignIn.OidcClient.HttpClientName, Bastion.Server.SignIn.OidcClient.Configure).RemoveAllLoggers();
builder.Services.AddSingleton<Bastion.Server.SignIn.OidcClient>();
builder.Services.AddSingleton<Bastion.Server.SignIn.SamlClient>();
builder.Services.AddSingleton<Bastion.Server.SignIn.LdapClient>();
builder.Services.AddScoped<Bastion.Server.SignIn.ExternalSignIn>();
builder.Services.AddSingleton<Bastion.Server.SignIn.PasswordResets>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.SignIn.PasswordResets>());
// Ohne Log des HttpClient: In den Adressen stecken Geheimnisse, bei Telegram das Token des Bots.
builder.Services.AddHttpClient(Bastion.Server.Notifications.Notifier.HttpClientName, Bastion.Server.Notifications.Notifier.Configure).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddSingleton<Bastion.Server.Notifications.Notifier>();
// Berichte leitet Microsoft auf eine Adresse mit Geheimnis um, deshalb ohne Log und ohne blindes Folgen.
builder.Services.AddHttpClient(Bastion.Server.Microsoft365.MicrosoftSetup.HttpClientName, Bastion.Server.Microsoft365.MicrosoftSetup.Configure).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddSingleton<Bastion.Server.Microsoft365.MicrosoftSetup>();
builder.Services.AddSingleton<Bastion.Server.Microsoft365.M365Client>();
builder.Services.AddSingleton<Bastion.Server.Microsoft365.M365Reader>();
builder.Services.AddSingleton<Bastion.Server.Microsoft365.M365Tenants>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Microsoft365.M365Tenants>());
builder.Services.AddSingleton<Bastion.Server.Microsoft365.M365Changes>();
builder.Services.AddScoped<Bastion.Server.Microsoft365.M365Directory>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Microsoft365.M365Changes>());
builder.Services.AddSingleton<Bastion.Server.Notifications.GraphConnect>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Notifications.Notifier>());
builder.Services.AddHostedService<Bastion.Server.Notifications.NotifyWatch>();
builder.Services.AddSingleton<AccessGuard>();
builder.Services.AddHostedService<AccessGuardService>();
builder.Services.AddScoped<LoginLog>();
builder.Services.AddSingleton<Bastion.Server.Branding.BrandSettings>();
builder.Services.AddSingleton<LoginSessions>();
builder.Services.AddHostedService<SignOutWatcher>();
builder.Services.AddSingleton<WorkTimes>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkTimes>());
builder.Services.AddSingleton<TunnelStore>();
builder.Services.AddSingleton<ConnectStore>();
builder.Services.AddSingleton<Bastion.Server.Credentials.CredentialSecrets>();
builder.Services.AddSingleton<Bastion.Server.Credentials.SshTerminals>();
builder.Services.AddScoped<Bastion.Server.Credentials.CredentialBook>();
builder.Services.AddScoped<Bastion.Server.Credentials.CredentialOpener>();
builder.Services.AddSingleton<ConnectSetup>();
builder.Services.AddSingleton<ConnectClaims>();
builder.Services.AddSingleton<UpdateSigningKey>();
builder.Services.AddSingleton<AgentSchedule>();
builder.Services.AddSingleton<AgentReleases>();
builder.Services.AddSingleton<ScreenPackages>();
builder.Services.AddSingleton<AgentSwitches>();
builder.Services.AddSingleton<AgentImport>();
builder.Services.AddHttpClient(AgentSource.HttpClientName, AgentSource.Configure);
builder.Services.AddHttpClient(OfficeVersions.HttpClientName, OfficeVersions.Configure);
builder.Services.AddSingleton<OfficeVersions>();
builder.Services.AddHttpClient(Bastion.Server.Background.ToolCatalog.HttpClientName, Bastion.Server.Background.ToolCatalog.Configure);
builder.Services.AddSingleton<Bastion.Server.Background.ToolSettings>();
builder.Services.AddHttpClient(Bastion.Server.Workflows.WorkflowSteps.HttpClientName, Bastion.Server.Workflows.WorkflowSteps.Configure).ConfigurePrimaryHttpMessageHandler(Bastion.Server.Workflows.WorkflowSteps.Handler).RemoveAllLoggers();
builder.Services.AddSingleton<Bastion.Server.Agents.ServerAddresses>();
builder.Services.AddSingleton<AcmeOrder>();
builder.Services.AddSingleton<ServerCertificates>();
if (!demo.Enabled) builder.Services.AddHostedService<CertificateRenewal>();
builder.Services.AddHttpClient(AcmeOrder.HttpClientName, c => { c.Timeout = TimeSpan.FromSeconds(60); c.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion"); }).RemoveAllLoggers();
// Manche Anbieter wollen den Schlüssel in der Adresse, deshalb kommt davon nichts ins Log.
builder.Services.AddHttpClient(AcmeOrder.DnsClientName, c => { c.Timeout = TimeSpan.FromSeconds(30); c.MaxResponseContentBufferSize = 8 * 1024 * 1024; }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddHttpClient(Bastion.Server.Agents.ServerAddresses.HttpClientName, c => { c.Timeout = TimeSpan.FromSeconds(10); c.MaxResponseContentBufferSize = 64 * 1024; }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8) });
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowSettings>();
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowVault>();
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowEngine>();
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowButtons>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Workflows.WorkflowEngine>());
builder.Services.AddHostedService<Bastion.Server.Workflows.WorkflowWatch>();
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowAi>();
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowInboxStore>();
builder.Services.AddHttpClient(Bastion.Server.Workflows.WorkflowMail.HttpClientName, c => { c.Timeout = TimeSpan.FromSeconds(30); c.MaxResponseContentBufferSize = 20 * 1024 * 1024; }).RemoveAllLoggers();
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowMail>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Workflows.WorkflowMail>());
builder.Services.AddSingleton<Bastion.Server.Workflows.WorkflowTelegram>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Workflows.WorkflowTelegram>());
builder.Services.AddScoped<Bastion.Server.Workflows.WorkflowSteps>();
builder.Services.AddScoped<Bastion.Server.Workflows.WorkflowStore>();
builder.Services.AddSingleton<Bastion.Server.Snmp.MibLibrary>();
builder.Services.AddSingleton<Bastion.Server.Snmp.SnmpWalks>();
builder.Services.AddSingleton<Bastion.Server.Snmp.SnmpRemotes>();
builder.Services.AddSingleton<Bastion.Server.Background.ToolCatalog>();
if (!demo.Enabled) builder.Services.AddHostedService(sp => sp.GetRequiredService<OfficeVersions>());
builder.Services.AddHttpClient(Bastion.Server.Vulnerabilities.VulnFeeds.HttpClientName, Bastion.Server.Vulnerabilities.VulnFeeds.Configure);
builder.Services.AddSingleton<Bastion.Server.Vulnerabilities.VulnFeeds>();
if (!demo.Enabled) builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Vulnerabilities.VulnFeeds>());
builder.Services.AddHttpClient(Bastion.Server.Geo.GeoData.HttpClientName, Bastion.Server.Geo.GeoData.Configure);
builder.Services.AddSingleton<Bastion.Server.Geo.GeoData>();
if (!demo.Enabled) builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Geo.GeoData>());
builder.Services.AddSingleton<Bastion.Server.Vulnerabilities.ScanPlans>();
builder.Services.AddSingleton<Bastion.Server.Vulnerabilities.ScanFolders>();
builder.Services.AddSingleton<Bastion.Server.Vulnerabilities.VulnDisplays>();
builder.Services.AddSingleton<Bastion.Server.Customers.Commissioning>();
builder.Services.AddSingleton<Bastion.Server.Vulnerabilities.VulnScans>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Vulnerabilities.VulnScans>());
builder.Services.AddSingleton<AgentSource>();
if (!demo.Enabled) builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentSource>());
ExtensionSource.Register(builder.Services);
Bastion.Server.Library.ScriptSources.Register(builder.Services);
Bastion.Server.Community.CommunityService.Register(builder.Services);
builder.Services.AddSingleton<PackageRepositories>();
builder.Services.AddSingleton<Bastion.Server.Packages.PackageMemory>();
if (!demo.Enabled) builder.Services.AddHostedService<PackageRepositoryService>();
builder.Services.AddSingleton<Bastion.Server.Sensors.SensorStarts>();
builder.Services.AddSingleton<Bastion.Server.Sensors.SensorSchedule>();
builder.Services.AddSingleton<Bastion.Server.Sensors.SensorCatalog>();
builder.Services.AddSingleton<Bastion.Server.Sensors.SensorUpdates>();
builder.Services.AddSingleton<Bastion.Server.Sensors.SensorSource>();
builder.Services.AddSingleton<Bastion.Server.Sensors.SensorPrograms>();
if (!demo.Enabled) builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Sensors.SensorSource>());
builder.Services.AddSingleton<Bastion.Server.Checks.CheckSecrets>();
builder.Services.AddSingleton<Bastion.Server.Checks.CheckService>();
builder.Services.AddSingleton<Bastion.Server.Checks.AlarmBoard>();
builder.Services.AddHostedService<Bastion.Server.Checks.CheckRefreshService>();
builder.Services.AddHostedService<Bastion.Server.Checks.ContactAlarms>();
builder.Services.AddSingleton<InstallQueues>();
builder.Services.AddSingleton<Bastion.Server.ActiveDirectory.AdCache>();
builder.Services.AddSingleton<Bastion.Server.ActiveDirectory.AdRefresher>();
builder.Services.AddScoped<Bastion.Server.ActiveDirectory.AdDesk>();
builder.Services.AddSingleton<PackageTakeovers>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PackageTakeovers>());
builder.Services.AddSingleton<AgentUpdateOffers>();
builder.Services.AddSingleton<AgentRollout>();
builder.Services.AddHostedService<AgentScheduleService>();
builder.Services.AddSingleton<AgentRestarts>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentRestarts>());
builder.Services.AddHostedService<InterfaceAssignmentService>();
builder.Services.AddSingleton<AgentToolCatalog>();
builder.Services.AddSingleton<ToolSchedule>();
builder.Services.AddSingleton<ToolReleases>();
builder.Services.AddSingleton<ToolUpdates>();
builder.Services.AddSingleton<ToolFetcher>();
if (!demo.Enabled) builder.Services.AddHostedService(sp => sp.GetRequiredService<ToolFetcher>());
builder.Services.AddSingleton<ConnectLauncher>();
builder.Services.AddHostedService<RemovalCleanupService>();
builder.Services.AddScoped<Uninstalls>();
builder.Services.AddScoped<RemovedAgents>();
builder.Services.AddScoped<DeviceArchive>();
builder.Services.AddScoped<DeviceReplace>();
builder.Services.AddScoped<Bastion.Server.Customers.PlaceDeletion>();
builder.Services.AddHostedService<UninstallWatch>();
builder.Services.AddSingleton<SnapshotRefresh>();
builder.Services.AddSingleton<AgentActionService>();
builder.Services.AddSingleton<SpeedTests>();
builder.Services.AddSingleton<Bastion.Server.Queue.QueueSettings>();
builder.Services.AddSingleton<Bastion.Server.Queue.ActionQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Server.Queue.ActionQueue>());
builder.Services.AddScoped<Bastion.Server.Queue.DeviceActions>();
builder.Services.AddScoped<DeviceReturn>();
builder.Services.AddSingleton<AutomaticReturn>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AutomaticReturn>());
builder.Services.AddScoped<Bastion.Server.Assignments.AssignmentUsage>();
builder.Services.AddScoped<Bastion.Server.Customers.TagStore>();
builder.Services.AddScoped<Bastion.Server.Assignments.AssignmentStore>();
builder.Services.AddScoped<Bastion.Server.Assignments.ConditionGuard>();
builder.Services.AddHostedService<Bastion.Server.Assignments.ConditionWatch>();
builder.Services.AddScoped<Bastion.Server.Assignments.ConditionLists>();
builder.Services.AddScoped<Bastion.Server.Checks.CheckPackageStore>();
builder.Services.AddScoped<Bastion.Server.Templates.TemplateStore>();
builder.Services.AddScoped<Bastion.Server.Assignments.AssignmentReview>();
builder.Services.AddScoped<Bastion.Server.Assignments.AssignmentTransfer>();
builder.Services.AddSingleton<Bastion.Server.Assignments.AssignmentActions>();
builder.Services.AddHostedService<Bastion.Server.Assignments.AssignmentClock>();
builder.Services.AddHostedService<ScheduledRestartService>();
builder.Services.AddSingleton<Bastion.Server.Ai.AiSchedules>();
builder.Services.AddHostedService(s => s.GetRequiredService<Bastion.Server.Ai.AiSchedules>());
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<UserAccess>();
builder.Services.AddScoped<Bastion.Server.Favorites.FavoriteStars>();
builder.Services.AddSingleton<Bastion.Server.Virtual.VmLinkCache>();
builder.Services.AddScoped<Bastion.Server.Virtual.VmLinks>();
builder.Services.AddScoped<Bastion.Server.Backups.BackupBook>();
builder.Services.AddScoped<Bastion.Server.Backups.VmBackups>();
builder.Services.AddScoped<Bastion.Server.Dashboard.CockpitMetrics>();
builder.Services.AddScoped<Bastion.Server.Infrastructure.InfraDevices>();
builder.Services.AddScoped<Bastion.Server.Infrastructure.InfraGroups>();
builder.Services.AddScoped<Bastion.Server.Infrastructure.InfraSearch>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<UserAdmin>();
builder.Services.AddScoped<AuditLog>();
builder.Services.AddSingleton<AuditChain>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditChain>());
builder.Services.AddScoped<Bastion.Server.CustomFields.CustomFieldService>();
builder.Services.AddSingleton<Bastion.Server.CustomFields.FieldScripts>();
builder.Services.AddSingleton<Bastion.Server.Commands.CommandSignals>();
builder.Services.AddScoped<Bastion.Server.Commands.AiCommandService>();
builder.Services.AddSingleton<Bastion.Server.Library.ScriptVault>();
builder.Services.AddSingleton<Bastion.Server.Library.ScriptIndex>();
builder.Services.AddSingleton<Bastion.Server.Library.SnmpTemplates>();
builder.Services.AddSingleton<Bastion.Server.Library.ScriptFlights>();
builder.Services.AddSingleton<Bastion.Server.Library.ScriptChecks>();
builder.Services.AddScoped<Bastion.Server.Library.ScriptLauncher>();
builder.Services.AddScoped<Bastion.Server.Library.ScriptBatches>();
builder.Services.AddScoped<Bastion.Server.Library.ScriptLibrary>();
builder.Services.AddScoped<Bastion.Server.CustomFields.FieldImport>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<WebAuthn>();
builder.Services.AddSingleton<SetupState>();
builder.Services.AddSingleton(tls);
builder.Services.AddSingleton(new UpkeepFolders(tls));
builder.Services.AddSingleton<BackupPlans>();
builder.Services.AddSingleton<BackupCopies>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddScoped<BackupStoreService>();
builder.Services.AddHostedService<AutoBackup>();
builder.Services.AddScoped<EmergencySheet>();
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddSingleton<UpdateChecks>();
builder.Services.AddRazorPages(o =>
{
    // Vorlagen öffnen sich im selben Editor.
    o.Conventions.AddPageRoute("/Assignments/Edit", "assignments/template/{template}");
    o.Conventions.AddPageRoute("/CheckPackages/Edit", "check-packages/template/{template}");
}).AddMvcOptions(o => { o.Filters.Add<DeniedAuditFilter>(); o.Filters.Add<Bastion.Server.Web.ExpiredForms>(); o.Filters.Add<Bastion.Server.Web.GoneEntries>(); o.Filters.Add<Bastion.Server.Api.InnerResultFilter>(); o.Filters.Add<Bastion.Server.Web.FreshRequests.KeepMessages>(); });
builder.Services.AddLanguages();
Bastion.Server.Web.PageDelivery.AddPageDelivery(builder.Services);
builder.Services.AddHealthChecks().AddDbContextCheck<BastionDbContext>();

if (demo.Enabled)
{
    // Erfundene Geräte statt echter Verbindungen, und kein Aufruf ins Internet.
    builder.Services.AddSingleton<DemoWorld>();
    builder.Services.AddSingleton<IHubContext<AgentHub, IAgentHubClient>, DemoHub>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<DemoWorld>());
    builder.Services.AddSingleton<DemoReset>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<DemoReset>());
    builder.Services.AddTransient<DemoNetwork>();
    builder.Services.ConfigureHttpClientDefaults(c => c.AddHttpMessageHandler<DemoNetwork>());
}

// Reverse Proxy (z. B. Caddy): X-Forwarded-For/-Proto nur von diesen Adressen übernehmen.
builder.Services.AddSingleton<ProxySettings>();
_ = ReverseProxy.ParseTrustedProxies(builder.Configuration["Bastion:TrustedProxies"]); // Ein Tippfehler soll den Start verhindern.
// Ob andere Seiten Bastion einbetten dürfen, steht in den Einstellungen (LoginRules.Frame).
builder.Services.AddAntiforgery(o => o.SuppressXFrameOptionsHeader = true);
Bastion.Server.Api.ApiEndpoints.AddApi(builder.Services);

var app = builder.Build();

await DatabaseMigrator.MigrateAsync(app.Services, app.Logger);
await demo.PrepareAsync(app.Services);
await app.Services.GetRequiredService<UpdateSigningKey>().InitializeAsync(app.Services, app.Logger);
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
    await ServerTimeZone.LoadAsync(db);
    await app.Services.GetRequiredService<LanguageStore>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Library.ScriptIndex>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Library.SnmpTemplates>().LoadAsync(db);
    await Bastion.Server.Community.CommunityService.EnsureAsync(db, app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BastionOptions>>().Value.Community, DateTimeOffset.UtcNow);
    await app.Services.GetRequiredService<Bastion.Server.Community.CommunitySettings>().LoadAsync(db);
    await Bastion.Server.Defender.ThreatCleanup.RunAsync(db, app.Logger);
    await AvailabilityLog.CloseDanglingAsync(db, DateTimeOffset.UtcNow);
    await app.Services.GetRequiredService<OfflineSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Certificates.CertificateSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<AutomaticReturn>().LoadAsync(db);
    await app.Services.GetRequiredService<SignOutSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<TwoFactorSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<LoginRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.SignIn.ProviderStore>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Ai.AiStore>().LoadAsync(db);
    await app.Services.GetRequiredService<ProxySettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Notifications.Notifier>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.SignIn.SignInWays>().LoadAsync(db);
    await app.Services.GetRequiredService<AccessGuard>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Api.McpRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Branding.BrandSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<RebootRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Agents.ServerAddresses>().LoadAsync(db);
    await app.Services.GetRequiredService<ServerCertificates>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Workflows.WorkflowSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Workflows.WorkflowInboxStore>().LoadAsync(db);
    await app.Services.GetRequiredService<InventorySettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Packages.CatalogPlan>().LoadAsync(db);
    await app.Services.GetRequiredService<InventorySync>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Queue.QueueSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Background.ToolSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Snmp.MibLibrary>().LoadAsync(db);
    await app.Services.GetRequiredService<AvailabilityWindow>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Checks.StartDelay>().LoadAsync(db);
    await app.Services.GetRequiredService<PublicIpSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Vulnerabilities.VulnFeeds>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Geo.GeoData>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Vulnerabilities.ScanPlans>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Vulnerabilities.ScanFolders>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Vulnerabilities.VulnDisplays>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Vulnerabilities.VulnScans>().LoadAsync(db);
    await app.Services.GetRequiredService<LogRetention>().LoadAsync(db);
    await app.Services.GetRequiredService<AgentLogs>().LoadAsync(db);
    await serverLogs.LoadAsync(db);
    await WorkTimes.CloseLeftoversAsync(db);
    await app.Services.GetRequiredService<InterfaceSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<WindowPosts>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Chat.ChatRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.AdminPasswords.PasswordRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.LocalGroups.GroupRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Defender.DefenderRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.NetworkDevices.DeviceCategories>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Assignments.AvailabilityRules>().LoadAsync(db);
    await app.Services.GetRequiredService<ServiceExclusions>().LoadAsync(db);
    var zones = app.Services.GetRequiredService<Bastion.Server.Assignments.ScheduleZones>();
    await zones.LoadAsync(db);
    await zones.RefreshAsync(db, CancellationToken.None);
    await app.Services.GetRequiredService<Bastion.Server.Customers.MaintenanceService>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Patching.PatchService>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Remote.RemoteRules>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.RustDesk.RustDeskService>().LoadAsync(db);
    await Bastion.Server.Remote.RemoteAccessUpgrade.RunAsync(db, app.Services.GetRequiredService<Bastion.Server.Remote.RemoteRules>(), app.Services.GetRequiredService<Bastion.Server.RustDesk.RustDeskService>(), CancellationToken.None);
    await app.Services.GetRequiredService<Bastion.Server.RustDesk.RustDeskVersions>().LoadAsync(db);
    await app.Services.GetRequiredService<AgentReleases>().InitializeAsync(db, app.Logger);
    await app.Services.GetRequiredService<AgentSource>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Sensors.SensorCatalog>().LoadAsync(db, app.Services.GetRequiredService<AgentSource>().Settings.PublicKey);
    await app.Services.GetRequiredService<Bastion.Server.Sensors.SensorUpdates>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Sensors.SensorStarts>().LoadAsync(db);
    await app.Services.GetRequiredService<ToolUpdates>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Checks.CheckService>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Checks.CheckService>().SyncPingAsync(db, db.NetworkDevices, AuditLog.SystemActor, CancellationToken.None);
    await app.Services.GetRequiredService<ExtensionCatalog>().LoadAsync(db);
    await app.Services.GetRequiredService<PackageRepositories>().LoadAsync(db);
    await app.Services.GetRequiredService<PackageTakeovers>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.OwnPackages.OwnFiles>().InitializeAsync(db);
    await app.Services.GetRequiredService<BackupPlans>().LoadAsync(db);
    app.Services.GetRequiredService<Bastion.Server.Packages.PackageService>().Synced = app.Services.GetRequiredService<Bastion.Server.Packages.PackageKiosk>().TellAsync;
    await app.Services.GetRequiredService<Bastion.Server.Packages.PackageService>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Jobs.JobSettings>().LoadAsync(db);
    await app.Services.GetRequiredService<Bastion.Server.Jobs.JobService>().LoadAsync(db);
    await app.Services.GetRequiredService<ExtensionSource>().LoadAsync(db);
    var rollout = app.Services.GetRequiredService<AgentRollout>();
    await rollout.LoadAsync(db);
    await rollout.AdoptAsync(db, scope.ServiceProvider.GetRequiredService<AuditLog>(), CancellationToken.None);
    await rollout.ApplyAsync(db, scope.ServiceProvider.GetRequiredService<AuditLog>(), CancellationToken.None); // neuer Agent aus einem neuen Image
}

if (demo.Enabled) await demo.FillAsync(app.Services, app.Logger);
else await UserBootstrap.RunAsync(app.Services, app.Logger);
if (!demo.Enabled) await app.Services.GetRequiredService<BackupService>().LogResultAsync();
if (!demo.Enabled) _ = app.Services.GetRequiredService<UpdateService>().CleanUpAsync(app.Lifetime.ApplicationStopping);
if (string.IsNullOrEmpty(app.Configuration["Bastion:EnrollmentToken"]))
    app.Logger.LogInformation("Bastion:EnrollmentToken ist nicht gesetzt. Neue Agents registrieren sich nur mit dem Token eines Standorts.");

ProxySettings.Use(app);
// Als Erstes: Wer nicht hineindarf, bekommt auch keine Anmeldeseite zu sehen.
AccessGuard.Use(app);
// Umschließt alles Weitere, damit jede Antwort mit einem Fehler ins Protokoll kommt.
Bastion.Server.Errors.ErrorRequests.UseErrorLog(app);
var loginRules = app.Services.GetRequiredService<LoginRules>();
app.Use((ctx, next) => { loginRules.Frame(ctx); return next(ctx); });

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/error");

app.UseTunnelFallback();
app.UseResponseCompression();
app.UseLanguageScripts();
app.UseStaticFiles();
app.UseWebSockets();
app.UseRouting();
app.UseRateLimiter();
if (demo.Enabled) app.UseDemoGuard();
// Vor der Ersteinrichtung ist die Datenbank leer. Mit 401 würden Agents, die schon hierher zeigen, ihre Zugangsdaten verwerfen, noch bevor ihre Sicherung
// eingespielt ist. So warten sie.
app.Use((ctx, next) =>
{
    if (ctx.RequestServices.GetRequiredService<SetupState>().Code is null || !ctx.Request.Path.StartsWithSegments("/hubs") && !ctx.Request.Path.StartsWithSegments("/api/agent")) return next(ctx);
    ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    ctx.Response.Headers.RetryAfter = "30";
    return Task.CompletedTask;
});
Bastion.Server.Web.FreshRequests.UseFreshRequestLog(app);
app.UseAuthentication();
app.UseLanguage(demo.Enabled);
Bastion.Server.Users.RightsView.UseRightsHeader(app);
app.UseAuthorization();

// Solange eine größere Datei hochlädt, endet die Anmeldung nicht.
app.Use(async (ctx, next) =>
{
    if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.ContentLength > 1024 * 1024 && UserService.SessionOf(ctx, ctx.RequestServices.GetRequiredService<LoginSessions>()) is { } session)
    {
        Interlocked.Increment(ref session.Uploads);
        try { await next(); } finally { Interlocked.Decrement(ref session.Uploads); }
    }
    else await next();
});

// Pflichtaufgaben (neues Passwort, 2FA einrichten): bis dahin nur die eigene Kontoseite.
app.Use(async (ctx, next) =>
{
    if (ctx.Items[UserService.PendingAction] is string pending)
    {
        var path = ctx.Request.Path;
        if (!path.StartsWithSegments("/account") && !path.StartsWithSegments("/logout") && !path.StartsWithSegments("/api/session")
            && !path.StartsWithSegments("/css") && !path.StartsWithSegments("/js") && !path.StartsWithSegments("/img") && !path.StartsWithSegments("/branding")
            && !path.StartsWithSegments("/healthz"))
        {
            ctx.Response.Redirect($"/account?required={pending}");
            return;
        }
    }
    await next();
});

app.MapHealthChecks("/healthz").AllowAnonymous();
if (demo.Enabled) DemoReset.Map(app);
app.MapSessions();
Bastion.Server.SignIn.SignInEndpoints.MapSignIn(app);
Bastion.Server.Ai.AiEndpoints.MapAi(app);
app.MapUpkeep();
Bastion.Server.Branding.BrandSettings.Map(app);
WorkTimes.Map(app);
app.MapAgentEndpoints();
app.MapInstallScripts();
app.MapUninstallScripts();
app.MapSearch();
Bastion.Server.Assignments.ScopedEndpoints.Map(app);
Bastion.Server.Remote.ExtraNetEndpoints.Map(app);
app.MapRecentDevices();
Bastion.Server.Favorites.FavoriteEndpoints.MapFavorites(app);
app.MapDeviceViews();
Bastion.Server.Chat.ChatEndpoints.MapChat(app);
Bastion.Server.Chat.ChatEndpoints.MapChatFiles(app);
Bastion.Server.Notices.NoticeEndpoints.MapNotices(app);
Bastion.Server.Workflows.WorkflowEndpoints.Map(app);
RemotePrefs.Map(app);
// Vorschau für Cron-Ausdrücke, damit Fenster und Agent dieselben Regeln benutzen (ab 0.71.0).
app.MapGet("/api/defender", (string kind, string value) =>
{
    var clean = Bastion.Shared.Contracts.DefenderExclusions.Clean(kind, value.Length > 2000 ? value[..2000] : value);
    var (text, tone) = Bastion.Shared.Contracts.DefenderExclusions.Rate(kind, clean);
    return Results.Json(new { error = Bastion.Shared.Contracts.DefenderExclusions.Error(kind, clean), value = clean, text, tone });
}).RequireAuthorization();
app.MapGet("/api/cron", (string when) => when.Length > 120 ? Results.BadRequest() : Results.Json(Bastion.Shared.Contracts.CronExpression.Error(when) is { } error ? new { error = (string?)error, text = "", runs = Array.Empty<string>() }
    : new { error = (string?)null, text = Bastion.Shared.Contracts.CronExpression.Describe(System.Text.RegularExpressions.Regex.Replace(when.Trim(), @"\s+", " ")), runs = Bastion.Shared.Contracts.CronExpression.Parse(when)?.NextRuns(DateTime.Now, 4).Select(d => d.ToString("ddd, dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))).ToArray() ?? [] })).RequireAuthorization();
Bastion.Server.Infrastructure.InfraProfile.MapInfrastructure(app);
Bastion.Server.Dashboard.CockpitLayout.Map(app);
app.MapDeviceStatus();
app.MapDeviceMap();
app.MapTopology();
app.MapRelayEndpoints();
app.MapTunnelEndpoints();
app.MapConnect();
// Lesezeichen aus der Zeit vor den Rollen (bis 0.45.1).
app.MapGet("/groups/{*rest}", () => Results.Redirect("/settings/roles")).RequireAuthorization();
// Bis 0.97.2 standen die Benutzer in der Seitenleiste, umgekehrt die globalen Ausnahmen in den Einstellungen.
app.MapGet("/users/{*rest}", (string? rest, HttpRequest request) => Results.LocalRedirect($"/settings/users{(string.IsNullOrEmpty(rest) ? "" : "/" + Uri.EscapeDataString(rest))}{request.QueryString}")).RequireAuthorization();
app.MapGet("/settings/assignments", () => Results.Redirect("/assignments/exceptions")).RequireAuthorization();
// Bis 0.96.1 hieß die Seite „Allgemein“. Wohin die Sprungmarken von damals gehören, weiß settings.js.
app.MapGet("/settings/general", () => Results.Redirect("/settings/language")).RequireAuthorization();
app.MapRazorPages();
Bastion.Server.Api.ApiEndpoints.MapApi(app);
Bastion.Server.Api.McpServer.MapMcp(app);
Bastion.Server.Api.McpSignIn.MapMcpSignIn(app);

app.MapPost("/logout", async (HttpContext ctx, AuditLog audit, LoginSessions sessions) =>
{
    if (UserService.SessionOf(ctx, sessions) is { } session) sessions.End(session, SignOutReasons.Manual);
    if (ctx.User.Identity?.IsAuthenticated == true)
        await audit.WriteAsync("logout", ctx.User.Identity.Name ?? "");
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    await ctx.SignOutAsync(UserService.TwoFactorScheme);
    // „Zurück“ soll keine alten Seiten aus dem Speicher des Browsers zeigen.
    ctx.Response.Headers["Clear-Site-Data"] = "\"cache\"";
    return Results.Redirect("/login");
});

app.Run();
