using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Remote-Shell mit echtem Terminal: Die Shell läuft in einer Pseudo-Konsole (Windows: ConPTY), der Browser zeigt sie
/// mit xterm.js. Tab-Vervollständigung, Verlauf, Farben und Strg+C funktionieren wie lokal.
/// </summary>
public sealed class ShellChannel(ChannelSocket socket, string? rawOption, ILogger<ShellChannel> logger)
{
    private readonly string? option = RemoteShellProtocol.ParseOption(rawOption).Shell;
    private readonly uint? userSession = OperatingSystem.IsWindows() ? RemoteShellProtocol.ParseOption(rawOption).Session : null;

    private const string Pct = "/usr/sbin/pct";

    public static (string File, string[] Args, string Name) Resolve(string? option)
    {
        if (OperatingSystem.IsWindows())
        {
            var sys = Environment.SystemDirectory;
            if (option == "pwsh" && FindPwsh() is { } pwsh) return (pwsh, ["-NoLogo"], "PowerShell 7");
            if (option == "cmd") return (Path.Combine(sys, "cmd.exe"), [], "Eingabeaufforderung");
            return (Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe"), ["-NoLogo"], "Windows PowerShell");
        }
        if (option == "pwsh" && FindPwsh() is { } upwsh) return (upwsh, ["-NoLogo"], "PowerShell 7");
        // Proxmox: Container (LXC) betreten, wie „Konsole“ in der Proxmox-Oberfläche.
        // Nie auf eine Host-Shell zurückfallen: Wer nur die Konsole darf, soll nicht auf dem Host landen.
        if (option is not null && option.StartsWith("pct:", StringComparison.Ordinal))
            return uint.TryParse(option[4..], out var vmid) && vmid > 0 && File.Exists(Pct)
                ? (Pct, ["enter", vmid.ToString(System.Globalization.CultureInfo.InvariantCulture)], $"Container {vmid}")
                : throw new InvalidOperationException("Proxmox-Container nicht gefunden (pct fehlt oder ungültige ID).");
        var bash = File.Exists("/bin/bash") ? "/bin/bash" : null;
        return option == "sh" || bash is null ? ("/bin/sh", ["-i"], "sh") : (bash, ["-i"], "bash");
    }

    /// <summary>PowerShell 7 (pwsh): installiert oder die vom Agent mitgebrachte portable Version.</summary>
    public static string? FindPwsh()
        => FindSystemPwsh() ?? (OperatingSystem.IsWindows() ? Updates.AgentToolPaths.Find("pwsh", "pwsh.exe") : null);

    /// <summary>PowerShell 7 (pwsh), falls auf dem Gerät installiert.</summary>
    public static string? FindSystemPwsh()
    {
        var candidates = OperatingSystem.IsWindows()
            ? new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7-preview", "pwsh.exe"),
            }
            : ["/usr/bin/pwsh", "/usr/local/bin/pwsh", "/opt/microsoft/powershell/7/pwsh", "/snap/bin/pwsh"];
        return candidates.FirstOrDefault(File.Exists);
    }

