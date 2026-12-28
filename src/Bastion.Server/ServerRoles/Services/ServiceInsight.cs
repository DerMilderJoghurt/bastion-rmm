using System.Globalization;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Etwas, das Aufmerksamkeit braucht. Steht oben auf der Übersicht des Dienstes, der schlimmste auch als Punkt im Menü.</summary>
/// <param name="Tone">bad, warn oder info.</param>
/// <param name="Table">Unterreiter, zu dem der Knopf führt.</param>
/// <param name="Id">Zeile dort, für <paramref name="Op"/>.</param>
/// <param name="Op">Aktion aus der Beschreibung, die der Knopf öffnet.</param>
/// <param name="Instance">Nur zeigen, wenn diese Instanz gewählt ist, leer = immer.</param>
public sealed record ServiceHint(string Tone, string Title, string Text, string Table = "", string Id = "", string Op = "", string Instance = "");
/// <summary>Zahl auf der Übersicht.</summary>
public sealed record ServiceTile(string Title, string Value, string Text = "", string Tone = "", string Table = "", string Instance = "");
/// <param name="Type">Leer = Text, mono = Kennung, badge = farbig nach <paramref name="Tone"/>, percent = Balken.</param>
public sealed record ServiceFact(string Title, string Value, string Type = "", string Tone = "");
/// <summary>Karte mit Angaben zum Server.</summary>
/// <param name="Op">Aktion hinter dem Knopf der Karte.</param>
/// <param name="Values">Womit das Fenster dazu ausgefüllt ist: Feld → Wert.</param>
public sealed record ServiceCard(string Title, IReadOnlyList<ServiceFact> Facts, string Op = "", IReadOnlyDictionary<string, string>? Values = null, string Instance = "");

/// <summary>Was der Server aus dem Stand eines Dienstes abliest. Neue Grenzen brauchen deshalb keinen neuen Agent.</summary>
/// <param name="Stand">Kurzer Satz für die Kachel, wenn alles in Ordnung ist.</param>
public sealed record ServiceInsight(string Stand, IReadOnlyList<ServiceHint> Hints, IReadOnlyList<ServiceTile> Tiles, IReadOnlyList<ServiceCard> Cards)
{
    private static int Rank(string tone) => tone switch { "bad" => 0, "warn" => 1, _ => 2 };
    public IEnumerable<ServiceHint> ByUrgency => Hints.OrderBy(h => Rank(h.Tone));
    public ServiceHint? Worst => ByUrgency.FirstOrDefault(h => Rank(h.Tone) < 2);
}

