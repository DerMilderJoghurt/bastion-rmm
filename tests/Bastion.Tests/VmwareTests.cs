using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.Vmware;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>ESXi und vCenter (0.105.0). Gegenüber steht die Demo, die in der Sprache von vSphere antwortet.</summary>
public class VmwareTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 30, 0, TimeSpan.Zero);
    private readonly NetworkDeviceSecrets _secrets = new(new EphemeralDataProtectionProvider());
    private readonly List<RestOrder> _orders = [];

    public VmwareTests() => DemoVsphere.Reset(Now);

    private VimClient Client(Func<RestAnswer, RestAnswer>? twist = null) => new(null!, null!, _secrets, new LanguageStore(), TimeProvider.System, NullLogger<VimClient>.Instance)
    {
        Route = args =>
        {
            var order = JsonSerializer.Deserialize<RestOrder>(args["order"])!;
            _orders.Add(order);
            var answer = DemoVsphere.Answer(order, Now.AddSeconds(10 * _orders.Count)); // Aufträge am Host sind so gleich fertig
            return Task.FromResult(new AgentActionResult(true, "", Zipped.Pack(twist?.Invoke(answer) ?? answer)));
        },
    };

    private NetworkDeviceEntity Device(string host, string password = DemoVsphere.Password)
    {
        var d = new NetworkDeviceEntity { Id = Guid.NewGuid(), Name = host, Host = host, MonitorId = Guid.NewGuid(), Vmware = true, VmwarePort = 443, VmwareUser = DemoVsphere.User, VmwareCertificate = DemoVsphere.Certificate };
        _secrets.Write(d, new(VmwarePassword: password));
        return d;
    }

    private static async Task<ServiceStateDto> ReadAsync(VimClient client, NetworkDeviceEntity device, ServiceStateDto? before = null)
    {
        var (state, answer) = await VimReader.ReadAsync(calls => client.RunAsync(device, calls, CancellationToken.None, manual: true), before, Now);
        Assert.True(state is not null, answer.Problem);
        return state;
    }

    private static string Text(ServiceStateDto s, string table, string title, string column) => InsightBuilder.Text(s.Tables[table].First(r => InsightBuilder.Text(r, "title") == title), column);

    // ---- Lesen ----
    [Theory]
    [InlineData(DemoVsphere.Center, true)]
    [InlineData(DemoVsphere.First, false)]
    [InlineData(DemoVsphere.Alone, false)]
    public async Task Everything_read_fits_the_description(string host, bool center)
    {
        var state = await ReadAsync(Client(), Device(host));
        Assert.Equal(center, state.Tables["hosts"].Count > 1);
        foreach (var (name, rows) in state.Tables)
        {
            var known = ServerServices.Vmware.Table(name)?.Columns.Select(c => c.Key).Append("id").ToHashSet() ?? ServerServices.RunTable.Columns.Select(c => c.Key).Append("id").ToHashSet();
            Assert.DoesNotContain(rows.SelectMany(r => r.Keys).Distinct(), k => !known.Contains(k));
            Assert.Equal(rows.Count, rows.Select(r => r["id"]).Distinct().Count());
        }
        Assert.NotEmpty(state.Tables["vms"]);
        Assert.NotEmpty(state.Tables["stores"]);
        Assert.NotEmpty(state.Tables["alarms"]);
        Assert.Empty(state.Errors ?? new Dictionary<string, string>());
    }

    /// <summary>Alles, was die Seite zeigt, hat eine englische Fassung.</summary>
    [Theory]
    [InlineData(DemoVsphere.Center)]
    [InlineData(DemoVsphere.First)]
    [InlineData(DemoVsphere.Alone)]
    public async Task Hints_and_states_exist_in_english(string host)
    {
        var english = new LanguageStore().Find("en")!;
        var i = ServiceInsights.Of(ServerServices.Vmware, await ReadAsync(Client(), Device(host)), Now);
        var german = new System.Text.RegularExpressions.Regex("(?<![A-Za-z])(der|die|das|und|nicht|kein|keine|von|seit|ist|sind|noch|davon|frei|Tage|Kerne|laufen)(?![A-Za-z])|[äöüß]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // Alarme und Ereignisse schreibt VMware selbst.
        var said = i.Hints.Where(h => h.Table != "alarms").SelectMany(h => new[] { h.Title, h.Text }).Concat(i.Tiles.SelectMany(t => new[] { t.Title, t.Value, t.Text })).Concat(i.Cards.SelectMany(c => c.Facts.SelectMany(f => new[] { f.Title, f.Value }).Append(c.Title))).Append(i.Stand);
        var missing = said.Where(t => german.IsMatch(t) && german.IsMatch(System.Text.RegularExpressions.Regex.Replace(english.Say(t), "“[^”]*”", ""))).Distinct().ToList();
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Fact]
    public async Task Without_a_vcenter_bastion_finds_the_alarms_itself()
    {
        var state = await ReadAsync(Client(), Device(DemoVsphere.Alone));
        Assert.All(state.Tables["alarms"], a => Assert.Equal("0", InsightBuilder.Text(a, "resetKey") is { Length: > 0 } key ? key : "0"));
        // Beginn und Bestätigung bleiben beim nächsten Lesen stehen.
        var first = state.Tables["alarms"][0];
        (first["ackKey"], first["ack"], first["since"]) = (1L, "Muster", Now.AddHours(-5).ToUnixTimeMilliseconds());
        var again = (await ReadAsync(Client(), Device(DemoVsphere.Alone), state)).Tables["alarms"].Single(a => Equals(a["id"], first["id"]));
        Assert.Equal((1L, Now.AddHours(-5).ToUnixTimeMilliseconds()), (again["ackKey"], again["since"]));
    }

    // ---- Anmeldung ----
    [Fact]
    public async Task A_wrong_password_is_tried_only_once()
    {
        var (client, device) = (Client(), Device(DemoVsphere.First, "falsch"));
        var wrong = await client.RunAsync(device, _ => [], CancellationToken.None);
        Assert.Equal((SshStates.Login, "Benutzer oder Kennwort stimmt nicht."), (wrong.State, wrong.Problem));
        var asked = _orders.Count;
        // ESXi sperrt das Konto nach fünf falschen Versuchen, darum fragt Bastion von selbst nicht gleich wieder.
        Assert.Equal(SshStates.Login, (await client.RunAsync(device, _ => [], CancellationToken.None)).State);
        Assert.Equal(asked, _orders.Count);
        // Wer selbst auf „Live abfragen“ klickt oder das Kennwort ändert, bekommt eine neue Antwort.
        await client.RunAsync(device, _ => [], CancellationToken.None, manual: true);
        Assert.True(_orders.Count > asked);
        _secrets.Write(device, new(VmwarePassword: DemoVsphere.Password));
        Assert.True((await client.RunAsync(device, _ => [], CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task Another_certificate_stops_before_the_login()
    {
        var (client, device) = (Client(), Device(DemoVsphere.First));
        device.VmwareCertificate = new string('0', 64);
        var answer = await client.RunAsync(device, _ => [], CancellationToken.None);
        Assert.Equal((SshStates.HostKey, DemoVsphere.Certificate), (answer.State, client.Offered(device.Id)));
        Assert.False(await client.AcceptAsync(device, new string('1', 64), CancellationToken.None));
    }

    [Fact]
    public async Task Every_order_logs_in_first_and_out_last()
    {
        await ReadAsync(Client(), Device(DemoVsphere.Center));
        foreach (var order in _orders.Where(o => o.Calls.Count > 1))
        {
            Assert.Contains("<Login ", order.Calls[0].Body);
            Assert.True(order.Calls[0].Must);
            Assert.Contains("<Logout ", order.Calls[^1].Body);
        }
        Assert.All(_orders, o => Assert.All(o.Calls, c => Assert.Equal((RestCalls.SoapPath, "POST"), (c.Path, c.Method))));
        Assert.True(_orders.Max(o => o.Calls.Count) <= RestCalls.MaxCalls);
    }

    [Theory]
    [InlineData(500, "<html>Bad Gateway</html>")]
    [InlineData(200, "<?xml version=\"1.0\"?><Envelope><Body><RetrieveServiceContentResponse/></Body></Envelope>")]
    [InlineData(200, "<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///etc/passwd\">]><Envelope><Body>&a;</Body></Envelope>")]
    [InlineData(200, "")]
    public async Task Something_else_behind_the_port_is_said_plainly(int status, string body)
    {
        var answer = await Client(a => a with { Results = [new(status, body)] }).RunAsync(Device(DemoVsphere.First), _ => [], CancellationToken.None);
        Assert.Equal(SshStates.Failed, answer.State);
        Assert.NotEmpty(answer.Problem!);
        Assert.DoesNotContain("root:", answer.Problem);
        // Ohne Begrüßung geht auch kein Kennwort hinaus.
        Assert.DoesNotContain(_orders.SelectMany(o => o.Calls), c => c.Body!.Contains("<Login ", StringComparison.Ordinal));
    }

    [Fact]
    public void Names_cannot_smuggle_xml()
    {
        var call = Vim.Call("CreateSnapshot_Task", new("VirtualMachine", "vm-1\"/><x"), Vim.Tag("name", "a</name><b>&\0"));
        Assert.DoesNotContain("<b>", call.Body);
        Assert.DoesNotContain("<x", call.Body);
        Assert.DoesNotContain('\0', call.Body!);
        System.Xml.Linq.XElement.Parse(call.Body!);
    }

    // ---- Steuern ----
    private async Task<VimOutcome> ActAsync(NetworkDeviceEntity device, string key, string[] ids, Dictionary<string, string>? values = null)
    {
        var client = Client();
        var state = await ReadAsync(client, device);
        return await new VimActions(client, new QuickTime(), NullLogger<VimActions>.Instance).RunAsync(device, ServerServices.Vmware.Op(key)!, ids, values ?? [], state, "Muster", CancellationToken.None);
    }

    /// <summary>Wartezeiten sind sofort vorbei, sonst dauerte jeder Auftrag Sekunden.</summary>
    private sealed class QuickTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    [Fact]
    public async Task Power_and_snapshots_change_the_host()
    {
        var device = Device(DemoVsphere.Center);
        Assert.True((await ActAsync(device, "vm.off", ["vm-102"])).Ok);
        Assert.Equal("off", Text(await ReadAsync(Client(), device), "vms", "HAN-ERP-01", "power"));
        Assert.True((await ActAsync(device, "vm.start", ["vm-102"])).Ok);
        Assert.True((await ActAsync(device, "vm.snapshot", ["vm-102"], new() { ["title"] = "Vor <Update> & mehr", ["memory"] = "0", ["quiesce"] = "0" })).Ok);
        var state = await ReadAsync(Client(), device);
        var snapshot = state.Tables["snapshots"].Single(s => InsightBuilder.Text(s, "title") == "Vor <Update> & mehr");
        Assert.Equal("on", Text(state, "vms", "HAN-ERP-01", "power"));
        Assert.True((await ActAsync(device, "snap.delete", [InsightBuilder.Text(snapshot, "id")], new() { ["children"] = "0" })).Ok);
        Assert.DoesNotContain((await ReadAsync(Client(), device)).Tables["snapshots"], s => Equals(s["id"], snapshot["id"]));
    }

    [Fact]
    public async Task Alarms_are_acknowledged_and_reset_in_the_vcenter()
    {
        var device = Device(DemoVsphere.Center);
        var open = (await ReadAsync(Client(), device)).Tables["alarms"].First(a => InsightBuilder.Text(a, "ackKey") == "0");
        Assert.True((await ActAsync(device, "alarm.ack", [(string)open["id"]!])).Ok);
        var after = (await ReadAsync(Client(), device)).Tables["alarms"].Single(a => Equals(a["id"], open["id"]));
        Assert.Equal("1", InsightBuilder.Text(after, "ackKey"));
        Assert.True((await ActAsync(device, "alarm.reset", [(string)open["id"]!])).Ok);
        Assert.DoesNotContain((await ReadAsync(Client(), device)).Tables["alarms"], a => Equals(a["id"], open["id"]));
    }

    [Fact]
    public async Task A_failure_names_the_entry_and_the_reason()
    {
        var device = Device(DemoVsphere.Center);
        var outcome = await ActAsync(device, "vm.start", ["vm-102", "vm-999"]);
        Assert.False(outcome.Ok);
        Assert.Equal("Das passt nicht zum jetzigen Stand der VM. Frag den Stand neu ab.", outcome.Failed!["vm-102"]);
        Assert.Equal("Das gibt es nicht mehr. Frag den Stand neu ab.", outcome.Failed["vm-999"]);
    }

    // ---- Verbindung am Netzwerkgerät ----
    private static NetworkDeviceInput Input(string? password = "geheim123") => new() { Name = "ESX", Customer = Guid.Empty, Host = "192.0.2.5", Ping = true, Vmware = true, VmwarePort = 443, VmwareUser = "bastion", VmwarePassword = password };

    [Fact]
    public void The_dialog_needs_user_and_password()
    {
        Assert.Equal("Bitte den Benutzer für VMware angeben.", new NetworkDeviceInput { Name = "ESX", Host = "192.0.2.5", Vmware = true, VmwarePassword = "x" }.Apply(new(), new(), out _));
        Assert.Equal("Bitte das Kennwort für VMware angeben.", Input(null).Apply(new(), new(), out _));
        var d = new NetworkDeviceEntity();
        Assert.Null(Input().Apply(d, new(), out var secrets));
        Assert.Equal((true, "bastion", "geheim123"), (d.Vmware, d.VmwareUser, secrets.VmwarePassword));
    }

    /// <summary>Sonst ließe sich ein gespeichertes Kennwort an eine selbst gewählte Adresse schicken.</summary>
    [Fact]
    public void A_new_address_forgets_password_and_certificate()
    {
        var d = new NetworkDeviceEntity();
        Input().Apply(d, new(), out var secrets);
        d.VmwareCertificate = DemoVsphere.Certificate;
        Assert.Null(Input(null).Apply(d, secrets, out var same));
        Assert.Equal(("geheim123", DemoVsphere.Certificate), (same.VmwarePassword, d.VmwareCertificate));
        var moved = Input(null);
        moved.Host = "192.0.2.66";
        Assert.Equal("Bitte das Kennwort für VMware angeben.", moved.Apply(d, secrets, out _));
        moved.VmwarePassword = "neu12345";
        Assert.Null(moved.Apply(d, secrets, out _));
        Assert.Null(d.VmwareCertificate);
    }

    // ---- Check „VMware-Alarme“ ----
    private static ServerMeasure Measure(DateTimeOffset? last, bool manual, params (string, string)[] input) => new(new SensorInput(input.ToDictionary(i => i.Item1, i => i.Item2)), Now, manual, last, null);
    private static Dictionary<string, object?> Alarm(string title, string tone, double minutes, bool acked = false) => new() { ["title"] = title, ["target"] = "ESX-01", ["tone"] = tone, ["since"] = Now.AddMinutes(-minutes).ToUnixTimeMilliseconds(), ["ackKey"] = acked ? 1L : 0L };

    [Fact]
    public void The_check_waits_skips_and_counts()
    {
        SensorStatus Of(Dictionary<string, object?> alarm, params (string, string)[] input) => VmwareSensor.Evaluate([alarm], Now, Measure(null, true, [("wait", "5"), .. input]))!.Status;
        Assert.Equal(SensorStatus.Error, Of(Alarm("Rot", "bad", 10)));
        Assert.Equal(SensorStatus.Ok, Of(Alarm("Rot", "bad", 2)));
        Assert.Equal(SensorStatus.Ok, Of(Alarm("Gelb", "warn", 10), ("level", "red")));
        Assert.Equal(SensorStatus.Warning, Of(Alarm("Gelb", "warn", 10), ("level", "both")));
        Assert.Equal(SensorStatus.Ok, Of(Alarm("Rot", "bad", 10, true), ("skip", "true")));
        Assert.Equal(SensorStatus.Error, Of(Alarm("Rot", "bad", 10, true), ("skip", "false")));
    }

    [Fact]
    public void Nothing_new_read_means_no_new_reading()
    {
        var (read, last) = (Now.AddMinutes(-3), Now.AddMinutes(-1));
        Assert.Null(VmwareSensor.Evaluate([Alarm("Rot", "bad", 60)], read, Measure(last, false, ("wait", "5"))));
        // Gerade ist die Wartezeit abgelaufen.
        Assert.Equal(SensorStatus.Error, VmwareSensor.Evaluate([Alarm("Rot", "bad", 5.5)], read, Measure(last, false, ("wait", "5")))!.Status);
    }

    // ---- Beschreibung ----
    [Fact]
    public void The_description_has_no_gaps()
    {
        var s = ServerServices.Vmware;
        Assert.Equal(s.Ops.Count, s.Ops.Select(o => o.Key).Distinct().Count());
        foreach (var op in s.Ops)
        {
            var columns = s.Table(op.Table)!.Columns.Select(c => c.Key).Append("id").ToHashSet();
            Assert.All(op.When.Split(';', StringSplitOptions.RemoveEmptyEntries), w => Assert.True(columns.Contains(w.Split('=')[0].TrimEnd('!')), $"{op.Key}: {w}"));
            if (op.Danger) Assert.EndsWith("…", op.Title);
        }
    }
}
