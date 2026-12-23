using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>
/// Steuern über TR-064 (ab 0.63.0). Angeboten wird nur, was der Router selbst beschreibt: Neustart, Neuverbinden, WLAN und Portfreigaben gehören zum
/// Standard, der Rest sind Erweiterungen der FRITZ!Box.
/// </summary>
internal sealed partial class Tr064Client
{
    /// <summary>Gepackt und als Base64 muss die Sicherung in eine Nachricht an den Server passen (4 MB).</summary>
    private const int MaxBackup = 2 * 1024 * 1024;
    private static readonly TimeSpan AddLimit = TimeSpan.FromSeconds(22);
    private const int AlreadyDisconnecting = 707, NeedsConfirmation = 866;

    [GeneratedRegex("^([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}$")] private static partial Regex MacPattern();

    /// <summary>Aktion in Bastion, Dienst und Aktionen des Routers, die es dafür alle braucht.</summary>
    private static readonly (string Action, string[] Services, string[] Needs)[] Known =
    [
        (Tr064Actions.Reboot, ["DeviceConfig"], ["Reboot"]),
        (Tr064Actions.Reconnect, ["WANPPPConnection", "WANIPConnection"], ["ForceTermination", "RequestConnection"]),
        (Tr064Actions.Wlan, ["WLANConfiguration"], ["SetEnable", "GetInfo"]),
        (Tr064Actions.Wake, ["Hosts"], ["X_AVM-DE_WakeOnLANByMACAddress"]),
        (Tr064Actions.Block, ["X_AVM-DE_HostFilter"], ["DisallowWANAccessByIP"]),
        (Tr064Actions.UpdateSearch, ["UserInterface"], ["X_AVM-DE_CheckUpdate", "GetInfo"]),
        (Tr064Actions.UpdateInstall, ["UserInterface"], ["X_AVM-DE_DoUpdate", "GetInfo"]),
        (Tr064Actions.Backup, ["DeviceConfig"], ["X_AVM-DE_GetConfigFile"]),
        (Tr064Actions.ForwardAdd, ["WANPPPConnection", "WANIPConnection"], ["AddPortMapping"]),
        (Tr064Actions.ForwardRemove, ["WANPPPConnection", "WANIPConnection"], ["DeletePortMapping", "GetGenericPortMappingEntry"]),
        (Tr064Actions.Plug, ["X_AVM-DE_Homeauto"], ["SetSwitch", "GetGenericDeviceInfos"]),
    ];

    // ---- Was geht und wie steht es ----

    private async Task FeaturesAsync(Func<Func<Task>, Task> part, CancellationToken ct)
    {
        // Je Art reicht ein Dienst: Die WLANs eines Routers haben alle dieselben Aktionen.
        var wanted = Known.SelectMany(k => k.Services).Distinct().Select(name => (Name: name, Service: _services.FirstOrDefault(s => s.Is(name)))).Where(s => s.Service is not null).ToList();
        var offered = (await Task.WhenAll(wanted.Select(async s => (s.Name, Actions: await ActionsAsync(s.Service!, ct))))).ToDictionary(s => s.Name, s => s.Actions);
        var can = Known.Where(k => k.Services.Any(s => offered.TryGetValue(s, out var actions) && k.Needs.All(actions.Contains))).Select(k => k.Action).ToList();
        if (can.Count == 0) return;
        var features = new Tr064FeaturesDto(can, OwnForwardsOnly: _services.Any(s => s.Type.Contains("X_AVM-DE", StringComparison.Ordinal)));
        void Set(Func<Tr064FeaturesDto, Tr064FeaturesDto> change) => _found = _found with { Features = features = change(features) };
        Set(f => f);
        if (can.Contains(Tr064Actions.Wlan)) await part(async () => { var list = await WlansAsync(offered["WLANConfiguration"], ct); Set(f => f with { Wlans = list }); });
        if (can.Contains(Tr064Actions.UpdateSearch)) await part(async () => { var update = await UpdateAsync(ct); Set(f => f with { Update = update }); });
        if (can.Contains(Tr064Actions.ForwardRemove)) await part(async () => { var list = await ForwardsAsync(ct); Set(f => f with { Forwards = list }); });
        if (can.Contains(Tr064Actions.Plug)) await part(async () => { var list = await PlugsAsync(ct); Set(f => f with { Plugs = list }); });
    }

