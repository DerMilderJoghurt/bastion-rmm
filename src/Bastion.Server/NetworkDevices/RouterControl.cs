using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>Eingaben von der Geräteseite, je nach Aktion ausgefüllt.</summary>
public sealed class RouterInput
{
    public string? Action { get; set; }
    public int? Index { get; set; }
    public bool On { get; set; }
    public string? Mac { get; set; }
    public string? Ip { get; set; }
    /// <summary>Kennung der Steckdose. Nicht „Id“, so heißt schon das Gerät in der Adresse der Seite.</summary>
    public string? Plug { get; set; }
    public string? Password { get; set; }
    /// <summary>Port außen beim Entfernen, bei einem Bereich der erste.</summary>
    public int? External { get; set; }
    public int? Count { get; set; }
    /// <summary>Ports außen beim Hinzufügen: 443 oder 5000-5010.</summary>
    public string? Ports { get; set; }
    /// <summary>Port am Ziel, bei einem Bereich der erste. Leer = wie außen.</summary>
    public int? Internal { get; set; }
    public string? Protocol { get; set; }
    public string? Client { get; set; }
    public string? Remote { get; set; }
    public string? Description { get; set; }
}

/// <param name="State">Wie <see cref="Tr064Answer.State"/>.</param>
/// <param name="Pending">Bei confirm: Nummer, unter der die Seite nach der Bestätigung weiterfragt.</param>
/// <param name="What">Aktion in Worten für das Protokoll. null = es wurde nichts versucht.</param>
public sealed record RouterResult(string State, string Message, string? What = null, Guid? Pending = null, IReadOnlyList<string>? Methods = null, byte[]? File = null)
{
    public bool Finished => State is Tr064Answer.Done or Tr064Answer.Failed;
}

/// <summary>
/// Steuert Router über TR-064 (ab 0.66.0). Erlaubt ist nur, was der Router bei der letzten Abfrage angeboten hat, und nur mit Geräten, die er dabei
/// genannt hat. Verlangt er eine Bestätigung vor Ort, merkt sich der Server den Auftrag so lange. Der Nachweis dafür geht nie an den Browser.
/// </summary>
public sealed class RouterControl(AgentActionService actions, NetworkDeviceSecrets secrets, NetworkDeviceMonitor monitor, AgentConnectionTracker tracker, IServiceScopeFactory scopes, TimeProvider time)
{
    /// <summary>Welches Recht ein Schritt am Router braucht (ab 0.107.0).</summary>
    public static string RightOf(string? action) => action switch
    {
        Tr064Actions.Wlan or Tr064Actions.Plug => Permissions.RoutersControlWifi,
        Tr064Actions.Wake or Tr064Actions.Block => Permissions.RoutersControlHosts,
        Tr064Actions.ForwardAdd or Tr064Actions.ForwardRemove => Permissions.RoutersControlPorts,
        Tr064Actions.UpdateSearch or Tr064Actions.UpdateInstall => Permissions.RoutersControlUpdate,
        Tr064Actions.Backup => Permissions.RoutersControlBackup,
        _ => Permissions.RoutersControlRestart,
    };

    public const int MinBackupPassword = 8, MaxBackupPassword = 64;
    private const int MaxFile = 8 * 1024 * 1024;
    private static readonly TimeSpan PendingTime = TimeSpan.FromMinutes(5), RefreshWait = TimeSpan.FromSeconds(8);

    private sealed record Waiting(Guid? User, Guid Device, string Host, Guid? Monitor, Route Route, Order Order, string Token, DateTimeOffset Until);
    /// <param name="What">Aktion in Worten.</param>
    /// <param name="Target">Bei Portfreigaben die Adresse des Ziels, null = das überwachende Gerät.</param>
    public sealed record Order(string Action, IReadOnlyDictionary<string, string> Args, string What, string? Target = null);
    /// <summary>Welcher Agent den Auftrag ausführt.</summary>
    /// <param name="Via">null = das überwachende Gerät.</param>
    /// <param name="Hint">Was bei einem Fehler zusätzlich zu sagen ist.</param>
    internal sealed record Route(Guid? Via, string? Name, string? Hint = null);

