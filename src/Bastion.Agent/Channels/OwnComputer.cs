using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Remote.Windows;
using Bastion.Agent.Services;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Channels;

/// <summary>Wer diesen PC als eigenen nutzen darf: der Bastion-Benutzer und das Windows-Konto, das zugestimmt hat.</summary>
public sealed record OwnComputerLink(string UserId, string UserName, string Account);

/// <summary>
/// Dieser Rechner als PC eines Technikers (ab 0.48.0): Der Agent baut SSH, RDP und VPN zu anderen Geräten selbst auf und
/// startet dafür „Bastion Connect“ als Zusatzprogramm. Welcher PC das ist, zeigt der Link (<see cref="LinkHandler"/>). Das geht erst, wenn jemand hier am Bildschirm zugestimmt hat. Die
/// Zustimmung liegt auf diesem Rechner, der Server allein kann sie nicht erteilen. Endet der Agent, schließt sich die
/// Eingabe des Programms: Es beendet das VPN und die virtuelle Netzwerkkarte verschwindet.
/// </summary>
public sealed class OwnComputer(IOptions<AgentOptions> options, AgentStateStore stateStore, IHostApplicationLifetime lifetime, ILogger<OwnComputer> logger)
{
    public const int MaxLinks = 20;
    private static readonly TimeSpan AskTime = TimeSpan.FromSeconds(38), ToolWait = TimeSpan.FromSeconds(35), AskToolWait = TimeSpan.FromSeconds(12);
    /// <summary>Ab dieser Version hat Bastion Connect ein eigenes Fenster für die Rückfrage und das Symbol neben der Uhr.</summary>
    private static readonly Version WindowsVersion = new(1, 1, 0);

    private readonly ConcurrentDictionary<int, Process> _vpns = new();

    private string LinksFile => Path.Combine(options.Value.DataDirectory, "own-computer.json");

    /// <summary>Offene Verbindung zum Server, darüber fragt der Agent nach, was ein Link bedeutet.</summary>
    public HubConnection? Server { get; set; }

    private int _asking;

    /// <summary>
    /// Ein Link aus dem Menü „VPN“ ging in dieser Sitzung auf, hier sitzt also der Techniker (ab 0.50.0). Beim ersten Mal
    /// fragt der Agent am Bildschirm nach: Ein untergeschobener Link soll niemanden in ein fremdes Netz bringen.
    /// </summary>
    public async Task OpenLinkAsync(string link, uint session)
    {
        if (ConnectLink.TicketOf(link) is not { } ticket || Server is not { State: HubConnectionState.Connected } server) return;
        if (Interlocked.Exchange(ref _asking, 1) != 0) return; // eine Rückfrage nach der anderen
        try
        {
            if (await server.InvokeAsync<ConnectLinkInfo?>(nameof(IAgentHubServer.ConnectLinkOpened), ticket) is not { } info)
            {
                logger.LogInformation("Bastion-Link abgelehnt: abgelaufen oder nicht von diesem Server");
                return;
            }
            Task Answer(string? account, string? error) => server.InvokeAsync(nameof(IAgentHubServer.ConnectLinkAnswered), ticket, account, error);
            if (AccountOf(session) is not { Length: > 0 } account)
            {
                await Answer(null, "Das Windows-Konto an diesem PC ließ sich nicht feststellen.");
                return;
            }
            if (!Load().Any(l => l.UserId == info.UserId && string.Equals(l.Account, account, StringComparison.OrdinalIgnoreCase)))
            {
                if (!await AskAsync(session, Printable(info.UserName), Printable(info.Label), Printable(info.Device)))
                {
                    await Answer(null, "An deinem PC wurde nicht zugestimmt.");
                    return;
                }
                Save(Load().Where(l => l.UserId != info.UserId).Append(new OwnComputerLink(info.UserId, info.UserName, account)).TakeLast(MaxLinks).ToList());
                logger.LogInformation("PC mit Bastion-Benutzer {User} verknüpft, bestätigt von {Account}", info.UserName, account);
            }
            await Answer(account, null); // der Server bietet darauf das Zusatzprogramm an
            var result = await OpenAsync(new Dictionary<string, string> { ["userId"] = info.UserId, ["mode"] = info.Mode, ["ticket"] = ticket });
            if (!result.Ok) await Answer(null, result.Message);
        }
        catch (Exception ex) { logger.LogWarning("Bastion-Link nicht ausgeführt: {Message}", ex.Message); }
        finally { Volatile.Write(ref _asking, 0); }
    }

    public AgentActionResult Unlink(IReadOnlyDictionary<string, string> args)
    {
        Save(Load().Where(l => l.UserId != Arg(args, "userId")).ToList());
        return new(true, "Die Verknüpfung ist aufgehoben.");
    }