    private async Task<HashSet<string>> ActionsAsync(Service service, CancellationToken ct)
    {
        try { return Address(service.Scpd) is { } url && service.Scpd.Length > 0 ? ActionNames(Parse(await _http.GetStringAsync(url, ct))) : []; }
        catch (HttpRequestException) { return []; }
    }

    internal static HashSet<string> ActionNames(XElement? root)
        => root?.Descendants().Where(e => e.Name.LocalName == "action").Select(e => e.Elements().FirstOrDefault(x => x.Name.LocalName == "name")?.Value.Trim() ?? "").ToHashSet() ?? [];

    private async Task<IReadOnlyList<Tr064WlanDto>> WlansAsync(HashSet<string> actions, CancellationToken ct)
    {
        var list = new List<Tr064WlanDto>();
        foreach (var (index, service) in All("WLANConfiguration").Take(MaxWlans).Index())
        {
            if (await CallAsync(service, "GetInfo", ct) is not { } info) continue;
            var more = actions.Contains("X_AVM-DE_GetWLANExtInfo") ? await CallAsync(service, "X_AVM-DE_GetWLANExtInfo", ct) : null;
            list.Add(new(index, Text(info, "NewSSID"), Flag(info, "NewEnable"), Text(more, "NewX_AVM-DE_APType") == "guest",
                Text(info, "NewX_AVM-DE_FrequencyBand") ?? Text(more, "NewX_AVM-DE_FrequencyBand"), Text(info, "NewChannel")));
        }
        return list;
    }

    private async Task<Tr064UpdateDto?> UpdateAsync(CancellationToken ct)
        => await CallAsync("UserInterface", "GetInfo", ct) is { } info ? new(Flag(info, "NewUpgradeAvailable"), Text(info, "NewX_AVM-DE_Version"), Text(info, "NewX_AVM-DE_UpdateState")) : null;

    private async Task<IReadOnlyList<Tr064ForwardDto>> ForwardsAsync(CancellationToken ct)
    {
        var list = new List<Tr064ForwardDto>();
        if ((await WanAsync(ct)).Service is not { } wan) return list;
        for (var i = 0; i < MaxForwards; i++)
        {
            // Hinter dem letzten Eintrag antwortet der Router mit einem Fehler.
            if (await CallAsync(wan, "GetGenericPortMappingEntry", ct, ("NewPortMappingIndex", i.ToString())) is not { } m) break;
            if (Number(m, "NewExternalPort") is { } external && Number(m, "NewInternalPort") is { } inner && external <= ushort.MaxValue && inner <= ushort.MaxValue)
                list.Add(new(Text(m, "NewRemoteHost"), (int)external, Text(m, "NewProtocol") ?? "", (int)inner, Text(m, "NewInternalClient"), Flag(m, "NewEnabled"), Text(m, "NewPortMappingDescription")));
        }
        return list;
    }

    private async Task<IReadOnlyList<Tr064PlugDto>> PlugsAsync(CancellationToken ct)
    {
        var list = new List<Tr064PlugDto>();
        for (var i = 0; i < MaxPlugs; i++)
        {
            if (await CallAsync("X_AVM-DE_Homeauto", "GetGenericDeviceInfos", ct, ("NewIndex", i.ToString())) is not { } d) break;
            if (Text(d, "NewSwitchIsEnabled") != "ENABLED" || Text(d, "NewAIN") is not { } id) continue;
            list.Add(new(id, Text(d, "NewDeviceName"), Text(d, "NewPresent") == "CONNECTED", Text(d, "NewSwitchState") switch { "ON" => true, "OFF" => false, _ => null },
                Text(d, "NewMultimeterIsEnabled") == "ENABLED" && Text(d, "NewMultimeterIsValid") == "VALID" ? Number(d, "NewMultimeterPower") / 100.0 : null));
        }
        return list;
    }

