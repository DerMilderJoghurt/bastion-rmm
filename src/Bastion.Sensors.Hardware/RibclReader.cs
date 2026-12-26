using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Bastion.Sensors.Hardware;

/// <summary>
/// Liest iLO 2 bis 4 über deren eigene XML-Schnittstelle (RIBCL). Sie kennt mehr als IPMI und braucht nichts, was erst eingeschaltet werden muss.
/// Das Gegenstück im Agent für Linux und Mac steht in unix/bmc/ribcl.go.
/// </summary>
internal sealed class RibclReader(CardHttp card, string user, string password)
{
    private const int MostBytes = 6 * 1024 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);

    /// <summary>null = das ist kein iLO.</summary>
    public async Task<Machine?> ReadAsync(CancellationToken ct)
    {
        // Diese Übersicht gibt es ohne Anmeldung.
        Machine? m;
        try { m = About(Documents(await SendAsync(new(HttpMethod.Get, "/xmldata?item=all"), ct))); }
        catch (Exception ex) when (CardHttp.Broken(ex, ct)) { return card.Changed ? throw card.Explain(ex) : null; }
        if (m is null) return null;

        const string ask = "<?xml version=\"1.0\"?>\r\n<LOCFG version=\"2.21\"><RIBCL VERSION=\"2.0\"><LOGIN USER_LOGIN=\"{0}\" PASSWORD=\"{1}\"><SERVER_INFO MODE=\"read\"><GET_EMBEDDED_HEALTH/><GET_HOST_POWER_STATUS/><GET_POWER_READINGS/></SERVER_INFO></LOGIN></RIBCL></LOCFG>\r\n";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ribcl") { Content = new StringContent(string.Format(CultureInfo.InvariantCulture, ask, Safe(user), Safe(password)), Encoding.UTF8, "text/xml") };
        List<XElement> answer;
        try { answer = Documents(await SendAsync(request, ct)); }
        catch (Exception ex) when (CardHttp.Broken(ex, ct)) { throw card.Explain(ex); }
        Fill(m, answer);
        m.Certificate = card.Seen;
        return m;
    }

    /// <summary>Name und Seriennummer aus der Übersicht, null = kein iLO.</summary>
    internal static Machine? About(List<XElement> answer)
    {
        if (answer.Find(d => d.Name.LocalName == "RIMP") is not { } about) return null;
        string? Find(string name) => Text.Clean(about.Descendants(name).FirstOrDefault()?.Value);
        var card = Find("PN") is { } name && name.IndexOf("iLO", StringComparison.Ordinal) is >= 0 and var at ? name[at..].TrimEnd(')') : "iLO";
        return new() { Maker = "HPE", Model = Find("SPN"), Serial = Find("SBSN"), Card = card, Firmware = Find("FWRI"), Way = "RIBCL" };
    }

    private static string Safe(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private async Task<string> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        using var response = await card.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (response.StatusCode != HttpStatusCode.OK) return "";
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
        using var all = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = await stream.ReadAsync(buffer, limit.Token)) > 0; all.Write(buffer, 0, n)) if (all.Length > MostBytes) return "";
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }

    /// <summary>iLO antwortet auf jeden Teil der Frage mit einem eigenen XML-Dokument, alle hintereinander.</summary>
    internal static List<XElement> Documents(string text)
    {
        List<XElement> list = [];
        foreach (var piece in text.Split("<?xml", StringSplitOptions.RemoveEmptyEntries))
        {
            var at = piece.IndexOf("?>", StringComparison.Ordinal);
            var body = at >= 0 ? piece[(at + 2)..] : piece;
            if (!body.Contains('<')) continue;
            try
            {
                using var reader = XmlReader.Create(new StringReader(body.Trim()), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, CheckCharacters = false });
                list.Add(XElement.Load(reader));
            }
            catch (XmlException) { }
        }
        return list;
    }

    private static string? Of(XElement e, string child) => Text.Clean(e.Elements(child).FirstOrDefault()?.Attribute("VALUE")?.Value);

    internal static void Fill(Machine m, List<XElement> answer)
    {
        foreach (var status in answer.Elements("RESPONSE"))
        {
            var (code, text) = (status.Attribute("STATUS")?.Value ?? "", status.Attribute("MESSAGE")?.Value ?? "");
            if (code.Equals("0x005f", StringComparison.OrdinalIgnoreCase) || code.Equals("0x000a", StringComparison.OrdinalIgnoreCase) || text.Contains("Login", StringComparison.OrdinalIgnoreCase))
                throw new CardException("Die Karte lehnt die Anmeldung ab. Stimmen Benutzer und Kennwort?");
        }
        var health = answer.Elements("GET_EMBEDDED_HEALTH_DATA").FirstOrDefault() ?? throw new CardException("Die Karte gibt den Zustand des Servers nicht heraus. Darf der Benutzer ihn lesen?");
        m.Off = answer.Descendants("GET_HOST_POWER").FirstOrDefault()?.Attribute("HOST_POWER")?.Value == "OFF";
        if (SnmpReader.Number(answer.Descendants("PRESENT_POWER_READING").FirstOrDefault()?.Attribute("VALUE")?.Value) is > 0 and var watts) m.Watts = watts;

        foreach (var f in health.Elements("FANS").Elements())
        {
            if (Text.Word(Of(f, "STATUS")) is not { } level) continue;
            var speed = SnmpReader.Number(Of(f, "SPEED"));
            if (speed is { } p) m.FanPercent = Math.Max(m.FanPercent ?? 0, p);
            m.Add(Kinds.Fan, Of(f, "LABEL"), level, speed == 0 && level == Level.Bad ? "steht" : null, speed is { } s ? $"{Text.N(s)} %" : null);
        }
        foreach (var t in health.Elements("TEMPERATURE").Elements())
        {
            if (Text.Word(Of(t, "STATUS")) is not { } level || SnmpReader.Number(Of(t, "CURRENTREADING")) is not { } celsius || celsius == 0) continue;
            var (name, place) = (Of(t, "LABEL") ?? "", Of(t, "LOCATION"));
            if (m.Inlet is null && place == "Ambient") m.Inlet = celsius;
            m.Temperature(name, celsius, level, $"{Text.N(celsius)} °C, zu heiß");
        }
        foreach (var p in health.Elements("POWER_SUPPLIES").Elements())
        {
            var state = Of(p, "STATUS");
            if (p.Name.LocalName is not ("SUPPLY" or "POWER_SUPPLY") || Of(p, "PRESENT") == "No" || Text.Word(state) is not { } level) continue;
            m.Add(Kinds.Power, Of(p, "LABEL"), level, level == Level.Bad ? "ausgefallen" : null);
        }
        foreach (var c in health.Elements("PROCESSORS").Elements()) if (Text.Word(Of(c, "STATUS")) is { } level) m.Add(Kinds.Processor, Of(c, "LABEL"), level, null, Of(c, "NAME"));
        foreach (var d in health.Elements("MEMORY").Elements("MEMORY_DETAILS").Elements())
            if (Text.Word(Of(d, "STATUS")) is { } level) m.Add(Kinds.Memory, $"{d.Name.LocalName.Replace('_', ' ')} DIMM {Of(d, "SOCKET")}", level, null, SnmpReader.Number(Of(d, "SIZE")) is { } mb ? $"{Text.N(mb / 1024)} GB" : null);
        foreach (var c in health.Elements("STORAGE").Elements("CONTROLLER"))
        {
            if (Text.Word(Of(c, "CONTROLLER_STATUS") ?? Of(c, "STATUS")) is { } own) m.Add(Kinds.Controller, Of(c, "LABEL"), own);
            foreach (var v in c.Descendants("LOGICAL_DRIVE")) if (Text.Word(Of(v, "STATUS")) is { } level) m.Add(Kinds.Volume, Of(v, "LABEL"), level, level == Level.Bad ? "ausgefallen" : "nicht vollständig", Of(v, "FAULT_TOLERANCE"));
            foreach (var d in c.Descendants("PHYSICAL_DRIVE")) if (Text.Word(Of(d, "STATUS")) is { } level) m.Add(Kinds.Drive, Of(d, "LABEL") ?? Of(d, "LOCATION"), level, level == Level.Bad ? "ausgefallen" : null, Of(d, "CAPACITY") ?? Of(d, "MARKETING_CAPACITY"), Of(d, "SERIAL_NUMBER"));
        }
        // Eine Zeile je Bereich, bei manchen steht der Zustand und die Redundanz in zwei Zeilen.
        foreach (var g in health.Elements("HEALTH_AT_A_GLANCE").Elements())
        {
            var (kind, name) = g.Name.LocalName switch
            {
                "FANS" => (Kinds.Fan, ""), "TEMPERATURE" => (Kinds.Temperature, ""), "POWER_SUPPLIES" => (Kinds.Power, ""), "PROCESSOR" => (Kinds.Processor, ""), "MEMORY" => (Kinds.Memory, ""),
                "STORAGE" => (Kinds.Controller, ""), "BATTERY" => (Kinds.Battery, ""), "NETWORK" => (Kinds.Other, "Netzwerkkarten"), "BIOS_HARDWARE" => (Kinds.Other, "BIOS oder Hardware"), _ => (Kinds.Other, g.Name.LocalName),
            };
            if (Text.Word(g.Attribute("STATUS")?.Value) is { } level) m.Sum(kind, name, level);
            if (kind is Kinds.Fan or Kinds.Power && Text.Word(g.Attribute("REDUNDANCY")?.Value) is > Level.Ok) m.Sum(kind == Kinds.Fan ? Kinds.FanSpare : Kinds.PowerSpare, "", Level.Warn, "verloren");
        }
    }
}
