using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.CustomFields;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Packages;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// „Gerät ersetzen“ (ab 0.114.0): Ein neues Gerät übernimmt vom alten, was jemand dort von Hand gepflegt hat. Beide Einträge bleiben, am alten ändert sich nichts außer den Jobs, die es
/// allein hatte. Verlauf, Kennwörter und BitLocker-Schlüssel gehören zum alten Gerät und bleiben dort. Dasselbe Gerät nach einer Neuinstallation ist ein anderer Fall, siehe <see cref="DeviceReturn"/>.
/// </summary>
public sealed class DeviceReplace(BastionDbContext db, AssignmentStore assignments, CheckService checks, JobService jobs, PackageService packages, ExtensionCatalog extensions, CustomFieldService fields, AuditLog audit, TimeProvider time)
{
    public const string Tags = "tags", Fields = "fields", Notes = "notes", Contact = "contact", Rules = "assignments", OwnJobs = "jobs", OwnChecks = "checks", Monitor = "monitor", Software = "software";
    public static readonly IReadOnlyList<string> Parts = [Tags, Fields, Notes, Contact, Rules, OwnJobs, OwnChecks, Monitor, Software];
    private const int MaxTags = 20, MaxNotes = 8000;

    /// <summary>Was es zu einem Teil gibt.</summary>
    /// <param name="Names">Was davon neu dazukommt. Leer = nichts zu tun.</param>
    /// <param name="Right">Fehlendes Recht, null = darf.</param>
    /// <param name="Hint">Was dabei anders ist als erwartet.</param>
    public sealed record Part(string Key, IReadOnlyList<string> Names, string? Right = null, string? Hint = null);
    /// <param name="Problem">Warum es sich auf dem neuen Gerät nicht installieren lässt, null = geht.</param>
    /// <param name="System">Paket des Betriebssystems, davon gibt es unter Linux Hunderte. Nicht vorausgewählt.</param>
    public sealed record Program(string Id, string Name, string Version, string Source, string? Problem, bool System);
    /// <param name="ByHand">Programme, die keine Paketquelle kennt.</param>
    /// <param name="Workflows">Workflows, die das alte Gerät namentlich nennen. Die ändert nur ihr Verfasser.</param>
    public sealed record Plan(IReadOnlyList<Part> Parts, IReadOnlyList<Program> Programs, IReadOnlyList<string> ByHand, int Workflows, bool NoSoftware);

    /// <summary>Recht, das ein Teil zusätzlich zu „Gerät durch ein neues ersetzen“ braucht. Das meiste gehört dort schon dazu.</summary>
    internal static string? RightOf(string part) => part switch
    {
        Rules => Permissions.AssignmentsEditChange, OwnJobs => Permissions.JobsManageEdit, OwnChecks => Permissions.ChecksEditChange, Monitor => Permissions.DevicesEditNetdetails, Software => Permissions.SoftwareInstallNew, _ => null,
    };

    private static bool May(EffectiveAccess access, string part, Guid? customer) => RightOf(part) is not { } right || (part == Rules ? access.HasGlobal(right) : access.Has(right, customer));

    // ---------- Vorschau ----------