    // ---- Steuern ----

    public static async Task<Tr064Answer> ControlAsync(IPAddress ip, Tr064Command command, ILogger logger, CancellationToken ct, int port = Port)
    {
        if (string.IsNullOrEmpty(command.Access.Password)) return Failed("Zum Steuern braucht Bastion Benutzer und Kennwort des Routers. Trag sie unter „Bearbeiten“ ein.");
        try
        {
            var (router, error) = await FindAsync(ip, port, ct);
            if (router is null) return Failed(error!);
            int? secure;
            using (var plain = new Tr064Client(router, new(null, null))) secure = (int?)Number(await plain.CallAsync("DeviceInfo:1", "GetSecurityPort", ct), "NewSecurityPort") is > 0 and <= 65535 and { } p ? p : null;
            var client = new Tr064Client(router, command.Access, secure) { _token = command.Token };
            // Das Neuverbinden läuft nach der Antwort weiter und schließt den Client dann selbst.
            var keep = false;
            try
            {
                if (command.Step == Tr064Actions.Cancel) { await client.CallAsync("X_AVM-DE_Auth", "SetConfig", ct, ("NewAction", "stop")); return new(Tr064Answer.Done, "Abgebrochen."); }
                if (command.Step == Tr064Actions.Confirm && await client.ConfirmedAsync(ct) is { } wait) return wait;
                try
                {
                    var answer = await client.ExecuteAsync(command, logger, ct);
                    keep = command.Action == Tr064Actions.Reconnect && answer.State == Tr064Answer.Done;
                    return answer;
                }
                catch (Tr064Failure ex) when (ex.Code == NeedsConfirmation && command.Token is null) { return await client.AskAsync(ct); }
            }
            finally { if (!keep) client.Dispose(); }
        }
        catch (UnauthorizedAccessException) { return Failed("Der Router lehnt die Anmeldung ab. Stimmen Benutzer und Kennwort, und darf der Benutzer die Einstellungen ändern?"); }
        catch (Tr064Failure ex) { return Failed(Explain(ex.Code)); }
        catch (HttpRequestException) { return Failed("Der Router hat die Verbindung abgebrochen. Ob die Aktion noch ausgeführt wurde, zeigt „Jetzt aktualisieren“."); }
        catch (OperationCanceledException) { return Failed("Der Router antwortet zu langsam. Ob die Aktion noch ausgeführt wurde, zeigt „Jetzt aktualisieren“."); }
    }

    private static Tr064Answer Failed(string message) => new(Tr064Answer.Failed, message);
    private static Tr064Answer Done(string message) => new(Tr064Answer.Done, message);

    internal static string Explain(int code) => code switch
    {
        401 or 602 => "Das kann dieser Router nicht.",
        402 or 600 or 601 => "Der Router nimmt diese Angaben nicht an.",
        606 => "Dem Benutzer fehlt am Router das Recht dafür.",
        501 => "Der Router konnte die Aktion nicht ausführen. In seiner jetzigen Betriebsart geht sie vielleicht nicht.",
        713 or 714 => "Den Eintrag gibt es am Router nicht mehr. „Jetzt aktualisieren“ holt den neuen Stand.",
        718 => "Der Port ist schon für ein anderes Gerät freigegeben.",
        729 => "Der Router lehnt die Freigabe ab, weil sie sich mit einer anderen überschneidet.",
        820 => "Der Router meldet einen internen Fehler.",
        NeedsConfirmation => "Der Router verlangt weiter eine Bestätigung. Bitte versuch es noch einmal.",
        867 => "Der Router sperrt Bestätigungen nach zu vielen Versuchen, das kann bis zu 60 Minuten dauern.",
        868 => "Am Router läuft gerade eine andere Bestätigung. Versuch es in zwei Minuten noch einmal.",
        880 => "Für dieses Gerät lässt der Router das nicht zu.",
        0 => "Die Antwort des Routers war nicht lesbar.",
        _ => $"Der Router hat die Aktion abgelehnt (Fehler {code}).",
    };

