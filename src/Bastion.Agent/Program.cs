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
    case Bastion.Agent.Interface.SignOut.Command:
        return Bastion.Agent.Interface.SignOut.Run();
    case Bastion.Agent.Interface.SignOut.AskCommand:
        return Bastion.Agent.Interface.SignOut.RunAsk(args.ElementAtOrDefault(1), args.ElementAtOrDefault(2));
    case AgentUpdater.VersionCommand:
        Console.WriteLine(InventoryCollector.AgentVersion);
        return 0;
    case InstalledProgram.UninstallCommand:
        return InstalledProgram.RunUninstall(AgentPaths.DefaultDataDirectory(), args.Contains(InstalledProgram.QuietSwitch));
    case Bastion.Agent.Uninstall.UninstallReporter.Command:
        return Bastion.Agent.Uninstall.UninstallReporter.Run(args.ElementAtOrDefault(1));
    case AgentUpdater.RestartServiceCommand:
        return AgentUpdater.RestartWindowsService(args.ElementAtOrDefault(1) ?? AgentUpdater.WindowsServiceName);
    case Bastion.Agent.Guard.GuardKeeper.Command when OperatingSystem.IsWindows():
        return Bastion.Agent.Guard.GuardWindowsService.Run(AgentPaths.DefaultDataDirectory());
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

// Log für „Agent-Log abrufen“.
var logDirectory = Path.Combine(builder.Configuration[$"{AgentOptions.SectionName}:{nameof(AgentOptions.DataDirectory)}"] is { Length: > 0 } configured ? configured : dataDirectory, "log");
var logBuffer = new Bastion.Agent.Actions.LogBuffer(new Bastion.Agent.Actions.LogFile(logDirectory));
if (OperatingSystem.IsWindows()) Bastion.Agent.Platform.Inventory.LocalSecret.Folder = Path.GetDirectoryName(logDirectory)!;
Bastion.Agent.Actions.VerboseLog.Use(Path.GetDirectoryName(logDirectory)!, logBuffer);
builder.Services.AddSingleton(logBuffer);
// Am Mac landet die Konsole in einer Datei ohne Obergrenze. Dort bleibt nur der Hinweis, wo das Log jetzt steht.
if (OperatingSystem.IsMacOS() && Console.IsOutputRedirected && args.Length == 0)
{
    Bastion.Agent.Actions.LogFile.Trim("/Library/Logs/BastionRMM/agent.log");
    builder.Logging.ClearProviders();
    Console.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Bastion Agent {InventoryCollector.AgentVersion} startet. Das Log steht in {logDirectory}");
}
builder.Logging.AddProvider(new Bastion.Agent.Actions.LogBufferProvider(logBuffer));
// Einzelheiten nur in dieses Log, nicht in Ereignisanzeige, Journal oder Konsole.
builder.Logging.AddFilter<Bastion.Agent.Actions.LogBufferProvider>("Bastion", LogLevel.Trace);
// SignalR schreibt nur bei „Ausführliches Log“ mit.
builder.Logging.AddFilter<Bastion.Agent.Actions.LogBufferProvider>("Microsoft.AspNetCore", LogLevel.Debug);
AppDomain.CurrentDomain.UnhandledException += (_, e) => logBuffer.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} CRIT  Program: Der Agent ist abgestürzt: {e.ExceptionObject}");
builder.Services.AddSingleton<Bastion.Agent.Actions.ProcessActions>();
builder.Services.AddSingleton<Bastion.Agent.Actions.OwnPackageOrders>();
builder.Services.AddSingleton<Bastion.Agent.Actions.UpdateManager>();
builder.Services.AddSingleton<PackageSetup>();
builder.Services.AddSingleton<ExtensionInstaller>();
builder.Services.AddSingleton<Bastion.Agent.Sensors.SensorHost>();
builder.Services.AddSingleton<Bastion.Agent.Sensors.CheckRunner>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Agent.Sensors.CheckRunner>());
builder.Services.AddSingleton<Bastion.Agent.Channels.OwnComputer>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.NetworkScanner>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.NetworkDevices>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.SshRunner>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.RestRunner>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.FlowCollector>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.TrapCollector>();
builder.Services.AddSingleton<Bastion.Agent.Discovery.SnmpWalks>();
builder.Services.AddSingleton<Bastion.Agent.Actions.AgentActionRunner>();
builder.Services.AddSingleton<Bastion.Agent.Interface.ActiveRemoteSessions>();
builder.Services.AddSingleton<Bastion.Agent.Interface.RemoteVisitors>();
builder.Services.AddSingleton<Bastion.Agent.Interface.ChatRooms>();
builder.Services.AddSingleton<Bastion.Agent.Interface.NoticeBoard>();
builder.Services.AddSingleton<Bastion.Agent.Interface.InterfaceRequests>();