    private int _columns = 120, _rows = 30;
    private volatile ITerminalProcess? _current;

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var ct = session.Token;
        ITerminalProcess? terminal = null;
        try
        {
            // Erste Nachricht des Browsers ist die Terminalgröße; kurz darauf warten, damit die Shell gleich passend startet.
            var first = await socket.ReceiveAsync(RemoteShellProtocol.MaxInput + 16, ct);
            if (first is null) return;
            ApplySize(first);
            await SendSessionsAsync(ct);
            terminal = Start(ct);
            if (first[0] == RemoteShellProtocol.Input) await WriteAsync(terminal, first, ct);

            while (!ct.IsCancellationRequested)
            {
                var msg = await socket.ReceiveAsync(RemoteShellProtocol.MaxInput + 16, ct);
                if (msg is null || msg.Length == 0) break;
                switch (msg[0])
                {
                    case RemoteShellProtocol.Input:
                        await WriteAsync(terminal, msg, ct);
                        break;
                    case RemoteShellProtocol.Resize:
                        if (ApplySize(msg)) terminal.Resize(_columns, _rows);
                        break;
                    case RemoteShellProtocol.Restart:
                        terminal.Dispose();
                        await socket.SendAsync(RemoteShellProtocol.Stdout, Encoding.UTF8.GetBytes("\r\n\x1b[36m— Shell neu gestartet —\x1b[0m\r\n"), ct);
                        terminal = Start(ct);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException or InvalidDataException) { }
        catch (Exception ex)
        {
            logger.LogWarning("Remote-Shell fehlgeschlagen: {Message}", ex.Message);
            try { await socket.SendTextAsync(RemoteShellProtocol.Info, $"Fehler: {ex.Message}", CancellationToken.None); } catch (Exception) { }
        }
        finally
        {
            session.Cancel();
            terminal?.Dispose();
        }
    }

    private bool ApplySize(byte[] msg)
    {
        if (msg[0] != RemoteShellProtocol.Resize || msg.Length < 5) return false;
        _columns = Math.Clamp((int)BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(1)), 10, 500);
        _rows = Math.Clamp((int)BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(3)), 5, 300);
        return true;
    }

    private static async Task WriteAsync(ITerminalProcess terminal, byte[] msg, CancellationToken ct)
    {
        try
        {
            await terminal.Input.WriteAsync(msg.AsMemory(1), ct);
            await terminal.Input.FlushAsync(ct);
        }
        catch (IOException) { } // Shell ist gerade beendet
    }

    private List<RemoteSessionEntry> _sessions = [];

    /// <summary>Windows: angemeldete Benutzer an den Browser melden (Auswahl im Zahnrad-Menü).</summary>
    private async Task SendSessionsAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { _sessions = WindowsSessions.List().Where(s => s.User.Length > 0).ToList(); }
        catch (Exception ex) { logger.LogDebug("Sitzungen nicht lesbar: {Message}", ex.Message); }
        var json = JsonSerializer.SerializeToUtf8Bytes(_sessions, JsonSerializerOptions.Web);
        await socket.SendAsync(RemoteShellProtocol.Sessions, json, ct);
    }

    private ITerminalProcess Start(CancellationToken ct)
    {
        var (file, args, name) = Resolve(option);
        var home = OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\" : "/root";
        if (!Directory.Exists(home)) home = "/";
        var terminal = TerminalFactory.Start(file, args, home, _columns, _rows, userSession);
        _current = terminal;
        var user = OperatingSystem.IsWindows() ? "SYSTEM" : Environment.UserName;
        if (userSession is { } sid)
            user = _sessions.FirstOrDefault(s => s.Id == sid)?.User is { Length: > 0 } u ? $"{u} (Sitzung {sid})" : $"Benutzer in Sitzung {sid}";
        var note = option != "pwsh" || name == "PowerShell 7" ? ""
            : OperatingSystem.IsWindows()
                ? " PowerShell 7 ist noch nicht da (der Agent lädt sie im Hintergrund vom Server), solange startet Windows PowerShell."
                : " PowerShell 7 ist nicht installiert.";
        _ = socket.SendTextAsync(RemoteShellProtocol.Info, $"{name} als {user} auf {Environment.MachineName}.{note}", ct);
        _ = PumpAsync(terminal, ct);
        logger.LogInformation("Remote-Shell {Shell} gestartet (PID {Pid})", name, terminal.ProcessId);
        return terminal;
    }

    private async Task PumpAsync(ITerminalProcess terminal, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            // ConPTY-Pipes sind synchron: Lesen auf einem eigenen Thread, damit kein Threadpool-Thread blockiert.
            await Task.Factory.StartNew(async () =>
            {
                int n;
                while ((n = terminal.Output.Read(buffer, 0, buffer.Length)) > 0)
                    await socket.SendAsync(RemoteShellProtocol.Stdout, buffer.AsMemory(0, n), ct);
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            var code = await terminal.WaitForExitAsync(ct);
            if (!ReferenceEquals(terminal, _current)) return; // absichtlich neu gestartet
            var bytes = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, code);
            await socket.SendAsync(RemoteShellProtocol.Exited, bytes, ct);
        }
        catch (Exception) { }
    }
}