    // ---- Bestätigung an der FRITZ!Box ----

    private async Task<Tr064Answer> AskAsync(CancellationToken ct)
    {
        var service = _services.FirstOrDefault(s => s.Is("X_AVM-DE_Auth"));
        if (service is null) return Failed(Explain(NeedsConfirmation));
        var reply = await InvokeAsync(service, "SetConfig", ct, ("NewAction", "start"));
        if (Text(reply, "NewToken") is not { } token) return Failed(StateError(Text(reply, "NewState")));
        var methods = (reply.GetValueOrDefault("NewMethods") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return new(Tr064Answer.Confirm, "Der Router verlangt eine Bestätigung vor Ort.", token, methods.Length > 0 ? methods : ["button"]);
    }

    /// <returns>null = bestätigt.</returns>
    private async Task<Tr064Answer?> ConfirmedAsync(CancellationToken ct)
    {
        var service = _services.FirstOrDefault(s => s.Is("X_AVM-DE_Auth"));
        if (service is null || _token is null) return Failed(Explain(NeedsConfirmation));
        var state = Text(await InvokeAsync(service, "GetState", ct), "NewState");
        return state switch { "authenticated" => null, "waitingforauth" => new(Tr064Answer.Waiting, "Wartet auf die Bestätigung."), _ => Failed(StateError(state)) };
    }

    private static string StateError(string? state) => state switch
    {
        "anotherauthprocess" => Explain(868),
        "blocked" => Explain(867),
        "stopped" => "Die Bestätigung ist abgelaufen oder wurde abgebrochen.",
        _ => "Die Bestätigung am Router ist fehlgeschlagen.",
    };

    // ---- Die einzelnen Aktionen ----

    private Service Need(string name) => _services.FirstOrDefault(s => s.Is(name)) ?? throw new Tr064Failure(401);

    private async Task<Tr064Answer> ExecuteAsync(Tr064Command command, ILogger logger, CancellationToken ct)
    {
        string Arg(string name) => command.Args.GetValueOrDefault(name) ?? "";
        var on = Arg("on") == "1";
        int PortOf(string name) => int.TryParse(Arg(name), out var p) && p is > 0 and <= 65535 ? p : throw new Tr064Failure(402);
        int Count() => Arg("count") is "" or "1" ? 1 : int.TryParse(Arg("count"), out var n) && n is > 1 and <= Tr064Actions.MaxRange ? n : throw new Tr064Failure(402);
        var protocol = Arg("protocol") is "UDP" ? "UDP" : "TCP";
        switch (command.Action)
        {
            case Tr064Actions.Reboot:
                await InvokeAsync(Need("DeviceConfig"), "Reboot", ct);
                return Done("Der Router startet neu. Das dauert einige Minuten, so lange ist das Netz dort ohne Internet.");

            case Tr064Actions.Reconnect:
                var (line, _) = await WanAsync(ct);
                if (line is null) return Failed("Der Router meldet keine Internetverbindung, die sich neu aufbauen lässt.");
                _ = ReconnectAsync(line, logger);
                return Done("Die Internetverbindung wird gleich getrennt und neu aufgebaut.");

            case Tr064Actions.Wlan:
                var wlan = int.TryParse(Arg("index"), out var index) && index is >= 0 and < MaxWlans ? All("WLANConfiguration").ElementAtOrDefault(index) : null;
                if (wlan is null) throw new Tr064Failure(714);
                // Sonst käme niemand mehr heran, um es wieder einzuschalten. Das Gastnetz ist davon nicht betroffen.
                if (!on && OnWlan(LocalAddress(_base)) && Text(await CallAsync(wlan, "X_AVM-DE_GetWLANExtInfo", ct), "NewX_AVM-DE_APType") != "guest")
                    return Failed("Das überwachende Gerät ist selbst über WLAN verbunden. Schaltest du es aus, erreicht Bastion den Router nicht mehr.");
                await InvokeAsync(wlan, "SetEnable", ct, ("NewEnable", on ? "1" : "0"));
                return Done(on ? "Das WLAN ist eingeschaltet." : "Das WLAN ist ausgeschaltet.");

            case Tr064Actions.Wake:
                if (!MacPattern().IsMatch(Arg("mac"))) throw new Tr064Failure(402);
                await InvokeAsync(Need("Hosts"), "X_AVM-DE_WakeOnLANByMACAddress", ct, ("NewMACAddress", Arg("mac").ToUpperInvariant()));
                return Done("Das Wecksignal ist gesendet.");

            case Tr064Actions.Block:
                if (!IPAddress.TryParse(Arg("ip"), out var target) || target.AddressFamily != AddressFamily.InterNetwork) throw new Tr064Failure(402);
                if (on && IsOwn(target)) return Failed("Das ist das überwachende Gerät. Ohne Internet verliert Bastion die Verbindung und könnte die Sperre nicht mehr aufheben.");
                await InvokeAsync(Need("X_AVM-DE_HostFilter"), "DisallowWANAccessByIP", ct, ("NewIPv4Address", target.ToString()), ("NewDisallow", on ? "1" : "0"));
                return Done(on ? "Das Internet ist für das Gerät gesperrt." : "Das Internet ist für das Gerät wieder frei.");

            case Tr064Actions.UpdateSearch:
                await InvokeAsync(Need("UserInterface"), "X_AVM-DE_CheckUpdate", ct);
                for (var i = 0; i < 10; i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    if (await UpdateAsync(ct) is not { } update || update.State == "Started") continue;
                    return update.State == "Error" ? Failed("Der Router konnte nicht nach Updates suchen.") : Done(update.Available ? "Ein Update ist verfügbar." : "Die Software ist aktuell.");
                }
                return Done("Der Router sucht noch. „Jetzt aktualisieren“ zeigt später das Ergebnis.");

            case Tr064Actions.UpdateInstall:
                if (await UpdateAsync(ct) is not { Available: true }) return Failed("Der Router kennt kein neues Update. Such zuerst danach.");
                var started = await InvokeAsync(Need("UserInterface"), "X_AVM-DE_DoUpdate", ct);
                return Text(started, "NewX_AVM-DE_UpdateState") == "Error" ? Failed("Der Router konnte das Update nicht starten.") : Done("Das Update läuft. Der Router startet dabei neu, das kann zehn Minuten dauern.");

            case Tr064Actions.Backup:
                return await BackupAsync(Arg("password"), ct);

            case Tr064Actions.ForwardAdd:
                var client = Arg("client");
                if (client.Length == 0) client = LocalAddress(_base)?.ToString() ?? "";
                if (!IPAddress.TryParse(client, out var inside) || inside.AddressFamily != AddressFamily.InterNetwork) throw new Tr064Failure(402);
                return await AddForwardsAsync(await LineAsync(ct), PortOf("external"), PortOf("internal"), Count(), protocol, inside.ToString(), Clip(Arg("description")) ?? "Bastion", ct);

            case Tr064Actions.ForwardRemove:
                return await RemoveForwardsAsync(await LineAsync(ct), Arg("remote"), PortOf("external"), Count(), protocol, ct);

            case Tr064Actions.Plug:
                await InvokeAsync(Need("X_AVM-DE_Homeauto"), "SetSwitch", ct, ("NewAIN", Arg("id")), ("NewSwitchState", on ? "ON" : "OFF"));
                return Done(on ? "Die Steckdose ist eingeschaltet." : "Die Steckdose ist ausgeschaltet.");

            default: return Failed("Diese Aktion kennt der Agent nicht. Ist er aktuell?");
        }
    }

    /// <summary>Alle Ports oder keiner: Geht es mittendrin nicht weiter, verschwinden die schon eingetragenen wieder.</summary>
    private async Task<Tr064Answer> AddForwardsAsync(Service line, int external, int inside, int count, string protocol, string client, string description, CancellationToken ct)
    {
        if (external + count - 1 > ushort.MaxValue || inside + count - 1 > ushort.MaxValue) throw new Tr064Failure(402);
        // Der Rest der Zeit reicht dann noch zum Aufräumen.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AddLimit);
        var added = 0;
        string reason;
        try
        {
            for (; added < count; added++)
                await InvokeAsync(line, "AddPortMapping", limit.Token, ("NewRemoteHost", ""), ("NewExternalPort", (external + added).ToString()), ("NewProtocol", protocol),
                    ("NewInternalPort", (inside + added).ToString()), ("NewInternalClient", client), ("NewEnabled", "1"), ("NewPortMappingDescription", description), ("NewLeaseDuration", "0"));
            // Nachsehen, ob der Router wirklich dieses Ziel eingetragen hat und nicht das Gerät, das ihn gefragt hat.
            var entry = await CallAsync(line, "GetSpecificPortMappingEntry", limit.Token, ("NewRemoteHost", ""), ("NewExternalPort", external.ToString()), ("NewProtocol", protocol));
            if (Text(entry, "NewInternalClient") is not { } actual || actual == client) return Done(count == 1 ? "Die Portfreigabe ist eingetragen." : $"{count} Portfreigaben sind eingetragen.");
            reason = $"Der Router hat als Ziel {actual} statt {client} eingetragen.";
        }
        catch (Tr064Failure) when (added == 0) { throw; }
        catch (UnauthorizedAccessException) when (added == 0) { throw; }
        catch (Tr064Failure ex) { reason = $"Port {external + added}: {Explain(ex.Code)}"; }
        catch (UnauthorizedAccessException) { reason = $"Port {external + added}: Der Router lehnt die Anmeldung ab."; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { reason = $"Port {external + added}: Der Router antwortet nicht oder zu langsam."; added++; }
        var left = await RemoveAsync(line, "", external, Math.Min(added, count), protocol, ct);
        return Failed(left == 0 ? $"{reason} Es ist nichts freigegeben." : $"{reason} {left} Ports ab {external} sind vielleicht noch freigegeben, bitte in der Liste entfernen.");
    }

    private async Task<Tr064Answer> RemoveForwardsAsync(Service line, string remote, int external, int count, string protocol, CancellationToken ct)
    {
        if (count == 1)
        {
            await InvokeAsync(line, "DeletePortMapping", ct, ("NewRemoteHost", remote), ("NewExternalPort", external.ToString()), ("NewProtocol", protocol));
            return Done("Die Portfreigabe ist entfernt.");
        }
        // Der erste Port meldet, woran es liegt, zum Beispiel an einer fehlenden Bestätigung.
        try { await InvokeAsync(line, "DeletePortMapping", ct, ("NewRemoteHost", remote), ("NewExternalPort", external.ToString()), ("NewProtocol", protocol)); }
        catch (Tr064Failure ex) when (ex.Code is 713 or 714) { }
        var left = await RemoveAsync(line, remote, external + 1, count - 1, protocol, ct);
        return left == 0 ? Done($"{count} Portfreigaben sind entfernt.") : Failed($"{left} von {count} Portfreigaben ließen sich nicht entfernen. „Jetzt aktualisieren“ zeigt, welche.");
    }

    /// <returns>Wie viele vielleicht noch da sind.</returns>
    private async Task<int> RemoveAsync(Service line, string remote, int external, int count, string protocol, CancellationToken ct)
    {
        var left = 0;
        for (var i = 0; i < count; i++)
        {
            try { await InvokeAsync(line, "DeletePortMapping", ct, ("NewRemoteHost", remote), ("NewExternalPort", (external + i).ToString()), ("NewProtocol", protocol)); }
            catch (Tr064Failure ex) when (ex.Code is 713 or 714) { }
            catch (Exception ex) when (ex is Tr064Failure or UnauthorizedAccessException or HttpRequestException) { left++; }
            catch (OperationCanceledException) { return left + count - i; }
        }
        return left;
    }

    private async Task<Service> LineAsync(CancellationToken ct) => (await WanAsync(ct)).Service ?? throw new Tr064Failure(401);

    /// <summary>Erst nach der Antwort trennen: Danach ist auch der Weg zu Bastion kurz weg. Wieder verbinden geht über das lokale Netz.</summary>
    private async Task ReconnectAsync(Service line, ILogger logger)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = limit.Token;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            try { await InvokeAsync(line, "ForceTermination", ct); }
            catch (Tr064Failure ex) when (ex.Code == AlreadyDisconnecting) { }
            // Viele Router wählen sich von selbst wieder ein. Die anderen brauchen den Anstoß, notfalls mehrmals.
            for (var i = 0; i < 8; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                if (Text(await CallAsync(line, "GetInfo", ct), "NewConnectionStatus") == "Connected") return;
                await CallAsync(line, "RequestConnection", ct);
            }
            logger.LogWarning("Der Router hat die Internetverbindung nach dem Trennen nicht wieder aufgebaut");
        }
        catch (Exception ex) { logger.LogWarning(ex, "Neuverbinden des Routers fehlgeschlagen"); }
        finally { Dispose(); }
    }

