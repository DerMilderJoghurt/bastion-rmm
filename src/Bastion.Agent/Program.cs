using Bastion.Agent;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote;
using Bastion.Agent.Services;
using Bastion.Agent.Updates;

// Sondermodi derselben Programmdatei, ohne Dienst-Host.
switch (args.FirstOrDefault())
{
    case DesktopHelper.Command:
        return DesktopHelper.Run(args);
    case Bastion.Agent.Channels.LinkHandler.Command:
        return Bastion.Agent.Channels.LinkHandler.Run(args);
    case AgentUpdater.VersionCommand:
        Console.WriteLine(InventoryCollector.AgentVersion);
        return 0;
    case InstalledProgram.UninstallCommand:
        return InstalledProgram.RunUninstall(AgentPaths.DefaultDataDirectory(), args.Contains(InstalledProgram.QuietSwitch));
    case AgentUpdater.RestartServiceCommand:
        return AgentUpdater.RestartWindowsService(args.ElementAtOrDefault(1) ?? AgentUpdater.WindowsServiceName);
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    // Wichtig für Windows-Dienste und Single-File: Konfiguration liegt neben der Programmdatei.
    ContentRootPath = AppContext.BaseDirectory,
});

var dataDirectory = AgentPaths.DefaultDataDirectory();
builder.Configuration
    .AddJsonFile(AgentPaths.ConfigFile(dataDirectory), optional: true, reloadOnChange: false)
    .AddEnvironmentVariables("BASTION_")
    .AddCommandLine(args);

// Letzte Log-Zeilen im Speicher für „Agent-Log abrufen“.
var logBuffer = new Bastion.Agent.Actions.LogBuffer();
builder.Services.AddSingleton(logBuffer);
builder.Logging.AddProvider(new Bastion.Agent.Actions.LogBufferProvider(logBuffer));
builder.Services.AddSingleton<Bastion.Agent.Actions.ProcessActions>();
builder.Services.AddSingleton<Bastion.Agent.Actions.UpdateManager>();
builder.Services.AddSingleton<PackageSetup>();
builder.Services.AddSingleton<ExtensionInstaller>();
builder.Services.AddSingleton<Bastion.Agent.Channels.OwnComputer>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.NetworkScanner>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.NetworkDevices>();
builder.Services.AddSingleton<Bastion.Agent.Actions.AgentActionRunner>();
builder.Services.AddSingleton<Bastion.Agent.Interface.ActiveRemoteSessions>();
builder.Services.AddSingleton<Bastion.Agent.Interface.RemoteVisitors>();
builder.Services.AddSingleton<Bastion.Agent.Interface.InterfaceRequests>();

builder.Services.AddWindowsService(o => o.ServiceName = "BastionAgent");
if (OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
{
    builder.Services.AddSingleton<IHostLifetime, ShutdownAwareServiceLifetime>();
    try { InstalledProgram.Register(); }
    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { Console.Error.WriteLine($"Eintrag unter „Installierte Apps“ nicht geschrieben: {ex.Message}"); }
}
builder.Services.AddSystemd();

builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.SectionName));
builder.Services.PostConfigure<AgentOptions>(o =>
{
    if (string.IsNullOrWhiteSpace(o.DataDirectory))
        o.DataDirectory = dataDirectory;
});

builder.Services.AddSingleton(PlatformInfoFactory.Create());
builder.Services.AddSingleton<InventoryCollector>();
builder.Services.AddSingleton<PublicIpLookup>();
builder.Services.AddSingleton<AgentStateStore>();
builder.Services.AddSingleton<ServerCertificateValidator>();
builder.Services.AddHttpClient<RegistrationClient>()
    .ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<ServerCertificateValidator>().CreateHandler());
builder.Services.AddSingleton<AgentUpdater>();
builder.Services.AddSingleton<AgentTrial>();
builder.Services.AddSingleton<Bastion.Agent.Actions.FirewallActions>();
builder.Services.AddSingleton<Bastion.Agent.Network.SpeedTest>();
builder.Services.AddSingleton<UpdateGuard>();
builder.Services.AddSingleton<AgentToolInstaller>();
builder.Services.AddSingleton(sp => Bastion.Agent.RustDesk.RustDeskProgram.Create(sp.GetRequiredService<ILoggerFactory>().CreateLogger("RustDesk")));
builder.Services.AddSingleton<Bastion.Agent.RustDesk.RustDeskManager>();
builder.Services.AddSingleton<Bastion.Agent.Uninstall.AgentUninstaller>();
builder.Services.AddSingleton<RemoteDesktopHost>();
builder.Services.AddSingleton<Bastion.Agent.Channels.RemoteChannelHost>();
if (OperatingSystem.IsWindows())
    builder.Services.AddSingleton<IHelperLauncher, Bastion.Agent.Remote.Windows.WindowsSessionLauncher>();
else if (OperatingSystem.IsMacOS())
    builder.Services.AddSingleton<IHelperLauncher, Bastion.Agent.Remote.Mac.MacLauncher>();
else
    builder.Services.AddSingleton<IHelperLauncher, ChildProcessLauncher>();
builder.Services.AddHostedService<AgentConnectionService>();
if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<WindowsShutdownEvents>();
if (OperatingSystem.IsMacOS()) builder.Services.AddHostedService<MacShutdown>();
builder.Services.AddHostedService<Bastion.Agent.Channels.LinkHandler>();
builder.Services.AddHostedService<Bastion.Agent.Interface.InterfaceService>();
builder.Services.AddHostedService<Bastion.Agent.Interface.RemoteWindowService>();

var host = builder.Build();
switch (args.FirstOrDefault())
{
    // Mit denselben Diensten und derselben Konfiguration, aber ohne sie zu starten.
    case AgentTrial.Command:
        return await host.Services.GetRequiredService<AgentTrial>().RunAsync();
    case UpdateGuard.Command:
        return await host.Services.GetRequiredService<UpdateGuard>().RunAsync();
}
host.Run();
return 0;
