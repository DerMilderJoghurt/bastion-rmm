using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>Mitgelieferte Vorlage für OPNsense oder MikroTik.</summary>
/// <param name="Id">Immer dieselbe. Eine Zeile mit dieser Kennung gibt es erst, wenn jemand die Vorlage geändert oder gelöscht hat.</param>
public sealed record ShippedTemplate(Guid Id, string Name, string Description, string Body)
{
    public static Guid IdOf(string kind, string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"template:{kind}:{key}")).AsSpan(0, 16));
}

/// <summary>Vorlage, wie sie in der Liste steht.</summary>
/// <param name="AtUtc">null = so, wie sie mitgeliefert ist.</param>
/// <param name="Changed">Mitgeliefert, aber von jemandem angepasst.</param>
/// <param name="Gone">Mitgeliefert und gelöscht, lässt sich wiederherstellen.</param>
public sealed record RunTemplate(Guid Id, string Name, string Description, string Body, DateTimeOffset? AtUtc, string? By, bool BuiltIn, bool Changed, bool Gone);

/// <summary>
/// Vorlagen für OPNsense und MikroTik (ab 0.97.2): mitgelieferte und eigene, alle änderbar. Mitgelieferte stehen im Programm und nur mit Änderungen in der Datenbank,
/// deshalb überschreibt ein Update von Bastion nichts davon.
/// </summary>
public static class RunTemplates
{
    public const string Missing = "Die Vorlage gibt es nicht mehr.";

    /// <param name="gone">Auch gelöschte mitgelieferte.</param>
    public static async Task<List<RunTemplate>> ListAsync<T>(DbSet<T> set, IReadOnlyList<ShippedTemplate> shipped, CancellationToken ct, bool gone = false) where T : class, IRunTemplateEntity
        => Merge(await set.AsNoTracking().ToListAsync(ct), shipped, gone);

    public static List<RunTemplate> Merge(IEnumerable<IRunTemplateEntity> rows, IReadOnlyList<ShippedTemplate> shipped, bool gone = false)
    {
        var known = rows.ToDictionary(r => r.Id);
        return [.. shipped.Select(s => known.Remove(s.Id, out var row) && !row.Gone ? Of(row, true) : new RunTemplate(s.Id, Texts.Say(s.Name), Texts.Say(s.Description), s.Body, row?.UpdatedUtc, row?.UpdatedBy, true, false, row is not null))
            .Concat(known.Values.Where(r => !r.Gone).Select(r => Of(r, false))).Where(t => gone || !t.Gone).OrderBy(t => t.Gone).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
    private static RunTemplate Of(IRunTemplateEntity r, bool builtIn) => new(r.Id, r.Name, r.Description, r.Body, r.UpdatedUtc, r.UpdatedBy, builtIn, builtIn, false);

    public static async Task<RunTemplate?> FindAsync<T>(DbSet<T> set, IReadOnlyList<ShippedTemplate> shipped, Guid? id, CancellationToken ct) where T : class, IRunTemplateEntity
        => id is null ? null : (await ListAsync(set, shipped, ct)).Find(t => t.Id == id);

    /// <summary>Legt an oder ändert. Speichern muss der Aufrufer.</summary>
    /// <param name="id">null = neu.</param>
    /// <returns>Was nicht passt.</returns>
    public static async Task<string?> PutAsync<T>(DbSet<T> set, IReadOnlyList<ShippedTemplate> shipped, Guid? id, string name, string description, string body, DateTimeOffset now, string by, CancellationToken ct) where T : class, IRunTemplateEntity, new()
    {
        var list = await ListAsync(set, shipped, ct);
        var old = id is null ? null : list.Find(t => t.Id == id);
        if (id is not null && old is null) return Missing;
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);
        if ((old is null || !Same(old.Name, name)) && list.Exists(t => t.Id != id && Same(t.Name, name))) return "Eine Vorlage mit diesem Namen gibt es schon.";
        if (id is not { } key || await set.FindAsync([key], ct) is not { } row) set.Add(row = new() { Id = id ?? Guid.CreateVersion7() });
        (row.Name, row.Description, row.Body, row.Gone, row.UpdatedUtc, row.UpdatedBy) = (name, description, body, false, now, by);
        return null;
    }

    /// <summary>Eigene sind danach weg, mitgelieferte lassen sich wiederherstellen. Speichern muss der Aufrufer.</summary>
    /// <returns>Name der gelöschten Vorlage oder null.</returns>
    public static async Task<string?> DropAsync<T>(DbSet<T> set, IReadOnlyList<ShippedTemplate> shipped, Guid id, DateTimeOffset now, string by, CancellationToken ct) where T : class, IRunTemplateEntity, new()
    {
        if (await FindAsync(set, shipped, id, ct) is not { } old) return null;
        var row = await set.FindAsync([id], ct);
        if (!old.BuiltIn) set.Remove(row!);
        else
        {
            if (row is null) set.Add(row = new() { Id = id });
            (row.Name, row.Description, row.Body, row.Gone, row.UpdatedUtc, row.UpdatedBy) = (old.Name, "", "", true, now, by);
        }
        return old.Name;
    }

    /// <summary>Holt das Original einer mitgelieferten Vorlage zurück. Speichern muss der Aufrufer.</summary>
    /// <returns>Name der Vorlage oder null.</returns>
    public static async Task<string?> ResetAsync<T>(DbSet<T> set, IReadOnlyList<ShippedTemplate> shipped, Guid id, CancellationToken ct) where T : class, IRunTemplateEntity
    {
        if (shipped.FirstOrDefault(s => s.Id == id) is not { } original || await set.FindAsync([id], ct) is not { } row) return null;
        set.Remove(row);
        return Texts.Say(original.Name);
    }
}
