using System.Text.Json;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.LocalGroups;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Packages;
using Bastion.Server.Patching;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Eine Aktion aus „Dann“, so wie sie gespeichert ist.</summary>
/// <param name="Target">Regel oder „Sonst“.</param>
public sealed record AssignmentActionState(Guid Target, string Kind, string Json, string Summary);

/// <summary>
/// Eine Art von Aktion für „Dann“ (ab 0.70.2). Es gibt keine zweite Ablage: Aktionen lesen und schreiben genau das, was auch die Einstellungsseite
/// zeigt. Kommt etwas dazu, reicht eine weitere Klasse in <see cref="AssignmentActions"/>.
/// </summary>
public abstract class AssignmentAction(string key, string label, string hint, string type, string permission, string href)
{
    public string Key => key;
    public string Label => label;
    public string Hint => hint;
    /// <summary>Typ der Zuweisung, zu dem die Aktion gehört. „Alle“ passt immer.</summary>
    public string Type => type;
    public string Permission => permission;
    public string Href => href;
    /// <summary>null = lässt sich nur auf der eigenen Seite ändern.</summary>
    public virtual string? Partial => null;
    public abstract IEnumerable<AssignmentActionState> All();
    /// <summary>Überschrift auf der Seite der Zuweisung unter „Wird verwendet in“ (ab 0.98.0).</summary>
    public virtual string Plural => label;
    /// <summary>Damit lässt sich die verlinkte Seite öffnen.</summary>
    public virtual string ViewPermission => permission;
    /// <summary>Was die Zuweisung davon verteilt, mit Link dorthin. Wer mehrere Dinge auswählt, nennt jedes einzeln.</summary>
    public virtual IEnumerable<(string Name, string? Href)> Places(string json) => [(Summary(json) ?? label, href.Length > 0 ? href : null)];
    /// <summary>Für das Formular.</summary>
    public virtual object? Model(string? json) => null;
    /// <summary>Formular lesen. Bei einem Problem steht der Text für die Oberfläche in Problem.</summary>
    public virtual (string? Json, string? Problem) Read(IFormCollection form, string? before) => (null, "Diese Aktion lässt sich hier nicht ändern.");
    /// <summary>Kurz in Worten. null: Der Inhalt ist nicht zu gebrauchen.</summary>
    public abstract string? Summary(string json);
    /// <summary>Entscheidet zwischen Zuweisungen gleicher Priorität, das Kleinere gewinnt. Muss zu dem passen, was die Bereiche selbst tun.</summary>
    public virtual int Rank(string json) => 0;
    /// <summary>Mehrere Zuweisungen ergänzen sich hier, statt sich zu widersprechen.</summary>
    public virtual bool Adds => false;
    /// <param name="changes">Neuer Inhalt je Regel, null = entfernen.</param>
    public abstract Task SaveAsync(BastionDbContext db, IReadOnlyDictionary<Guid, string?> changes, CancellationToken ct);
}

public abstract class AssignmentAction<T>(string key, string label, string hint, string type, string permission, string href) : AssignmentAction(key, label, hint, type, permission, href) where T : class
{
    protected abstract IEnumerable<(Guid Target, T Rule)> Rules { get; }
    /// <summary>Womit eine neue Aktion anfängt.</summary>
    protected abstract T Fresh { get; }
    protected abstract string Text(T rule);
    protected abstract T Read(IFormCollection form, T before);
    protected virtual string? Problem(T rule) => null;
    protected virtual object View(T rule) => rule;
    protected abstract Task SaveAsync(BastionDbContext db, Guid target, T? rule, CancellationToken ct);
    protected virtual T Clean(T rule) => rule;
    protected virtual int Rank(T rule) => 0;

    private string Json(T rule) => JsonSerializer.Serialize(rule, JsonSerializerOptions.Web);
    protected T? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web) is { } rule ? Clean(rule) : null; }
        catch (JsonException) { return null; }
    }

    public override IEnumerable<AssignmentActionState> All() => Rules.Select(r => new AssignmentActionState(r.Target, Key, Json(r.Rule), Text(r.Rule)));
    public override object Model(string? json) => View(Parse(json) ?? Fresh);
    public override int Rank(string json) => Parse(json) is { } rule ? Rank(rule) : 0;
    public override string? Summary(string json) => Parse(json) is { } rule && Problem(rule) is null ? Text(rule) : null;
    public override (string? Json, string? Problem) Read(IFormCollection form, string? before)
    {
        var rule = Read(form, Parse(before) ?? Fresh);
        return Problem(rule) is { } problem ? (null, problem) : (Json(Clean(rule)), null);
    }
    public override async Task SaveAsync(BastionDbContext db, IReadOnlyDictionary<Guid, string?> changes, CancellationToken ct)
    {
        foreach (var (target, json) in changes) await SaveAsync(db, target, Parse(json), ct);
    }

    protected static bool On(IFormCollection form, string name) => form[name].Contains("true");
    protected static int Number(IFormCollection form, string name, int fallback) => int.TryParse(form[name].FirstOrDefault(), out var n) ? n : fallback;
}

