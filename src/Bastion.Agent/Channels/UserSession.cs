using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Remote.Windows;

namespace Bastion.Agent.Channels;

/// <summary>Sitzung des Menschen an diesem PC. Fenster, SSH und RDP laufen dort mit seinen Rechten, nicht mit denen des Dienstes.</summary>
public abstract class UserSession
{
    public abstract string? Account { get; }

    /// <summary>Startet Bastion Connect. Mit <paramref name="wait"/> kommt der Rückgabewert, sonst null.</summary>
    public abstract Task<int?> RunAsync(string tool, string[] args, TimeSpan? wait);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsUserSession(uint id) : UserSession
{
    public uint Id => id;
    /// <summary>Konsolenprogramme ohne sichtbares Fenster.</summary>
    public bool Hidden { get; init; }

    /// <summary>Wer in der Sitzung angemeldet ist, egal ob am Bildschirm oder per Remotedesktop.</summary>
    public override string? Account { get; } = WindowsSessions.List().Where(s => s.Id == id).Select(s => s.User).FirstOrDefault();

    /// <summary>Sitzung, in der das Konto gerade arbeitet, bevorzugt die am Bildschirm.</summary>
    public static WindowsUserSession? ActiveOf(string account)
        => WindowsSessions.List().Where(s => s.State == "Aktiv" && s.User.Length > 0 && string.Equals(s.User, account, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.Console).Select(s => new WindowsUserSession(s.Id)).FirstOrDefault();

    public override Task<int?> RunAsync(string tool, string[] args, TimeSpan? wait) => Task.Run(() => Run(tool, string.Join(' ', args), wait));

    private int? Run(string tool, string args, TimeSpan? wait)
    {
        if (!WTSQueryUserToken(id, out var token)) throw new System.ComponentModel.Win32Exception();
        var environment = IntPtr.Zero;
        try
        {
            if (!CreateEnvironmentBlock(out environment, token, false)) environment = IntPtr.Zero;
            const uint unicodeEnvironment = 0x400, noWindow = 0x08000000;
            var startup = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            if (!Native.CreateProcessAsUser(token, tool, $"\"{tool}\" {args}", IntPtr.Zero, IntPtr.Zero, false, unicodeEnvironment | (Hidden ? noWindow : 0), environment, Path.GetDirectoryName(tool), ref startup, out var info))
                throw new System.ComponentModel.Win32Exception();
            Native.CloseHandle(info.hThread);
            try
            {
                if (wait is not { } time) return null;
                if (WaitForSingleObject(info.hProcess, (uint)time.TotalMilliseconds) == 0 && GetExitCodeProcess(info.hProcess, out var code)) return (int)code;
                TerminateProcess(info.hProcess, 11); // Frage nicht stehen lassen, wenn niemand mehr auf die Antwort wartet
                return 11;
            }
            finally { Native.CloseHandle(info.hProcess); }
        }
        finally
        {
            if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
            Native.CloseHandle(token);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool DestroyEnvironmentBlock(IntPtr environment);
}

/// <summary>
/// Linux und macOS (ab 0.52.0): Der Dienst kommt von sich aus nicht auf den Bildschirm. Das Programm, das der Browser mit dem
/// Link gestartet hat, bleibt deshalb verbunden und führt in der Sitzung aus, was hier gebraucht wird.
/// </summary>
public sealed class HelperSession(Socket socket, string account) : UserSession
{
    private readonly NetworkStream _stream = new(socket);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public override string? Account => account;

    private sealed record Answer(int Code);

    public override async Task<int?> RunAsync(string tool, string[] args, TimeSpan? wait)
    {
        await _gate.WaitAsync();
        try
        {
            using var limit = new CancellationTokenSource((wait ?? TimeSpan.Zero) + TimeSpan.FromSeconds(10));
            var order = JsonSerializer.SerializeToUtf8Bytes(new { run = args, wait = wait is not null });
            await _stream.WriteAsync((byte[])[.. order, (byte)'\n'], limit.Token);
            var line = await LinkHandler.ReadLineAsync(_stream, 256, limit.Token);
            var code = line is null ? 1 : JsonSerializer.Deserialize<Answer>(line, JsonSerializerOptions.Web)?.Code ?? 1;
            if (wait is not null) return code;
            return code == 0 ? null : throw new InvalidOperationException("Bastion Connect ließ sich nicht starten.");
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException)
        {
            if (wait is not null) return null; // keine Antwort ist keine Zustimmung
            throw new InvalidOperationException("Bastion Connect auf diesem PC antwortet nicht mehr.");
        }
        finally { _gate.Release(); }
    }

    /// <summary>Wer am anderen Ende sitzt, sagt das Betriebssystem, nicht das Programm.</summary>
    internal static uint? UserOf(Socket socket)
    {
        var buffer = new byte[128];
        var length = OperatingSystem.IsMacOS() ? socket.GetRawSocketOption(0, 1, buffer) : socket.GetRawSocketOption(1, 17, buffer); // LOCAL_PEERCRED, SO_PEERCRED
        if (length < 8) return null;
        var uid = BitConverter.ToUInt32(buffer, 4); // hinter Prozessnummer bzw. Version
        return uid != 0 && uid < (OperatingSystem.IsMacOS() ? 500 : 1000) ? null : uid; // Dienstkonten
    }

    internal static async Task<string?> AccountOfAsync(Socket socket)
    {
        if (UserOf(socket) is not { } uid) return null;
        using var id = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo("id", ["-un", uid.ToString()]) { RedirectStandardOutput = true, RedirectStandardError = true });
        if (id is null) return null;
        var name = (await id.StandardOutput.ReadToEndAsync()).Trim();
        await id.WaitForExitAsync();
        return id.ExitCode == 0 && name.Length > 0 ? name : null;
    }
}
