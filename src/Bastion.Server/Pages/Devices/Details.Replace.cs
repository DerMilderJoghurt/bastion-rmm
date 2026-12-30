using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Devices;

/// <summary>„Gerät ersetzen“ (ab 0.114.0): Das Gerät dieser Seite ist das neue. Gezeichnet wird in device-replace.js.</summary>
public sealed partial class DetailsModel
{
    public bool CanReplace => May(Permissions.DevicesReplace);

    /// <summary>Geräte, die sich ersetzen lassen: beim selben Kunden oder ohne Kunden, auch aus dem Archiv.</summary>
    private IQueryable<AgentEntity> Replaceable(AgentEntity agent, EffectiveAccess access)
    {
        var customer = agent.Site?.CustomerId;
        return UserAccess.FilterDevices(DeviceArchive.All(db).AsNoTracking(), access, Permissions.DevicesReplace).Where(a => a.Id != agent.Id && a.RemovalRequestedUtc == null && (a.SiteId == null || a.Site!.CustomerId == customer));
    }

    /// <summary>Ohne „old“ die Geräte zur Auswahl, sonst was das neue Gerät von diesem übernehmen kann.</summary>
    /// <param name="old">Id des alten Geräts.</param>
    public async Task<IActionResult> OnGetReplaceAsync(Guid id, Guid? old, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesReplace, track: false, ct);
        if (agent is null) return denied!;
        var access = await userAccess.GetAsync(ct);
        if (old is null)
            return new JsonResult(new
            {
                ok = true, devices = (await Replaceable(agent, access).OrderBy(a => a.LastSeenUtc ?? a.CreatedUtc)
                        .Select(a => new { a.Id, a.Hostname, a.OsDescription, a.OsPlatform, a.LastUser, Site = a.Site == null ? null : a.Site.Name, a.LastSeenUtc, a.ArchivedUtc }).ToListAsync(ct))
                    .Select(a => new { a.Id, name = new Raw(a.Hostname), system = new Raw(a.OsDescription), user = new Raw(a.LastUser ?? ""), site = new Raw(a.Site ?? ""), seen = a.LastSeenUtc?.ToUnixTimeMilliseconds(), online = tracker.IsConnected(a.Id), archived = a.ArchivedUtc is not null, same = a.OsPlatform == agent.OsPlatform }),
            });
        if (await Replaceable(agent, access).Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == old, ct) is not { } from) return ReplaceAnswer(false, "Dieses Gerät gibt es nicht, oder es gehört zu einem anderen Kunden.");
        var plan = await Replacer.PlanAsync(from, agent, access, ct);
        return new JsonResult(new
        {
            ok = true, parts = plan.Parts.Select(p => new { p.Key, names = p.Names.Select(n => new Raw(n)), right = p.Right is null ? null : Permissions.LabelOf(p.Right), p.Hint }),
            programs = plan.Programs.Select(p => new { p.Id, name = new Raw(p.Name), version = new Raw(p.Version), p.Source, p.Problem, p.System }), byHand = plan.ByHand.Select(n => new Raw(n)), plan.Workflows, noSoftware = plan.NoSoftware,
            archive = from.ArchivedUtc is not null ? "done" : !access.Has(Permissions.DevicesArchive, from.Site?.CustomerId) ? "denied" : tracker.IsConnected(from.Id) ? "online" : "",
        });
    }

    /// <summary>Übernimmt vom alten Gerät, was gewählt ist.</summary>
    /// <param name="old">Id des alten Geräts.</param>
    /// <param name="parts">Teile, durch Komma getrennt: tags, fields, notes, contact, assignments, jobs, checks, monitor, software.</param>
    /// <param name="packages">Pakete, die auf das neue Gerät sollen, durch Zeilenumbruch getrennt.</param>
    /// <param name="archive">Das alte Gerät danach ins Archiv legen.</param>
    public async Task<IActionResult> OnPostReplaceAsync(Guid id, Guid old, string? parts, string? packages, bool archive, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesReplace, track: false, ct);
        if (agent is null) return denied!;
        var access = await userAccess.GetAsync(ct);
        if (await Replaceable(agent, access).Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == old, ct) is not { } from) return ReplaceAnswer(false, "Dieses Gerät gibt es nicht, oder es gehört zu einem anderen Kunden.");
        var chosen = (parts ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        if (chosen.Exists(p => !DeviceReplace.Parts.Contains(p))) return ReplaceAnswer(false, "Diesen Teil gibt es nicht.");
        if (chosen.Select(DeviceReplace.RightOf).OfType<string>().FirstOrDefault(r => r == Permissions.AssignmentsEditChange ? !access.HasGlobal(r) : !access.Has(r, agent.Site?.CustomerId)) is { } missing) return ReplaceAnswer(false, $"Dafür fehlt das Recht „{Permissions.LabelOf(missing)}“.");
        if (archive && !access.Has(Permissions.DevicesArchive, from.Site?.CustomerId)) return ReplaceAnswer(false, $"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.DevicesArchive)}“.");
        if (chosen.Count == 0 && !archive) return ReplaceAnswer(false, "Bitte mindestens einen Punkt auswählen.");
        var by = User.FindFirst("bastion:display")?.Value ?? CurrentUser;
        var (done, installs, problem) = await Replacer.RunAsync(from, agent, chosen, [.. (packages ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], access, by, ct);
        List<string> said = [done.Count == 0 ? "Es gab nichts zu übernehmen." : "Übernommen."];
        if (installs > 0) said.Add(installs == 1 ? "1 Installation ist eingereiht." : $"{installs} Installationen sind eingereiht.");
        if (archive && from.ArchivedUtc is null)
            said.Add(await HttpContext.RequestServices.GetRequiredService<DeviceArchive>().ArchiveAsync([from], by, $"Ersetzt durch {agent.Hostname}", ct) > 0 ? "Das alte Gerät liegt im Archiv." : "Das alte Gerät ist online und bleibt deshalb in der Liste.");
        if (problem is not null) said.Add(problem);
        return new JsonResult(new { ok = problem is null, message = string.Join(" ", said.Select(s => Texts.Say(s))) });
    }

    private DeviceReplace Replacer => HttpContext.RequestServices.GetRequiredService<DeviceReplace>();
    private static JsonResult ReplaceAnswer(bool ok, string message) => new(new { ok, message = Texts.Say(message) });
}