/// <summary>Regeln, die es auf mehreren Ebenen gibt und die ihre eigene Seite haben.</summary>
internal sealed class ScopedAction<T>(string key, string label, string type, string permission, string href, ScopedRules<T> rules, Func<T, string> text, Func<T, int> rank, bool adds = false) : AssignmentAction(key, label, "", type, permission, href) where T : class, IScopedRule<T>, new()
{
    public override IEnumerable<AssignmentActionState> All() => rules.Assignments.Select(r => new AssignmentActionState(r.RuleId, Key, ScopedRules<T>.ToJson(r.Rule), text(r.Rule)));
    public override int Rank(string json) => rank(JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!);
    public override bool Adds => adds;
    public override string? Summary(string json)
    {
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)?.Clean() is { } rule ? text(rule) : null; }
        catch (JsonException) { return null; }
    }
    public override async Task SaveAsync(BastionDbContext db, IReadOnlyDictionary<Guid, string?> changes, CancellationToken ct)
    {
        foreach (var (target, json) in changes)
            await rules.SaveAsync(db, ScopedRules<T>.Assignment, target, json is null ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web), ct);
    }
}

internal sealed class InterfaceAction(InterfaceSettings settings) : AssignmentAction<InterfaceRule>("interface", "Agent-Oberfläche", "Ob Benutzer das Agent-Fenster sehen und was darin steht", "interface", Permissions.SettingsAgentui, "/settings/agent-interface")
{
    public override string Partial => "/Pages/Settings/_InterfaceRule.cshtml";
    protected override IEnumerable<(Guid, InterfaceRule)> Rules => settings.Assignments.Select(a => (a.RuleId, a.Rule));
    protected override InterfaceRule Fresh => settings.Global with { Enabled = true };
    protected override InterfaceRule Clean(InterfaceRule rule) => rule.Clean();
    protected override int Rank(InterfaceRule rule) => rule.Enabled ? 1 : 0;
    protected override object View(InterfaceRule rule) => new AgentInterfaceModel.Switches(rule);
    protected override string Text(InterfaceRule rule) => rule.Enabled ? $"Agent-Fenster an, {rule.Sections.Count} {(rule.Sections.Count == 1 ? "Bereich" : "Bereiche")}" : "Agent-Fenster aus";
    protected override InterfaceRule Read(IFormCollection form, InterfaceRule before) => AgentInterfaceModel.Rule(On(form, "enabled"), On(form, "servers"), On(form, "terminals"), On(form, "userUpdates"), On(form, "pinned"), On(form, "desktop"), On(form, "startMenu"), form["sections"].OfType<string>().ToArray(), form["order"].OfType<string>().ToArray(), form["home"].OfType<string>().ToArray());
    protected override Task SaveAsync(BastionDbContext db, Guid target, InterfaceRule? rule, CancellationToken ct) => settings.SaveAssignmentAsync(db, target, rule, ct);
}

internal sealed class RemoteAction(RemoteRules settings, Bastion.Server.RustDesk.RustDeskService rustDesk) : AssignmentAction<RemoteRule>("remote", "Fernwartung", "Welche Funktionen erlaubt sind, ob der Benutzer gefragt wird und was er sieht", "remote", Permissions.SettingsRemote, "/settings/remote")
{
    public override string Partial => "/Pages/Settings/_RemoteRule.cshtml";
    protected override IEnumerable<(Guid, RemoteRule)> Rules => settings.Assignments.Select(a => (a.RuleId, a.Rule));
    protected override RemoteRule Fresh => settings.Global.AsNew(inheritAccess: false) with { Access = RemoteRule.Ask, ServerAccess = RemoteRule.Ask };
    // Jede Funktion kommt von der ersten Zuweisung, die etwas dazu sagt. Mehrere ergänzen sich also.
    public override bool Adds => true;
    protected override RemoteRule Clean(RemoteRule rule) => rule.Clean();
    protected override int Rank(RemoteRule rule) => RemoteRules.Loose(rule) ? 1 : 0;
    protected override object View(RemoteRule rule) => new RemoteModel.Fields(rule, settings.ForGlobal);
    protected override string Text(RemoteRule rule) => rule.OwnSummary;
    protected override string? Problem(RemoteRule rule) => rule.SaysNothing ? "Die Fernwartung erbt noch alles. Leg mindestens eine Funktion oder Einstellung fest." : null;
    protected override RemoteRule Read(IFormCollection form, RemoteRule before) => RemoteModel.Read(form, before, global: false);
    protected override async Task SaveAsync(BastionDbContext db, Guid target, RemoteRule? rule, CancellationToken ct)
    {
        await settings.SaveAssignmentAsync(db, target, rule, ct);
        await rustDesk.RemoteChangedAsync(db, ct);
    }
}