    private async Task<Tr064Answer> BackupAsync(string password, CancellationToken ct)
    {
        if (password.Length == 0) return Failed("Die Sicherung braucht ein Kennwort.");
        // Kennwort und Datei nie unverschlüsselt durch das Netz.
        if (_control.Scheme != Uri.UriSchemeHttps) return Failed("Der Router bietet keine verschlüsselte Verbindung für die Sicherung an.");
        var reply = await InvokeAsync(Need("DeviceConfig"), "X_AVM-DE_GetConfigFile", ct, ("NewX_AVM-DE_Password", password));
        // Der Router nennt hier oft seinen Namen statt der Adresse. Geholt wird immer nur von dem Gerät, das gefragt wurde.
        if (!Uri.TryCreate(_control, Text(reply, "NewX_AVM-DE_ConfigFileUrl"), out var named)) throw new Tr064Failure(0);
        using var file = await _http.GetAsync(new Uri(_control, named.PathAndQuery), ct);
        if (file.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new UnauthorizedAccessException();
        if (!file.IsSuccessStatusCode) return Failed("Der Router hat die Sicherung nicht herausgegeben.");
        var content = await file.Content.ReadAsByteArrayAsync(ct);
        if (content.Length == 0) return Failed("Die Sicherung des Routers war leer.");
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(content);
        CryptographicOperations.ZeroMemory(content);
        return packed.Length > MaxBackup ? Failed("Die Sicherung ist zu groß.") : new(Tr064Answer.Done, "Die Sicherung ist fertig.", File: Convert.ToBase64String(packed.ToArray()));
    }

    // ---- Eigene Adresse ----

    /// <summary>Adresse, mit der dieses Gerät den Router erreicht.</summary>
    private static IPAddress? LocalAddress(Uri router)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(IPAddress.Parse(router.Host), router.Port);
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException) { return null; }
    }

    private static bool Has(NetworkInterface card, IPAddress ip) => card.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip));
    private static bool IsOwn(IPAddress ip) => NetworkInterface.GetAllNetworkInterfaces().Any(c => Has(c, ip));
    private static bool OnWlan(IPAddress? ip) => ip is not null && NetworkInterface.GetAllNetworkInterfaces().Any(c => c.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && Has(c, ip));
}