    public async Task<AgentActionResult> OpenAsync(IReadOnlyDictionary<string, string> args)
    {
        var (mode, ticket) = (Arg(args, "mode"), Arg(args, "ticket"));
        if (mode is not ("ssh" or "rdp" or "device" or "network") || ticket.Length != 64 || !ticket.All(char.IsAsciiHexDigitLower)) return new(false, "Ungültiger Auftrag.");
        if (Load().FirstOrDefault(l => l.UserId == Arg(args, "userId")) is not { } link) return new(false, "Dieser PC ist nicht mit deinem Bastion-Benutzer verknüpft.", OwnComputerResults.NotLinked);
        // Nur für das Konto, das zugestimmt hat, und nur solange es hier angemeldet ist.
        if (ActiveSession(link.Account) is not { } session) return new(false, $"„{link.Account}“ ist an diesem PC gerade nicht angemeldet.");
        if (await ToolAsync() is not { } tool) return new(false, "Das Zusatzprogramm für diesen PC wird noch geladen. Bitte gleich noch einmal versuchen.");
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        var order = JsonSerializer.SerializeToUtf8Bytes(new
        {
            server = state.ServerUrl.TrimEnd('/'), mode, ticket, thumbprint = ServerCertificateValidator.Normalize(options.Value.ServerCertificateThumbprint).ToLowerInvariant(),
        });
        if (mode is "device" or "network") await StartVpnAsync(tool, order, session.Id);
        else StartForUser(session.Id, tool, "direct", Convert.ToBase64String(order));
        return new(true, "Verbindung wird aufgebaut.");
    }

    /// <summary>
    /// Mehrere VPNs laufen nebeneinander, jedes als eigener Prozess (ab 0.51.0). Er endet mit seiner Verbindung: getrennt in
    /// Bastion, am Symbol neben der Uhr oder weil der Agent endet und sich damit die Eingabe schließt.
    /// </summary>
    private async Task StartVpnAsync(string tool, byte[] order, uint session)
    {
        var psi = new ProcessStartInfo(tool, "agent") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        var vpn = Process.Start(psi) ?? throw new InvalidOperationException("Bastion Connect ließ sich nicht starten.");
        _vpns[vpn.Id] = vpn; // hält die Eingabe offen
        _ = vpn.WaitForExitAsync().ContinueWith(_ => { if (_vpns.TryRemove(vpn.Id, out var ended)) ended.Dispose(); }, TaskScheduler.Default);
        await vpn.StandardInput.BaseStream.WriteAsync(order);
        await vpn.StandardInput.BaseStream.FlushAsync();
        if (!OperatingSystem.IsWindows() || !HasWindows()) return;
        try { StartForUser(session, tool, "tray"); }
        catch (Exception ex) { logger.LogInformation("Symbol neben der Uhr nicht gestartet: {Message}", ex.Message); } // das VPN läuft auch ohne
    }

    private static bool HasWindows() => SupportsWindows(AgentToolPaths.CurrentVersion("connect"));

    /// <summary>Die Version trägt hinten einen Teil der Prüfsumme, z. B. „1.1.0-0a1b2c“.</summary>
    internal static bool SupportsWindows(string? version) => Version.TryParse(version?.Split('-')[0], out var v) && v >= WindowsVersion;

    /// <summary>Direkt nach dem Verknüpfen lädt der Agent das Programm erst noch herunter.</summary>
    private async Task<string?> ToolAsync(TimeSpan? wait = null)
    {
        var until = DateTime.UtcNow + (wait ?? ToolWait);
        while (true)
        {
            if (AgentToolPaths.Find("connect", OperatingSystem.IsWindows() ? "bastion-connect.exe" : "bastion-connect") is { } path) return path;
            if (DateTime.UtcNow >= until) return null;
            await Task.Delay(500, lifetime.ApplicationStopping);
        }
    }

    // ---- Zustimmungen ----
    internal IReadOnlyList<OwnComputerLink> Load()
    {
        try { return JsonSerializer.Deserialize<List<OwnComputerLink>>(File.ReadAllText(LinksFile)) ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException) { return []; }
    }

    internal void Save(IReadOnlyList<OwnComputerLink> links) => File.WriteAllText(LinksFile, JsonSerializer.Serialize(links));

    private static string Arg(IReadOnlyDictionary<string, string> args, string key) => args.GetValueOrDefault(key) ?? "";
    private static string Printable(string s) => new(s.Where(c => !char.IsControl(c)).Take(80).ToArray());

    // ---- Windows ----
    private sealed record Session(uint Id, string User);