internal sealed class PasswordAction(PasswordRules settings, AdminPasswordService service) : AssignmentAction<PasswordRule>("passwords", "Admin-Kennwörter", "Eigenes Admin-Konto mit wechselndem Kennwort", "passwords", Permissions.SettingsPasswords, "/settings/admin-passwords")
{
    public override string Partial => "/Pages/Settings/_PasswordRule.cshtml";
    protected override IEnumerable<(Guid, PasswordRule)> Rules => settings.Assignments;
    protected override PasswordRule Fresh => settings.Global with { Enabled = true };
    protected override PasswordRule Clean(PasswordRule rule) => rule.Clean();
    protected override int Rank(PasswordRule rule) => rule.Enabled ? 1 : 0;
    protected override string Text(PasswordRule rule) => rule.Summary;
    protected override string? Problem(PasswordRule rule) => AdminPasswordsModel.Invalid(rule);
    protected override PasswordRule Read(IFormCollection form, PasswordRule before) => new()
    {
        Enabled = On(form, "enabled"), Mode = form["mode"].FirstOrDefault() ?? PasswordRule.Own, Account = form["account"].FirstOrDefault() ?? "", OwnName = form["ownName"].FirstOrDefault() ?? "",
        Days = Number(form, "days", before.Days), Hours = Number(form, "hours", before.Hours), Length = Number(form, "length", before.Length), AskReason = On(form, "askReason"), Hide = On(form, "hide"), OnDemand = On(form, "onDemand"),
        OpenMinutes = Number(form, "openMinutes", before.OpenMinutes), OfflineMinutes = Number(form, "offlineMinutes", before.OfflineMinutes),
    };
    protected override async Task SaveAsync(BastionDbContext db, Guid target, PasswordRule? rule, CancellationToken ct)
    {
        if (await settings.SaveAsync(db, PasswordRules.Assignment, target, rule, ct)) service.Wake();
    }
}

/// <summary>Reihenfolge der Updates, einmal für den Agent und einmal für die Sensoren.</summary>
internal abstract class StageAction(string key, string label, string hint, string type, string href) : AssignmentAction<AgentStage>(key, label, hint, type, Permissions.AgentsReleasePlan, href)
{
    public sealed record Form(AgentStage Stage, string Title, string Hint);
    public override string Partial => "/Pages/Assignments/_StageAction.cshtml";
    protected abstract AgentRolloutSettings Order { get; }
    protected abstract Task StoreAsync(BastionDbContext db, AgentRolloutSettings order, CancellationToken ct);
    protected override IEnumerable<(Guid, AgentStage)> Rules => (Order.Stages ?? []).Where(s => s.RuleId is not null).Select(s => (s.RuleId!.Value, s with { RuleId = null }));
    protected override AgentStage Fresh => new(Days: 1);
    protected override string Text(AgentStage rule) => rule.Label;
    protected override int Rank(AgentStage rule) => AgentSchedule.Rank(rule);
    protected override string? Problem(AgentStage rule) => UpdateCards.ParseStage(null, rule.Days, rule.From, rule.To, out var problem) is null ? problem : null;
    protected override AgentStage Read(IFormCollection form, AgentStage before) => Number(form, "days", 0) is var days && days == AgentStage.Manual ? new(null, days)
        : new(null, days, form["from"].FirstOrDefault() is { Length: > 0 } from ? from : null, form["to"].FirstOrDefault() is { Length: > 0 } to ? to : null);
    protected override Task SaveAsync(BastionDbContext db, Guid target, AgentStage? rule, CancellationToken ct)
    {
        List<AgentStage> stages = [.. Order.Stages ?? []];
        var at = stages.FindIndex(s => s.RuleId == target);
        if (at < 0 && rule is null) return Task.CompletedTask;
        if (rule is null) stages.RemoveAt(at);
        else if (at < 0) stages.Add(rule with { RuleId = target });
        else stages[at] = rule with { RuleId = target };
        return StoreAsync(db, Order with { Stages = stages.Count == 0 ? null : stages }, ct);
    }
}

internal sealed class UpdateAction(AgentRollout rollout) : StageAction("agent", "Agent-Updates", "Wann die Geräte eine freigegebene Agent-Version bekommen", "agent", "/settings/agent-version")
{
    protected override AgentRolloutSettings Order => rollout.Settings;
    protected override object View(AgentStage rule) => new Form(rule, "Neue Agent-Version installieren", "Gezählt ab der Freigabe der Version unter Einstellungen, „Agent-Version“.");
    protected override Task StoreAsync(BastionDbContext db, AgentRolloutSettings order, CancellationToken ct) => rollout.SaveAsync(db, order, ct);
}

internal sealed class SensorUpdateAction(Bastion.Server.Sensors.SensorUpdates updates) : StageAction("sensors", "Sensor-Updates", "Wann die Geräte eine freigegebene Version eines Sensors bekommen", "sensors", "/settings/sensors")
{
    protected override AgentRolloutSettings Order => updates.Settings.Order;
    protected override object View(AgentStage rule) => new Form(rule, "Neue Sensor-Version verwenden", "Gezählt ab der Freigabe der Version unter Einstellungen, „Sensoren & Checks“.");
    protected override Task StoreAsync(BastionDbContext db, AgentRolloutSettings order, CancellationToken ct) => updates.SaveAsync(db, updates.Settings with { Rollout = order }, ct);
}

