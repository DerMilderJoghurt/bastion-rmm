using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using Bastion.Agent.Platform;
using Microsoft.Win32;

namespace Bastion.Agent.RustDesk;

/// <summary>RustDesk unter Windows. Der Agent läuft als SYSTEM, das Setup des Herstellers kennt dafür <c>--silent-install</c>.</summary>
public sealed class WindowsRustDesk(ILogger logger) : RustDeskProgram(logger)
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RustDesk";
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\RustDesk";

    public override string PackageKind => "exe";
    public override string? Unsupported => Environment.OSVersion.Version.Major < 10 ? "RustDesk braucht mindestens Windows 10 oder Server 2016." : null;

    protected override string Executable
    {
        get
        {
            var folder = OperatingSystem.IsWindows() ? InstallLocation() : null;
            return Path.Combine(string.IsNullOrWhiteSpace(folder) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RustDesk") : folder, "RustDesk.exe");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? InstallLocation()
    {
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key?.Text("InstallLocation");
    }

    [SupportedOSPlatform("windows")]
    private static bool HasService()
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServiceKey);
        return key is not null;
    }

    public override Task<string?> VersionAsync(CancellationToken ct)
    {
        var info = FileVersionInfo.GetVersionInfo(Executable);
        return Task.FromResult(info.FileMajorPart + info.FileMinorPart == 0 ? null : $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}");
    }

    protected override Task<IReadOnlyList<string>> CommandLinesAsync(CancellationToken ct) => Task.Run(() => OperatingSystem.IsWindows() ? CommandLines() : [], ct);

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> CommandLines()
    {
        using var searcher = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name = 'rustdesk.exe'");
        using var found = searcher.Get();
        return found.Cast<ManagementObject>().Select(p => p.Text("CommandLine")).OfType<string>().ToList();
    }

    public override async Task InstallAsync(string file, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        var link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "RustDesk.lnk");
        var hadLink = File.Exists(link);
        await RunAsync(file, ["--silent-install"], TimeSpan.FromMinutes(5), ct);
        if (!await WaitForAsync(() => Installed, TimeSpan.FromMinutes(1), ct)) throw new InvalidOperationException("Das Setup von RustDesk ist durchgelaufen, das Programm fehlt aber.");
        if (!await WaitForAsync(HasService, TimeSpan.FromSeconds(30), ct))
        {
            await RunAsync(Executable, ["--install-service"], TimeSpan.FromMinutes(2), ct);
            if (!await WaitForAsync(HasService, TimeSpan.FromSeconds(30), ct)) throw new InvalidOperationException("Der Dienst von RustDesk ließ sich nicht einrichten.");
        }
        await Task.Delay(TimeSpan.FromSeconds(5), ct); // der Dienst nimmt Befehle erst kurz nach dem Start an
        if (hadLink) return;
        try { File.Delete(link); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logger.LogDebug("Verknüpfung nicht entfernt: {Message}", ex.Message); }
    }

    public override async Task UninstallAsync(CancellationToken ct)
    {
        var program = Executable;
        await RunAsync(program, ["--uninstall"], TimeSpan.FromMinutes(3), ct);
        if (!await WaitForAsync(() => !File.Exists(program), TimeSpan.FromMinutes(1), ct)) throw new InvalidOperationException("RustDesk ließ sich nicht deinstallieren.");
    }
}
