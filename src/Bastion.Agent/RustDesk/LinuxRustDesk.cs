namespace Bastion.Agent.RustDesk;

/// <summary>RustDesk unter Linux über die Paketverwaltung, die auch seine Abhängigkeiten holt.</summary>
public sealed class LinuxRustDesk(ILogger logger) : RustDeskProgram(logger)
{
    private static readonly TimeSpan PackageTimeout = TimeSpan.FromMinutes(20);

    private static string? Manager => new[] { "/usr/bin/apt-get", "/usr/bin/zypper", "/usr/bin/dnf", "/usr/bin/yum" }.FirstOrDefault(File.Exists);

    protected override string Executable => "/usr/bin/rustdesk";
    public override string PackageKind => Path.GetFileName(Manager) switch { "apt-get" => "deb", "zypper" => "suse", _ => "rpm" };

    public override string? Unsupported
        => !Channels.UnixLinks.HasDesktop() ? "Auf diesem Gerät gibt es keine grafische Oberfläche, RustDesk hätte dort nichts zu zeigen."
            : Manager is null ? "Diese Linux-Distribution wird nicht unterstützt (nur apt, dnf, yum und zypper)." : null;

    public override async Task InstallAsync(string file, CancellationToken ct)
    {
        var manager = Manager!;
        await CheckedAsync(manager, Path.GetFileName(manager) switch
        {
            "zypper" => ["--non-interactive", "install", "--allow-unsigned-rpm", file],
            _ => ["install", "-y", file],
        }, PackageTimeout, ct);
        if (!Installed) throw new InvalidOperationException("Das Paket ist installiert, das Programm fehlt aber.");
        await Task.Delay(TimeSpan.FromSeconds(3), ct); // der Dienst nimmt Befehle erst kurz nach dem Start an
    }

    public override Task UninstallAsync(CancellationToken ct)
    {
        var manager = Manager!;
        return CheckedAsync(manager, Path.GetFileName(manager) switch
        {
            "apt-get" => ["purge", "-y", "rustdesk"], // purge nimmt auch die Einstellungen mit
            "zypper" => ["--non-interactive", "remove", "rustdesk"],
            _ => ["remove", "-y", "rustdesk"],
        }, PackageTimeout, ct);
    }
}