internal sealed class ToolUpdateAction(ToolUpdates updates) : StageAction("tools", "Zusatzprogramme", "Wann die Geräte eine freigegebene Version von PowerShell 7 und ffmpeg bekommen", "tools", "/settings/agent-tools")
{
    protected override AgentRolloutSettings Order => updates.Settings.Order;
    protected override object View(AgentStage rule) => new Form(rule, "Neue Version von PowerShell 7 und ffmpeg installieren", "Gezählt ab der Freigabe der Version unter Einstellungen, „Agent-Version“, „Zusatzprogramme“.");
    protected override Task StoreAsync(BastionDbContext db, AgentRolloutSettings order, CancellationToken ct) => updates.SaveAsync(db, updates.Settings with { Rollout = order }, ct);
}

/// <summary>Kennungen der Paketquellen, die für die Geräte gelten.</summary>
public sealed record PackageChoice(IReadOnlyList<string> Sources);

public sealed class PackageAction(PackageRepositories packages) : AssignmentAction<PackageChoice>("packages", "Paketquellen", "Welche Paketquellen die Geräte bekommen", "packages", Permissions.AgentsReleaseSources, "/settings/package-sources")
{
    public sealed record Form(IReadOnlyList<PackageRepository> All, IReadOnlyList<string> Chosen);
    public override string Partial => "/Pages/Assignments/_PackageAction.cshtml";
    protected override IEnumerable<(Guid, PackageChoice)> Rules => packages.All.SelectMany(r => (r.Rules ?? []).Select(rule => (rule, r.Id))).GroupBy(x => x.rule, x => x.Id).Select(g => (g.Key, new PackageChoice(g.ToList())));
    protected override PackageChoice Fresh => new([]);
    public override bool Adds => true;
    protected override PackageChoice Clean(PackageChoice rule) => new((rule.Sources ?? []).Where(s => packages.Find(s) is not null).Distinct().ToList());
    protected override object View(PackageChoice rule) => new Form(packages.All, rule.Sources);
    public override IEnumerable<(string, string?)> Places(string json) => (Parse(json)?.Sources ?? []).Select(s => packages.Find(s)?.Name).OfType<string>().Select(name => (name, (string?)Href));
    protected override string Text(PackageChoice rule) => string.Join(", ", rule.Sources.Select(s => packages.Find(s)?.Name).OfType<string>());
    protected override string? Problem(PackageChoice rule) => rule.Sources.Count == 0 ? "Bitte mindestens eine Paketquelle auswählen." : null;
    protected override PackageChoice Read(IFormCollection form, PackageChoice before) => new(form["source"].OfType<string>().ToList());
    protected override async Task SaveAsync(BastionDbContext db, Guid target, PackageChoice? rule, CancellationToken ct)
    {
        // Eine Quelle, die für alle Geräte gilt, hat keine Liste und bleibt so.
        foreach (var r in packages.All.ToList())
        {
            if (r.Rules is not { } rules) continue;
            var wanted = rule?.Sources.Contains(r.Id) == true;
            if (wanted != rules.Contains(target)) await packages.SaveAsync(db, r with { Rules = wanted ? [.. rules, target] : [.. rules.Where(x => x != target)] }, ct);
        }
    }
}

/// <summary>Check-Pakete, die auf die Geräte kommen (ab 0.76.0).</summary>
public sealed record CheckChoice(IReadOnlyList<Guid> Packages);

