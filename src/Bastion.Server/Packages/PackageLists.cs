using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.Data.Sqlite;

namespace Bastion.Server.Packages;

/// <summary>Liest die Listen der Paketquellen: den Index von WinGet, die JSON-Dateien von Homebrew und was die Agents aus APT und DNF schicken.</summary>
public static partial class PackageLists
{
    /// <summary>So viele Versionen je Paket stehen im Katalog, die neuesten zuerst.</summary>
    public const int MaxVersions = 30;
    internal const int MaxText = 48 * 1024 * 1024;

    // ---------- WinGet ----------

    /// <summary>
    /// Der Index von WinGet ist eine SQLite-Datenbank in einem MSIX-Paket. Tabellen und Spalten laut „Schema/1_0“ in microsoft/winget-cli:
    /// Jede Zeile in manifest ist eine Version und verweist auf ids, names, monikers und versions, Schlagwörter und Befehle hängen über eigene Tabellen daran.
    /// Neuere Ausgaben haben stattdessen eine Tabelle packages, dann steht nur die neueste Version im Katalog.
    /// </summary>
    public static List<PackageCatalogEntity> Winget(string msix, string folder)
    {
        var file = Path.Combine(folder, "winget-index.db");
        using (var zip = ZipFile.OpenRead(msix))
        {
            var entry = zip.GetEntry("Public/index.db") ?? throw new InvalidDataException("Im Paket fehlt der Index.");
            if (entry.Length > 512L * 1024 * 1024) throw new InvalidDataException("Der Index ist zu groß.");
            entry.ExtractToFile(file, overwrite: true);
        }
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            db.Open();
            return ReadWinget(db);
        }
        finally { File.Delete(file); }
    }

    internal static List<PackageCatalogEntity> ReadWinget(SqliteConnection db)
    {
        IEnumerable<T> Rows<T>(string sql, Func<SqliteDataReader, T> read)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            while (reader.Read()) yield return read(reader);
        }
        static string Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var tables = Rows("SELECT name FROM sqlite_master WHERE type = 'table'", r => Text(r, 0)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (tables.Contains("packages"))
            return [.. Rows("SELECT id, name, moniker, latest_version FROM packages", r => WingetPackage(Text(r, 0), Text(r, 1), Text(r, 2), [Text(r, 3)], [], [])).OfType<PackageCatalogEntity>()];
        if (!tables.Contains("manifest")) throw new InvalidDataException("Der Index von WinGet ist anders aufgebaut als erwartet.");
        var names = Rows("SELECT rowid, name FROM names", r => (r.GetInt64(0), Text(r, 1))).ToDictionary(x => x.Item1, x => x.Item2);
        var monikers = Rows("SELECT rowid, moniker FROM monikers", r => (r.GetInt64(0), Text(r, 1))).ToDictionary(x => x.Item1, x => x.Item2);
        var versions = Rows("SELECT rowid, version FROM versions", r => (r.GetInt64(0), Text(r, 1))).ToDictionary(x => x.Item1, x => x.Item2);
        var manifests = Rows("SELECT m.rowid, i.id, m.name, m.moniker, m.version FROM manifest m JOIN ids i ON i.rowid = m.id",
            r => (Row: r.GetInt64(0), Id: Text(r, 1), Name: names.GetValueOrDefault(r.GetInt64(2), ""), Moniker: r.IsDBNull(3) ? "" : monikers.GetValueOrDefault(r.GetInt64(3), ""), Version: versions.GetValueOrDefault(r.GetInt64(4), ""))).ToList();
        Dictionary<long, List<string>> Words(string table, string column) => !tables.Contains(table) || !tables.Contains(table + "_map") ? []
            : Rows($"SELECT m.manifest, w.{column} FROM {table}_map m JOIN {table} w ON w.rowid = m.{column}", r => (r.GetInt64(0), Text(r, 1))).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.Select(x => x.Item2).ToList());
        var (tags, commands) = (Words("tags", "tag"), Words("commands", "command"));
        List<PackageCatalogEntity> list = [];
        foreach (var g in manifests.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
        {
            // Name, Kurzname und Schlagwörter können sich mit jeder Version ändern, es zählt die neueste.
            var sorted = g.OrderDescending(Comparer<(long Row, string Id, string Name, string Moniker, string Version)>.Create((a, b) => PackageRules.Compare(a.Version, b.Version))).ToList();
            var newest = sorted[0];
            if (WingetPackage(newest.Id, newest.Name, newest.Moniker, sorted.Select(m => m.Version), tags.GetValueOrDefault(newest.Row) ?? [], commands.GetValueOrDefault(newest.Row) ?? []) is { } package) list.Add(package);
        }
        return list;
    }

    private static PackageCatalogEntity? WingetPackage(string id, string name, string moniker, IEnumerable<string> versions, List<string> tags, List<string> commands)
        => !PackageRules.ValidId("winget:" + id) ? null : new()
        {
            Manager = "winget", PackageId = id, Name = Clip(name.Length > 0 ? name : id, 300), Publisher = Clip(Publisher(id), 200), Moniker = Clip(moniker, 200), Tags = Clip(string.Join(' ', tags.Distinct(StringComparer.OrdinalIgnoreCase)), 2000), Commands = Clip(string.Join(' ', commands.Distinct()), 1000),
            Versions = [.. versions.Where(PackageRules.ValidVersion).Distinct().Take(MaxVersions)],
        };

    /// <summary>„TheDocumentFoundation.LibreOffice“ kommt von „The Document Foundation“. Den Namen selbst nennt der Index nicht.</summary>
    internal static string Publisher(string id) => Hump().Replace(id.Split('.')[0], " ").Trim();
    [GeneratedRegex(@"(?<=[a-z]{2})(?=[A-Z][a-z]{2})")] private static partial Regex Hump();

    // ---------- Homebrew ----------

    private sealed record BrewVersions(string? Stable);
    private sealed record Formula(string? Name, string? Desc, string? Homepage, BrewVersions? Versions, bool? Disabled, List<string>? Aliases);
    private sealed record Cask(string? Token, List<string>? Name, string? Desc, string? Homepage, string? Version, bool? Disabled);

    private static readonly JsonSerializerOptions Snake = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static async Task<List<PackageCatalogEntity>> BrewAsync(string manager, Stream json, CancellationToken ct)
    {
        List<PackageCatalogEntity> list = [];
        if (manager == "cask")
            await foreach (var c in JsonSerializer.DeserializeAsyncEnumerable<Cask>(json, Snake, ct))
            {
                if (c is { Token: { } token, Disabled: not true }) Add(token, c.Name?.FirstOrDefault() ?? token, c.Desc, c.Homepage, c.Version, c.Name?.Skip(1));
            }
        else
            await foreach (var f in JsonSerializer.DeserializeAsyncEnumerable<Formula>(json, Snake, ct))
            {
                if (f is { Name: { } name, Disabled: not true }) Add(name, name, f.Desc, f.Homepage, f.Versions?.Stable, f.Aliases);
            }
        return list;

        void Add(string id, string name, string? description, string? homepage, string? version, IEnumerable<string>? more)
        {
            if (!PackageRules.ValidId($"{manager}:{id}")) return;
            list.Add(new()
            {
                Manager = manager, PackageId = id, Name = Clip(name, 300), Publisher = Uri.TryCreate(homepage, UriKind.Absolute, out var uri) ? Clip(uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host, 200) : "",
                Description = Clip(description ?? "", 500), Tags = Clip(string.Join(' ', more ?? []), 2000), Versions = string.IsNullOrEmpty(version) ? [] : [Clip(version.Split(',')[0], 64)],
            });
        }
    }

    // ---------- APT und DNF ----------

    /// <summary>Führt die Repositorys einer Paketverwaltung zu einer Liste zusammen. Dasselbe Paket gibt es oft in mehreren.</summary>
    public static List<PackageCatalogEntity> Merge(string manager, IEnumerable<PackageFeedEntity> feeds)
    {
        Dictionary<string, (string Description, HashSet<string> Versions, SortedSet<string> Systems, List<string> Origins)> found = new(StringComparer.Ordinal);
        foreach (var f in feeds.Where(f => f.Data is not null))
        {
            if (Packed.ReadText(f.Data!, MaxText) is not { } text) continue;
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                if (Parse(line) is not { } p || !PackageRules.ValidId($"{manager}:{p.Name}")) continue;
                if (!found.TryGetValue(p.Name, out var known)) found[p.Name] = known = (p.Description, new(StringComparer.Ordinal), new(StringComparer.Ordinal), []);
                known.Versions.UnionWith(p.Versions);
                known.Systems.UnionWith(f.Systems);
                if (!known.Origins.Contains(f.Label)) known.Origins.Add(f.Label);
            }
        }
        return [.. found.Select(p => new PackageCatalogEntity
        {
            Manager = manager, PackageId = p.Key, Name = p.Key, Description = Clip(p.Value.Description, 500), Systems = [.. p.Value.Systems], Origin = Clip(string.Join(", ", p.Value.Origins), 500),
            Versions = [.. p.Value.Versions.Where(PackageRules.ValidVersion).OrderDescending(Comparer<string>.Create(PackageRules.Compare)).Take(MaxVersions)],
        })];
    }

    /// <summary>„curl⇥8.14.1-2 8.12.0-1⇥command line tool …“.</summary>
    private static (string Name, string[] Versions, string Description)? Parse(ReadOnlySpan<char> line)
    {
        var first = line.IndexOf('\t');
        if (first <= 0) return null;
        var rest = line[(first + 1)..];
        var second = rest.IndexOf('\t');
        return (line[..first].ToString(), (second < 0 ? rest : rest[..second]).ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries), second < 0 ? "" : rest[(second + 1)..].Trim().ToString());
    }

    /// <summary>Zeilen im Text, die ein Paket nennen.</summary>
    public static int Count(string text) => text.AsSpan().Count('\n');

    private static string Clip(string s, int max) => (CleanText.Of(s) ?? "") is var clean && clean.Length <= max ? clean : clean[..max];
}
