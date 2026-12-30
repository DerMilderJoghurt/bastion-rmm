using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Scripts;

// Quellen auf GitHub: nachsehen, ansehen und importieren.
public sealed partial class IndexModel
{
    public async Task<IActionResult> OnGetSourcesAsync(CancellationToken ct)
    {
        var rows = await db.ScriptSources.AsNoTracking().ToListAsync(ct);
        var mine = await db.Scripts.AsNoTracking().Where(s => s.SourceId != null).Select(s => new { s.SourceId, Newer = s.ReleasedId != null && s.ReleasedId != s.CurrentId }).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true,
            sources = rows.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new
            {
                s.Id, type = s.Kind, s.Name, s.Repository, s.Branch, path = s.Path, link = SourceAddress.Link(s), hasToken = s.Token is not null, s.Daily, license = Say(s.License), s.Commit, committed = Ms(s.CommitUtc), scripts = SourceFile.Parse(s.FilesJson).Count,
                imported = mine.Count(m => m.SourceId == s.Id), newer = mine.Count(m => m.SourceId == s.Id && m.Newer), @checked = Ms(s.CheckedUtc), s.Error, by = s.CreatedBy,
            }),
        });
    }

    /// <param name="source">Vorhandene Quelle, leer = neue.</param>
    /// <param name="address">Repository, Ordner, einzelne Datei oder Gist auf github.com.</param>
    /// <param name="token">Lese-Token für private Repositorys. Er wird verschlüsselt gespeichert und nie wieder angezeigt.</param>
    public async Task<IActionResult> OnPostSourceAsync(Guid? source, string? name, string? address, string? branch, string? folder, string? token, bool removeToken, bool? daily, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibrarySources, ct)) return Denied(Permissions.LibrarySources);
        var before = source is { } id ? await db.ScriptSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) : null;
        if (before is not null && address is null)
            (address, name, branch, folder) = (before.Kind == ScriptSourceEntity.Repo ? before.Repository : SourceAddress.Link(before), name ?? before.Name, branch ?? before.Branch, folder ?? (before.Kind == ScriptSourceEntity.Repo ? before.Path : null));
        var (saved, problem) = await sources.SaveAsync(source, name, address, branch, folder, token, removeToken, daily ?? before?.Daily ?? true, ct);
        return saved is null ? Answer(false, problem!) : Answer(true, before is null ? "Quelle hinzugefügt." : "Gespeichert.", new { id = saved.Id });
    }

    public async Task<IActionResult> OnPostDeleteSourceAsync(string? ids, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibrarySources, ct)) return Denied(Permissions.LibrarySources);
        var count = 0;
        foreach (var id in Ids(ids)) if (await sources.RemoveAsync(id, ct) is { } problem) return Answer(false, problem); else count++;
        return Answer(count > 0, count == 0 ? "Diese Quelle gibt es nicht mehr." : count == 1 ? "Quelle entfernt. Ihre importierten Skripte bleiben." : $"{count} Quellen entfernt. Ihre importierten Skripte bleiben.");
    }

    /// <summary>Jetzt nachsehen, welche Skripte und neuen Fassungen es gibt.</summary>
    public async Task<IActionResult> OnPostCheckAsync(Guid source, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryImport, ct)) return Denied(Permissions.LibraryImport);
        try
        {
            var newer = await sources.CheckAsync(source, ct);
            return Answer(true, newer == 0 ? "Keine neuen Fassungen." : newer == 1 ? "Eine neue Fassung. Sie läuft erst nach deiner Freigabe." : $"{newer} neue Fassungen. Sie laufen erst nach deiner Freigabe.", new { newer });
        }
        catch (ScriptSourceException e) { return Answer(false, e.Message); }
    }

    /// <summary>Alle Skripte einer Quelle.</summary>
    public async Task<IActionResult> OnGetFilesAsync(Guid source, CancellationToken ct)
    {
        if (await db.ScriptSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == source, ct) is not { } s) return Answer(false, "Diese Quelle gibt es nicht mehr.");
        var files = SourceFile.Parse(s.FilesJson);
        var keys = files.Where(f => f.Meta is not null).Select(f => f.Meta!.Key).ToList();
        var mine = await db.Scripts.AsNoTracking().Where(x => x.SourceId == s.Id || keys.Contains(x.Key)).Select(x => new { x.Id, x.Key, x.SourceId, x.Path, x.ReleasedId, x.CurrentId }).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true, s.Id, type = s.Kind, s.Name, s.Repository, folder = s.Path, link = SourceAddress.Link(s), license = Say(s.License), committed = Ms(s.CommitUtc), @checked = Ms(s.CheckedUtc), s.Error,
            files = files.Select(f =>
            {
                var own = mine.Find(m => f.Meta is { } meta && m.Key == meta.Key) ?? mine.Find(m => m.SourceId == s.Id && m.Path == f.Path);
                return new
                {
                    path = f.Path, f.Size, title = Say(f.Meta?.Name ?? ScriptReader.NameOf(f.Path)), description = Say(f.Meta?.Description ?? ""), author = Say(f.Meta?.Author ?? ""), category = f.Meta?.Category, checks = f.Meta?.Checks, jobs = f.Meta?.Jobs, workflows = f.Meta?.Workflows ?? f.Meta?.Jobs, os = f.Meta?.Os,
                    language = f.Meta?.Language is { Length: > 0 } l ? l : ScriptReader.Extensions.GetValueOrDefault(Path.GetExtension(f.Path)) switch { ScriptShells.Bash => "Bash", ScriptShells.Cmd => "CMD", ScriptShells.PowerShell => "PowerShell", _ => "" },
                    created = f.Meta?.Created, changed = f.Meta?.Changed, known = own?.Id, newer = own is not null && own.ReleasedId is not null && own.ReleasedId != own.CurrentId,
                };
            }),
        });
    }

    /// <summary>Ein Skript aus einer Quelle ansehen, ohne es aufzunehmen.</summary>
    public async Task<IActionResult> OnGetFileAsync(Guid source, string path, CancellationToken ct)
    {
        try
        {
            var (read, _, file, s) = await sources.ReadAsync(source, path, ct);
            var d = ScriptLibrary.Strip(read.Definition);
            var known = await db.Scripts.AsNoTracking().Where(x => read.Meta != null && x.Key == read.Meta.Key || x.SourceId == s.Id && x.Path == file.Path).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            return new JsonResult(new
            {
                ok = true, source = s.Id, type = s.Kind, repository = s.Repository, path = file.Path, read.Name, description = Say(read.Description), author = Say(read.Author), category = file.Meta?.Category, license = Say(s.License), checks = read.Meta?.Checks, jobs = read.Meta?.Jobs, workflows = read.Meta?.Workflows ?? read.Meta?.Jobs,
                created = file.Meta?.Created, changed = file.Meta?.Changed, s.Commit, committed = Ms(s.CommitUtc), link = SourceAddress.Link(s, file.Path), definition = d, d.Language, hints = ScriptReview.Hints(d.Script).Select(h => new { h.Line, h.Text, more = Say(h.More) }), known,
                mayRelease = await library.MayReleaseAsync(ct),
            });
        }
        catch (ScriptSourceException e) { return Answer(false, e.Message); }
    }

    /// <param name="paths">Dateien aus der Quelle, je Zeile eine.</param>
    /// <param name="category">Leer = nach den Angaben der Datei, sonst die Id.</param>
    public async Task<IActionResult> OnPostImportAsync(Guid source, string? paths, Guid? category, bool? checks, bool? jobs, bool? workflows, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryImport, ct)) return Denied(Permissions.LibraryImport);
        var wanted = (paths ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0) return Answer(false, "Wähle mindestens ein Skript.");
        try
        {
            var (fresh, known, problems, last) = await sources.ImportAsync(source, wanted, category, checks, jobs, ct, workflows);
            var text = fresh == 1 ? "Ein Skript importiert. Es ist gesperrt, bis du es geprüft und freigegeben hast." : fresh > 1 ? $"{fresh} Skripte importiert. Sie sind gesperrt, bis du sie geprüft und freigegeben hast." : known > 0 ? "Schon importiert, es gibt nichts Neues." : "Es wurde kein Skript importiert.";
            return Answer(fresh > 0 || known > 0, text, new { fresh, known, problems = problems.Select(Say), id = last });
        }
        catch (ScriptSourceException e) { return Answer(false, e.Message); }
    }

}