public sealed class CheckAction(CheckService checks) : AssignmentAction<CheckChoice>("checks", "Check-Pakete", "Welche Checks auf den Geräten laufen", "all", Permissions.ChecksEditPackages, "/check-packages")
{
    public sealed record Form(IReadOnlyList<CheckPackageEntity> All, IReadOnlyList<Guid> Chosen);
    public override string Partial => "/Pages/Assignments/_CheckAction.cshtml";
    protected override IEnumerable<(Guid, CheckChoice)> Rules => checks.Packages.Where(p => !p.Everywhere).SelectMany(p => p.Rules.Select(rule => (rule, p.Id))).GroupBy(x => x.rule, x => x.Id).Select(g => (g.Key, new CheckChoice(g.ToList())));
    protected override CheckChoice Fresh => new([]);
    public override bool Adds => true;
    protected override CheckChoice Clean(CheckChoice rule) => new((rule.Packages ?? []).Where(id => Find(id) is { Everywhere: false }).Distinct().ToList());
    protected override object View(CheckChoice rule) => new Form(checks.Packages, rule.Packages);
    protected override string Text(CheckChoice rule) => string.Join(", ", rule.Packages.Select(id => Find(id)?.Name).OfType<string>());
    protected override string? Problem(CheckChoice rule) => rule.Packages.Count == 0 ? "Bitte mindestens ein Check-Paket auswählen." : null;
    protected override CheckChoice Read(IFormCollection form, CheckChoice before) => new(form["package"].Select(v => Guid.TryParse(v, out var id) ? id : default).Where(id => id != default).ToList());
    public override string ViewPermission => Permissions.ChecksViewPackages;
    public override IEnumerable<(string, string?)> Places(string json) => (Parse(json)?.Packages ?? []).Select(Find).OfType<CheckPackageEntity>().Select(p => (p.Name, (string?)$"/check-packages/{p.Id}"));
    private CheckPackageEntity? Find(Guid id) => checks.Packages.FirstOrDefault(p => p.Id == id);
    protected override async Task SaveAsync(BastionDbContext db, Guid target, CheckChoice? rule, CancellationToken ct)
    {
        foreach (var package in await db.CheckPackages.Where(p => !p.Everywhere).ToListAsync(ct))
        {
            var wanted = rule?.Packages.Contains(package.Id) == true;
            if (wanted != package.Rules.Contains(target)) package.Rules = wanted ? [.. package.Rules, target] : [.. package.Rules.Where(x => x != target)];
        }
        await db.SaveChangesAsync(ct);
        await checks.LoadAsync(db, ct);
    }
}

/// <summary>Regelmäßige Wartung (ab 0.97.2). Für wen sie gerade gilt, steht unter „Wartungen“.</summary>
public sealed class MaintenanceAction(MaintenanceService maintenance) : AssignmentAction<MaintenanceRule>("maintenance", "Wartung", "Zu welchen Zeiten die Geräte in Wartung sind", "maintenance", Permissions.DevicesMaintenanceEdit, "/maintenance-windows")
{
    public override string Partial => "/Pages/Assignments/_MaintenanceAction.cshtml";
    public override bool Adds => true;
    protected override IEnumerable<(Guid, MaintenanceRule)> Rules => maintenance.Rules.Select(w => (w.RuleId!.Value, MaintenanceRule.Of(w)));
    protected override MaintenanceRule Fresh => MaintenanceRule.Fresh;
    protected override MaintenanceRule Clean(MaintenanceRule rule) => rule.Clean();
    protected override string Text(MaintenanceRule rule) => rule.Text;
    protected override string? Problem(MaintenanceRule rule) => rule.Problem;
    protected override MaintenanceRule Read(IFormCollection form, MaintenanceRule before) => new(form["maintName"].FirstOrDefault() ?? "", form["maintKind"].FirstOrDefault() ?? before.Kind, form["maintDay"].Sum(d => int.TryParse(d, out var bit) && bit is >= 0 and < 7 ? 1 << bit : 0),
        Number(form, "maintMonthDay", 1), FixedTime.Parse(form["maintStart"].FirstOrDefault()) ?? -1, Number(form, "maintMinutes", 0), !On(form, "maintAlarmsOnly"));
    protected override Task SaveAsync(BastionDbContext db, Guid target, MaintenanceRule? rule, CancellationToken ct) => maintenance.SaveRuleAsync(db, target, rule, ct);
}

/// <summary>Patch-Richtlinie, die für die Geräte gilt (ab 0.98.0).</summary>
public sealed record PatchChoice(Guid? Policy);

public sealed class PatchAction(PatchService patching, TimeProvider time) : AssignmentAction<PatchChoice>("patch", "Patch-Richtlinie", "Wie die Geräte ihre Windows-Updates bekommen", "patch", Permissions.PatchingManagePolicies, "/patch-management?tab=policies")
{
    public sealed record Form(IReadOnlyList<PatchPolicyEntity> All, Guid? Chosen);
    public override string Partial => "/Pages/Assignments/_PatchAction.cshtml";
    protected override IEnumerable<(Guid, PatchChoice)> Rules => patching.Book.Policies.SelectMany(p => p.Rules.Select(rule => (rule, new PatchChoice(p.Id)))).DistinctBy(x => x.rule);
    protected override PatchChoice Fresh => new((Guid?)null);
    // Treffen mehrere ein Gerät, entscheidet die Priorität der Richtlinie, nicht die der Zuweisung.
    public override bool Adds => true;
    protected override object View(PatchChoice rule) => new Form(patching.Book.Policies, rule.Policy);
    public override string Plural => "Patch-Richtlinien";
    public override string ViewPermission => Permissions.UpdatesViewRules;
    public override IEnumerable<(string, string?)> Places(string json) => Parse(json) is { } rule && Find(rule) is { } policy ? [(policy.Name, $"{Href}&open={policy.Id}")] : [];
    private PatchPolicyEntity? Find(PatchChoice rule) => patching.Book.Policies.FirstOrDefault(p => p.Id == rule.Policy);
    protected override string Text(PatchChoice rule) => Find(rule)?.Name ?? "";
    protected override string? Problem(PatchChoice rule) => Find(rule) is null ? "Bitte eine Patch-Richtlinie auswählen." : null;
    protected override PatchChoice Read(IFormCollection form, PatchChoice before) => new(Guid.TryParse(form["patchPolicy"].FirstOrDefault(), out var id) ? id : null);
    protected override async Task SaveAsync(BastionDbContext db, Guid target, PatchChoice? rule, CancellationToken ct)
    {
        await PatchService.AssignAsync(db, target, rule?.Policy, time.GetUtcNow(), ct);
        await patching.LoadAsync(db, ct);
    }
}