/// <summary>Sammelt Hinweise, Zahlen und Angaben zu einem Dienst ein.</summary>
public sealed class InsightBuilder(ServiceStateDto state, DateTimeOffset now)
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    private readonly List<ServiceHint> _hints = [];
    private readonly List<ServiceTile> _tiles = [];
    private readonly List<ServiceCard> _cards = [];

    public DateTimeOffset Now => now;
    public ServiceStateDto State => state;
    public IReadOnlyList<Dictionary<string, object?>> Rows(string table) => state.Tables.GetValueOrDefault(table) ?? [];
    /// <summary>Alle Zeilen, auch die, die nicht mitkamen.</summary>
    public int Count(string table) => state.Cut?.GetValueOrDefault(table) is > 0 and var all ? all : Rows(table).Count;
    public bool Has(string table) => state.Tables.ContainsKey(table);

    public string? Text(string fact) => state.Facts.GetValueOrDefault(fact) is { } v ? v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
    public double? Number(string fact) => Number(state.Facts.GetValueOrDefault(fact));
    public bool? Yes(string fact) => state.Facts.GetValueOrDefault(fact) switch { bool b => b, long n => n != 0, _ => null };
    public DateTimeOffset? Time(string fact) => Time(state.Facts.GetValueOrDefault(fact));

    public static double? Number(object? value) => value switch { long n => n, double d => d, string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => n, _ => null };
    public static double? Number(IReadOnlyDictionary<string, object?> row, string column) => Number(row.GetValueOrDefault(column));
    public static string Text(IReadOnlyDictionary<string, object?> row, string column) => row.GetValueOrDefault(column) is { } v ? v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";
    public static bool On(IReadOnlyDictionary<string, object?> row, string column) => row.GetValueOrDefault(column) is long n && n != 0;
    public static DateTimeOffset? Time(object? value) => value is long ms && ms is > 0 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
    public static DateTimeOffset? Time(IReadOnlyDictionary<string, object?> row, string column) => Time(row.GetValueOrDefault(column));

    public static string N(double value) => value.ToString(value == Math.Floor(value) ? "N0" : "N1", De);
    /// <summary>„1 Bereich“ oder „3 Bereiche“.</summary>
    public static string N(double count, string one, string many) => count == 1 ? one : $"{N(count)} {many}";
    public static string Bytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        var i = 0;
        while (Math.Abs(bytes) >= 1000 && i < units.Length - 1) { bytes /= 1024; i++; }
        return $"{bytes.ToString(bytes >= 100 || i == 0 ? "N0" : "N1", De)} {units[i]}";
    }
    public static string At(DateTimeOffset at) => at.ToLocalTime().ToString("dd.MM.yyyy, HH:mm", De);
    public static string Day(DateTimeOffset at) => at.ToLocalTime().ToString("dd.MM.yyyy", De);
    /// <summary>Ganze Tage bis dahin, vergangen = negativ.</summary>
    public int DaysTo(DateTimeOffset at) => (int)Math.Floor((at - now).TotalDays);
    public static string Names(IEnumerable<string> names, int show = 3)
    {
        var all = names.Where(n => n.Length > 0).ToList();
        return all.Count <= show ? string.Join(", ", all) : $"{string.Join(", ", all.Take(show))} und {N(all.Count - show)} weitere";
    }
    public static string PercentTone(double percent) => percent >= 90 ? "bad" : percent >= 80 ? "warn" : "";

    // ---- Eintragen ----
    public InsightBuilder Bad(string title, string text, string table = "", string id = "", string op = "", string instance = "") => Hint("bad", title, text, table, id, op, instance);
    public InsightBuilder Warn(string title, string text, string table = "", string id = "", string op = "", string instance = "") => Hint("warn", title, text, table, id, op, instance);
    public InsightBuilder Info(string title, string text, string table = "", string id = "", string op = "", string instance = "") => Hint("info", title, text, table, id, op, instance);
    private InsightBuilder Hint(string tone, string title, string text, string table, string id, string op, string instance) { _hints.Add(new(tone, title, text, table, id, op, instance)); return this; }

    public InsightBuilder Tile(string title, string value, string text = "", string tone = "", string table = "", string instance = "") { _tiles.Add(new(title, value, text, tone, table, instance)); return this; }

    /// <summary>Angaben ohne Wert fallen weg, eine leere Karte auch.</summary>
    public InsightBuilder Card(string title, IEnumerable<ServiceFact?> facts, string op = "", IReadOnlyDictionary<string, string>? values = null, string instance = "")
    {
        var known = facts.OfType<ServiceFact>().ToList();
        if (known.Count > 0) _cards.Add(new(title, known, op, values, instance));
        return this;
    }
    public static ServiceFact? F(string title, string? value, string type = "", string tone = "") => string.IsNullOrEmpty(value) ? null : new(title, value, type, tone);
    public static ServiceFact? F(string title, bool? value, string yes = "Ja", string no = "Nein", string yesTone = "", string noTone = "")
        => value is not { } b ? null : new(title, b ? yes : no, (b ? yesTone : noTone).Length > 0 ? "badge" : "", b ? yesTone : noTone);

    /// <summary>Dienste, die von selbst laufen sollten und es nicht tun. Gilt für jeden Dienst gleich.</summary>
    private void Stopped(ServerService service)
    {
        foreach (var row in Rows(ServerServices.ServiceTable.Key).Where(r => Text(r, "tone") == "bad"))
            Bad($"Der Dienst „{Text(row, "title")}“ läuft nicht", $"Er sollte von selbst starten. Solange er steht, geht „{service.Title}“ ganz oder teilweise nicht.", ServerServices.ServiceTable.Key, Text(row, "id"), "service.start", Text(row, "instance"));
    }

    private void Failed()
    {
        foreach (var run in Rows(ServerServices.RunTable.Key).Where(r => Text(r, "tone") == "bad" && Time(r, "start") > now.AddDays(-2)).Take(3))
            Warn($"„{Text(run, "title")}“ ist fehlgeschlagen", Text(run, "message") is { Length: > 0 } why ? why : "Das Gerät nannte keinen Grund.", ServerServices.RunTable.Key, instance: Text(run, "instance"));
    }

    internal ServiceInsight Done(ServerService service, string stand)
    {
        Stopped(service);
        Failed();
        // Exchange teilt sich Hinweise mit den Datenbanken, kann aber nicht jede ihrer Aktionen.
        var known = service.AllOps.Select(o => o.Key).ToHashSet();
        return new(stand, [.. new ServiceInsight("", _hints, [], []).ByUrgency.Select(h => h.Op.Length == 0 || known.Contains(h.Op) ? h : h with { Op = "" })], _tiles, _cards);
    }
}

/// <summary>Je Dienst eine Funktion, die aus dem Stand abliest, was wichtig ist.</summary>
public static partial class ServiceInsights
{
    /// <returns>Kurzer Satz für die Kachel, wenn alles in Ordnung ist.</returns>
    public delegate string Reader(InsightBuilder i);

    private static class Book
    {
        public static readonly IReadOnlyDictionary<string, Reader> Items = new Dictionary<string, Reader> { ["dhcp"] = Dhcp, ["dns"] = Dns, ["files"] = Files, ["print"] = Print, ["rds"] = Rds, ["mssql"] = Mssql, ["postgres"] = Postgres, ["mysql"] = Mysql, ["exchange"] = Exchange, ["web"] = Web, ["wsus"] = Wsus, ["ca"] = Ca, ["cluster"] = Cluster, ["replica"] = Replica, ["vmware"] = Vmware };
    }

    public static bool Knows(string service) => Book.Items.ContainsKey(service);

    public static ServiceInsight Of(ServerService service, ServiceStateDto state, DateTimeOffset now)
    {
        var builder = new InsightBuilder(state, now);
        return builder.Done(service, Book.Items.GetValueOrDefault(service.Key)?.Invoke(builder) ?? "");
    }

    /// <summary>Zustand für Menü, Kachel und Punkt am Reiter.</summary>
    public static RoleStand? Stand(ServerService service, string? json, DateTimeOffset now)
    {
        if (ServiceStore.Read(json) is not { } state) return null;
        var insight = Of(service, state, now);
        return insight.Worst is { } worst ? new(worst.Title, worst.Tone == "bad" ? RoleStand.Bad : RoleStand.Warn) : new(insight.Stand);
    }
}
