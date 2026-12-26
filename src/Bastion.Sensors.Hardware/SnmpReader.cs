using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;

namespace Bastion.Sensors.Hardware;

/// <summary>Was ein Hersteller über SNMP meldet, aus snmp.json. Alle Nummern stehen hinter <paramref name="Root"/>.</summary>
/// <param name="Health">Gesamtzustand, mit <paramref name="Warn"/> und <paramref name="Bad"/> als Werten für Warnung und Störung.</param>
internal sealed record SnmpVendor(string Maker, string Card, string Root, string[] Health, string[] Warn, string[] Bad, SnmpTable[] Tables,
    string? Model = null, string? Serial = null, string? Firmware = null, string? Bios = null, string? Watts = null, SnmpSwitch? Off = null, SnmpLog? Log = null);
internal sealed record SnmpSwitch(string At, string Is);
/// <param name="Is">Nur Einträge mit diesem Schweregrad.</param>
internal sealed record SnmpLog(string At, int Level, string[] Is, int Time, int Text);
internal sealed record SnmpNames(int Column, Dictionary<string, string> Names);

/// <summary>Eine Tabelle mit Bauteilen, die Zahlen sind Spalten.</summary>
/// <param name="Name">Ohne diese Angabe heißt das Bauteil nach <paramref name="Place"/> und seiner Nummer.</param>
/// <param name="Only">Nur Zeilen, die in dieser Spalte einen dieser Werte haben. <paramref name="Not"/> schließt welche aus.</param>
/// <param name="When">Nur dann stimmt die Restlebensdauer.</param>
/// <param name="Instead">Nur lesen, wenn es noch kein Bauteil dieser Art gibt.</param>
internal sealed record SnmpTable(string Kind, string At, int Level, int Name = 0, int Value = 0, double Scale = 1, string Unit = "", int Size = 0, int Serial = 0, int Life = 0, int Used = 0, bool Instead = false, string? Fault = null,
    string[]? Warn = null, string[]? Bad = null, SnmpNames? Place = null, SnmpNames? States = null, Dictionary<string, string[]>? Only = null, Dictionary<string, string[]>? Not = null, Dictionary<string, string[]>? When = null, Dictionary<string, string[]>? Soon = null);

/// <summary>Liest eine Karte über SNMP v1, v2c oder v3. Das Gegenstück im Agent für Linux und Mac steht in unix/bmc/snmpread.go.</summary>
internal sealed class SnmpReader(Func<string, CancellationToken, Task<List<(string Row, string Value)>>> column)
{
    private sealed record File(SnmpVendor[] Vendors);
    internal static readonly IReadOnlyList<SnmpVendor> Vendors = Load();
    private static SnmpVendor[] Load()
    {
        using var stream = typeof(SnmpReader).Assembly.GetManifestResourceStream("snmp.json")!;
        return JsonSerializer.Deserialize<File>(stream, JsonSerializerOptions.Web)!.Vendors;
    }

    public async Task<Machine> ReadAsync(CancellationToken ct)
    {
        foreach (var vendor in Vendors)
            // Der Gesamtzustand steht bei allen, nur nicht jede Karte füllt den Namen.
            foreach (var probe in new[] { vendor.Model, vendor.Health.FirstOrDefault(), vendor.Tables[0].At + ".2" })
                if (probe is not null && (await column($"{vendor.Root}.{probe}", ct)).Count > 0) return await ReadAsync(vendor, ct);
        throw new CardException("Über SNMP antwortet das Gerät, meldet aber keine Hardware einer bekannten Fernwartungskarte");
    }