/// <summary>Konfigurationen für Programmpakete, die für die Geräte gelten (ab 0.99.0).</summary>
/// <param name="Sets">Softwarepakete (ab 0.113.0). Bastion führt dafür je Paketquelle eine eigene Konfiguration.</param>
public sealed record PackagesChoice(IReadOnlyList<Guid> Configs, IReadOnlyList<Guid>? Sets = null);

public sealed class PackagesAction(PackageService packages, ExtensionCatalog extensions, TimeProvider time) : AssignmentAction<PackagesChoice>("software", "Programmpakete", "Welche Programme Bastion installiert, aktuell hält oder im Kiosk anbietet", "patch", Permissions.PatchingManageConfigs, "/patch-management/packages")
{
    public sealed record Form(IReadOnlyList<(PackageConfigEntity Config, string Source)> All, IReadOnlyList<Guid> Chosen, IReadOnlyList<(SoftwareSetEntity Set, string Text)> Sets, IReadOnlyList<Guid> ChosenSets);
    public override string Partial => "/Pages/Assignments/_PackagesAction.cshtml";
    protected override IEnumerable<(Guid, PackagesChoice)> Rules => packages.Book.Configs.SelectMany(c => c.Rules.Select(rule => (Rule: rule, Config: c))).GroupBy(x => x.Rule)
        .Select(g => (g.Key, new PackagesChoice([.. g.Where(x => x.Config.SetId is null).Select(x => x.Config.Id)], [.. g.Select(x => x.Config.SetId).OfType<Guid>().Distinct()])));
    protected override PackagesChoice Fresh => new([]);
    public override bool Adds => true;
    protected override object View(PackagesChoice rule) => new Form([.. PackageRules.Sources(extensions).SelectMany(s => packages.Book.Configs.Where(c => c.Source == s.Key && c.SetId is null).Select(c => (c, s.Label)))], rule.Configs,
        [.. packages.Book.Sets.Select(s => (s, string.Join(", ", SoftwareSets.Items(s).Take(6).Select(p => p.Name)) + (SoftwareSets.Items(s).Count > 6 ? " …" : "")))], rule.Sets ?? []);
    public override string Plural => "Programmpakete";
    public override string ViewPermission => Permissions.UpdatesViewCatalog;
    private IEnumerable<PackageConfigEntity> Find(PackagesChoice rule) => packages.Book.Configs.Where(c => rule.Configs.Contains(c.Id));
    private IEnumerable<SoftwareSetEntity> FindSets(PackagesChoice rule) => packages.Book.Sets.Where(s => rule.Sets?.Contains(s.Id) == true);
    public override IEnumerable<(string, string?)> Places(string json) => Parse(json) is { } rule ? Find(rule).Select(c => (c.Name, (string?)$"{Href}?source={Uri.EscapeDataString(c.Source)}&tab=configs&open={c.Id}")).Concat(FindSets(rule).Select(s => (s.Name, (string?)$"/patch-management/software-sets?open={s.Id}"))) : [];
    protected override PackagesChoice Clean(PackagesChoice rule) => new([.. (rule.Configs ?? []).Distinct()], [.. (rule.Sets ?? []).Distinct()]);
    protected override string Text(PackagesChoice rule) => string.Join(", ", Find(rule).Select(c => c.Name).Concat(FindSets(rule).Select(s => s.Name)));
    protected override string? Problem(PackagesChoice rule) => Find(rule).Any() || FindSets(rule).Any() ? null : "Bitte mindestens eine Konfiguration oder ein Softwarepaket auswählen.";
    protected override PackagesChoice Read(IFormCollection form, PackagesChoice before) => new(Ids(form, "packageConfig"), Ids(form, "packageSet"));
    private static List<Guid> Ids(IFormCollection form, string field) => [.. form[field].Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];
    protected override async Task SaveAsync(BastionDbContext db, Guid target, PackagesChoice? rule, CancellationToken ct)
    {
        await PackageService.AssignAsync(db, target, rule?.Configs ?? [], time.GetUtcNow(), ct);
        await SoftwareSets.AssignAsync(db, extensions, target, rule?.Sets ?? [], "Bastion", time.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await packages.SyncAsync(db, ct);
    }
}

/// <summary>Jobs, die auf den Geräten laufen (ab 0.100.0).</summary>
public sealed record JobsChoice(IReadOnlyList<Guid> Jobs);

public sealed class JobsAction(JobService jobs, TimeProvider time) : AssignmentAction<JobsChoice>("job", "Job", "Was Bastion auf den Geräten nach Zeitplan ausführt", "job", Permissions.JobsManageEdit, "/jobs")
{
    public sealed record Form(IReadOnlyList<JobEntity> All, IReadOnlyList<Guid> Chosen);
    public override string Partial => "/Pages/Assignments/_JobsAction.cshtml";
    protected override IEnumerable<(Guid, JobsChoice)> Rules => jobs.Book.Jobs.Values.SelectMany(j => j.Rules.Select(rule => (Rule: rule, j.Id))).GroupBy(x => x.Rule).Select(g => (g.Key, new JobsChoice([.. g.Select(x => x.Id)])));
    protected override JobsChoice Fresh => new([]);
    public override bool Adds => true;
    // Jobs für ein einzelnes Gerät gehören dorthin und stehen hier nicht zur Wahl.
    protected override object View(JobsChoice rule) => new Form([.. Named(jobs.Book.Jobs.Values.Where(j => !JobRules.OnlyOne(j)))], rule.Jobs);
    public override string Plural => "Jobs";
    public override string ViewPermission => Permissions.JobsView;
    private static IEnumerable<JobEntity> Named(IEnumerable<JobEntity> list) => list.OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase);
    private IEnumerable<JobEntity> Find(JobsChoice rule) => Named(jobs.Book.Jobs.Values.Where(j => rule.Jobs.Contains(j.Id)));
    public override IEnumerable<(string, string?)> Places(string json) => Parse(json) is { } rule ? Find(rule).Select(j => (j.Name, (string?)$"{Href}?open={j.Id}")) : [];
    protected override JobsChoice Clean(JobsChoice rule) => new([.. (rule.Jobs ?? []).Distinct()]);
    protected override string Text(JobsChoice rule) => string.Join(", ", Find(rule).Select(j => j.Name));
    protected override string? Problem(JobsChoice rule) => Find(rule).Any() ? null : "Bitte mindestens einen Job auswählen.";
    protected override JobsChoice Read(IFormCollection form, JobsChoice before) => new([.. form["job"].Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)]);
    protected override async Task SaveAsync(BastionDbContext db, Guid target, JobsChoice? rule, CancellationToken ct)
    {
        await JobService.AssignAsync(db, target, rule?.Jobs ?? [], time.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await jobs.SyncAsync(db, ct);
    }
}

