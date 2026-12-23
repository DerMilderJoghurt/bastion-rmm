using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Agent.RustDesk;

/// <summary>Zugriff auf das installierte RustDesk. Eigene Schnittstelle, damit sich der Ablauf ohne RustDesk testen lässt.</summary>
public interface IRustDeskProgram
{
    /// <summary>Grund, warum es auf diesem Gerät nicht geht, sonst null.</summary>
    string? Unsupported { get; }
    bool Installed { get; }
    /// <summary>Art der Installationsdatei, die dieses Gerät braucht, siehe RustDeskPackage.</summary>
    string PackageKind { get; }
    Task<string?> VersionAsync(CancellationToken ct);
    Task<string?> IdAsync(CancellationToken ct);
    Task<string?> GetOptionAsync(string key, CancellationToken ct);
    Task SetOptionAsync(string key, string value, CancellationToken ct);
    /// <summary>False, solange RustDesk das Passwort noch nicht annimmt.</summary>
    Task<bool> SetPasswordAsync(string password, CancellationToken ct);
    /// <summary>Ist gerade jemand über RustDesk mit diesem Gerät verbunden?</summary>
    Task<bool> InUseAsync(CancellationToken ct);
    Task InstallAsync(string file, CancellationToken ct);
    Task UninstallAsync(CancellationToken ct);
}

/// <summary>
/// RustDesk über seine Befehlszeile. Sie spricht mit dem laufenden Dienst und endet immer mit Code 0, deshalb zählt nur die Ausgabe.
/// </summary>
public abstract partial class RustDeskProgram(ILogger logger) : IRustDeskProgram
{
    protected ILogger Logger { get; } = logger;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    public static IRustDeskProgram Create(ILogger logger)
        => OperatingSystem.IsWindows() ? new WindowsRustDesk(logger) : OperatingSystem.IsMacOS() ? new MacRustDesk(logger) : new LinuxRustDesk(logger);

    public virtual string? Unsupported => null;
    public bool Installed => File.Exists(Executable);
    public abstract string PackageKind { get; }
    protected abstract string Executable { get; }

    public virtual async Task<string?> VersionAsync(CancellationToken ct)
        => LastLine(await CommandAsync(ct, "--version")) is { } v && v.All(c => char.IsAsciiDigit(c) || c == '.') ? v : null;

    public async Task<string?> IdAsync(CancellationToken ct)
        => LastLine(await CommandAsync(ct, "--get-id")) is { Length: <= 32 } id && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? id : null;

    public async Task<string?> GetOptionAsync(string key, CancellationToken ct) => (await CommandAsync(ct, "--option", key)).Trim();

    public Task SetOptionAsync(string key, string value, CancellationToken ct) => CommandAsync(ct, "--option", key, value);

    public async Task<bool> SetPasswordAsync(string password, CancellationToken ct) => LastLine(await CommandAsync(ct, "--password", password)) == "Done!";

    /// <summary>
    /// Zu jeder Verbindung startet RustDesk am Gerät sein Verbindungsfenster (<c>--cm</c>, ohne Oberfläche <c>--cm-no-ui</c>) und beendet es
    /// mit der letzten. Eine Abfrage dafür hat die Befehlszeile nicht.
    /// </summary>
    public async Task<bool> InUseAsync(CancellationToken ct) => (await CommandLinesAsync(ct)).Any(IsConnectionWindow);

    protected virtual async Task<IReadOnlyList<string>> CommandLinesAsync(CancellationToken ct)
    {
        var (code, output) = await RunAsync("/bin/ps", ["-Aww", "-o", "args="], CommandTimeout, ct, stdoutOnly: true);
        return code == 0 ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : throw new InvalidOperationException("Laufende Programme nicht lesbar.");
    }

    internal static bool IsConnectionWindow(string commandLine) => ConnectionWindow().IsMatch(commandLine);

    [GeneratedRegex(@"^(""[^""]*[\\/]|\S*/|)rustdesk(\.exe)?""?\s+--cm(-no-ui)?(\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionWindow();

    public abstract Task InstallAsync(string file, CancellationToken ct);
    public abstract Task UninstallAsync(CancellationToken ct);

    private async Task<string> CommandAsync(CancellationToken ct, params string[] args) => (await RunAsync(Executable, args, CommandTimeout, ct, stdoutOnly: true)).Output;

    internal static string? LastLine(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

    /// <summary>Ohne Shell. Argumente kommen nie ins Log, darunter kann das Passwort sein.</summary>
    protected static async Task<(int Code, string Output)> RunAsync(string file, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct, bool stdoutOnly = false)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetTempPath(),
        };
        if (!OperatingSystem.IsWindows())
        {
            psi.Environment["LC_ALL"] = "C";
            psi.Environment["DEBIAN_FRONTEND"] = "noninteractive";
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HOME"))) psi.Environment["HOME"] = OperatingSystem.IsMacOS() ? "/var/root" : "/root";
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var process = Bastion.Agent.Actions.VerboseLog.Start(psi) ?? throw new InvalidOperationException($"{Path.GetFileName(file)} ließ sich nicht starten.");
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(limit.Token);
            var stderr = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, stdoutOnly ? await stdout : await stdout + await stderr);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileName(file)} hat nicht rechtzeitig geantwortet.");
        }
    }

    protected static async Task CheckedAsync(string file, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var (code, output) = await RunAsync(file, args, timeout, ct);
        if (code == 0) return;
        var line = LastLine(output) ?? "keine Ausgabe";
        throw new InvalidOperationException($"{Path.GetFileName(file)} meldet {code}: {(line.Length > 300 ? line[..300] : line)}");
    }

    protected static async Task<bool> WaitForAsync(Func<bool> done, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > timeout) return false;
            await Task.Delay(1000, ct);
        }
        return true;
    }
}