    private readonly ConcurrentDictionary<Guid, Waiting> _waiting = new();

    /// <summary>Ist dieser Eintrag in der Liste des Routers der Router selbst? Sein eigenes Internet zu sperren ergibt keinen Sinn.</summary>
    public static bool IsSelf(NetworkDeviceEntity device, Tr064HostDto host)
    {
        static string Plain(string? mac) => (mac ?? "").Replace(":", "").Replace("-", "").ToUpperInvariant();
        return host.Ip is not null && (host.Ip == device.Ip || host.Ip == device.Host) || Plain(host.Mac) is { Length: > 0 } mac && mac == Plain(device.Mac);
    }

    /// <summary>Prüft die Eingaben gegen den letzten Stand des Routers.</summary>
    public static (Order? Order, string? Error) Check(RouterInput input, Tr064Dto? router, NetworkDeviceEntity device)
    {
        if (router?.Features is not { } features || !features.Actions.Contains(input.Action ?? "")) return (null, "Das bietet dieser Router nicht an.");
        var action = input.Action!;
        var on = input.On ? "1" : "0";
        (Order?, string?) Ok(string what, params (string Key, string Value)[] args) => (new(action, args.ToDictionary(a => a.Key, a => a.Value), what), null);
        (Order?, string?) No(string error) => (null, error);
        static string Named(string? name, string? other) => $"„{(string.IsNullOrWhiteSpace(name) ? other : name)}“";
        var protocol = input.Protocol == "UDP" ? "UDP" : "TCP";
        switch (action)
        {
            case Tr064Actions.Reboot: return Ok("Neustart");
            case Tr064Actions.Reconnect: return Ok("Internet neu verbinden");
            case Tr064Actions.UpdateSearch: return Ok("Nach Updates suchen");
            case Tr064Actions.UpdateInstall: return features.Update is { Available: true } update ? Ok($"Update installieren{(NetworkDeviceFormat.Firmware(router with { Firmware = update.Version }) is { } version ? $": {version}" : "")}") : No("Der Router kennt kein neues Update. Such zuerst danach.");
            case Tr064Actions.Wlan:
                return features.Wlans?.FirstOrDefault(w => w.Index == input.Index) is { } wlan
                    ? Ok($"{(wlan.Guest ? "Gast-WLAN" : "WLAN")} {Named(wlan.Name, $"Nr. {wlan.Index + 1}")} {(input.On ? "einschalten" : "ausschalten")}", ("index", wlan.Index.ToString()), ("on", on)) : No("Das WLAN gibt es am Router nicht mehr.");
            case Tr064Actions.Wake:
                return router.Hosts?.FirstOrDefault(h => h.Mac is not null && string.Equals(h.Mac, input.Mac, StringComparison.OrdinalIgnoreCase)) is { } sleeper
                    ? Ok($"Gerät wecken: {Named(sleeper.Name, sleeper.Mac)}", ("mac", sleeper.Mac!)) : No("Der Router kennt das Gerät nicht mehr.");
            case Tr064Actions.Block:
                return router.Hosts?.FirstOrDefault(h => h.Ip is not null && h.Ip == input.Ip) is { } host
                    ? input.On && IsSelf(device, host) ? No("Das ist der Router selbst. Sein Internet lässt sich nicht sperren.") : Ok($"Internet {(input.On ? "sperren" : "freigeben")}: {Named(host.Name, host.Ip)}", ("ip", host.Ip!), ("on", on)) : No("Der Router kennt das Gerät nicht mehr.");
            case Tr064Actions.Plug:
                return features.Plugs?.FirstOrDefault(p => p.Id == input.Plug) is { } plug
                    ? Ok($"Steckdose {Named(plug.Name, plug.Id)} {(input.On ? "einschalten" : "ausschalten")}", ("id", plug.Id), ("on", on)) : No("Die Steckdose gibt es am Router nicht mehr.");
            case Tr064Actions.Backup:
                return input.Password is { Length: >= MinBackupPassword and <= MaxBackupPassword } password
                    ? Ok("Einstellungen sichern", ("password", password)) : No($"Das Kennwort muss {MinBackupPassword} bis {MaxBackupPassword} Zeichen haben.");
            case Tr064Actions.ForwardAdd:
                if (PortForwards.Parse(input.Ports) is not var (outer, count)) return No("Bitte einen Port von 1 bis 65535 oder einen Bereich wie 5000-5010 angeben.");
                if (count > Tr064Actions.MaxRange) return No($"Ein Bereich darf höchstens {Tr064Actions.MaxRange} Ports haben, denn der Router bekommt für jeden einen eigenen Eintrag.");
                var inner = input.Internal ?? outer;
                if (inner is < 1 or > 65535 || inner + count - 1 > 65535) return No("Der Port am Ziel muss zwischen 1 und 65535 liegen, bei einem Bereich auch der letzte.");
                var client = input.Client?.Trim() ?? "";
                if (client.Length > 0 && (client = PortForwards.Address(client) ?? "").Length == 0) return No("Bitte als Ziel eine IPv4-Adresse angeben.");
                if (features.Forwards?.Where(f => f.Protocol == protocol && f.ExternalPort >= outer && f.ExternalPort < outer + count).MinBy(f => f.ExternalPort) is { } taken)
                    return No($"{protocol} {taken.ExternalPort} ist schon an {taken.Client} freigegeben. Entferne zuerst diese Freigabe.");
                return (new(action, new Dictionary<string, string>
                {
                    ["external"] = outer.ToString(), ["internal"] = inner.ToString(), ["count"] = count.ToString(), ["protocol"] = protocol, ["client"] = client,
                    ["description"] = Validation.Clean(input.Description, 60),
                }, $"Portfreigabe hinzufügen: {protocol} {PortForwards.Ports(outer, count)} an {(client.Length > 0 ? client : "das überwachende Gerät")}, Port {PortForwards.Ports(inner, count)}", client.Length > 0 ? client : null), null);
            case Tr064Actions.ForwardRemove:
                // Genau die Zeile, die der Benutzer gesehen hat: Hat sich der Bereich inzwischen geändert, soll er noch einmal hinsehen.
                return PortForwards.Group(features.Forwards ?? []).FirstOrDefault(r => r.First.ExternalPort == input.External && r.Count == (input.Count ?? 1) && r.First.Protocol == input.Protocol
                        && (r.First.RemoteHost ?? "") == (input.Remote ?? "")) is { First: var forward } range
                    ? (new(action, new Dictionary<string, string> { ["external"] = forward.ExternalPort.ToString(), ["count"] = range.Count.ToString(), ["protocol"] = forward.Protocol, ["remote"] = forward.RemoteHost ?? "" },
                        $"Portfreigabe entfernen: {forward.Protocol} {range.External} an {forward.Client}, Port {range.Internal}", forward.Client), null)
                    : No("Die Portfreigabe gibt es am Router so nicht mehr. „Jetzt aktualisieren“ holt den neuen Stand.");
            default: return No("Das bietet dieser Router nicht an.");
        }
    }

