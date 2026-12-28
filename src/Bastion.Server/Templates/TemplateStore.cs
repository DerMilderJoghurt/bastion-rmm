using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Commands;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Templates;

/// <param name="Key">Schlüssel der mitgelieferten oder Kennung der eigenen Vorlage.</param>
/// <param name="Changed">Mitgeliefert, aber von jemandem angepasst.</param>
/// <param name="Gone">Mitgeliefert und gelöscht, lässt sich wiederherstellen.</param>
public sealed record TemplateInfo(string Kind, string Key, string Name, string Hint, bool BuiltIn, bool Changed, bool Gone, DateTimeOffset? AtUtc, string By, int Count);

/// <summary>Vorlagen für Zuweisungen, Check-Pakete (ab 0.83.0) und KI-Befehle (ab 0.97.2): mitgelieferte und eigene, alle änderbar.</summary>
public sealed class TemplateStore(BastionDbContext db, CheckService checks, CheckPackageStore packages, AssignmentStore assignments, AiCommandService commands, AuditLog audit, TimeProvider time)
{
    public const string Assignment = "assignment", Package = "package", Command = "command";
    public static readonly string[] Kinds = [Assignment, Package, Command];
    public const int Max = 200;

    public static string Permission(string kind) => kind switch { Package => Permissions.ChecksEditPackages, Command => Permissions.CommandsManageEdit, _ => Permissions.AssignmentsEditTemplates };
    /// <summary>Recht zum Ansehen. Für Zuweisungen gibt es ein eigenes (ab 0.107.0).</summary>
    public static string ViewPermission(string kind) => kind == Assignment ? Permissions.AssignmentsEditTemplatelist : Permission(kind);
    /// <summary>Wofür eine Vorlage ist, auf Deutsch.</summary>
    public static string Label(string kind) => kind switch { Package => "Check-Paket", Command => "KI-Befehl", _ => "Zuweisung" };
    /// <summary>Kennwörter kommen in keine Vorlage.</summary>
    private CheckPackageState Open(CheckPackageState state) => state with { Checks = state.Checks?.ConvertAll(c => c with { Settings = CheckSecrets.Strip(checks.Sensors.Find(c.Sensor), c.Settings) }) };
    private static string Data(object state) => JsonSerializer.Serialize(state, AssignmentState.Options);
    public static CheckPackageState PackageState(string? json)
    {
        try { return JsonSerializer.Deserialize<CheckPackageState>(json ?? "{}", AssignmentState.Options) ?? new(null, null); }
        catch (JsonException) { return new(null, null); }
    }
    /// <summary>Inhalt einer Vorlage für einen KI-Befehl. Die KI-Freigabe steht nie darin.</summary>
    public static AiCommandInput CommandState(string? json)
    {
        try { if (JsonSerializer.Deserialize<AiCommandInput>(json ?? "{}", AssignmentState.Options) is { } input) return input with { AiAllowed = false }; }
        catch (JsonException) { }
        return NoCommand;
    }
    private static readonly AiCommandInput NoCommand = new(null, null, null, null, null, null, true, null, false);
    private static string Data(AiCommandInput input) => Data((object)(input with { Name = null, Description = null, AiAllowed = false }));

    private IEnumerable<(string Key, string Name, string Hint, Func<string> Json)> Shipped(string kind) => kind == Package
        ? PackageTemplate.List.Select(t => (t.Key, Texts.Say(t.Name), Texts.Say(t.Hint), (Func<string>)(() => Data(t.State(checks, Texts.Say)))))
        : kind == Command ? AiCommandTemplate.List.Select(t => (t.Key, Texts.Say(t.Name), Texts.Say(t.Description), (Func<string>)(() => Data(t.Input(Texts.Say)))))
        : AssignmentTemplate.List.Select(t => (t.Key, Texts.Say(t.Name), Texts.Say(t.Hint), (Func<string>)(() => Data(new AssignmentState(Texts.Say(t.Name), 100, "all", true, true, [], [], [new(Guid.NewGuid(), null, t.Filter)])))));

