using System.Net;
using System.Net.Sockets;

namespace Bastion.Sensors.Hardware;

/// <summary>Die Fernwartungskarte war nicht zu lesen. Der Text ist für die Oberfläche.</summary>
internal sealed class CardException(string message, bool other = false, string? certificate = null) : Exception(message)
{
    /// <summary>Auf diesem Weg antwortet dort niemand, der andere könnte trotzdem gehen.</summary>
    public bool Other { get; } = other;
    /// <summary>Die Karte zeigt dieses Zertifikat, erwartet war ein anderes.</summary>
    public string? Certificate { get; } = certificate;
}

/// <summary>
/// Fragt die Fernwartungskarte eines Servers nach dem Zustand der Hardware: HPE iLO, Dell iDRAC, Fujitsu iRMC, Lenovo XClarity, Supermicro und alle anderen,
/// die Redfish oder IPMI 2.0 sprechen. Er liest nur und ändert nichts.
/// </summary>
public sealed class HardwareSensor : ISensor
{
    public async Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct)
    {
        try { return Judge.Read(await ReadAsync(input, ct), input, DateTime.UtcNow); }
        catch (CardException ex) { return Failed(ex); }
    }

    internal static SensorReading Failed(CardException ex) => ex.Certificate is { } shown
        // Das muss sich jemand ansehen, also gleich eine Warnung. Den neuen Fingerabdruck liest der Server aus der letzten Zeile.
        ? new(ex.Message, new Dictionary<string, double>(), SensorStatus.Warning) { Detail = Judge.CertificateLine + shown }
        // Ob die Hardware in Ordnung ist, weiß dann niemand. Ein Ausfall ist das nicht.
        : new(ex.Message, new Dictionary<string, double>(), SensorStatus.Unknown);

    private static async Task<Machine> ReadAsync(SensorInput input, CancellationToken ct)
    {
        var (host, user, password, way) = (input.Text("address"), input.Text("user"), input.Text("password"), input.Text("way"));
        if (host is "" or "localhost" || IPAddress.TryParse(host, out var own) && IPAddress.IsLoopback(own)) throw new CardException("Bitte die Adresse der Fernwartungskarte eintragen.");
        var snmp = new SnmpLogin(input.Text("snmp"), input.Text("community"), user, password, input.Text("auth"), input.Text("privacy"), input.Text("cipher"));
        if (snmp.Version is not ("1" or "3")) snmp = snmp with { Version = "2" };
        if (way == "snmp" && snmp.Version != "3" && snmp.Community.Length == 0) throw new CardException("Bitte die SNMP-Community der Fernwartungskarte eintragen.");
        if (user.Length == 0 && (way != "snmp" || snmp.Version == "3") && (way.Length > 0 && way != "auto" || snmp.Community.Length == 0)) throw new CardException("Bitte den Benutzer der Fernwartungskarte eintragen.");
        var address = await ResolveAsync(host, ct) ?? throw new CardException($"Der Name {host} ließ sich nicht auflösen");
        // Ein eigener Port gehört zum gewählten Weg, sonst zu dem, mit dem Bastion anfängt.
        var port = (int)input.Number("port", 0);
        int Port(int usual, string of) => port > 0 && (way == of || of == "redfish" && way is not ("ipmi" or "snmp" or "ribcl")) ? port : usual;

        List<(string Way, Func<Task<Machine>> Read)> ways =
        [
            ("redfish", () => WebAsync(address, Port(443, "redfish"), input, xml: way != "redfish", ct)),
            ("ribcl", () => WebAsync(address, Port(443, "ribcl"), input, xml: true, ct, json: false)),
            ("ipmi", () => IpmiAsync(address, Port(IpmiClient.UsualPort, "ipmi"), user, password, ct)),
            ("snmp", () => new SnmpReader(new SnmpColumns(new(address, Port(SnmpColumns.UsualPort, "snmp")), snmp).ReadAsync).ReadAsync(ct)),
        ];
        if (ways.Find(w => w.Way == way).Read is { } chosen) return await chosen();
        List<CardException> silent = [];
        foreach (var (name, read) in ways)
        {
            // iLO probiert schon der erste Weg, und ohne Benutzer bleibt nur SNMP.
            if (name == "ribcl" || name != "snmp" && user.Length == 0 || name == "snmp" && snmp.Version != "3" && snmp.Community.Length == 0) continue;
            try { return await read(); }
            catch (CardException ex) when (ex.Other) { silent.Add(ex); }
        }
        throw new CardException(silent.Count == 1 ? silent[0].Message : $"{silent[0].Message}. Auch auf den anderen Wegen antwortet sie nicht.");
    }

    /// <summary>Redfish und, bei iLO 2 bis 4 ohne Redfish, deren eigene Schnittstelle am selben Port.</summary>
    private static async Task<Machine> WebAsync(IPAddress address, int port, SensorInput input, bool xml, CancellationToken ct, bool json = true)
    {
        using var card = new CardHttp(address, port, input.Text("certificate"));
        var (user, password) = (input.Text("user"), input.Text("password"));
        CardException? missing = null;
        if (json)
            try { return await new RedfishClient(card, port, user, password).ReadAsync(ct); }
            // Ohne Verbindung hilft auch die andere Schnittstelle nicht.
            catch (CardException ex) when (ex.Other && xml && card.Seen is not null) { missing = ex; }
        return await new RibclReader(card, user, password).ReadAsync(ct) ?? throw missing ?? new CardException($"An Port {port} antwortet kein iLO");
    }

    private static async Task<Machine> IpmiAsync(IPAddress address, int port, string user, string password, CancellationToken ct)
    {
        using var client = new IpmiClient(address, port);
        await client.OpenAsync(user, password, ct);
        try { return await IpmiReader.ReadAsync(client, ct); }
        finally { await client.CloseAsync(); }
    }

    /// <summary>IPv4 zuerst.</summary>
    private static async Task<IPAddress?> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var address)) return address;
        try { return await Dns.GetHostAddressesAsync(host, ct) is var found ? found.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? found.FirstOrDefault() : null; }
        catch (SocketException) { return null; }
    }
}
