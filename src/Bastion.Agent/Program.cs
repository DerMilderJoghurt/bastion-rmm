using Bastion.Agent;
using Bastion.Agent.Platform;
using Bastion.Agent.Services;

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

builder.Services.AddWindowsService(o => o.ServiceName = "BastionAgent");
builder.Services.AddSystemd();

builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.SectionName));
builder.Services.PostConfigure<AgentOptions>(o =>
{
    if (string.IsNullOrWhiteSpace(o.DataDirectory))
        o.DataDirectory = dataDirectory;
});

builder.Services.AddSingleton(PlatformInfoFactory.Create());
builder.Services.AddSingleton<InventoryCollector>();
builder.Services.AddSingleton<AgentStateStore>();
builder.Services.AddSingleton<ServerCertificateValidator>();
builder.Services.AddHttpClient<RegistrationClient>()
    .ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<ServerCertificateValidator>().CreateHandler());
builder.Services.AddHostedService<AgentConnectionService>();

builder.Build().Run();