builder.Services.AddWindowsService(o => o.ServiceName = "BastionAgent");
if (OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
{
    builder.Services.AddSingleton<IHostLifetime, ShutdownAwareServiceLifetime>();
    try { InstalledProgram.Register(); }
    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { Console.Error.WriteLine($"Eintrag unter „Installierte Apps“ nicht geschrieben: {ex.Message}"); }
}
if (OperatingSystem.IsWindows()) Bastion.Agent.Actions.SafeEventLog.Use(builder.Services);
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
builder.Services.AddSingleton<AddressBook>();
builder.Services.AddSingleton<ServerCertificateValidator>();
builder.Services.AddHttpClient<RegistrationClient>()
    .ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<ServerCertificateValidator>().CreateHandler());
builder.Services.AddSingleton<AgentUpdater>();
builder.Services.AddSingleton<AgentTrial>();
builder.Services.AddSingleton<Bastion.Agent.Actions.FirewallActions>();
builder.Services.AddSingleton<Bastion.Agent.Network.SpeedTest>();
builder.Services.AddSingleton<Bastion.Agent.Actions.ProgramFinder>();
builder.Services.AddSingleton<Bastion.Agent.Actions.FieldScriptRunner>();
builder.Services.AddSingleton<Bastion.Agent.Actions.ScriptRunner>();
builder.Services.AddSingleton<Bastion.Agent.Actions.AdminAccountActions>();
builder.Services.AddSingleton<Bastion.Agent.Actions.LocalGroupActions>();
builder.Services.AddSingleton<Bastion.Agent.Actions.AdminAccountKeeper>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Agent.Actions.AdminAccountKeeper>());
builder.Services.AddHostedService<Bastion.Agent.Actions.DefenderKeeper>();
builder.Services.AddSingleton<Bastion.Agent.Interface.RestartQuestions>();
builder.Services.AddSingleton<Bastion.Agent.Actions.UpdateRestarts>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Agent.Actions.UpdateRestarts>());
builder.Services.AddHostedService<Bastion.Agent.Actions.AutomaticKeeper>();
builder.Services.AddSingleton<UpdateGuard>();
builder.Services.AddSingleton<AgentToolInstaller>();
builder.Services.AddSingleton(sp => Bastion.Agent.RustDesk.RustDeskProgram.Create(sp.GetRequiredService<ILoggerFactory>().CreateLogger("RustDesk")));
builder.Services.AddSingleton<Bastion.Agent.RustDesk.RustDeskManager>();
builder.Services.AddSingleton<Bastion.Agent.Uninstall.AgentUninstaller>();
builder.Services.AddSingleton<RemoteDesktopHost>();
builder.Services.AddSingleton<Bastion.Agent.Remote.Background.BackgroundTools>();
builder.Services.AddSingleton<Bastion.Agent.Remote.Background.BackgroundHost>();
builder.Services.AddSingleton<Bastion.Agent.Channels.RemoteChannelHost>();
if (OperatingSystem.IsWindows())
    builder.Services.AddSingleton<IHelperLauncher, Bastion.Agent.Remote.Windows.WindowsSessionLauncher>();
else if (OperatingSystem.IsMacOS())
    builder.Services.AddSingleton<IHelperLauncher, Bastion.Agent.Remote.Mac.MacLauncher>();
else
    builder.Services.AddSingleton<IHelperLauncher, ChildProcessLauncher>();
builder.Services.AddSingleton<Bastion.Agent.Guard.GuardKeeper>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Bastion.Agent.Guard.GuardKeeper>());
builder.Services.AddHostedService<AgentConnectionService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<SleepWatch>();
builder.Services.AddSingleton<SessionWatch>();
builder.Services.AddSingleton<GuestWatch>();
builder.Services.AddHostedService(s => s.GetRequiredService<GuestWatch>());
builder.Services.AddSingleton<DefenderWatch>();
builder.Services.AddHostedService(s => s.GetRequiredService<DefenderWatch>());
builder.Services.AddHostedService(s => s.GetRequiredService<SessionWatch>());
if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<WindowsShutdownEvents>();
if (OperatingSystem.IsMacOS()) builder.Services.AddHostedService<MacShutdown>();
builder.Services.AddHostedService<Bastion.Agent.Channels.LinkHandler>();
builder.Services.AddHostedService<Bastion.Agent.Interface.InterfaceService>();
builder.Services.AddHostedService<Bastion.Agent.Interface.RemoteWindowService>();
builder.Services.AddHostedService<Bastion.Agent.Interface.ChatWindowService>();
builder.Services.AddHostedService<Bastion.Agent.Interface.NoticeWindowService>();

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