    public async Task<RouterResult> RunAsync(NetworkDeviceEntity device, RouterInput input, Guid? user, string userName, CancellationToken ct)
    {
        if (!device.Tr064) return new(Tr064Answer.Failed, "TR-064 ist für dieses Gerät ausgeschaltet.");
        var state = NetworkDeviceData.Parse(device.DataJson)?.Tr064;
        var (order, error) = Check(input, state, device);
        if (order is null) return new(Tr064Answer.Failed, error!);
        var (route, blocked) = await RouteAsync(device, order, state!, ct);
        if (route is null) return new(Tr064Answer.Failed, blocked!);
        if (route.Name is not null) order = order with { What = $"{order.What} (über „{route.Name}“)" };
        var answer = await SendAsync(device, route, order, Tr064Actions.Run, null, userName, ct);
        if (answer.State != Tr064Answer.Confirm) return await FinishAsync(device, route, order, answer);
        if (string.IsNullOrEmpty(answer.Token)) return new(Tr064Answer.Failed, "Die Bestätigung am Router ließ sich nicht starten.", order.What);
        var now = time.GetUtcNow();
        foreach (var old in _waiting.Where(w => w.Value.Until < now).ToList()) _waiting.TryRemove(old.Key, out _);
        var id = Guid.NewGuid();
        _waiting[id] = new(user, device.Id, device.Host, device.MonitorId, route, order, answer.Token, now + PendingTime);
        return new(Tr064Answer.Confirm, answer.Message, order.What, id, answer.Methods?.Take(4).ToList());
    }

