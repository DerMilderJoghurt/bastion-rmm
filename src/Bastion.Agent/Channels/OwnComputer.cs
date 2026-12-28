using System.Collections.Concurrent;
using System.Diagnostics;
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
    /// <summary>Ab dieser Version reicht Bastion Connect Tastenkombinationen an die Fernwartung durch.</summary>
    private static readonly Version KeysVersion = new(1, 4, 0);
    /// <summary>Ab dieser Version kennt das Fenster die Frage „Soll das ein Computer von … werden?“ und eine eigene Dauer.</summary>
    private static readonly Version OwnVersion = new(1, 21, 0);
    /// <summary>So lange nach der Installation versucht der Agent noch, sich einzutragen, siehe <see cref="ClaimAsync"/>.</summary>
    internal static readonly TimeSpan ClaimTime = TimeSpan.FromHours(24);
    private static readonly TimeSpan ClaimInterval = TimeSpan.FromSeconds(15);
    private const int MinSeconds = 15, MaxSeconds = 120;

    private readonly ConcurrentDictionary<int, Process> _vpns = new();

    private string LinksFile => Path.Combine(options.Value.DataDirectory, "own-computer.json");

    /// <summary>Offene Verbindung zum Server, darüber fragt der Agent nach, was ein Link bedeutet.</summary>
    public HubConnection? Server { get; set; }

    private int _asking;

    /// <summary>
    /// Ein Link aus dem Menü „VPN“ ging in dieser Sitzung auf, hier sitzt also der Techniker (ab 0.50.0). Beim ersten Mal
    /// fragt der Agent am Bildschirm nach: Ein untergeschobener Link soll niemanden in ein fremdes Netz bringen.
    /// </summary>
    public async Task OpenLinkAsync(string link, UserSession session)
    {
        if (ConnectLink.KeysCodeOf(link) is { } code) { await OpenKeysAsync(link, code, session); return; }
        if (ConnectLink.TicketOf(link) is not { } ticket) return;
        if (Server is not { State: HubConnectionState.Connected } server) { await HandOverAsync(link, session); return; }
        if (Interlocked.Exchange(ref _asking, 1) != 0) return; // eine Rückfrage nach der anderen
        try
        {
            if (await server.InvokeAsync<ConnectLinkInfo?>(nameof(IAgentHubServer.ConnectLinkOpened), ticket) is not { } info)
            {
                if (!await HandOverAsync(link, session)) logger.LogInformation("Bastion-Link abgelehnt: abgelaufen oder nicht von diesem Server");
                return;
            }
            Task Answer(string? account, string? error) => server.InvokeAsync(nameof(IAgentHubServer.ConnectLinkAnswered), ticket, account, error);
            if (session.Account is not { Length: > 0 } account)
            {
                await Answer(null, "Das Windows-Konto an diesem PC ließ sich nicht feststellen.");
                return;
            }
            var own = info.Mode == ConnectLinkInfo.Own;
            if (!Load().Any(l => l.UserId == info.UserId && string.Equals(l.Account, account, StringComparison.OrdinalIgnoreCase)))
            {
                logger.LogInformation("Rückfrage am Bildschirm für {User}: {What}", info.UserName, own ? "eigener Computer" : info.Label);
                if (!await (own ? AskOwnAsync(session, info.UserName, account, AskTime) : AskAsync(session, Printable(info.UserName), Printable(info.Label), Printable(info.Device))))
                {
                    logger.LogInformation("{Account} hat {User} nicht zugestimmt oder nicht geantwortet", account, info.UserName);
                    await Answer(null, own ? "Am Computer wurde nicht zugestimmt." : "An deinem PC wurde nicht zugestimmt.");
                    return;
                }
                Remember(info.UserId, info.UserName, account);
            }
            await Answer(account, null); // der Server bietet darauf das Zusatzprogramm an
            if (own) return; // nur eintragen, nichts aufbauen
            var result = await OpenAsync(new Dictionary<string, string> { ["userId"] = info.UserId, ["mode"] = info.Mode, ["ticket"] = ticket }, session);
            if (!result.Ok) await Answer(null, result.Message);
        }
        catch (Exception ex) { logger.LogWarning("Bastion-Link nicht ausgeführt: {Message}", ex.Message); }
        finally { Volatile.Write(ref _asking, 0); }
    }

    /// <summary>
    /// Tastenkombinationen für die Fernwartung im Browser (ab 0.59.0). Eine Rückfrage braucht es nicht: Es entsteht keine
    /// Verbindung, und das Programm berührt die Tastatur nur, während das Fenster der Fernwartung sie hat.
    /// </summary>
    private async Task OpenKeysAsync(string link, string code, UserSession session)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var own = string.Equals(ConnectLink.ServerOf(link), stateStore.Load()?.ServerUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            if (!own && await HandOverAsync(link, session)) return;
            if (!IsAtLeast(AgentToolPaths.CurrentVersion("connect"), KeysVersion) && Server is { State: HubConnectionState.Connected } server)
                await server.InvokeAsync(nameof(IAgentHubServer.ConnectProgramWanted));
            for (var until = DateTime.UtcNow + ToolWait; !IsAtLeast(AgentToolPaths.CurrentVersion("connect"), KeysVersion);)
            {
                if (DateTime.UtcNow >= until) { await HandOverAsync(link, session); return; }
                await Task.Delay(500, lifetime.ApplicationStopping);
            }
            if (AgentToolPaths.Find("connect", ProgramFile) is { } tool) await session.RunAsync(tool, ["keys", code], null);
        }
        catch (Exception ex) { logger.LogWarning("Tastenkombinationen für die Fernwartung nicht möglich: {Message}", ex.Message); }
    }

    /// <summary>
    /// Der Agent nimmt alle Bastion-Links an, damit es nur ein Symbol gibt (ab 0.53.0). Gehört einer zu einem anderen Bastion
    /// oder ist der Server nicht erreichbar, übernimmt das zusätzlich installierte „Bastion Connect“.
    /// </summary>
    private static async Task<bool> HandOverAsync(string link, UserSession session)
    {
        if (!OperatingSystem.IsWindows() || LinkHandler.InstalledConnect() is not { } program || link.Any(c => c is '"' or '\\' || c <= ' ' || c > '~')) return false;
        await session.RunAsync(program, ["open", $"\"{link}\""], null);
        return true;
    }

    private void Remember(string userId, string userName, string account)
    {
        Save(Load().Where(l => l.UserId != userId).Append(new OwnComputerLink(userId, userName, account)).TakeLast(MaxLinks).ToList());
        logger.LogInformation("PC mit Bastion-Benutzer {User} verknüpft, bestätigt von {Account}", userName, account);
    }

    /// <summary>
    /// Jemand hat dieses Gerät in Bastion als eigenen Computer ausgesucht (ab 0.104.0). Ob es das wird, entscheidet, wer hier gerade angemeldet ist. Ohne Antwort bleibt es
    /// beim Nein. <see cref="AgentActionResult.Output"/> nennt das Konto, das zugestimmt hat.
    /// </summary>
    public async Task<AgentActionResult> LinkAsync(IReadOnlyDictionary<string, string> args)
    {
        var (userId, userName) = (Arg(args, "userId"), Arg(args, "userName"));
        if (!Guid.TryParse(userId, out _) || string.IsNullOrWhiteSpace(userName)) return new(false, "Ungültiger Auftrag.");
        if (!OperatingSystem.IsWindows()) return new(false, "Dieser Agent kann hier nicht nachfragen.");
        var until = DateTime.UtcNow + SecondsOf(Arg(args, "seconds"));
        if (Interlocked.Exchange(ref _asking, 1) != 0) return new(false, "An diesem Gerät steht gerade schon eine Rückfrage.");
        try
        {
            if (AtScreen() is not { } session || session.Account is not { Length: > 0 } account) return new(false, "Am Gerät ist gerade niemand angemeldet.");
            logger.LogInformation("Rückfrage am Bildschirm: {User} möchte dieses Gerät als eigenen Computer, gefragt wird {Account}", userName, account);
            if (!await AskOwnAsync(session, userName, account, until - DateTime.UtcNow))
            {
                logger.LogInformation("{Account} hat {User} nicht zugestimmt oder nicht geantwortet", account, userName);
                return new(false, "Am Gerät wurde nicht zugestimmt.");
            }
            Remember(userId, userName, account);
            return new(true, "Das ist jetzt ein Computer dieses Benutzers.", account);
        }
        finally { Volatile.Write(ref _asking, 0); }
    }

    internal static TimeSpan SecondsOf(string text)
        => TimeSpan.FromSeconds(int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var s) ? Math.Clamp(s, MinSeconds, MaxSeconds) : 60);

    /// <summary>Wer gerade am Gerät arbeitet, bevorzugt vor dem Bildschirm und nicht per Remotedesktop.</summary>
    [SupportedOSPlatform("windows")]
    private static WindowsUserSession? AtScreen()
        => WindowsSessions.List().Where(s => s.State == "Aktiv" && s.User.Length > 0).OrderByDescending(s => s.Console).Select(s => new WindowsUserSession(s.Id)).FirstOrDefault();

    // ---- Bei der Installation hieß es „Das ist mein Computer“ ----
    private string ClaimFile => Path.Combine(options.Value.DataDirectory, "own-claim.json");

    private sealed record PendingClaim(DateTimeOffset UntilUtc);

    /// <summary>Nach der ersten Registrierung: Sobald jemand am Bildschirm angemeldet ist, trägt sich das Gerät ein.</summary>
    public void Registered()
    {
        if (!options.Value.OwnComputer) return;
        File.WriteAllText(ClaimFile, JsonSerializer.Serialize(new PendingClaim(DateTimeOffset.UtcNow + ClaimTime)));
        logger.LogInformation("Bei der Installation war „Das ist mein Computer“ an, das Gerät trägt sich ein, sobald sich jemand anmeldet");
    }

    internal bool ClaimPending(DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(ClaimFile)) return false;
            if (JsonSerializer.Deserialize<PendingClaim>(File.ReadAllText(ClaimFile)) is { } claim && claim.UntilUtc > now && claim.UntilUtc <= now + ClaimTime) return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { logger.LogWarning("Vormerkung für den eigenen Computer nicht lesbar: {Message}", ex.Message); }
        EndClaim();
        logger.LogInformation("Eintragen als eigener Computer aufgegeben, die Frist nach der Installation ist vorbei");
        return false;
    }

    private void EndClaim()
    {
        try { File.Delete(ClaimFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Vormerkung für den eigenen Computer nicht gelöscht: {Message}", ex.Message); }
    }

    /// <summary>Läuft, solange die Verbindung steht und die Vormerkung gilt. Eine Rückfrage gibt es nicht: Wer den Befehl hier ausgeführt hat, saß am Gerät.</summary>
    public async Task ClaimAsync(HubConnection server, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && OperatingSystem.IsWindows() && ClaimPending(DateTimeOffset.UtcNow))
            {
                if (AtScreen()?.Account is { Length: > 0 } account && await ClaimOnceAsync(account, a => server.InvokeAsync<OwnComputerClaimDto>(nameof(IAgentHubServer.ClaimOwnComputer), a, ct))) return;
                await Task.Delay(ClaimInterval, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { logger.LogWarning("Eintragen als eigener Computer nicht möglich, nächster Versuch mit der nächsten Verbindung: {Message}", ex.Message); }
    }

    /// <returns>true = erledigt, so oder so.</returns>
    internal async Task<bool> ClaimOnceAsync(string account, Func<string, Task<OwnComputerClaimDto>> claim)
    {
        var answer = await claim(account);
        switch (answer.State)
        {
            case OwnComputerClaims.Linked when answer is { UserId: { Length: > 0 } userId, UserName: { } userName }:
                Remember(userId, userName, account);
                break;
            case OwnComputerClaims.Later:
                logger.LogDebug("Eintragen als eigener Computer: Der Server ist noch nicht so weit");
                return false;
            default:
                logger.LogWarning("Dieses Gerät wird kein eigener Computer: {Message}", answer.Message ?? answer.State);
                break;
        }
        EndClaim();
        return true;
    }

    public AgentActionResult Unlink(IReadOnlyDictionary<string, string> args)
    {
        Save(Load().Where(l => l.UserId != Arg(args, "userId")).ToList());
        return new(true, "Die Verknüpfung ist aufgehoben.");
    }

    public async Task<AgentActionResult> OpenAsync(IReadOnlyDictionary<string, string> args, UserSession? from = null)
    {
        var (mode, ticket) = (Arg(args, "mode"), Arg(args, "ticket"));
        if (mode is not ("ssh" or "rdp" or "device" or "network") || ticket.Length != 64 || !ticket.All(char.IsAsciiHexDigitLower)) return new(false, "Ungültiger Auftrag.");
        if (Load().FirstOrDefault(l => l.UserId == Arg(args, "userId")) is not { } link) return new(false, "Dieser PC ist nicht mit deinem Bastion-Benutzer verknüpft.", OwnComputerResults.NotLinked);
        // Nur für das Konto, das zugestimmt hat, und nur solange es hier angemeldet ist.
        var session = from is not null && string.Equals(from.Account, link.Account, StringComparison.OrdinalIgnoreCase) ? from
            : OperatingSystem.IsWindows() ? WindowsUserSession.ActiveOf(link.Account) : null;
        if (session is null) return new(false, $"„{link.Account}“ ist an diesem PC gerade nicht angemeldet.");
        if (await ToolAsync() is not { } tool) return new(false, "Das Zusatzprogramm für diesen PC wird noch geladen. Bitte gleich noch einmal versuchen.");
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        var order = JsonSerializer.SerializeToUtf8Bytes(new
        {
            server = state.ServerUrl.TrimEnd('/'), mode, ticket, thumbprint = ServerCertificateValidator.Normalize(options.Value.ServerCertificateThumbprint).ToLowerInvariant(),
        });
        if (mode is "device" or "network") await StartVpnAsync(tool, order, session);
        else await session.RunAsync(tool, ["direct", Convert.ToBase64String(order)], null);
        return new(true, "Verbindung wird aufgebaut.");
    }

    /// <summary>
    /// Mehrere VPNs laufen nebeneinander, jedes als eigener Prozess (ab 0.51.0). Er endet mit seiner Verbindung: getrennt in
    /// Bastion, am Symbol neben der Uhr oder weil der Agent endet und sich damit die Eingabe schließt.
    /// </summary>
    private async Task StartVpnAsync(string tool, byte[] order, UserSession session)
    {
        var psi = new ProcessStartInfo(tool, "agent") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        var vpn = Bastion.Agent.Actions.VerboseLog.Start(psi) ?? throw new InvalidOperationException("Bastion Connect ließ sich nicht starten.");
        _vpns[vpn.Id] = vpn; // hält die Eingabe offen
        _ = vpn.WaitForExitAsync().ContinueWith(_ => { if (_vpns.TryRemove(vpn.Id, out var ended)) ended.Dispose(); }, TaskScheduler.Default);
        await vpn.StandardInput.BaseStream.WriteAsync(order);
        await vpn.StandardInput.BaseStream.FlushAsync();
        if (!HasWindows()) return;
        try { await session.RunAsync(tool, ["tray"], null); }
        catch (Exception ex) { logger.LogInformation("Symbol neben der Uhr nicht gestartet: {Message}", ex.Message); } // das VPN läuft auch ohne
    }

    private static bool HasWindows() => SupportsWindows(AgentToolPaths.CurrentVersion("connect"));

    /// <summary>Die Version trägt hinten einen Teil der Prüfsumme, z. B. „1.1.0-0a1b2c“.</summary>
    internal static bool SupportsWindows(string? version) => IsAtLeast(version, WindowsVersion);

    internal static bool IsAtLeast(string? version, Version wanted) => Version.TryParse(version?.Split('-')[0], out var v) && v >= wanted;

    internal static string ProgramFile => OperatingSystem.IsWindows() ? "bastion-connect.exe"
        : OperatingSystem.IsMacOS() ? "Bastion Connect.app/Contents/MacOS/bastion-connect" : "bastion-connect";

    /// <summary>Direkt nach dem Verknüpfen lädt der Agent das Programm erst noch herunter.</summary>
    private async Task<string?> ToolAsync(TimeSpan? wait = null)
    {
        var until = DateTime.UtcNow + (wait ?? ToolWait);
        while (true)
        {
            if (AgentToolPaths.Find("connect", ProgramFile) is { } path) return path;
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

    /// <summary>„Soll das ein Computer von … werden?“ Hat Bastion Connect dafür noch kein Fenster, fragt Windows selbst.</summary>
    private async Task<bool> AskOwnAsync(UserSession session, string userName, string account, TimeSpan time)
    {
        var until = DateTime.UtcNow + time;
        var user = Printable(userName);
        for (var tool = DateTime.UtcNow + AskToolWait; DateTime.UtcNow < tool && !IsAtLeast(AgentToolPaths.CurrentVersion("connect"), OwnVersion);) await Task.Delay(500, lifetime.ApplicationStopping);
        TimeSpan Left() => until - DateTime.UtcNow is { TotalSeconds: >= 5 } left ? left : TimeSpan.FromSeconds(5);
        if (IsAtLeast(AgentToolPaths.CurrentVersion("connect"), OwnVersion) && AgentToolPaths.Find("connect", ProgramFile) is { } program)
        {
            var seconds = (int)Left().TotalSeconds;
            if (await AskWindowAsync(session, program, new { user, label = "", device = Environment.MachineName, kind = ConnectLinkInfo.Own, account = Printable(account), seconds }, Left() + TimeSpan.FromSeconds(2)) is { } answer) return answer;
        }
        var text = $"Soll das ein Computer von „{user}“ werden?\n\nComputer: {Environment.MachineName}\nKonto: {Printable(account)}\n\n"
                   + "Stimme nur zu, wenn du gerade selbst in Bastion darauf geklickt hast.\n\n"
                   + $"Danach darf „{user}“ von hier aus SSH, RDP und VPN öffnen, ohne dass der Computer noch einmal fragt.";
        return OperatingSystem.IsWindows() && await AskPlainAsync(session, text, Left());
    }

    /// <returns>null = Das Fenster ging nicht auf.</returns>
    private async Task<bool?> AskWindowAsync(UserSession session, string tool, object question, TimeSpan time)
    {
        try
        {
            const int yes = 10, no = 11;
            var answer = await session.RunAsync(tool, ["ask", Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(question))], time);
            if (answer is yes or no) return answer == yes;
            logger.LogInformation("Eigenes Fenster für die Rückfrage nicht möglich ({Code})", answer);
        }
        catch (System.ComponentModel.Win32Exception ex) { logger.LogInformation("Eigenes Fenster für die Rückfrage nicht möglich: {Message}", ex.Message); }
        return null;
    }

    /// <summary>
    /// Rückfrage im Fenster von Bastion Connect. Fehlt das Programm noch oder ist es älter, fragt Windows selbst. Ohne
    /// Antwort gilt sie als abgelehnt.
    /// </summary>
    private async Task<bool> AskAsync(UserSession session, string user, string label, string device)
    {
        if (await ToolAsync(AskToolWait) is { } tool && HasWindows() && await AskWindowAsync(session, tool, new { user, label, device }, AskTime) is { } answer) return answer;
        var text = $"„{user}“ möchte von diesem PC aus eine Verbindung aufbauen:\n\n{label} – {device}\n\n"
                   + "Erlaube das nur, wenn du gerade selbst in Bastion darauf geklickt hast.\n\n"
                   + $"Danach darf „{user}“ von hier aus SSH, RDP und VPN öffnen, ohne dass dieser PC noch einmal fragt.";
        return OperatingSystem.IsWindows() && await AskPlainAsync(session, text, AskTime);
    }

    [SupportedOSPlatform("windows")]
    private static bool AskWindows(uint session, string text, TimeSpan time)
    {
        const string title = "Bastion";
        const int yesNo = 0x4, question = 0x20, defaultNo = 0x100, yes = 6;
        return Native.WTSSendMessage(IntPtr.Zero, session, title, title.Length * 2, text, text.Length * 2,
            yesNo | question | defaultNo | Native.MB_SETFOREGROUND | Native.MB_TOPMOST, (int)time.TotalSeconds, out var answer, true) && answer == yes;
    }

    [SupportedOSPlatform("windows")]
    private static async Task<bool> AskPlainAsync(UserSession session, string text, TimeSpan time)
        => session is WindowsUserSession windows && await Task.Run(() => AskWindows(windows.Id, text, time));
}