    public async Task<Plan> PlanAsync(AgentEntity from, AgentEntity to, EffectiveAccess access, CancellationToken ct)
    {
        var customer = to.Site?.CustomerId;
        Part Of(string key, IEnumerable<string> names, string? hint = null) => new(key, [.. names], May(access, key, customer) ? null : RightOf(key), hint);
        var (programs, byHand, none) = await ProgramsAsync(from, to, access, ct);
        var contact = from.ContactUserId is { } c && c != to.ContactUserId ? await db.Users.AsNoTracking().Where(u => u.Id == c).Select(u => u.DisplayName != "" ? u.DisplayName : u.Username).FirstOrDefaultAsync(ct) : null;
        var links = await LinksAsync(from, to, ct);
        var (rules, packs, globals) = await NamedAsync(from.Id, to.Id, ct);
        var moved = await JobsAsync(from.Id, to, ct);
        List<Part> parts =
        [
            Of(Tags, NewTags(from, to)), Of(Fields, (await FieldsAsync(from, to, ct)).Select(f => f.Field.Name), "Ein Wert, den das neue Gerät schon hat, bleibt."),
            Of(Notes, Merge(from.Notes, to.Notes) == to.Notes ? [] : [Short(from.Notes)], to.Notes.Length > 0 ? "Kommt unter die Notizen des neuen Geräts." : null),
            Of(Contact, [.. contact is null ? [] : new[] { contact }, .. links.Select(l => l.Title.Length > 0 ? l.Title : l.Url)]),
            Of(Rules, [.. rules.Select(r => r.Name), .. packs.Select(p => p.Name), .. globals is null ? [] : new[] { "Globale Ausnahmen" }], "Nur, wo das alte Gerät namentlich steht. Alles andere gilt von selbst, sobald Tags, Kunde und Standort passen."),
            Of(OwnJobs, moved.Select(j => j.Name), "Ein Job nur für das alte Gerät zieht um. Bei den anderen kommt das neue dazu."),
            Of(OwnChecks, (await ChecksAsync(from.Id, to.Id, ct)).Select(x => x.Name)),
            Of(Monitor, await db.NetworkDevices.AsNoTracking().Where(d => d.MonitorId == from.Id).OrderBy(d => d.Name).Select(d => d.Name).ToListAsync(ct), "Das neue Gerät überwacht sie dann statt des alten."),
            Of(Software, programs.Where(p => p.Problem is null).Select(p => p.Name)),
        ];
        var old = from.Id.ToString();
        return new(parts, programs, byHand, await db.Workflows.CountAsync(w => w.DefinitionJson.Contains(old), ct), none);
    }

    private static string Short(string text) => text.Trim().Split('\n')[0] is var line && line.Length > 80 ? line[..79] + "…" : line.Trim();

    internal static List<string> NewTags(AgentEntity from, AgentEntity to) => [.. from.Tags.Except(to.Tags, StringComparer.OrdinalIgnoreCase).Take(Math.Max(0, MaxTags - to.Tags.Count))];

    /// <summary>Die alten Notizen unter die neuen. Stehen sie dort schon, bleibt es dabei.</summary>
    internal static string Merge(string old, string now)
    {
        old = old.Trim();
        if (old.Length == 0 || now.Contains(old, StringComparison.Ordinal)) return now;
        var text = now.Trim().Length == 0 ? old : $"{now.TrimEnd()}\n\n{old}";
        return text.Length > MaxNotes ? text[..MaxNotes] : text;
    }

    private async Task<List<(CustomFieldEntity Field, CustomFieldValueEntity Value)>> FieldsAsync(AgentEntity from, AgentEntity to, CancellationToken ct)
    {
        var values = await db.CustomFieldValues.AsNoTracking().Where(v => v.Scope == "device" && v.TargetId == from.Id && !v.Scripted).ToDictionaryAsync(v => v.FieldId, ct);
        if (values.Count == 0) return [];
        // Was das Skript eines Felds am neuen Gerät gefunden hat, stimmt dort besser als der alte Wert.
        return [.. (await fields.PanelAsync("device", to.Id, CustomFieldRules.KindOf(to), true, ct)).Rows.Where(r => r.CanSet && r.Own is null && values.ContainsKey(r.Field.Id)).Select(r => (r.Field, values[r.Field.Id]))];
    }

    private async Task<List<DeviceLinkEntity>> LinksAsync(AgentEntity from, AgentEntity to, CancellationToken ct)
        => [.. (await db.DeviceLinks.AsNoTracking().Where(l => l.AgentId == from.Id).OrderBy(l => l.Title).ToListAsync(ct)).ExceptBy(await db.DeviceLinks.Where(l => l.AgentId == to.Id).Select(l => l.Url).ToListAsync(ct), l => l.Url)];

    // ---------- Zuweisungen ----------

