using System.Diagnostics;
using System.Text;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Remote-Shell ohne Terminal-Emulation: Befehlszeilen gehen an stdin, stdout und stderr kommen zurück.
/// Interaktive Vollbildprogramme (z. B. Editoren) funktionieren daher nicht.
/// </summary>
public sealed class ShellChannel(ChannelSocket socket, string? option, ILogger<ShellChannel> logger)
{
    public static (string File, string[] Args, string Name, string Init) Resolve(string? option)
    {
        if (OperatingSystem.IsWindows())
        {
            var sys = Environment.SystemDirectory;
            return option == "cmd"
                ? (Path.Combine(sys, "cmd.exe"), ["/Q", "/K", "chcp 65001>nul"], "Eingabeaufforderung (cmd)", "")
                : (Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe"),
                   ["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", "-"], "Windows PowerShell",
                   // UTF-8 und Fehler als Text; jeder Befehl endet mit Leerzeile, damit mehrzeilige Blöcke laufen.
                   "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'\n");
        }
        var bash = File.Exists("/bin/bash") ? "/bin/bash" : null;
        return option == "sh" || bash is null
            ? ("/bin/sh", ["-s"], "sh", "")
            : (bash, ["--noprofile", "--norc", "-s"], "bash", "");
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var ct = session.Token;
        Process? process = null;
        try
        {
            process = Start();
            while (!ct.IsCancellationRequested)
            {
                var msg = await socket.ReceiveAsync(RemoteShellProtocol.MaxInput + 16, ct);
                if (msg is null || msg.Length == 0) break;
                switch (msg[0])
                {
                    case RemoteShellProtocol.Input:
                        if (process.HasExited) process = Restart(process);
                        var text = Encoding.UTF8.GetString(msg, 1, msg.Length - 1).Replace("\r\n", "\n");
                        if (OperatingSystem.IsWindows()) text = text.Replace("\n", "\r\n");
                        await process.StandardInput.WriteAsync(text);
                        await process.StandardInput.FlushAsync(ct);
                        break;
                    case RemoteShellProtocol.Restart:
                        process = Restart(process);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException or InvalidDataException) { }
        finally
        {
            session.Cancel();
            if (process is not null) Stop(process);
        }

        Process Restart(Process old)
        {
            Stop(old);
            _ = socket.SendTextAsync(RemoteShellProtocol.Info, "Shell neu gestartet.", ct);
            return Start();
        }

        Process Start()
        {
            var (file, args, name, init) = Resolve(option);
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
                WorkingDirectory = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 0 } w ? Path.GetPathRoot(w)! : "C:\\" : "/",
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["TERM"] = "dumb";
            var p = Process.Start(psi) ?? throw new InvalidOperationException($"{name} ließ sich nicht starten.");
            if (init.Length > 0) { p.StandardInput.Write(init); p.StandardInput.Flush(); }
            var user = OperatingSystem.IsWindows() ? "SYSTEM" : Environment.UserName;
            _ = socket.SendTextAsync(RemoteShellProtocol.Info, $"{name} gestartet als {user} auf {Environment.MachineName}.", ct);
            _ = PumpAsync(p.StandardOutput, RemoteShellProtocol.Stdout, ct);
            _ = PumpAsync(p.StandardError, RemoteShellProtocol.Stderr, ct);
            _ = WatchAsync(p, ct);
            logger.LogInformation("Remote-Shell {Shell} gestartet (PID {Pid})", name, p.Id);
            return p;
        }
    }

    private async Task PumpAsync(StreamReader reader, byte type, CancellationToken ct)
    {
        var buffer = new char[8192];
        try
        {
            int n;
            while ((n = await reader.ReadAsync(buffer, ct)) > 0)
                await socket.SendAsync(type, Encoding.UTF8.GetBytes(buffer, 0, n), ct);
        }
        catch (Exception) { }
    }

    private async Task WatchAsync(Process p, CancellationToken ct)
    {
        try
        {
            await p.WaitForExitAsync(ct);
            var code = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(code, p.ExitCode);
            await socket.SendAsync(RemoteShellProtocol.Exited, code, ct);
        }
        catch (Exception) { }
    }

    private static void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (Exception) { }
        p.Dispose();
    }
}