    private async Task<Machine> ReadAsync(SnmpVendor v, CancellationToken ct)
    {
        async Task<string?> First(string? at) => at is null ? null : (await column($"{v.Root}.{at}", ct)).Select(x => Text.Clean(x.Value)).FirstOrDefault(x => x is not null);
        var m = new Machine { Way = "SNMP", Maker = v.Maker, Card = v.Card, Model = await First(v.Model), Serial = await First(v.Serial), Firmware = await First(v.Firmware), Bios = await First(v.Bios) };
        m.Off = v.Off is { } off && await First(off.At) == off.Is;
        if (Number(await First(v.Watts)) is > 0 and var watts) m.Watts = watts;
        foreach (var at in v.Health) if (await First(at) is { } health && Rate(health, v.Warn, v.Bad) is { } level && level > m.Health) m.Health = level;
        foreach (var table in v.Tables) if (!table.Instead || !m.Parts.Exists(p => p.Kind == table.Kind)) await TableAsync(m, v.Root, table, ct);
        if (v.Log is { } log) await LogAsync(m, $"{v.Root}.{log.At}", log, ct);
        return m;
    }

    /// <summary>Ohne Listen steht der Zustand in Worten da.</summary>
    private static Level? Rate(string value, string[]? warn, string[]? bad) => warn is null && bad is null ? Text.Word(value) : bad?.Contains(value) == true ? Level.Bad : warn?.Contains(value) == true ? Level.Warn : Level.Ok;

