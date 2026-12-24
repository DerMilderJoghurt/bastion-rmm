using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>Suchen, umbenennen, exportieren und Berechtigungen ansehen (ab 0.79.0). Suche und Export laufen im Hintergrund, der Browser holt den Stand ab.</summary>
[SupportedOSPlatform("windows")]
public static class RegistryTools
{
    /// <summary>So viel Text darf ein Export haben. Der ganze Zweig SOFTWARE ist je nach Gerät mehrere hundert MB groß.</summary>
    private const int MaxExport = 40_000_000;
    private const int Part = 60_000, HitsPerPart = 200;
    private static readonly TimeSpan Forgotten = TimeSpan.FromSeconds(40), Kept = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, Job> Jobs = new();

    private sealed class Job(string id)
    {
        public readonly string Id = id;
        public readonly CancellationTokenSource Stop = new();
        public readonly List<RegistryHitDto> Hits = [];
        public readonly StringBuilder Text = new();
        public RegistrySearcher? Search;
        public RegistryQuery? Query;
        public bool Export, Capped;
        public long Keys, Values;
        public string? Current, Error;
        public volatile bool Done;
        public DateTime Asked = DateTime.UtcNow;
    }

    public static AgentActionResult Run(IReadOnlyDictionary<string, string> args)
    {
        var path = args.GetValueOrDefault("path") ?? "";
        var user = args.GetValueOrDefault("user");
        return args.GetValueOrDefault("op") switch
        {
            "rename" => args.TryGetValue("name", out var name) ? RenameValue(path, user, name, args.GetValueOrDefault("to") ?? "") : RenameKey(path, user, (args.GetValueOrDefault("to") ?? "").Trim()),
            "permissions" => RegistryActions.With(path, user, writable: false, Permissions),
            "search" => Search(args.GetValueOrDefault("query") ?? ""),
            "export" => Export(path, user, args.GetValueOrDefault("id")),
            "state" => State(args.GetValueOrDefault("id") ?? "", int.TryParse(args.GetValueOrDefault("from"), out var from) ? Math.Max(0, from) : 0),
            "stop" => StopJob(args.GetValueOrDefault("id") ?? ""),
            _ => new(false, "Diesen Auftrag kennt der Agent nicht."),
        };
    }

    // ---- Umbenennen ----
    private static AgentActionResult RenameKey(string path, string? user, string to)
    {
        if (RegistryActions.KeyNameError(to) is { } wrong) return new(false, wrong);
        if (RegistryActions.Fixed(path, user) is { } no) return new(false, no);
        var split = RegistryActions.Split(path)!.Value;
        var full = $"{split.HiveName}\\{split.SubPath}";
        var leaf = full[(full.LastIndexOf('\\') + 1)..];
        return RegistryActions.With(full[..full.LastIndexOf('\\')], user, writable: true, (parent, _) =>
        {
            // Nur andere Groß- und Kleinschreibung ist erlaubt, sonst darf es den neuen Namen noch nicht geben.
            if (!to.Equals(leaf, StringComparison.OrdinalIgnoreCase) && parent.GetSubKeyNames().Contains(to, StringComparer.OrdinalIgnoreCase)) return new AgentActionResult(false, $"Einen Schlüssel „{to}“ gibt es hier schon.");
            RegistryNative.Rename(parent, leaf, to);
            return new AgentActionResult(true, $"Schlüssel {leaf} heißt jetzt {to}.");
        });
    }

    private static AgentActionResult RenameValue(string path, string? user, string name, string to)
    {
        if (name.Length == 0) return new(false, "Der Standardwert lässt sich nicht umbenennen.");
        if (to.Length is 0 or > 16383 || to.Contains('\0')) return new(false, "Ungültiger Name.");
        return RegistryActions.With(path, user, writable: true, (key, _) =>
        {
            if (key.GetValueNames().FirstOrDefault(n => n.Equals(to, StringComparison.OrdinalIgnoreCase)) is { } there)
            {
                if (!there.Equals(name, StringComparison.OrdinalIgnoreCase)) return new AgentActionResult(false, $"Einen Wert „{to}“ gibt es hier schon.");
                if (to == name) return new AgentActionResult(true, "Der Name ist unverändert.");
            }
            var (type, data) = RegistryNative.Raw(key, name);
            if (to.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                // Windows hält beide Schreibweisen für denselben Wert, deshalb erst weg und dann neu.
                key.DeleteValue(name);
                try { RegistryNative.Write(key, to, type, data); } catch { RegistryNative.Write(key, name, type, data); throw; }
            }
            else
            {
                RegistryNative.Write(key, to, type, data);
                key.DeleteValue(name);
            }
            return new AgentActionResult(true, $"Wert {name} heißt jetzt {to}.");
        });
    }