    /// <summary>Nachsehen, ob am Router bestätigt wurde, und dann ausführen.</summary>
    public async Task<RouterResult> ConfirmAsync(NetworkDeviceEntity device, Guid pending, bool cancel, Guid? user, string userName, CancellationToken ct)
    {
        // Herausnehmen, damit dieselbe Bestätigung nicht zweimal ausgeführt wird.
        if (!_waiting.TryGetValue(pending, out var w) || w.User != user || w.Device != device.Id || !_waiting.TryRemove(pending, out w)) return new(Tr064Answer.Failed, "Der Auftrag ist nicht mehr da. Bitte noch einmal starten.");
        if (w.Host != device.Host || w.Monitor != device.MonitorId || !device.Tr064) return new(Tr064Answer.Failed, "Das Gerät wurde inzwischen geändert. Bitte noch einmal starten.", w.Order.What);
        if (cancel)
        {
            await SendAsync(device, w.Route, w.Order, Tr064Actions.Cancel, w.Token, userName, ct);
            return new(Tr064Answer.Failed, "Abgebrochen.", w.Order.What);
        }
        if (w.Until < time.GetUtcNow()) return new(Tr064Answer.Failed, "Niemand hat am Router bestätigt.", w.Order.What);
        var answer = await SendAsync(device, w.Route, w.Order, Tr064Actions.Confirm, w.Token, userName, ct);
        if (answer.State != Tr064Answer.Waiting) return await FinishAsync(device, w.Route, w.Order, answer);
        _waiting[pending] = w;
        return new(Tr064Answer.Waiting, answer.Message, w.Order.What, pending);
    }