    /// <summary>Wer in der Sitzung angemeldet ist, egal ob am Bildschirm oder per Remotedesktop.</summary>
    private static string? AccountOf(uint session)
    {
#if DEBUG
        if (!OperatingSystem.IsWindows()) return "test";
#endif
        return OperatingSystem.IsWindows() ? WindowsSessions.List().Where(s => s.Id == session).Select(s => s.User).FirstOrDefault() : null;
    }

    /// <summary>Sitzung, in der das Konto gerade arbeitet, bevorzugt die am Bildschirm.</summary>
    private static Session? ActiveSession(string account)
    {
#if DEBUG
        if (!OperatingSystem.IsWindows()) return new(0, "test"); // Ablauf ohne Windows ausprobieren, nicht in ausgelieferten Paketen
#endif
        if (!OperatingSystem.IsWindows()) return null;
        return WindowsSessions.List().Where(s => s.State == "Aktiv" && s.User.Length > 0 && string.Equals(s.User, account, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.Console).Select(s => new Session(s.Id, s.User)).FirstOrDefault();
    }

    /// <summary>
    /// Rückfrage im Fenster von Bastion Connect. Fehlt das Programm noch oder ist es älter, fragt Windows selbst. Ohne
    /// Antwort gilt sie als abgelehnt.
    /// </summary>
    private async Task<bool> AskAsync(uint session, string user, string label, string device)
    {
#if DEBUG
        if (!OperatingSystem.IsWindows()) return true;
#endif
        return OperatingSystem.IsWindows() && await AskOnWindowsAsync(session, user, label, device);
    }

    [SupportedOSPlatform("windows")]
    private async Task<bool> AskOnWindowsAsync(uint session, string user, string label, string device)
    {
        if (await ToolAsync(AskToolWait) is { } tool && HasWindows())
        {
            try
            {
                var question = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { user, label, device }));
                const uint yes = 10, no = 11;
                var answer = await Task.Run(() => RunInSession(session, tool, "ask " + question, AskTime));
                if (answer is yes or no) return answer == yes;
                logger.LogInformation("Eigenes Fenster für die Rückfrage nicht möglich ({Code})", answer);
            }
            catch (System.ComponentModel.Win32Exception ex) { logger.LogInformation("Eigenes Fenster für die Rückfrage nicht möglich: {Message}", ex.Message); }
        }
        var text = $"„{user}“ möchte von diesem PC aus eine Verbindung aufbauen:\n\n{label} – {device}\n\n"
                   + "Erlaube das nur, wenn du gerade selbst in Bastion darauf geklickt hast.\n\n"
                   + $"Danach darf „{user}“ von hier aus SSH, RDP und VPN öffnen, ohne dass dieser PC noch einmal fragt.";
        return await Task.Run(() => AskWindows(session, text));
    }

    [SupportedOSPlatform("windows")]
    private static bool AskWindows(uint session, string text)
    {
        const string title = "Bastion";
        const int yesNo = 0x4, question = 0x20, defaultNo = 0x100, yes = 6;
        return Native.WTSSendMessage(IntPtr.Zero, session, title, title.Length * 2, text, text.Length * 2,
            yesNo | question | defaultNo | Native.MB_SETFOREGROUND | Native.MB_TOPMOST, (int)AskTime.TotalSeconds, out var answer, true) && answer == yes;
    }

    private static void StartForUser(uint session, string tool, params string[] args)
    {
        if (OperatingSystem.IsWindows()) RunInSession(session, tool, string.Join(' ', args), null);
        else Process.Start(new ProcessStartInfo(tool, args) { UseShellExecute = false })?.Dispose();
    }

    /// <summary>Läuft mit den Rechten des Benutzers, nicht als SYSTEM. Mit <paramref name="wait"/> kommt der Rückgabewert, sonst null.</summary>
    [SupportedOSPlatform("windows")]
    private static uint? RunInSession(uint session, string tool, string args, TimeSpan? wait)
    {
        if (!WTSQueryUserToken(session, out var token)) throw new System.ComponentModel.Win32Exception();
        var environment = IntPtr.Zero;
        try
        {
            if (!CreateEnvironmentBlock(out environment, token, false)) environment = IntPtr.Zero;
            const int unicodeEnvironment = 0x400;
            var startup = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            if (!Native.CreateProcessAsUser(token, tool, $"\"{tool}\" {args}", IntPtr.Zero, IntPtr.Zero, false, unicodeEnvironment, environment, Path.GetDirectoryName(tool), ref startup, out var info))
                throw new System.ComponentModel.Win32Exception();
            Native.CloseHandle(info.hThread);
            try
            {
                if (wait is not { } time) return null;
                if (WaitForSingleObject(info.hProcess, (uint)time.TotalMilliseconds) == 0 && GetExitCodeProcess(info.hProcess, out var code)) return code;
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