    // ---- Berechtigungen ----
    private static AgentActionResult Permissions(RegistryKey key, string path)
    {
        var security = key.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
            .Select(r => new RegistryRuleDto(UserHives.AccountName(r.IdentityReference.Value), r.AccessControlType == AccessControlType.Allow, RegistryRightsText.Name((int)r.RegistryRights),
                RegistryRightsText.Scope(r.InheritanceFlags.HasFlag(InheritanceFlags.ContainerInherit), r.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)), r.IsInherited)).ToList();
        var owner = security.GetOwner(typeof(SecurityIdentifier))?.Value;
        return new(true, path, JsonSerializer.Serialize(new RegistryAccessDto(path, owner is null ? "" : UserHives.AccountName(owner), security.AreAccessRulesProtected, rules), EventLogActions.Json));
    }

    // ---- Suche und Export ----
    private static AgentActionResult Search(string json)
    {
        RegistryQuery? query;
        try { query = JsonSerializer.Deserialize<RegistryQuery>(json, EventLogActions.Json); } catch (JsonException) { query = null; }
        if (query is null) return new(false, "Die Suche ist unvollständig.");
        if (query.Error() is { } wrong) return new(false, wrong);
        foreach (var root in query.Roots)
            if (RegistryActions.Split(root) is not { } s) return new(false, $"Unbekannter Zweig „{root}“.");
            else if (s.Hive == RegistryHive.CurrentUser && query.User is { Length: > 0 } sid && !UserHives.Loaded(sid))
                return new(false, "Dieser Benutzer ist nicht angemeldet. Solange Bastion seine Registrierung geladen hat, könnte er sich nicht richtig anmelden, deshalb geht die Suche dort nur, während er angemeldet ist.");
        return Start(job =>
        {
            var search = new RegistrySearcher(query, h => { lock (job.Hits) { if (job.Hits.Count >= RegistryQuery.MaxHits) return !(job.Capped = true); job.Hits.Add(h); return true; } }, job.Stop.Token);
            job.Search = search;
            foreach (var root in query.Roots)
            {
                if (search.Full) break;
                RegistryActions.With(root, query.User, writable: false, (key, path) => { search.Run(path, new Node(key, owned: false)); return true; });
            }
        }, job => job.Query = query);
    }

    private static AgentActionResult Export(string path, string? user, string? from)
    {
        if (string.IsNullOrEmpty(from))
        {
            if (RegistryActions.Split(path) is null) return new(false, "Unbekannter Hauptschlüssel.");
            return Start(job => RegistryActions.With(path, user, writable: false, (key, full) => { Write(job, full, key, deep: true); return true; }), job => job.Export = true);
        }
        if (!Jobs.TryGetValue(from, out var search) || search.Query is not { } query) return new(false, "Diese Suche kennt der Agent nicht mehr. Bitte neu suchen.");
        List<RegistryHitDto> hits;
        lock (search.Hits) hits = [.. search.Hits];
        return Start(job =>
        {
            foreach (var group in hits.GroupBy(h => h.Path, StringComparer.OrdinalIgnoreCase))
            {
                job.Stop.Token.ThrowIfCancellationRequested();
                try
                {
                    RegistryActions.With(group.Key, query.User, writable: false, (key, full) =>
                    {
                        // Ein Schlüssel kommt mit allen Werten mit, sonst nur die gefundenen.
                        Write(job, full, key, deep: false, group.Any(h => h.What == "key") ? null : group.Select(h => h.Name ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase));
                        return true;
                    });
                }
                catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
        }, job => job.Export = true);
    }

    private static void Write(Job job, string path, RegistryKey key, bool deep, HashSet<string>? only = null)
    {
        job.Stop.Token.ThrowIfCancellationRequested();
        job.Current = path; job.Keys++;
        var text = new StringBuilder(RegistryFile.Key(path));
        foreach (var name in key.GetValueNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (only?.Contains(name) == false) continue;
            var (type, data) = RegistryNative.Raw(key, name);
            text.Append(RegistryFile.Value(name, type, data));
            job.Values++;
        }
        lock (job.Text)
        {
            if (job.Text.Length == 0) job.Text.Append(RegistryFile.Head);
            job.Text.Append(text);
            if (job.Text.Length > MaxExport) throw new InvalidDataException("Der Schlüssel ist zu groß für einen Export über den Browser (mehr als 40 MB). Bitte einen kleineren Schlüssel wählen.");
        }
        if (!deep) return;
        foreach (var name in key.GetSubKeyNames().Where(n => path != "HKEY_USERS" || !UserHives.IsMount(n)).Order(StringComparer.OrdinalIgnoreCase))
        {
            RegistryKey? child;
            try { child = key.OpenSubKey(name); } catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { child = null; }
            if (child is null) { job.Capped = true; continue; }
            using (child) Write(job, $"{path}\\{name}", child, true);
        }
    }

    private static AgentActionResult Start(Action<Job> work, Action<Job> prepare)
    {
        foreach (var (id, old) in Jobs) if (old.Done && DateTime.UtcNow - old.Asked > Kept) Jobs.TryRemove(id, out _);
        if (Jobs.Values.Count(j => !j.Done) >= 3) return new(false, "Auf diesem Gerät laufen schon drei Suchen oder Exporte. Bitte warten, bis eine fertig ist.");
        while (Jobs.Count > 6 && Jobs.Values.Where(j => j.Done).MinBy(j => j.Asked) is { } oldest) Jobs.TryRemove(oldest.Id, out _);
        var job = new Job(Guid.NewGuid().ToString("N"));
        prepare(job);
        Jobs[job.Id] = job;
        // Wer das Fenster schließt, fragt nicht mehr nach. Dann braucht auch das Gerät nicht weiterzuarbeiten.
        var watch = new Timer(_ => { if (DateTime.UtcNow - job.Asked > Forgotten) job.Stop.Cancel(); }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        _ = Task.Run(() =>
        {
            try { Areas.Quietly(() => { work(job); return true; }); }
            catch (OperationCanceledException) { job.Error = "Abgebrochen."; }
            catch (Exception ex) { job.Error = RegistryActions.Reason(ex); }
            finally { watch.Dispose(); job.Asked = DateTime.UtcNow; job.Done = true; }
        });
        return Answer(new RegistryJobDto(job.Id, false, 0, 0, null, 0, null));
    }

    private static AgentActionResult State(string id, int from)
    {
        if (!Jobs.TryGetValue(id, out var job)) return new(false, "Diesen Vorgang kennt der Agent nicht mehr. Vielleicht wurde er neu gestartet.");
        job.Asked = DateTime.UtcNow;
        // Zuerst „fertig“ lesen: Was danach noch dazukommt, holt die nächste Abfrage.
        var done = job.Done;
        if (job.Export)
            lock (job.Text)
            {
                // Erst am Ende ist sicher, dass der Export vollständig ist.
                var text = done && job.Error is null && from < job.Text.Length ? job.Text.ToString(from, Math.Min(Part, job.Text.Length - from)) : "";
                var next = from + text.Length;
                return Answer(new RegistryJobDto(id, done && (job.Error is not null || next >= job.Text.Length), job.Keys, job.Values, job.Current, next, null, text, job.Capped, job.Error));
            }
        lock (job.Hits)
        {
            var hits = job.Hits.Skip(from).Take(HitsPerPart).ToList();
            var next = from + hits.Count;
            var search = job.Search;
            return Answer(new RegistryJobDto(id, done && next >= job.Hits.Count, search?.Keys ?? 0, search?.Values ?? 0, search?.Current, next, hits, Capped: job.Capped, Error: job.Error, Denied: search?.Denied ?? 0));
        }
    }

    private static AgentActionResult StopJob(string id)
    {
        if (Jobs.TryGetValue(id, out var job)) job.Stop.Cancel();
        return new(true, "Abgebrochen.");
    }

    private static AgentActionResult Answer(RegistryJobDto job) => new(true, "", JsonSerializer.Serialize(job, EventLogActions.Json));

    /// <summary>Ein echter Schlüssel für die Suche.</summary>
    private sealed class Node(RegistryKey key, bool owned) : IRegistryNode
    {
        public DateTimeOffset? Changed => RegistryNative.Changed(key);
        public IReadOnlyList<string> Keys => Try(key.GetSubKeyNames) ?? [];
        public IReadOnlyList<string> Names => Try(key.GetValueNames) ?? [];
        public RegistryValueDto? Value(string name) => Try(() => RegistryActions.Describe(key, name));
        public IRegistryNode? Open(string name) => Try(() => key.OpenSubKey(name)) is { } child ? new Node(child, owned: true) : null;
        public void Dispose() { if (owned) key.Dispose(); }

        // Während der Suche verschwinden Schlüssel und Werte, das ist normal.
        private static T? Try<T>(Func<T?> read) where T : class
        {
            try { return read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ObjectDisposedException) { return null; }
        }
    }
}

/// <summary>Rechte an einem Schlüssel in Worten.</summary>
internal static class RegistryRightsText
{
    private static readonly (int Bit, string Name)[] Single =
    [
        (0x1, "Werte lesen"), (0x2, "Werte setzen"), (0x4, "Unterschlüssel anlegen"), (0x8, "Unterschlüssel auflisten"), (0x10, "Benachrichtigen"), (0x20, "Verknüpfung anlegen"),
        (0x10000, "Löschen"), (0x20000, "Berechtigungen lesen"), (0x40000, "Berechtigungen ändern"), (0x80000, "Besitz übernehmen"),
    ];

    public static string Name(int rights)
    {
        // Vererbte Einträge stehen manchmal mit den allgemeinen Rechten da (GENERIC_ALL, GENERIC_READ, GENERIC_WRITE).
        if ((rights & 0x10000000) != 0) rights |= 0xF003F;
        if ((rights & unchecked((int)0x80000000)) != 0) rights |= 0x20019;
        if ((rights & 0x40000000) != 0) rights |= 0x20006;
        rights &= 0xF003F;
        return rights switch
        {
            0xF003F => "Vollzugriff",
            0x20019 => "Lesen",
            0x2001F or 0x3001F => "Lesen und Schreiben",
            0x20006 => "Schreiben",
            0 => "Keine",
            _ => string.Join(", ", Single.Where(s => (rights & s.Bit) != 0).Select(s => s.Name)),
        };
    }

    public static string Scope(bool inherits, bool only) => !inherits ? "Nur dieser Schlüssel" : only ? "Nur Unterschlüssel" : "Dieser Schlüssel und Unterschlüssel";
}