    /// <summary>
    /// Die FRITZ!Box nimmt Portfreigaben nur von dem Gerät an, für das sie gelten. Läuft auf dem Ziel ein Agent desselben Kunden, macht er es,
    /// sonst versucht es das überwachende Gerät.
    /// </summary>
    private async Task<(Route? Route, string? Error)> RouteAsync(NetworkDeviceEntity device, Order order, Tr064Dto state, CancellationToken ct)
    {
        ForwardTarget? target = null;
        if (order.Target is not null && state.Features?.OwnForwardsOnly == true)
        {
            await using var scope = scopes.CreateAsyncScope();
            target = (await PortForwards.TargetsAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), tracker, device, state, order.Target, ct)).FirstOrDefault(t => t.Ip == order.Target);
        }
        return Choose(order, target, device.Monitor?.AgentVersion);
    }

    /// <param name="target">null = der Weg spielt keine Rolle.</param>
    internal static (Route? Route, string? Error) Choose(Order order, ForwardTarget? target, string? monitorVersion)
    {
        var add = order.Action == Tr064Actions.ForwardAdd;
        var range = order.Args.GetValueOrDefault("count") is { } count && count != "1";
        bool Able(string? version) => AgentFeatures.Supports(version, range ? AgentFeatures.NetControlRangeMinVersion : AgentFeatures.NetControlMinVersion);
        string Old(string name) => $"{name} braucht dafür mindestens Agent {(range ? AgentFeatures.NetControlRangeMinVersion : AgentFeatures.NetControlMinVersion)}.";
        if (target is { Agent: { } agent, Monitor: false })
        {
            if (target.Online && Able(target.AgentVersion)) return (new(agent, target.Name), null);
            // Entfernen darf vielleicht auch das überwachende Gerät. Hinzufügen kann nur der Agent am Ziel.
            if (add) return (null, target.Online ? Old($"„{target.Name}“") : $"„{target.Name}“ ist offline. Der Router nimmt die Freigabe nur von diesem Gerät an.");
        }
        if (!Able(monitorVersion)) return (null, Old("Das überwachende Gerät"));
        return (new(null, null, target is null or { Monitor: true } ? null : add ? "Laut AVM nimmt die FRITZ!Box Portfreigaben nur von dem Gerät an, für das sie gelten, und dort läuft kein Bastion-Agent."
            : "Vielleicht darf nur das Zielgerät selbst sie entfernen. In der Weboberfläche des Routers geht es immer."), null);
    }

    private async Task<Tr064Answer> SendAsync(NetworkDeviceEntity device, Route route, Order order, string step, string? token, string user, CancellationToken ct)
    {
        if (await monitor.ProblemAsync(device, ct) is { } problem) return new(Tr064Answer.Failed, problem);
        if (route.Via is { } via)
        {
            await using var scope = scopes.CreateAsyncScope();
            if (!await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.AnyAsync(a => a.Id == via && a.Site != null && a.Site.CustomerId == device.CustomerId, ct))
                return new(Tr064Answer.Failed, "Das Zielgerät gehört nicht mehr zu diesem Kunden.");
        }
        // Den Namen löst vielleicht nur das überwachende Gerät auf.
        var command = new Tr064Command(route.Via is null ? device.Host : device.Ip ?? device.Host, new(device.Tr064User, secrets.Read(device).Tr064Password), order.Action, order.Args, step, token);
        var result = await actions.RunAsync(route.Via ?? device.MonitorId!.Value, AgentActions.NetControl, new Dictionary<string, string> { ["command"] = JsonSerializer.Serialize(command) }, user, ct);
        try { if (result.Output is { Length: > 0 } json && JsonSerializer.Deserialize<Tr064Answer>(json) is { State: not null, Message: not null } answer) return answer; }
        catch (JsonException) { }
        return new(Tr064Answer.Failed, result.Ok ? "Die Antwort des Agents war nicht lesbar." : result.Message);
    }

    private async Task<RouterResult> FinishAsync(NetworkDeviceEntity device, Route route, Order order, Tr064Answer answer)
    {
        if (answer.State != Tr064Answer.Done) return new(Tr064Answer.Failed, route.Hint is null ? answer.Message : $"{answer.Message} {route.Hint}", order.What);
        if (order.Action == Tr064Actions.Backup)
            return Unpack(answer.File) is { } file ? new(Tr064Answer.Done, answer.Message, order.What, File: file) : new(Tr064Answer.Failed, "Die Sicherung war nicht lesbar.", order.What);
        // Gleich den neuen Stand holen. Startet der Router neu oder trennt er sich, wäre die Abfrage nur ein Fehler.
        if (order.Action is not (Tr064Actions.Reboot or Tr064Actions.Reconnect or Tr064Actions.UpdateInstall or Tr064Actions.Wake))
            await Task.WhenAny(monitor.RefreshAsync(device, CancellationToken.None), Task.Delay(RefreshWait));
        return new(Tr064Answer.Done, answer.Message, order.What);
    }

    /// <summary>Entpackt die Sicherung, aber nie mehr, als eine sein kann.</summary>
    internal static byte[]? Unpack(string? base64)
    {
        try
        {
            using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(base64 ?? "")), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = zip.Read(buffer)) > 0;)
            {
                if (plain.Length + n > MaxFile) return null;
                plain.Write(buffer, 0, n);
            }
            return plain.Length > 0 ? plain.ToArray() : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException) { return null; }
    }
}