    /// <summary>Auch „23% of maximum“.</summary>
    internal static double? Number(string? text)
    {
        var digits = new string([.. (text ?? "").Trim().TakeWhile(c => char.IsAsciiDigit(c) || c is '.' or '-')]);
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private async Task TableAsync(Machine m, string root, SnmpTable t, CancellationToken ct)
    {
        var levels = await column($"{root}.{t.At}.{t.Level}", ct);
        if (levels.Count == 0) return;
        Dictionary<int, Dictionary<string, string>> columns = [];
        async Task<string?> Cell(int number, string row)
        {
            if (number == 0) return null;
            if (!columns.TryGetValue(number, out var cells)) columns[number] = cells = (await column($"{root}.{t.At}.{number}", ct)).GroupBy(x => x.Row).ToDictionary(g => g.Key, g => g.First().Value);
            return cells.GetValueOrDefault(row);
        }
        async Task<bool> Is(Dictionary<string, string[]>? rules, string row)
        {
            foreach (var (number, wanted) in rules ?? []) if (await Cell(int.Parse(number, CultureInfo.InvariantCulture), row) is not { } value || !wanted.Contains(value)) return false;
            return true;
        }
        foreach (var (row, state) in levels)
        {
            if (!await Is(t.Only, row) || t.Not is not null && await Is(t.Not, row) || Rate(state, t.Warn, t.Bad) is not { } level) continue;
            var value = await Cell(t.Value, row) is { } raw ? Number(raw) * t.Scale : null;
            if (t.Kind == "watts") { if (value is > 0) m.Watts ??= value; continue; }
            var place = t.Place is { } where && await Cell(where.Column, row) is { } at ? where.Names.GetValueOrDefault(at) ?? (where.Names.Count == 0 ? at : null) : null;
            var name = await Cell(t.Name, row) is { } given && Text.Clean(given) is { } clean ? clean : t.Place is { Names.Count: 0 } && place is not null ? place : $"{place} {row.Split('.')[^1]}".Trim();
            if (t.Kind is Kinds.FanSpare or Kinds.PowerSpare) { m.Sum(t.Kind, "", level, t.Fault); continue; }
            var text = t.States is { } states && await Cell(states.Column, row) is { } code ? states.Names.GetValueOrDefault(code) : null;
            if (t.Soon is not null && await Is(t.Soon, row)) (level, text) = (level == Level.Ok ? Level.Warn : level, "Ausfall angekündigt");
            switch (t.Kind)
            {
                case Kinds.Temperature:
                    if (value is { } c && c != 0) m.Temperature(name, c, level, $"{Text.N(c)} °C, zu heiß");
                    break;
                case Kinds.Drive:
                    var life = Number(await Cell(t.Life, row)) ?? (Number(await Cell(t.Used, row)) is { } used ? Math.Max(0, 100 - used) : null);
                    if (life is not (>= 0 and <= 100) || !await Is(t.When, row)) life = null;
                    if (life is { } l) m.Life = Math.Min(m.Life ?? 100, l);
                    m.Add(t.Kind, name, level, text, Sizes(Number(await Cell(t.Size, row)) * 1.048576 / 1000, life), await Cell(t.Serial, row));
                    break;
                default:
                    if (t.Kind == Kinds.Fan && t.Unit == "%" && value is { } p) m.FanPercent = Math.Max(m.FanPercent ?? 0, p);
                    m.Add(t.Kind, name, level, text ?? t.Fault, value is { } n ? $"{Text.N(n)} {t.Unit}".Trim() : t.Unit.Length == 0 && t.Value > 0 ? Text.Clean(await Cell(t.Value, row)) : null);
                    break;
            }
        }
    }

    /// <summary>„960 GB, Restlebensdauer 97 %“</summary>
    internal static string Sizes(double? gigabytes, double? life) => string.Join(", ", new[]
    {
        gigabytes is > 0 and var s ? s >= 1000 ? $"{Text.N(s / 1000)} TB" : $"{Text.N(Math.Round(s))} GB" : null, life is { } rest ? $"Restlebensdauer {Text.N(rest)} %" : null,
    }.OfType<string>());

    private async Task LogAsync(Machine m, string at, SnmpLog log, CancellationToken ct)
    {
        var rows = (await column($"{at}.{log.Level}", ct)).Where(x => log.Is.Contains(x.Value)).Select(x => x.Row).ToHashSet();
        if (rows.Count == 0) return;
        var times = (await column($"{at}.{log.Time}", ct)).Where(x => rows.Contains(x.Row)).ToList();
        var texts = (await column($"{at}.{log.Text}", ct)).Where(x => rows.Contains(x.Row)).GroupBy(x => x.Row).ToDictionary(g => g.Key, g => g.First().Value);
        foreach (var (row, time) in times)
            if (Date(time) is { } when && texts.TryGetValue(row, out var text) && Text.Clean(text) is { } clean) m.Log.Add(new(when, clean.Length > 160 ? clean[..160] + "…" : clean));
    }

    /// <summary>„20261226123000.000000+060“, die Zahl am Ende sind Minuten zu UTC.</summary>
    internal static DateTime? Date(string text)
        => text.Length >= 14 && DateTime.TryParseExact(text[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)
            ? text.Length >= 25 && int.TryParse(text.AsSpan(21, 4), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var minutes) ? t.AddMinutes(-minutes) : t : null;
}

/// <summary>Zugang per SNMP, so wie er im Check steht.</summary>
internal sealed record SnmpLogin(string Version, string Community, string User, string Password, string Method, string Secret, string Cipher);

/// <summary>Fragt ganze Spalten ab. Es wird nur gelesen, nie gesetzt.</summary>
internal sealed class SnmpColumns(IPEndPoint endpoint, SnmpLogin login)
{
    public const int UsualPort = 161;
    private const int Attempts = 2, Repetitions = 20, MostRows = 1000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly VersionCode _version = login.Version switch { "1" => VersionCode.V1, "3" => VersionCode.V3, _ => VersionCode.V2 };
    private readonly OctetString _user = new(login.User, Encoding.UTF8), _community = new(login.Community, Encoding.UTF8);
    private IPrivacyProvider? _privacy;
    private ISnmpMessage? _report;

    /// <summary>Alle Zeilen einer Spalte, die Zeile ohne die Nummer der Spalte davor.</summary>
    public async Task<List<(string Row, string Value)>> ReadAsync(string column, CancellationToken ct)
    {
        List<(string, string)> list = [];
        var (from, prefix) = (new ObjectIdentifier(column), column + ".");
        while (list.Count < MostRows)
        {
            List<Variable> ask = [new(from)];
            var answer = await RequestAsync(() => _version switch
            {
                VersionCode.V1 => new GetNextRequestMessage(Messenger.NextRequestId, _version, _community, ask),
                VersionCode.V3 => new GetBulkRequestMessage(VersionCode.V3, Messenger.NextMessageId, Messenger.NextRequestId, _user, OctetString.Empty, 0, Repetitions, ask, _privacy!, Messenger.MaxMessageSize, _report!),
                _ => new GetBulkRequestMessage(Messenger.NextRequestId, _version, _community, 0, Repetitions, ask),
            }, ct);
            if (answer.Count == 0) return list;
            foreach (var v in answer)
            {
                var id = v.Id.ToString();
                // Hinter der Spalte ist Schluss, ebenso, wenn sich das Gerät im Kreis dreht.
                if (!id.StartsWith(prefix, StringComparison.Ordinal) || v.Data.TypeCode is SnmpType.EndOfMibView or SnmpType.NoSuchObject or SnmpType.NoSuchInstance || v.Id.CompareTo(from) <= 0) return list;
                list.Add((id[prefix.Length..], v.Data is OctetString s ? Encoding.Latin1.GetString(s.GetRaw()) : v.Data.ToString() ?? ""));
                from = v.Id;
            }
        }
        return list;
    }

    private async Task<IList<Variable>> RequestAsync(Func<ISnmpMessage> create, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Timeout);
            try
            {
                if (_version == VersionCode.V3 && _report is null)
                {
                    _privacy ??= Provider();
                    _report = await Messenger.GetNextDiscovery(SnmpType.GetRequestPdu).GetResponseAsync(endpoint, limit.Token);
                }
                using var socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                var users = new UserRegistry();
                if (_version == VersionCode.V3) users.Add(_user, _privacy!);
                var reply = _version == VersionCode.V3 ? await create().GetResponseAsync(endpoint, users, socket, limit.Token) : await create().GetResponseAsync(endpoint, socket, limit.Token);
                var pdu = reply.Pdu();
                if (pdu.TypeCode == SnmpType.ReportPdu)
                {
                    // 1.3.6.1.6.3.15.1.1.2: Nur die Uhr der Karte passt nicht, dann einmal neu kennenlernen.
                    if (pdu.Variables.Any(v => v.Id.ToString().StartsWith("1.3.6.1.6.3.15.1.1.2", StringComparison.Ordinal)) && attempt < Attempts) { _report = reply; continue; }
                    throw new CardException("Die Karte lehnt die Anmeldung über SNMP ab. Stimmen Benutzer, Kennwörter und Verfahren?");
                }
                var status = pdu.ErrorStatus.ToInt32();
                if (_version == VersionCode.V1 && status == 2) return []; // gibt es an diesem Gerät nicht
                return status == 0 ? pdu.Variables : throw new CardException(status == 16 ? "Der SNMP-Benutzer darf den Zustand nicht lesen" : $"Das Gerät meldet den SNMP-Fehler {status}");
            }
            catch (Exception ex) when (ex is OperationCanceledException or Lextm.SharpSnmpLib.Messaging.TimeoutException or SocketException && !ct.IsCancellationRequested)
            {
                if (attempt < Attempts) continue;
                throw new CardException($"Die Karte antwortet nicht über SNMP (UDP {endpoint.Port})", other: true);
            }
            catch (Exception ex) when (ex is SnmpException or ArgumentException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
            {
                throw new CardException("Die Antwort über SNMP ließ sich nicht lesen. Stimmen Kennwörter und Verfahren?");
            }
        }
    }

    private IPrivacyProvider Provider()
    {
        if (login.Password.Length == 0) return DefaultPrivacyProvider.DefaultPair;
        var password = new OctetString(login.Password, Encoding.UTF8);
        IAuthenticationProvider auth = login.Method switch
        {
#pragma warning disable CS0618 // Veraltet, aber ältere Karten können nichts anderes.
            "MD5" => new MD5AuthenticationProvider(password), "SHA-1" => new SHA1AuthenticationProvider(password),
#pragma warning restore CS0618
            "SHA-512" => new SHA512AuthenticationProvider(password), _ => new SHA256AuthenticationProvider(password),
        };
        if (login.Secret.Length == 0) return new DefaultPrivacyProvider(auth);
        var secret = new OctetString(login.Secret, Encoding.UTF8);
        return login.Cipher switch
        {
#pragma warning disable CS0618
            "DES" => new DESPrivacyProvider(secret, auth),
#pragma warning restore CS0618
            "AES-256" => new AES256PrivacyProvider(secret, auth), _ => new AESPrivacyProvider(secret, auth),
        };
    }
}