    /// <summary>Zuweisungen, Check-Pakete und globale Ausnahmen, in denen das alte Gerät namentlich steht und das neue noch nicht.</summary>
    private async Task<(List<AssignmentRuleEntity> Rules, List<CheckPackageEntity> Packages, List<AssignmentException>? Globals)> NamedAsync(Guid from, Guid to, CancellationToken ct)
    {
        var rules = (await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).OrderBy(r => r.Name).ToListAsync(ct)).Where(r => Extend(assignments.Read(r), from, to) is not null).ToList();
        var packs = (await db.CheckPackages.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct)).Where(p => Extend(p, from, to)).ToList();
        return (rules, packs, Beside(await GlobalExceptions.LoadAsync(db, ct), from, to));
    }

    /// <summary>Nimmt das neue Gerät überall dort auf, wo das alte namentlich steht: „ist“ wird zu „ist eines von“.</summary>
    /// <returns>true, wenn sich etwas geändert hat.</returns>
    internal static bool Extend(FilterNode? filter, Guid from, Guid to)
    {
        var changed = false;
        foreach (var n in filter?.Descendants() ?? [])
        {
            if (n.Field != "devicePick") continue;
            var ids = (n.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(v => v != Guid.Empty).ToList();
            if (!ids.Contains(from) || ids.Contains(to)) continue;
            n.Value = string.Join(", ", ids.Append(to));
            n.Cmp = n.Cmp switch { "eq" => "in", "neq" => "notin", var other => other };
            changed = true;
        }
        return changed;
    }

    /// <returns>Die Ausnahmen mit dem neuen Gerät neben dem alten, null = nichts zu tun.</returns>
    internal static List<AssignmentException>? Beside(IReadOnlyList<AssignmentException> list, Guid from, Guid to)
        => list.FirstOrDefault(e => e.Kind == "device" && e.Id == from) is { } old && !list.Any(e => e.Kind == "device" && e.Id == to) ? [.. list, old with { Id = to }] : null;

    private static AssignmentState? Extend(AssignmentState state, Guid from, Guid to)
    {
        var changed = false;
        foreach (var r in state.Rules ?? []) changed |= Extend(r.Filter, from, to);
        if (Beside(state.Exceptions ?? [], from, to) is { } more) (state, changed) = (state with { Exceptions = more }, true);
        return changed ? state : null;
    }

    private static bool Extend(CheckPackageEntity package, Guid from, Guid to)
    {
        var branches = package.Branches;
        var changed = false;
        foreach (var b in branches.Rules) changed |= Extend(b.Filter, from, to);
        if (changed) package.Branches = branches;
        if (Beside(AssignmentException.Parse(package.ExceptionsJson), from, to) is not { } more) return changed;
        package.ExceptionsJson = AssignmentException.Serialize(more);
        return true;
    }

    private async Task<string?> RulesAsync(AgentEntity from, AgentEntity to, EffectiveAccess access, string by, List<string> done, CancellationToken ct)
    {
        const string note = "Gerät ersetzt";
        var (rules, packs, globals) = await NamedAsync(from.Id, to.Id, ct);
        foreach (var id in rules.Select(r => r.Id))
        {
            if (await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } rule || Extend(assignments.Read(rule), from.Id, to.Id) is not { } state) continue;
            // Läuft eine Testphase, gilt es in beiden Fassungen.
            if (await assignments.PilotAsync(id, ct) is { } pilot && Extend(assignments.Read(pilot), from.Id, to.Id) is { } tested) AssignmentStore.Apply(pilot, tested);
            if (await assignments.SaveAsync(rule, state, access, by, ct, note) is { } problem) return problem;
        }
        if (packs.Count > 0)
        {
            var (ids, now) = (packs.ConvertAll(p => p.Id), time.GetUtcNow());
            foreach (var p in await db.CheckPackages.Where(p => ids.Contains(p.Id)).ToListAsync(ct))
                if (Extend(p, from.Id, to.Id)) (p.UpdatedUtc, p.UpdatedBy) = (now, AgentHub.Clip(by, 64));
            await db.SaveChangesAsync(ct);
            await checks.ChangedAsync(db, ct);
        }
        if (globals is not null) await assignments.SaveGlobalsAsync(globals, ct);
        if (rules.Count + packs.Count > 0 || globals is not null) done.Add($"Zuweisungen: {string.Join(", ", [.. rules.Select(r => r.Name), .. packs.Select(p => p.Name), .. globals is null ? [] : new[] { "Globale Ausnahmen" }])}");
        return null;
    }

    // ---------- Jobs und Checks ----------

    /// <summary>Jobs, in denen das alte Gerät einzeln steht. Was schon vorbei ist und geplante Neustarts gehören nicht dazu.</summary>
    private async Task<List<JobEntity>> JobsAsync(Guid from, AgentEntity to, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return [.. (await db.Jobs.Where(j => j.Devices.Contains(from) && !j.Devices.Contains(to.Id) && j.CancelledUtc == null).OrderBy(j => j.Name).ToListAsync(ct))
            .Where(j => j.Schedule != JobPlan.Once || j.Kind != JobKinds.Power && j.OnceAt > now.LocalDateTime).Where(j => JobRules.Unfit(j, JobRules.Options(j), to.OsPlatform) is null)];
    }

    /// <summary>Eigene Checks des alten Geräts, die das neue noch nicht hat.</summary>
    private async Task<List<CheckEntity>> ChecksAsync(Guid from, Guid to, CancellationToken ct)
    {
        var all = await db.Checks.AsNoTracking().Where(c => (c.AgentId == from || c.AgentId == to) && c.PackageId == null && c.DeletedUtc == null).OrderBy(c => c.Name).ToListAsync(ct);
        var there = all.Where(c => c.AgentId == to).Select(c => (c.Sensor, c.Name, c.SettingsJson)).ToHashSet();
        return [.. all.Where(c => c.AgentId == from && !there.Contains((c.Sensor, c.Name, c.SettingsJson)))];
    }

    private async Task CopyChecksAsync(Guid from, Guid to, IReadOnlyList<CheckEntity> list, string by, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var c in list)
            db.Checks.Add(new()
            {
                Id = Guid.CreateVersion7(), AgentId = to, Sensor = c.Sensor, Name = c.Name, IntervalSeconds = c.IntervalSeconds, Live = c.Live, DailyAt = c.DailyAt, CatchUp = c.CatchUp, SettingsJson = c.SettingsJson, LimitsJson = c.LimitsJson,
                Confirm = c.Confirm, Enabled = c.Enabled, Silent = c.Silent, Position = c.Position, DetachedFrom = c.DetachedFrom, DetachedCheckId = c.DetachedCheckId, CreatedUtc = now, CreatedBy = AgentHub.Clip(by, 64), UpdatedUtc = now, UpdatedBy = AgentHub.Clip(by, 64),
            });
        // Was am alten Gerät von einem Paket abweicht, etwa ein dort ausgeschalteter Check. Ohne das liefe ein abgekoppelter Check doppelt.
        var known = await db.CheckOverrides.Where(o => o.AgentId == to).Select(o => o.CheckId).ToListAsync(ct);
        foreach (var o in await db.CheckOverrides.AsNoTracking().Where(o => o.AgentId == from && !known.Contains(o.CheckId)).ToListAsync(ct))
            db.CheckOverrides.Add(new() { CheckId = o.CheckId, AgentId = to, Paused = o.Paused, Silent = o.Silent, Removed = o.Removed, AtUtc = now, By = AgentHub.Clip(by, 64) });
        await db.SaveChangesAsync(ct);
    }

    // ---------- Programme ----------

    private async Task<(List<Program> Programs, List<string> ByHand, bool None)> ProgramsAsync(AgentEntity from, AgentEntity to, EffectiveAccess access, CancellationToken ct)
    {
        if (from.OsPlatform != to.OsPlatform || !access.Has(Permissions.UpdatesView, to.Site?.CustomerId) || !access.Has(Permissions.UpdatesView, from.Site?.CustomerId)) return ([], [], true);
        var stands = await packages.StandsAsync(db, [from.Id, to.Id], ct);
        var (old, now) = (stands[from.Id], stands[to.Id]);
        if ((await packages.DevicesAsync(db, db.Agents.Where(a => a.Id == to.Id), ct)).FirstOrDefault() is not { } device) return ([], [], true);
        var excepted = packages.Book.Excepted(device);
        List<Program> programs = [];
        foreach (var p in old.Packages.Values)
        {
            ConfigPackage wanted = new(p.Id, p.Name);
            if (now.Find(wanted) is not null || now.Elsewhere(wanted) is not null) continue;
            var source = PackageRules.SourceOf(extensions, p.Id);
            programs.Add(new(p.Id, p.Name, p.Version, source?.Label ?? "", ProblemOf(source, wanted, device, now, excepted), p.Id.StartsWith("apt:", StringComparison.Ordinal) || p.Id.StartsWith("dnf:", StringComparison.Ordinal)));
        }
        List<string> byHand = to.OsPlatform == "linux" ? [] : [.. old.Foreign().Select(f => f.Program.Name).Where(n => !programs.Exists(p => ProgramMatch.Same(p.Name, n)) && !old.Packages.Values.Any(p => ProgramMatch.Same(p.Name, n))
            && now.Elsewhere(new("name:" + n, n)) is null).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
        return ([.. programs.OrderBy(p => p.System).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)], byHand, old.Unknown && old.Packages.Count == 0 && byHand.Count == 0);
    }

    private static string? ProblemOf(PackageSource? source, ConfigPackage wanted, PackageDevice device, PackageStand now, HashSet<string> excepted)
        => !PackageRules.ValidId(wanted.Id) || source is null || !device.Fits(source) ? "Dafür gibt es hier keine Paketquelle."
            : excepted.Contains(wanted.Id) ? "Eine Ausnahme im Patchmanagement verbietet es."
            : source.Own && now.Own.Problem(wanted) is { } own ? PackageRules.Label(PackageRules.Skips, own) + "."
            : !now.Unknown && !source.Managers.Any(m => now.Managers.Contains(m) || now.Setup.Contains(m)) ? $"{source.Label} fehlt auf dem neuen Gerät." : null;

    // ---------- Übernehmen ----------

    /// <param name="parts">Teile aus <see cref="Parts"/>.</param>
    /// <param name="wanted">Pakete, die auf das neue Gerät sollen. Nur, was in der Vorschau steht, zählt.</param>
    /// <returns>Was geschehen ist, in Worten für den Activity Feed, und wie viele Installationen eingereiht sind. Problem = nicht alles ging.</returns>
    public async Task<(IReadOnlyList<string> Done, int Installs, string? Problem)> RunAsync(AgentEntity from, AgentEntity to, IReadOnlyCollection<string> parts, IReadOnlyCollection<string> wanted, EffectiveAccess access, string by, CancellationToken ct)
    {
        var customer = to.Site?.CustomerId;
        bool On(string part) => parts.Contains(part) && May(access, part, customer);
        List<string> done = [];
        string? problem = null;
        if (On(Fields))
        {
            var copied = await FieldsAsync(from, to, ct);
            foreach (var (field, value) in copied)
                try { await fields.CopyAsync(field, value, to.Id, by, ct); }
                catch (ArgumentException e) { problem ??= $"„{field.Name}“: {e.Message}"; }
            if (copied.Count > 0) done.Add($"eigene Felder: {string.Join(", ", copied.Select(f => f.Field.Name))}");
        }
        var me = await db.Agents.FirstAsync(a => a.Id == to.Id, ct);
        if (On(Tags) && NewTags(from, me) is { Count: > 0 } tags)
        {
            me.Tags = [.. me.Tags, .. tags];
            done.Add($"Tags: {string.Join(", ", tags)}");
        }
        if (On(Notes) && Merge(from.Notes, me.Notes) is var notes && notes != me.Notes)
        {
            me.Notes = notes;
            done.Add("Notizen");
        }
        if (On(Contact))
        {
            if (from.ContactUserId is { } contact && contact != me.ContactUserId) { me.ContactUserId = contact; done.Add("Ansprechpartner"); }
            var links = await LinksAsync(from, to, ct);
            foreach (var l in links) db.DeviceLinks.Add(new() { Id = Guid.CreateVersion7(), AgentId = to.Id, Title = l.Title, Url = l.Url, Description = l.Description, CreatedUtc = time.GetUtcNow() });
            if (links.Count > 0) done.Add($"Links: {string.Join(", ", links.Select(l => l.Title.Length > 0 ? l.Title : l.Url))}");
            var known = await db.Favorites.Where(f => f.Kind == "device" && f.TargetId == to.Id).Select(f => f.UserId).ToListAsync(ct);
            foreach (var user in await db.Favorites.Where(f => f.Kind == "device" && f.TargetId == from.Id && !known.Contains(f.UserId)).Select(f => f.UserId).ToListAsync(ct))
                db.Favorites.Add(new() { UserId = user, Kind = "device", TargetId = to.Id, CreatedUtc = time.GetUtcNow() });
        }
        await db.SaveChangesAsync(ct);

        if (On(OwnChecks) && await ChecksAsync(from.Id, to.Id, ct) is { Count: > 0 } own)
        {
            await CopyChecksAsync(from.Id, to.Id, own, by, ct);
            done.Add($"Checks: {string.Join(", ", own.Select(c => c.Name))}");
        }
        if (On(Monitor) && await db.NetworkDevices.Where(d => d.MonitorId == from.Id).ToListAsync(ct) is { Count: > 0 } watched)
        {
            foreach (var d in watched) d.MonitorId = to.Id;
            await db.SaveChangesAsync(ct);
            done.Add($"überwachte Netzwerkgeräte: {string.Join(", ", watched.Select(d => d.Name))}");
        }
        if (On(OwnJobs) && await JobsAsync(from.Id, to, ct) is { Count: > 0 } moved)
        {
            foreach (var j in moved)
            {
                j.Devices = JobRules.OnlyOne(j) ? [to.Id] : [.. j.Devices, to.Id];
                (j.UpdatedUtc, j.UpdatedBy) = (time.GetUtcNow(), AgentHub.Clip(by, 64));
            }
            await db.SaveChangesAsync(ct);
            await jobs.ChangedAsync(db);
            done.Add($"Jobs: {string.Join(", ", moved.Select(j => j.Name))}");
        }
        if (On(Rules)) problem ??= await RulesAsync(from, to, access, by, done, ct);
        // Tags, Felder und Notizen können entscheiden, welche Checks gelten.
        await checks.RefreshAsync(db, db.Agents.Where(a => a.Id == to.Id || a.Id == from.Id), ct);

        var installs = 0;
        if (On(Software) && wanted.Count > 0)
        {
            var chosen = (await ProgramsAsync(from, to, access, ct)).Programs.Where(p => p.Problem is null && wanted.Contains(p.Id)).ToList();
            foreach (var p in chosen)
                installs += (await packages.QueueAsync(db, [to.Id], new(p.Id, p.Name), PackageRules.Install, PackageRules.SourceOf(extensions, p.Id)!.Key, PackageRules.System, by, ct)).Jobs.Count;
            if (installs > 0)
            {
                _ = Task.Run(() => packages.RunAsync(CancellationToken.None), CancellationToken.None);
                done.Add($"Programme: {string.Join(", ", chosen.Select(p => p.Name))}");
            }
        }
        await audit.WriteAsync("device.replace", to, AgentHub.Clip($"von {from.Hostname}: {(done.Count == 0 ? "nichts zu übernehmen" : string.Join("; ", done))}", 1900), ct, error: problem);
        return (done, installs, problem);
    }
}
