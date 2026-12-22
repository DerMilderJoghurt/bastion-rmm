using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Remote.Windows;
using Bastion.Agent.Services;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Channels;

/// <summary>Wer diesen PC als eigenen nutzen darf: der Bastion-Benutzer und das Windows-Konto, das zugestimmt hat.</summary>
public sealed record OwnComputerLink(string UserId, string UserName, string Account);

/// <summary>
/// Dieser Rechner als PC eines Technikers (ab 0.48.0): Der Agent baut SSH, RDP und VPN zu anderen Geräten selbst auf und
/// startet dafür „Bastion Connect“ als Zusatzprogramm. Das geht erst, wenn jemand hier am Bildschirm zugestimmt hat. Die
/// Zustimmung liegt auf diesem Rechner, der Server allein kann sie nicht erteilen. Endet der Agent, schließt sich die
/// Eingabe des Programms: Es beendet das VPN und die virtuelle Netzwerkkarte verschwindet.
/// </summary>
public sealed class OwnComputer(IOptions<AgentOptions> options, AgentStateStore stateStore, IHostApplicationLifetime lifetime, ILogger<OwnComputer> logger)
{
    public const int MaxLinks = 20;
    private static readonly TimeSpan AskTime = TimeSpan.FromSeconds(38), ToolWait = TimeSpan.FromSeconds(35);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _vpn;

    private string LinksFile => Path.Combine(options.Value.DataDirectory, "own-computer.json");

    public async Task<AgentActionResult> LinkAsync(IReadOnlyDictionary<string, string> args)
    {
        var (userId, userName, code) = (Arg(args, "userId"), Arg(args, "userName"), Arg(args, "code"));
        if (!Guid.TryParse(userId, out _) || code.Length != 4 || !code.All(char.IsAsciiDigit)) return new(false, "Ungültiger Auftrag.");
        if (ActiveSession(null) is not { } session) return new(false, "An diesem PC ist gerade niemand angemeldet.");
        var text = $"„{Printable(userName)}“ möchte diesen PC in Bastion als eigenen PC verknüpfen.\n\n"
                   + "Danach kann Bastion von hier aus SSH, RDP und VPN zu anderen Geräten öffnen.\n\n"
                   + $"Code: {code}\n\nStimme nur zu, wenn du das gerade selbst in Bastion angefordert hast und dort derselbe Code steht.";
        if (!await Task.Run(() => Ask(session.Id, text))) return new(false, "Am PC wurde nicht zugestimmt.");
        var links = Load().Where(l => l.UserId != userId).Append(new OwnComputerLink(userId, userName, session.User)).TakeLast(MaxLinks).ToList();
        Save(links);
        logger.LogInformation("PC mit Bastion-Benutzer {User} verknüpft, bestätigt von {Account}", userName, session.User);
        return new(true, "Der PC ist verknüpft.", session.User);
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
        if (mode is "device" or "network") await StartVpnAsync(tool, order);
        else StartForUser(session.Id, tool, Convert.ToBase64String(order));
        return new(true, "Verbindung wird aufgebaut.");
    }

    private async Task StartVpnAsync(string tool, byte[] order)
    {
        await _gate.WaitAsync();
        try
        {
            await StopCurrentAsync(); // es gibt immer nur ein VPN
            var psi = new ProcessStartInfo(tool, "agent") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
            _vpn = Process.Start(psi) ?? throw new InvalidOperationException("Bastion Connect ließ sich nicht starten.");
            await _vpn.StandardInput.BaseStream.WriteAsync(order);
            await _vpn.StandardInput.BaseStream.FlushAsync();
        }
        finally { _gate.Release(); }
    }

    private async Task StopCurrentAsync()
    {
        if (_vpn is not { } running) return;
        _vpn = null;
        try
        {
            running.StandardInput.Close(); // Zeichen zum Aufräumen
            await running.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException) { running.Kill(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        running.Dispose();
    }

    /// <summary>Direkt nach dem Verknüpfen lädt der Agent das Programm erst noch herunter.</summary>
    private async Task<string?> ToolAsync()
    {
        var until = DateTime.UtcNow + ToolWait;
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

    /// <summary>Sitzung, in der gerade jemand arbeitet, bevorzugt die am Bildschirm; mit Konto nur dessen Sitzung.</summary>
    private static Session? ActiveSession(string? account)
    {
#if DEBUG
        if (!OperatingSystem.IsWindows()) return new(0, "test"); // Ablauf ohne Windows ausprobieren, nicht in ausgelieferten Paketen
#endif
        if (!OperatingSystem.IsWindows()) return null;
        return WindowsSessions.List().Where(s => s.State == "Aktiv" && s.User.Length > 0 && (account is null || string.Equals(s.User, account, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.Console).Select(s => new Session(s.Id, s.User)).FirstOrDefault();
    }

    private static bool Ask(uint session, string text)
    {
#if DEBUG
        if (!OperatingSystem.IsWindows()) return true;
#endif
        if (!OperatingSystem.IsWindows()) return false;
        const string title = "Bastion";
        const int yesNo = 0x4, question = 0x20, defaultNo = 0x100, yes = 6;
        return Native.WTSSendMessage(IntPtr.Zero, session, title, title.Length * 2, text, text.Length * 2,
            yesNo | question | defaultNo | Native.MB_SETFOREGROUND | Native.MB_TOPMOST, (int)AskTime.TotalSeconds, out var answer, true) && answer == yes;
    }

    private static void StartForUser(uint session, string tool, string order)
    {
        if (OperatingSystem.IsWindows()) StartInSession(session, tool, order);
        else Process.Start(new ProcessStartInfo(tool) { ArgumentList = { "direct", order }, UseShellExecute = false })?.Dispose();
    }

    /// <summary>SSH und RDP laufen mit den Rechten des Benutzers, nicht als SYSTEM.</summary>
    [SupportedOSPlatform("windows")]
    private static void StartInSession(uint session, string tool, string order)
    {
        if (!WTSQueryUserToken(session, out var token)) throw new System.ComponentModel.Win32Exception();
        var environment = IntPtr.Zero;
        try
        {
            if (!CreateEnvironmentBlock(out environment, token, false)) environment = IntPtr.Zero;
            const int unicodeEnvironment = 0x400;
            var startup = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            if (!Native.CreateProcessAsUser(token, tool, $"\"{tool}\" direct {order}", IntPtr.Zero, IntPtr.Zero, false, unicodeEnvironment, environment, Path.GetDirectoryName(tool), ref startup, out var info))
                throw new System.ComponentModel.Win32Exception();
            Native.CloseHandle(info.hThread);
            Native.CloseHandle(info.hProcess);
        }
        finally
        {
            if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
            Native.CloseHandle(token);
        }
    }

    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool DestroyEnvironmentBlock(IntPtr environment);
}
