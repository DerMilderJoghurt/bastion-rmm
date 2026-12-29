using System.Net;
using System.Net.Sockets;
using System.Text;
using Bastion.Shared.Contracts;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;

namespace Bastion.Agent.Discovery;

/// <summary>Fehler mit einem Text, den Bastion so anzeigen kann.</summary>
internal sealed class SnmpFailure(string message) : Exception(message);

/// <summary>Liest per SNMP v1, v2c und v3 Systeminformationen und Schnittstellen aus (ab 0.62.0). Es wird nur gelesen, nie gesetzt.</summary>
/// <param name="timeoutMs">So lange wartet der erste Versuch, der zweite doppelt so lang und so weiter. 0 = immer zwei Sekunden.</param>
/// <param name="retries">Weitere Versuche nach dem ersten.</param>
internal sealed class SnmpClient(IPEndPoint endpoint, SnmpAccess access, int timeoutMs = 0, int retries = 1)
{
    internal const int MaxInterfaces = 1024;
    private const int Repetitions = 20;
    /// <summary>Nach einer abgelaufenen Uhr des Geräts braucht es immer einen zweiten Versuch.</summary>
    private readonly int _attempts = Math.Clamp(retries, 0, 10) + 1;
    private int _attempt = 1;
    private TimeSpan Timeout => timeoutMs <= 0 ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 100, 60_000) * _attempt);

    private const string System = "1.3.6.1.2.1.1", IfTable = "1.3.6.1.2.1.2.2.1", IfXTable = "1.3.6.1.2.1.31.1.1.1";
    internal const string UpTime = System + ".3.0";

    private readonly VersionCode _version = access.Version switch { SnmpOptions.V1 => VersionCode.V1, SnmpOptions.V3 => VersionCode.V3, _ => VersionCode.V2 };
    private readonly OctetString _community = new(access.Community ?? "", Encoding.UTF8);
    private readonly OctetString _user = new(access.User ?? "", Encoding.UTF8);
    private IPrivacyProvider? _privacy;
    /// <summary>v3: letzte Antwort des Geräts, daraus stammen Kennung und Uhr für die nächste Anfrage.</summary>
    private ISnmpMessage? _report;

    /// <summary>Antwortet das Gerät mit diesen Zugangsdaten?</summary>
    public Task CheckAsync(CancellationToken ct) => GetAsync([UpTime], ct);

    public async Task<(SnmpSystemDto System, IReadOnlyList<SnmpInterfaceDto> Interfaces)> ReadAsync(CancellationToken ct)
    {
        // v1 lehnt die ganze Anfrage ab, wenn das Gerät eine der Angaben nicht kennt. Darum dort einzeln.
        var ids = new[] { "1.0", "2.0", "3.0", "4.0", "5.0", "6.0" }.Select(x => $"{System}.{x}").ToArray();
        var values = new Dictionary<string, ISnmpData>();
        if (_version == VersionCode.V1)
            foreach (var id in ids) foreach (var v in await GetAsync([id], ct)) values[v.Id.ToString()] = v.Data;
        else
            foreach (var v in await GetAsync(ids, ct)) values[v.Id.ToString()] = v.Data;
        string? Value(int n) => values.GetValueOrDefault($"{System}.{n}.0") is { } d ? Text(d) : null;

        var measured = DateTimeOffset.UtcNow;
        var wide = _version != VersionCode.V1;
        // Die Zähler zuerst, damit sie möglichst zum selben Zeitpunkt gehören.
        var inHigh = wide ? await ColumnAsync($"{IfXTable}.6", ct) : [];
        var outHigh = wide ? await ColumnAsync($"{IfXTable}.10", ct) : [];
        var status = await ColumnAsync($"{IfTable}.8", ct);
        var inLow = inHigh.Count < status.Count ? await ColumnAsync($"{IfTable}.10", ct) : [];
        var outLow = outHigh.Count < status.Count ? await ColumnAsync($"{IfTable}.16", ct) : [];
        var description = await ColumnAsync($"{IfTable}.2", ct);
        var type = await ColumnAsync($"{IfTable}.3", ct);
        var speed = await ColumnAsync($"{IfTable}.5", ct);
        var mac = await ColumnAsync($"{IfTable}.6", ct);
        var enabled = await ColumnAsync($"{IfTable}.7", ct);
        var inDiscards = await ColumnAsync($"{IfTable}.13", ct);
        var inErrors = await ColumnAsync($"{IfTable}.14", ct);
        var outDiscards = await ColumnAsync($"{IfTable}.19", ct);
        var outErrors = await ColumnAsync($"{IfTable}.20", ct);
        var name = await ColumnAsync($"{IfXTable}.1", ct);
        var highSpeed = await ColumnAsync($"{IfXTable}.15", ct);
        var alias = await ColumnAsync($"{IfXTable}.18", ct);

        var interfaces = status.Keys.Order().Take(MaxInterfaces).Select(i =>
        {
            var high = inHigh.ContainsKey(i) && outHigh.ContainsKey(i);
            var bits = Number(highSpeed.GetValueOrDefault(i)) is { } mega and > 0 ? (long)Math.Min(mega, 10_000_000) * 1_000_000 : (long)(Number(speed.GetValueOrDefault(i)) ?? 0);
            return new SnmpInterfaceDto(i, NonEmpty(name.GetValueOrDefault(i)) ?? NonEmpty(description.GetValueOrDefault(i)) ?? $"Schnittstelle {i}", NonEmpty(alias.GetValueOrDefault(i)),
                (int)(Number(type.GetValueOrDefault(i)) ?? 0), bits, MacOf(mac.GetValueOrDefault(i)), Number(enabled.GetValueOrDefault(i)) != 2, StatusOf(Number(status[i])),
                Number((high ? inHigh : inLow).GetValueOrDefault(i)), Number((high ? outHigh : outLow).GetValueOrDefault(i)), high,
                Count(inErrors, i), Count(outErrors, i), Count(inDiscards, i), Count(outDiscards, i));
        }).ToList();
        long? upTime = values.GetValueOrDefault(UpTime) is TimeTicks ticks ? ticks.ToUInt32() / 100 : null;
        return (new SnmpSystemDto(Value(5), Value(1), upTime, Value(4), Value(6), values.GetValueOrDefault($"{System}.2.0")?.ToString(), measured), interfaces);
    }

    private static long Count(Dictionary<int, ISnmpData> column, int index) => (long)Math.Min(Number(column.GetValueOrDefault(index)) ?? 0, long.MaxValue);
    private static string? NonEmpty(ISnmpData? data) => data is null ? null : Text(data);

    internal static ulong? Number(ISnmpData? data) => data switch
    {
        Counter64 c => c.ToUInt64(), Counter32 c => c.ToUInt32(), Gauge32 g => g.ToUInt32(), Integer32 i => (ulong)Math.Max(0, i.ToInt32()), TimeTicks t => t.ToUInt32(), _ => null,
    };

    internal static string StatusOf(ulong? value) => value switch { 1 => "up", 2 => "down", 3 => "testing", 5 => "dormant", 6 => "notPresent", 7 => "lowerLayerDown", _ => "unknown" };

    internal static string? MacOf(ISnmpData? data)
        => data is OctetString s && s.GetRaw() is { Length: 6 } raw && raw.Any(b => b != 0) ? string.Join(':', raw.Select(b => b.ToString("X2"))) : null;

    /// <summary>Texte kommen vom Gerät: UTF-8, sonst Latin-1, ohne Steuerzeichen und mit begrenzter Länge.</summary>
    internal static string? Text(ISnmpData data)
    {
        if (data is not OctetString s) return data.TypeCode is SnmpType.NoSuchObject or SnmpType.NoSuchInstance or SnmpType.EndOfMibView or SnmpType.Null ? null : data.ToString();
        var raw = s.GetRaw();
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw); }
        catch (ArgumentException) { text = Encoding.Latin1.GetString(raw); }
        text = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return text.Length == 0 ? null : text.Length > 500 ? text[..500] : text;
    }

    private async Task<IList<Variable>> GetAsync(string[] ids, CancellationToken ct)
    {
        var variables = ids.Select(id => new Variable(new ObjectIdentifier(id))).ToList();
        return await RequestAsync(() => _version == VersionCode.V3
            ? new GetRequestMessage(VersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, _user, OctetString.Empty, variables, _privacy!, Messenger.MaxMessageSize, _report!)
            : new GetRequestMessage(Messenger.NextRequestId, _version, _community, variables), ct);
    }

    /// <summary>Eine Spalte der Schnittstellentabelle: Nummer der Schnittstelle und Wert.</summary>
    private async Task<Dictionary<int, ISnmpData>> ColumnAsync(string column, CancellationToken ct)
    {
        var values = new Dictionary<int, ISnmpData>();
        var next = new ObjectIdentifier(column);
        var prefix = column + ".";
        while (values.Count < MaxInterfaces)
        {
            var from = new List<Variable> { new(next) };
            var answer = await RequestAsync(() => _version switch
            {
                VersionCode.V1 => new GetNextRequestMessage(Messenger.NextRequestId, _version, _community, from),
                VersionCode.V3 => new GetBulkRequestMessage(VersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, _user, OctetString.Empty, 0, Repetitions, from, _privacy!, Messenger.MaxMessageSize, _report!),
                _ => new GetBulkRequestMessage(Messenger.NextRequestId, _version, _community, 0, Repetitions, from),
            }, ct);
            if (answer.Count == 0) return values;
            foreach (var v in answer)
            {
                var id = v.Id.ToString();
                // Hinter der Spalte ist Schluss. Eine Nummer, die schon da war, hieße: Das Gerät dreht sich im Kreis.
                if (!id.StartsWith(prefix, StringComparison.Ordinal) || v.Data.TypeCode == SnmpType.EndOfMibView
                    || !int.TryParse(id.AsSpan(prefix.Length), out var index) || !values.TryAdd(index, v.Data)) return values;
                next = v.Id;
            }
        }
        return values;
    }

    private const string Vendors = "1.3.6.1.4.1", AfterVendors = "1.3.6.1.4.2";

    /// <summary>Alle Werte des Geräts der Reihe nach (ab 0.78.0).</summary>
    /// <param name="vendor">Auch den Zweig der Hersteller, der oft den größten Teil ausmacht.</param>
    public async IAsyncEnumerable<SnmpValueDto> WalkAsync(bool vendor, [global::System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // Von ganz vorn, damit auch LLDP und Ähnliches außerhalb von 1.3.6.1 dabei ist. Manches Gerät kennt diesen Anfang nicht.
        var starts = new Queue<string>(["1.0", "1.3.6.1.2.1"]);
        var (next, last, any) = (new ObjectIdentifier(starts.Dequeue()), (uint[]?)null, false);
        var size = _version == VersionCode.V1 ? 1 : Repetitions;
        while (true)
        {
            IList<Variable> answer;
            try { answer = await NextAsync(next, size, ct); }
            // Zu große Antworten gehen unterwegs verloren oder das Gerät lehnt sie ab. Dann mit kleineren weiter.
            catch (SnmpFailure) when (size > 1) { size = size > 5 ? 5 : 1; continue; }
            catch (SnmpFailure) when (!any && starts.Count > 0) { next = new(starts.Dequeue()); continue; }
            var ended = answer.Count == 0;
            var jump = false;
            foreach (var v in answer)
            {
                if (v.Data.TypeCode is SnmpType.EndOfMibView) { ended = true; break; }
                var id = v.Id.ToNumerical();
                if (last is not null && Compare(id, last) <= 0) throw new SnmpFailure("Das Gerät liefert dieselben Werte immer wieder. Hier endet das Lesen.");
                var oid = v.Id.ToString();
                if (!vendor && oid.StartsWith(Vendors + ".", StringComparison.Ordinal)) { (next, last, jump) = (new(AfterVendors), new ObjectIdentifier(AfterVendors).ToNumerical(), true); break; }
                (last, next, any) = (id, v.Id, true);
                if (oid.Length <= SnmpTypes.MaxOid && ValueOf(v.Data) is { } value) yield return new(oid, value.Type, value.Text);
            }
            if (jump || !ended) continue;
            if (any || starts.Count == 0) yield break;
            next = new(starts.Dequeue());
        }
    }

    /// <summary>Nur diese Nummern und was darunter steht (ab 0.106.0). Kennt das Gerät eine davon nicht, geht es mit der nächsten weiter.</summary>
    public async IAsyncEnumerable<SnmpValueDto> WalkAsync(IReadOnlyList<string> roots, [global::System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var full = _version == VersionCode.V1 ? 1 : Repetitions;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            var whole = new ObjectIdentifier(root).ToNumerical();
            // Einen einzelnen Wert findet „der nächste nach“ nur von der Nummer davor aus, also direkt fragen.
            var own = await GetAsync([root], ct);
            foreach (var v in own) if (v.Data.TypeCode is not (SnmpType.NoSuchObject or SnmpType.NoSuchInstance or SnmpType.EndOfMibView) && ValueOf(v.Data) is { } value && seen.Add(root)) yield return new(root, value.Type, value.Text);
            if (whole[^1] == 0) continue;
            var (next, last, size) = (new ObjectIdentifier(root), whole, full);
            for (var inside = true; inside;)
            {
                IList<Variable> answer;
                try { answer = await NextAsync(next, size, ct); }
                catch (SnmpFailure) when (size > 1) { size = size > 5 ? 5 : 1; continue; }
                inside = answer.Count > 0;
                foreach (var v in answer)
                {
                    var id = v.Id.ToNumerical();
                    if (v.Data.TypeCode is SnmpType.EndOfMibView || id.Length <= whole.Length || !id.AsSpan(0, whole.Length).SequenceEqual(whole)) { inside = false; break; }
                    if (Compare(id, last) <= 0) throw new SnmpFailure("Das Gerät liefert dieselben Werte immer wieder. Hier endet das Lesen.");
                    (last, next) = (id, v.Id);
                    var oid = v.Id.ToString();
                    if (oid.Length <= SnmpTypes.MaxOid && ValueOf(v.Data) is { } value && seen.Add(oid)) yield return new(oid, value.Type, value.Text);
                }
            }
        }
    }

    internal static int Compare(uint[] a, uint[] b)
    {
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Length.CompareTo(b.Length);
    }

    internal static (string Type, string Text)? ValueOf(ISnmpData data)
    {
        static string Cut(string text) => text.Length > SnmpTypes.MaxValue ? text[..(SnmpTypes.MaxValue - 1)] + "…" : text;
        switch (data)
        {
            case Integer32 i: return (SnmpTypes.Integer, i.ToInt32().ToString(global::System.Globalization.CultureInfo.InvariantCulture));
            case Counter32 or Gauge32 or Counter64 or TimeTicks:
                return (data switch { Counter32 => SnmpTypes.Counter, Counter64 => SnmpTypes.Counter64, TimeTicks => SnmpTypes.Ticks, _ => SnmpTypes.Gauge }, Number(data)!.Value.ToString(global::System.Globalization.CultureInfo.InvariantCulture));
            case ObjectIdentifier o: return (SnmpTypes.Oid, Cut(o.ToString()));
            case IP ip: return (SnmpTypes.Address, ip.ToString());
            case OctetString s:
                var raw = s.GetRaw();
                return Readable(raw) is { } text ? (SnmpTypes.Text, Cut(text)) : (SnmpTypes.Hex, Cut(Convert.ToHexString(raw)));
            case Opaque p: return (SnmpTypes.Hex, Cut(Convert.ToHexString(p.GetRaw())));
            default: return null;
        }
    }

    /// <summary>Text, wenn die Bytes wirklich einer sind, sonst null. MAC-Adressen, Uhrzeiten und Bitfelder gehen als Hex weiter.</summary>
    internal static string? Readable(byte[] raw)
    {
        // Viele Geräte hängen ein Nullzeichen an ihre Texte.
        var bytes = raw.AsSpan().TrimEnd((byte)0);
        if (bytes.Length == 0) return raw.Length == 0 ? "" : null;
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (ArgumentException)
        {
            if (bytes.Length < 4) return null;
            var plain = 0;
            foreach (var b in bytes)
                if (b is >= 0x20 and < 0x7F) plain++; else if (b < 0xA0) return null;
            if (plain * 4 < bytes.Length * 3) return null;
            text = Encoding.Latin1.GetString(bytes);
        }
        return text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ? null : text;
    }

    private Task<IList<Variable>> NextAsync(ObjectIdentifier from, int size, CancellationToken ct)
    {
        List<Variable> list = [new(from)];
        return RequestAsync(() => (_version, size) switch
        {
            (VersionCode.V3, 1) => new GetNextRequestMessage(VersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, _user, OctetString.Empty, list, _privacy!, Messenger.MaxMessageSize, _report!),
            (VersionCode.V3, _) => new GetBulkRequestMessage(VersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, _user, OctetString.Empty, 0, size, list, _privacy!, Messenger.MaxMessageSize, _report!),
            (_, 1) => new GetNextRequestMessage(Messenger.NextRequestId, _version, _community, list),
            _ => new GetBulkRequestMessage(Messenger.NextRequestId, _version, _community, 0, size, list),
        }, ct);
    }

    private async Task<IList<Variable>> RequestAsync(Func<ISnmpMessage> create, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            _attempt = attempt;
            try
            {
                if (_version == VersionCode.V3 && _report is null) await DiscoverAsync(ct);
                var reply = await SendAsync(create(), ct);
                // An der Art der Nachricht erkennen, nicht an der Klasse: Ab Version 13 der Bibliothek kommt ein Bericht nicht mehr
                // als ReportMessage. Übersehen hieße, falsche Zugangsdaten als Erfolg zu melden.
                if (reply.Pdu().TypeCode == SnmpType.ReportPdu)
                {
                    var reason = ReportReason(reply);
                    // Uhr des Geräts abgelaufen oder neu gestartet: einmal neu kennenlernen.
                    if (reason is null && attempt < Math.Max(_attempts, 2)) { _report = reply; continue; }
                    throw new SnmpFailure(reason ?? "Das Gerät lehnt die Anfrage ab.");
                }
                var pdu = reply.Pdu();
                var status = pdu.ErrorStatus.ToInt32();
                if (_version == VersionCode.V1 && status == 2) return []; // noSuchName: gibt es an diesem Gerät nicht
                if (status == 16) throw new SnmpFailure("Der Benutzer darf diese Werte nicht lesen.");
                if (status != 0) throw new SnmpFailure($"Das Gerät meldet den SNMP-Fehler {status}.");
                return pdu.Variables;
            }
            catch (Exception ex) when ((ex is OperationCanceledException or SnmpTimeoutException) && !ct.IsCancellationRequested)
            {
                if (attempt < _attempts) continue;
                throw new SnmpFailure(_version == VersionCode.V3 ? "Keine Antwort per SNMP. Ist es am Gerät eingeschaltet, stimmen Port, Verfahren und Passwort für die Verschlüsselung?"
                    : "Keine Antwort per SNMP. Ist es am Gerät eingeschaltet, stimmen Port und Community?");
            }
            catch (SocketException ex) { throw new SnmpFailure(ex.SocketErrorCode == SocketError.ConnectionReset ? "Am Gerät ist SNMP auf diesem Port nicht eingeschaltet." : ex.Message); }
            catch (Exception ex) when (ex is SnmpException or SnmpRequestException or SnmpMessageProcessingException or ArgumentException or InvalidOperationException or global::System.Security.Cryptography.CryptographicException)
            {
                throw new SnmpFailure(_version == VersionCode.V3 ? "Die Antwort ließ sich nicht lesen. Stimmen Verfahren und Passwörter?" : "Die Antwort des Geräts ist kein gültiges SNMP.");
            }
        }
    }

    private async Task DiscoverAsync(CancellationToken ct)
    {
        _privacy ??= Provider(access);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        _report = await Messenger.GetNextDiscovery(SnmpType.GetRequestPdu).GetResponseAsync(endpoint, limit.Token);
    }

    private async Task<ISnmpMessage> SendAsync(ISnmpMessage message, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        using var socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        if (_version != VersionCode.V3) return await message.GetResponseAsync(endpoint, socket, limit.Token);
        var users = new UserRegistry();
        users.Add(_user, _privacy!);
        return await message.GetResponseAsync(endpoint, users, socket, limit.Token);
    }

    /// <summary>Ein Bericht statt einer Antwort sagt, woran es liegt. null = nur die Uhr des Geräts passt nicht.</summary>
    private static string? ReportReason(ISnmpMessage report)
        => report.Pdu().Variables.Select(v => v.Id.ToString()).FirstOrDefault() switch
        {
            "1.3.6.1.6.3.15.1.1.1.0" => "Das Gerät verlangt eine andere Sicherheitsstufe.",
            "1.3.6.1.6.3.15.1.1.3.0" => "Den Benutzer kennt das Gerät nicht.",
            "1.3.6.1.6.3.15.1.1.5.0" => "Das Passwort oder das Verfahren für die Anmeldung stimmt nicht.",
            "1.3.6.1.6.3.15.1.1.6.0" => "Das Passwort oder das Verfahren für die Verschlüsselung stimmt nicht.",
            _ => null,
        };

    internal static IPrivacyProvider Provider(SnmpAccess access)
    {
        if (access.Level == SnmpOptions.NoAuth) return DefaultPrivacyProvider.DefaultPair;
        var password = new OctetString(access.AuthPassword ?? "", Encoding.UTF8);
        IAuthenticationProvider auth = access.Auth switch
        {
#pragma warning disable CS0618 // Veraltet, aber ältere Geräte können nichts anderes. Vorgabe ist SHA-256.
            "MD5" => new MD5AuthenticationProvider(password), "SHA-1" => new SHA1AuthenticationProvider(password),
#pragma warning restore CS0618
            "SHA-512" => new SHA512AuthenticationProvider(password), _ => new SHA256AuthenticationProvider(password),
        };
        if (access.Level != SnmpOptions.AuthPriv) return new DefaultPrivacyProvider(auth);
        var secret = new OctetString(access.PrivacyPassword ?? "", Encoding.UTF8);
        return access.Privacy switch
        {
#pragma warning disable CS0618
            "DES" => new DESPrivacyProvider(secret, auth),
#pragma warning restore CS0618
            "AES-192" => new AES192PrivacyProvider(secret, auth), "AES-256" => new AES256PrivacyProvider(secret, auth), _ => new AESPrivacyProvider(secret, auth),
        };
    }
}