    /// <summary>„Leer“ zuerst, dann die mitgelieferten in ihrer Reihenfolge, dann die eigenen nach Namen.</summary>
    /// <param name="gone">Auch gelöschte mitgelieferte.</param>
    public async Task<IReadOnlyList<TemplateInfo>> ListAsync(string kind, CancellationToken ct, bool gone = false)
    {
        var rows = await db.Templates.AsNoTracking().Where(t => t.Kind == kind).ToListAsync(ct);
        int Count(string json) => kind == Package ? PackageState(json).Checks?.Count ?? 0 : kind == Command ? AiCommandTemplate.Platforms(CommandState(json)).Count() : AssignmentState.Parse(json)?.Rules?.Count ?? 0;
        List<TemplateInfo> list = [];
        foreach (var (key, name, hint, json) in Shipped(kind))
            if (rows.Find(r => r.BuiltIn == key) is not { } row) list.Add(new(kind, key, name, hint, true, false, false, null, "", Count(json())));
            else if (!row.Gone) list.Add(new(kind, key, row.Name, row.Hint, true, true, false, row.UpdatedUtc, row.UpdatedBy, Count(row.Json)));
            else if (gone) list.Add(new(kind, key, name, hint, true, false, true, row.UpdatedUtc, row.UpdatedBy, Count(json())));
        list.AddRange(rows.Where(r => r.BuiltIn is null).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).Select(r => new TemplateInfo(kind, r.Id.ToString(), r.Name, r.Hint, false, false, false, r.UpdatedUtc, r.UpdatedBy, Count(r.Json))));
        return list;
    }

    /// <summary>Vorlage samt Inhalt, null = gibt es nicht oder nicht mehr.</summary>
    public async Task<(string Name, string Hint, string Json)?> FindAsync(string kind, string? key, CancellationToken ct)
    {
        if (await RowAsync(kind, key, ct) is { } row) return row.Gone ? null : (row.Name, row.Hint, row.Json);
        return Shipped(kind).Where(t => t.Key == key).Select(t => ((string, string, string)?)(t.Name, t.Hint, t.Json())).FirstOrDefault();
    }
    private Task<TemplateEntity?> RowAsync(string kind, string? key, CancellationToken ct) => Guid.TryParse(key, out var id)
        ? db.Templates.FirstOrDefaultAsync(t => t.Kind == kind && t.Id == id && t.BuiltIn == null, ct) : db.Templates.FirstOrDefaultAsync(t => t.Kind == kind && t.BuiltIn == key && key != null, ct);

    private async Task<string?> ProblemAsync(string kind, string? except, string name, CancellationToken ct)
        => name.Length == 0 ? "Bitte einen Namen angeben." : (await ListAsync(kind, ct)).Any(t => t.Key != except && string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase)) ? "Eine Vorlage mit diesem Namen gibt es schon." : null;

    /// <summary>Legt eine eigene Vorlage an.</summary>
    /// <param name="json">Inhalt, null = leer.</param>
    public async Task<(TemplateEntity? Template, string? Problem)> CreateAsync(string kind, string? name, string? hint, string? json, string by, CancellationToken ct)
    {
        var clean = Validation.Clean(name, 100);
        if (await ProblemAsync(kind, null, clean, ct) is { } problem) return (null, problem);
        if (await db.Templates.CountAsync(t => t.Kind == kind && t.BuiltIn == null, ct) >= Max) return (null, $"Möglich sind höchstens {Max} eigene Vorlagen.");
        TemplateEntity row = new() { Id = Guid.CreateVersion7(), Kind = kind, Name = clean, Hint = Validation.Clean(hint, 500), Json = json ?? (kind == Command ? Data(NoCommand) : (await FindAsync(kind, "empty", ct))?.Json ?? Shipped(kind).First().Json()), UpdatedUtc = time.GetUtcNow(), UpdatedBy = by };
        db.Templates.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("template.create", Target(kind, clean), "", ct);
        return (row, null);
    }

    /// <summary>Speichert eine vorhandene Zuweisung, ein vorhandenes Paket oder einen KI-Befehl als Vorlage. Wem es zugewiesen ist, bleibt draußen.</summary>
    public async Task<(TemplateEntity? Template, string? Problem)> FromAsync(string kind, Guid id, string? name, string? hint, string by, CancellationToken ct)
    {
        string json;
        if (kind == Package)
        {
            if (await db.CheckPackages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } package) return (null, "Das Check-Paket gibt es nicht mehr.");
            json = Data(Open(CheckPackageStore.Read(package, await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct))) with { Enabled = true, Everywhere = false, Rules = [], Exceptions = [] });
        }
        else if (kind == Command)
        {
            // Über die API gibt es nur freigegebene Befehle, sonst ließen sich so die anderen lesen.
            if (await commands.Visible.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is not { } c) return (null, commands.Unknown);
            (json, hint) = (Data(new AiCommandInput(null, null, c.WindowsShell, c.WindowsScript, c.LinuxScript, c.MacScript, c.Changes, c.Seconds, false)), string.IsNullOrWhiteSpace(hint) ? c.Description : hint);
        }
        else
        {
            if (await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.PilotOf == null, ct) is not { } rule) return (null, "Die Zuweisung gibt es nicht mehr.");
            json = Data(assignments.Read(rule) with { Exceptions = [] });
        }
        return await CreateAsync(kind, name, hint, json, by, ct);
    }

    /// <summary>Ändert eine Vorlage. Was daraus schon angelegt wurde, bleibt, wie es ist.</summary>
    /// <param name="hint">null = bleibt.</param>
    /// <param name="json">null = bleibt.</param>
    public async Task<string?> SaveAsync(string kind, string key, string? name, string? hint, string? json, string by, CancellationToken ct)
    {
        if (await FindAsync(kind, key, ct) is not var (_, oldHint, oldJson)) return "Die Vorlage gibt es nicht mehr.";
        var clean = Validation.Clean(name, 100);
        if (await ProblemAsync(kind, key, clean, ct) is { } problem) return problem;
        if (await RowAsync(kind, key, ct) is not { } row) db.Templates.Add(row = new() { Id = Guid.CreateVersion7(), Kind = kind, BuiltIn = key });
        (row.Name, row.Hint, row.Json, row.UpdatedUtc, row.UpdatedBy) = (clean, hint is null ? oldHint : Validation.Clean(hint, 500), json ?? oldJson, time.GetUtcNow(), by);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("template.update", Target(kind, clean), "", ct);
        return null;
    }

    /// <summary>Prüft und speichert, was im Editor steht.</summary>
    public async Task<string?> SaveAsync(string key, CheckPackageState input, string by, CancellationToken ct)
    {
        var (branches, problem) = await packages.BranchesAsync(input, true, ct);
        if (problem is not null) return problem;
        if (input.Checks?.Count > CheckPackageStore.MaxChecks) return $"Ein Check-Paket kann höchstens {CheckPackageStore.MaxChecks} Checks haben.";
        foreach (var c in input.Checks ?? []) if (checks.Fill(new() { PackageId = Guid.Empty }, c) is { } wrong) return $"„{Validation.Clean(c.Name, 100)}“: {wrong}";
        return await SaveAsync(Package, key, input.Name, input.Description, Data(Open(input) with { Enabled = true, Everywhere = false, Rules = [], Exceptions = [], Description = "", Else = branches.Else }), by, ct);
    }
    public async Task<string?> SaveAsync(string key, AssignmentState input, string by, CancellationToken ct)
    {
        var (state, problem) = await assignments.CheckAsync(Guid.Empty, input, by, ct);
        return state is null ? problem : await SaveAsync(Assignment, key, state.Name, null, Data(state with { Exceptions = [] }), by, ct);
    }

    /// <param name="key">null = neue Vorlage.</param>
    /// <returns>Schlüssel der Vorlage oder was nicht passt.</returns>
    public async Task<(string? Key, string? Problem)> SaveAsync(string? key, AiCommandInput input, string by, CancellationToken ct)
    {
        var (clean, problem) = AiCommandService.Check(input);
        if (clean is null) return (null, problem);
        if (key is not null) return await SaveAsync(Command, key, clean.Name, clean.Description, Data(clean), by, ct) is { } wrong ? (null, wrong) : (key, null);
        var (row, refused) = await CreateAsync(Command, clean.Name, clean.Description, Data(clean), by, ct);
        return (row?.Id.ToString(), refused);
    }

    /// <summary>Eigene sind danach weg, mitgelieferte lassen sich wiederherstellen.</summary>
    /// <returns>Name der gelöschten Vorlage oder null.</returns>
    public async Task<string?> DeleteAsync(string kind, string key, string by, CancellationToken ct)
    {
        if (key == "empty" || await FindAsync(kind, key, ct) is not var (name, _, _)) return null;
        var row = await RowAsync(kind, key, ct);
        if (row is { BuiltIn: null }) db.Templates.Remove(row);
        else
        {
            if (row is null) db.Templates.Add(row = new() { Id = Guid.CreateVersion7(), Kind = kind, BuiltIn = key, Name = name });
            (row.Gone, row.Json, row.UpdatedUtc, row.UpdatedBy) = (true, "{}", time.GetUtcNow(), by);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("template.delete", Target(kind, name), "", ct);
        return name;
    }

    /// <summary>Holt das Original einer mitgelieferten Vorlage zurück.</summary>
    public async Task<bool> ResetAsync(string kind, string key, CancellationToken ct)
    {
        if (await RowAsync(kind, key, ct) is not { BuiltIn: not null } row) return false;
        db.Templates.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("template.reset", Target(kind, Shipped(kind).FirstOrDefault(t => t.Key == key).Name ?? row.Name), "", ct);
        return true;
    }

    private static AuditTarget Target(string kind, string name) => new("template", $"{name} ({Label(kind)})");

    // ---- Daraus etwas anlegen ----
    /// <summary>Vorlagen für KI-Befehle samt Inhalt.</summary>
    /// <param name="gone">Auch gelöschte mitgelieferte.</param>
    public async Task<IReadOnlyList<(TemplateInfo Info, AiCommandInput Input)>> CommandsAsync(CancellationToken ct, bool gone = false)
    {
        var shipped = Shipped(Command).ToDictionary(t => t.Key, t => t.Json);
        var rows = await db.Templates.AsNoTracking().Where(t => t.Kind == Command && !t.Gone).ToDictionaryAsync(t => t.BuiltIn ?? t.Id.ToString(), t => t.Json, ct);
        return [.. (await ListAsync(Command, ct, gone)).Select(t => (t, CommandState(rows.GetValueOrDefault(t.Key) ?? shipped[t.Key]()) with { Name = t.Name, Description = t.Hint }))];
    }

    /// <summary>Inhalt für ein neues Paket, mit eigenen Kennungen.</summary>
    public async Task<CheckPackageState?> NewPackageAsync(string? key, CancellationToken ct)
    {
        if (await FindAsync(Package, string.IsNullOrEmpty(key) ? "empty" : key, ct) is not var (_, _, json)) return null;
        var state = PackageState(json);
        var ids = (state.Branches ?? []).Select(b => b.Id).Concat(state.Else is { } other ? [other] : []).Distinct().ToDictionary(b => b, _ => Guid.NewGuid());
        return state with
        {
            Branches = [.. (state.Branches ?? []).Select(b => b with { Id = ids[b.Id] })], Else = state.Else is { } last ? ids[last] : null,
            Checks = [.. (state.Checks ?? []).Where(c => checks.Sensors.Find(c.Sensor) is not null).Select(c => c with { Id = null, Branch = c.Branch is { } b ? ids.GetValueOrDefault(b) is { } own && own != default ? own : null : null })],
        };
    }

    /// <summary>Inhalt für eine neue Zuweisung. Gibt es keinen der Kunden mehr, gilt sie für alle und ist erst einmal aus.</summary>
    public async Task<AssignmentState?> NewAssignmentAsync(string? key, string name, bool active, CancellationToken ct)
    {
        if (await FindAsync(Assignment, string.IsNullOrEmpty(key) ? "empty" : key, ct) is not var (_, _, json) || AssignmentState.Parse(json) is not { Rules.Count: > 0 } state) return null;
        var wanted = state.CustomerIds ?? [];
        var customers = await db.Customers.Where(c => wanted.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        var lost = !state.AllCustomers && customers.Count == 0;
        return state with { Name = name, Active = active && state.Active && !lost, AllCustomers = state.AllCustomers || lost, CustomerIds = customers };
    }
}
