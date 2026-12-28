using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Microsoft.Win32;

namespace Bastion.Agent.Channels;

/// <summary>
/// Öffnet Bastion-Links (bastion-connect://…) auf diesem PC (ab 0.50.0). So findet Bastion von selbst heraus, an welchem
/// PC jemand sitzt: Der Browser startet dieselbe Programmdatei mit <see cref="Command"/>, sie reicht den Link an den Dienst
/// weiter, und der meldet sich damit beim Server. Der Agent hat Vorrang vor einem installierten „Bastion Connect“ (ab 0.53.0),
/// damit es am PC nur ein Symbol gibt.
/// </summary>
public sealed class LinkHandler(OwnComputer ownComputer, ILogger<LinkHandler> logger) : BackgroundService
{
    public const string Command = "open-link";
    private const string PipeName = "bastion-agent-link", SchemeKey = @"SOFTWARE\Classes\" + ConnectLink.Scheme;
    private const int MaxLink = 2048;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5); // so bald übernimmt der Agent, wenn jemand „Bastion Connect“ entfernt

    // ---- Aufruf durch den Browser, läuft mit den Rechten des Benutzers ----
    public static int Run(string[] args)
    {
        if (OperatingSystem.IsWindows()) ShowWindow(GetConsoleWindow(), 0);
        if (args.ElementAtOrDefault(1) is not { Length: > 0 and <= MaxLink } link) return 2;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
            pipe.Connect(5_000);
            // Den Link bekommt nur der Dienst, kein Programm eines anderen Benutzers, das sich unter dem Namen anmeldet.
            if (OperatingSystem.IsWindows() && !(GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var session) && session == 0)) return 3;
            pipe.Write(Encoding.UTF8.GetBytes(link + "\n"));
            pipe.Flush();
            _ = pipe.ReadByte(); // bis der Dienst gelesen hat
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { return 1; }
    }

    // ---- Dienst ----
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows()) { await UnixLinks.RunAsync(ownComputer, logger, stoppingToken); return; }
        if (!IsSupported()) return;
        var registration = RegisterLoopAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(stoppingToken);
                var link = await ReadLinkAsync(pipe, stoppingToken);
                var session = SessionOf(pipe);
                pipe.WriteByte(1);
                if (link is not null && session is { } id) _ = ownComputer.OpenLinkAsync(link, new WindowsUserSession(id));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { } // Gegenstelle hat nichts geschickt
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Bastion-Link nicht angenommen");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
        await registration;
    }

    /// <summary>Nur Windows-PCs: Auf einem Server arbeiten mehrere Personen, das VPN gälte für alle.</summary>
    private static bool IsSupported()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.X64) return false;
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return string.Equals(key?.Text("InstallationType"), "Client", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<string?> ReadLinkAsync(Stream stream, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        return await ReadLineAsync(stream, MaxLink, limit.Token);
    }

    internal static async Task<string?> ReadLineAsync(Stream stream, int max, CancellationToken ct)
    {
        var buffer = new byte[max + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0) return null;
            length += read;
            if (Array.IndexOf(buffer, (byte)'\n', 0, length) is >= 0 and var end) return Encoding.UTF8.GetString(buffer, 0, end);
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        // Nur wer an diesem PC angemeldet ist, nicht über das Netz.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, MaxLink, 16, security);
    }

    private static uint? SessionOf(NamedPipeServerStream pipe)
        => GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var id) && id != 0 ? id : null;

    // ---- Windows: Zuständigkeit für die Links ----
    private async Task RegisterLoopAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        while (!ct.IsCancellationRequested)
        {
            try { Register(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { logger.LogWarning("Bastion-Links lassen sich nicht einrichten: {Message}", ex.Message); }
            await Task.Delay(CheckInterval, ct).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Register()
    {
        if (Environment.ProcessPath is not { } exe || !IsAgent(exe)) return;
        var command = $"\"{exe}\" {Command} \"%1\"";
        if (CurrentCommand() == command) return;
        Write(command);
    }

    [SupportedOSPlatform("windows")]
    private static void Write(string command)
    {
        using var key = Registry.LocalMachine.CreateSubKey(SchemeKey, writable: true);
        key.SetValue("", "URL:Bastion Connect");
        key.SetValue("URL Protocol", "");
        using var open = key.CreateSubKey(@"shell\open\command", writable: true);
        open.SetValue("", command);
    }

    /// <summary>Beim Deinstallieren des Agents aufräumen, aber nur den eigenen Eintrag.</summary>
    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows()) { UnixLinks.Unregister(); return; }
        try { Interface.PanelShortcuts.Remove(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(ex.Message); }
        if (CurrentCommand() is not { } current || !IsAgent(current)) return;
        if (InstalledConnect() is { } connect) Write($"\"{connect}\" open \"%1\""); // ab jetzt wieder zuständig
        else Registry.LocalMachine.DeleteSubKeyTree(SchemeKey, throwOnMissingSubKey: false);
    }

    /// <summary>Programmdatei des eigenständig installierten „Bastion Connect“, falls vorhanden.</summary>
    internal static string? InstalledConnect()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Bastion Connect", "bastion-connect.exe");
        return File.Exists(path) ? path : null;
    }

    [SupportedOSPlatform("windows")]
    private static string? CurrentCommand()
    {
        using var key = Registry.LocalMachine.OpenSubKey(SchemeKey + @"\shell\open\command");
        return key?.Text("") is { Length: > 0 } s ? s : null;
    }

    internal static bool IsAgent(string command) => command.Contains(@"\bastion-agent.exe", StringComparison.OrdinalIgnoreCase);

    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeServerSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint session);
}

/// <summary>Link aus dem Menü „VPN“: bastion-connect://open?server=…&amp;mode=…&amp;ticket=… oder aus der Fernwartung: bastion-connect://keys?server=…&amp;code=…</summary>
public static class ConnectLink
{
    public const string Scheme = "bastion-connect";

    /// <summary>Nur das Ticket zählt. Was damit geht, sagt der Server, bei dem dieser Agent angemeldet ist.</summary>
    public static string? TicketOf(string link) => Hex(link, "open", "ticket", 64);

    /// <summary>Tastenkombinationen für die Fernwartung im Browser (ab 0.59.0): Kennzeichen, an dem „Bastion Connect“ ihr Fenster erkennt.</summary>
    public static string? KeysCodeOf(string link) => Hex(link, "keys", "code", 8);

    /// <summary>Adresse des Servers aus dem Link.</summary>
    public static string? ServerOf(string link) => Uri.TryCreate(link, UriKind.Absolute, out var uri) && Query(uri, "server") is { } s ? Uri.UnescapeDataString(s).TrimEnd('/') : null;

    private static string? Hex(string link, string action, string name, int length)
        => Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Scheme && (uri.Host + uri.AbsolutePath).Trim('/') == action
            && Query(uri, name) is { } value && value.Length == length && value.All(char.IsAsciiHexDigitLower) ? value : null;

    private static string? Query(Uri uri, string name)
        => uri.Query.TrimStart('?').Split('&').Where(p => p.StartsWith(name + "=", StringComparison.Ordinal)).Select(p => p[(name.Length + 1)..]).FirstOrDefault();
}
