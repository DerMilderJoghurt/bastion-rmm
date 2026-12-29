using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Manche Bedingungen lassen auf Geräten etwas laufen oder nachsehen. Dafür braucht, wer sie einträgt, dasselbe Recht wie am Gerät.</summary>
public sealed class ConditionGuard(BastionDbContext db, UserAccess userAccess, ScriptIndex scripts)
{
    /// <summary>Recht, das eine Bedingung braucht, null = keines.</summary>
    public static string? RightOf(string? field) => field switch
    {
        MoreConditions.Script => Permissions.LibraryRun, MoreConditions.Registry => Permissions.RegistryView, MoreConditions.File => Permissions.FilesView, _ => null,
    };

    /// <summary>Was gegen die Bedingungen spricht, null = nichts. Was schon vorher da war, bleibt erlaubt.</summary>
    public async Task<string?> ProblemAsync(IEnumerable<FilterNode> wanted, IEnumerable<FilterNode> before, CancellationToken ct)
    {
        var fresh = wanted.Where(n => RightOf(n.Field) is not null).ToList();
        if (fresh.Count == 0) return null;
        if (fresh.FirstOrDefault(n => string.IsNullOrWhiteSpace(n.Value)) is { } empty) return empty.Field == MoreConditions.Script ? "Wähle für die Bedingung per Skript ein Skript." : $"Bei „{AssignmentFilter.Find(empty.Field)!.Label}“ fehlt der Pfad.";
        var known = before.Where(n => RightOf(n.Field) is not null).Select(MoreConditions.KeyOf).ToHashSet();
        var access = await userAccess.GetAsync(ct);
        foreach (var node in fresh.Where(n => !known.Contains(MoreConditions.KeyOf(n))))
        {
            if (!access.HasGlobal(RightOf(node.Field)!)) return $"Die Bedingung „{AssignmentFilter.Find(node.Field)!.Label}“ darfst du nur mit dem Recht „{Permissions.LabelOf(RightOf(node.Field)!)}“ eintragen.";
            if (node.Field == MoreConditions.Script && Unusable(scripts.Find(node.Value)) is { } unusable) return unusable;
        }
        return null;
    }

    public static string? Unusable(IndexedScript? script) => ScriptIndex.Unusable(script, check: true)
        ?? (script!.Definition!.Inputs.FirstOrDefault(i => i is { Required: true, Default: "", Field: "" }) is { } input ? $"„{script.Name}“ braucht einen Wert für „{input.Label}“. In einer Bedingung gibt es keine Eingaben, trag im Skript eine Vorgabe oder ein eigenes Feld ein." : null);

    /// <summary>Bedingungen, die eine Zuweisung bisher hat, auch in ihrer Testphase.</summary>
    public async Task<List<FilterNode>> OfAssignmentAsync(Guid id, CancellationToken ct)
        => [.. (await db.AssignmentRules.AsNoTracking().Where(r => r.Id == id || r.PilotOf == id).ToListAsync(ct)).SelectMany(r => AssignmentBranches.Of(r).Nodes)];
}