/// <summary>Vorgaben für Einstellungen (ab 0.113.0).</summary>
public sealed record BaselinesChoice(IReadOnlyList<Guid> Baselines);

public sealed class BaselinesAction(IServiceScopeFactory scopes, Bastion.Server.Baselines.BaselineService service, TimeProvider time) : AssignmentAction<BaselinesChoice>("baseline", "Vorgaben", "Einstellungen, die auf den Geräten gelten sollen", "all", Permissions.BaselinesEdit, "/baselines")
{
    public sealed record Form(IReadOnlyList<BaselineEntity> All, IReadOnlyList<Guid> Chosen);
    public override string Partial => "/Pages/Assignments/_BaselinesAction.cshtml";
    // Zuweisungen ändert nur ein Mensch, da darf jedes Mal nachgesehen werden.
    private List<BaselineEntity> Stored()
    {
        using var scope = scopes.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<BastionDbContext>().Baselines.AsNoTracking().ToList().OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
    protected override IEnumerable<(Guid, BaselinesChoice)> Rules => Stored().SelectMany(b => b.Rules.Select(rule => (Rule: rule, b.Id))).GroupBy(x => x.Rule).Select(g => (g.Key, new BaselinesChoice([.. g.Select(x => x.Id)]))).ToList();
    protected override BaselinesChoice Fresh => new([]);
    public override bool Adds => true;
    protected override object View(BaselinesChoice rule) => new Form(Stored(), rule.Baselines);
    public override string Plural => "Vorgaben";
    public override string ViewPermission => Permissions.BaselinesView;
    private IEnumerable<BaselineEntity> Find(BaselinesChoice rule) => Stored().Where(b => rule.Baselines.Contains(b.Id));
    public override IEnumerable<(string, string?)> Places(string json) => Parse(json) is { } rule ? Find(rule).Select(b => (b.Name, (string?)$"{Href}?open={b.Id}")) : [];
    protected override BaselinesChoice Clean(BaselinesChoice rule) => new([.. (rule.Baselines ?? []).Distinct()]);
    protected override string Text(BaselinesChoice rule) => string.Join(", ", Find(rule).Select(b => b.Name));
    protected override string? Problem(BaselinesChoice rule) => Find(rule).Any() ? null : "Bitte mindestens eine Vorgabe auswählen.";
    protected override BaselinesChoice Read(IFormCollection form, BaselinesChoice before) => new([.. form["baseline"].Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)]);
    protected override async Task SaveAsync(BastionDbContext db, Guid target, BaselinesChoice? rule, CancellationToken ct)
    {
        await Bastion.Server.Baselines.BaselineService.AssignAsync(db, target, rule?.Baselines ?? [], time.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        service.Wake();
    }
}

/// <summary>Alles, was eine Zuweisung auslösen kann.</summary>
public sealed class AssignmentActions(InterfaceSettings interfaces, RemoteRules remote, Bastion.Server.RustDesk.RustDeskService rustDesk, PasswordRules passwords, AdminPasswordService passwordService, AgentRollout rollout, PackageRepositories packages,
    GroupRules groups, LocalGroupService groupService, ScanPlans plans, ScanFolders folders, CheckService checks, Bastion.Server.Sensors.SensorUpdates sensorUpdates, ToolUpdates toolUpdates, MaintenanceService maintenance,
    PatchService patching, PackageService software, ExtensionCatalog extensions, JobService jobs, Bastion.Server.Baselines.BaselineService baselines, IServiceScopeFactory scopes, TimeProvider time)
{
    public IReadOnlyList<AssignmentAction> Kinds { get; } =
    [
        new InterfaceAction(interfaces), new RemoteAction(remote, rustDesk), new PasswordAction(passwords, passwordService), new UpdateAction(rollout), new SensorUpdateAction(sensorUpdates), new ToolUpdateAction(toolUpdates), new PackageAction(packages), new CheckAction(checks), new MaintenanceAction(maintenance), new PatchAction(patching, time), new PackagesAction(software, extensions, time), new JobsAction(jobs, time),
        new BaselinesAction(scopes, baselines, time),
        new ScopedAction<GroupRule>("groups", "Lokale Gruppen", "all", Permissions.LocalGroupsManageRules, "/infrastructure/groups", groups, r => r.ModeText, r => r.Enabled ? 1 : 0),
        new ScopedAction<ScanPlan>("scan", "Schwachstellen-Scan", "all", Permissions.VulnerabilitiesManageRules, "/security#vorgaben", plans, r => r.Text, r => r.Enabled ? 1 : 0),
        new ScopedAction<ScanFolderList>("folders", "Ignorierte Ordner beim Schwachstellen-Scan", "all", Permissions.VulnerabilitiesManageRules, "/security#vorgaben", folders, r => r.Folders.Count == 1 ? "1 Ordner" : $"{r.Folders.Count} Ordner", _ => 0, adds: true),
    ];

    public AssignmentAction? Find(string? key) => Kinds.FirstOrDefault(k => k.Key == key);
    /// <summary>Arten, für die am Gerät selbst etwas Eigenes festgelegt ist. Das geht jeder Zuweisung vor.</summary>
    public async Task<IReadOnlySet<string>> OnDeviceAsync(BastionDbContext db, Guid device, CancellationToken ct)
    {
        HashSet<string> own = [];
        if (await db.Agents.AsNoTracking().Where(a => a.Id == device).Select(a => new { a.AgentInterfaceJson, a.RemoteRuleJson }).FirstOrDefaultAsync(ct) is not { } a) return own;
        if (a.AgentInterfaceJson is not null) own.Add("interface");
        if (a.RemoteRuleJson is not null) own.Add("remote");
        if (passwords.Own(PasswordRules.Device, device) is not null) own.Add("passwords");
        if (groups.Own(GroupRules.Device, device) is not null) own.Add("groups");
        if (plans.Own(ScanPlans.Device, device) is not null) own.Add("scan");
        return own;
    }

    public ILookup<Guid, AssignmentActionState> All() => Kinds.SelectMany(k => k.All()).ToLookup(a => a.Target);

    /// <summary>Nach jeder Änderung an Zuweisungen: Alle Bereiche werten neu aus, wer jetzt was bekommt.</summary>
    public async Task RefreshAsync(BastionDbContext db, CancellationToken ct)
    {
        await rollout.RefreshAsync(db, ct);
        await sensorUpdates.RefreshAsync(db, ct);
        await toolUpdates.RefreshAsync(db, ct);
        await interfaces.RefreshAssignedAsync(db, ct);
        await packages.RefreshAsync(db, ct);
        if (maintenance.Rules.Count > 0)
        {
            await maintenance.SyncAsync(db, ct);
            await maintenance.RunAsync(false, ct);
        }
        if (patching.Book is { } book && (book.Policies.Any(p => p.Rules.Count > 0) || book.Hits.Count > 0 || book.Blocks.Any(b => b.RuleId is not null))) await patching.SyncAsync(db, ct);
        if (software.Book is { } kits && (kits.Configs.Any(c => c.Rules.Count > 0) || kits.Hits.Count > 0 || kits.Exceptions.Any(e => e.RuleId is not null))) await software.SyncAsync(db, ct);
        if (jobs.Book.Jobs.Values.Any(j => j.Rules.Count > 0)) await jobs.SyncAsync(db, ct);
        await checks.RefreshAsync(db, ct);
        if (passwords.Assignments.Count > 0) passwordService.Wake();
        if (groups.Assignments.Count > 0) groupService.Wake();
        baselines.Wake();
    }
}
