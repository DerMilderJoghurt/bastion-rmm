using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>Ein Schritt einer Änderung, wie er im Verlauf steht.</summary>
/// <param name="State">open, running, ok, failed oder skipped.</param>
/// <param name="Note">Was dabei auffiel oder warum es nicht ging.</param>
/// <param name="Detail">Die Meldung von Microsoft im Wortlaut.</param>
public sealed record M365Step(string Text, [property: AsIs] string State, string? Note = null, [property: AsIs] string? Detail = null)
{
    public const string Open = "open", Running = "running", Ok = "ok", Failed = "failed", Skipped = "skipped";
}

/// <summary>Ein Konto, wie es gerade bei Microsoft steht.</summary>
/// <param name="Roles">Seine Admin-Rollen, auch über Gruppen.</param>
public sealed record M365Person(string Id, string Name, string Upn, bool Enabled, bool Guest, bool Synced, string Location, IReadOnlyList<M365PersonLicense> Licenses, IReadOnlyList<string> Roles);
/// <param name="Direct">Direkt zugewiesen.</param>
/// <param name="Groups">Kommt (auch) über diese Gruppen.</param>
public sealed record M365PersonLicense(string Sku, bool Direct, IReadOnlyList<string> Groups);

/// <summary>Vorlage für neue Mitarbeiter: was sie in diesem Microsoft 365 bekommen.</summary>
public sealed record M365Template
{
    public IReadOnlyList<Guid> Skus { get; init; } = [];
    public IReadOnlyList<Guid> Groups { get; init; } = [];
    public string Department { get; init; } = "";
    public string Title { get; init; } = "";
    public string Domain { get; init; } = "";
    public string Location { get; init; } = "";
}

/// <summary>Was beim Ausscheiden eines Mitarbeiters geschehen soll.</summary>
/// <param name="Forward">Neue E-Mails gehen dorthin.</param>
/// <param name="Access">Dieses Konto bekommt Zugriff auf das Postfach.</param>
/// <param name="Reply">Text der Abwesenheit.</param>
public sealed record M365Leave(bool Block, bool SignOut, bool Shared, string? Forward, bool Keep, Guid? Access, string? Reply, bool Groups, bool Licenses);
public sealed record M365NewUser(string Name, string? First, string? Last, string Upn, string Password, bool MustChange, bool Enabled, string? Department, string? Title, string Location, IReadOnlyList<Guid> Skus, IReadOnlyList<Guid> Groups);
public sealed record M365Reply(bool On, string Inside, string Outside, string Audience, DateTimeOffset? From, DateTimeOffset? Until);

/// <summary>
/// Ändert etwas in einem Microsoft 365 (ab 0.116.0): Benutzer, Lizenzen, Gruppen, Postfächer und Geräte. Jede Änderung läuft Schritt für Schritt, steht im Verlauf und im Activity Feed
/// und geht nur, wenn „Verwalten“ für dieses Microsoft 365 eingeschaltet ist. Anmeldung, Kennwort und Mehrfaktor von Konten mit Admin-Rolle rührt Bastion nicht an. Kennwörter stehen nur im Arbeitsspeicher.
/// </summary>
public sealed partial class M365Changes(IServiceScopeFactory scopes, M365Client client, M365Reader reader, M365Tenants tenants, TimeProvider time, ILogger<M365Changes> logger) : IHostedService
{
    public const int MostUsers = 50, KeepRuns = 500;
    /// <summary>So lange wartet die Seite auf das Ergebnis, danach fragt sie nach.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(8);
    /// <summary>Kleinste Pause zwischen zwei Versuchen. Die Tests stellen sie auf null.</summary>
    internal TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Etwas geht nicht, und zwar aus einem Grund, den Bastion kennt.</summary>
    private sealed class RefusedException(string message, string? detail = null) : Exception(message) { public string? Detail => detail; }
    /// <summary>Hier gibt es nichts zu tun, oder es wäre gerade schädlich.</summary>
    private sealed class SkippedException(string message) : Exception(message);

    private sealed record Step(string Text, Func<CancellationToken, Task<string?>> Run, bool Must = false);
    /// <summary>Was sich dadurch am gespeicherten Stand ändert. Bis Microsoft es überall kennt, dauert es Minuten.</summary>
    private sealed class Effects
    {
        public ConcurrentQueue<Action<M365Users>> Users { get; } = new();
        public ConcurrentQueue<Action<M365Licenses>> Licenses { get; } = new();
        public ConcurrentQueue<Action<M365Mailboxes>> Mailboxes { get; } = new();
        public ConcurrentQueue<Action<M365Security>> Security { get; } = new();
        public ConcurrentQueue<Action<M365Rules>> Rules { get; } = new();
    }
    private sealed record Order(M365TenantEntity Tenant, string Kind, string Subject, List<Step> Steps, Effects Effects, params string[] Areas);
    public sealed record Actor(Guid? Id, string Name);

    // ---- Ablauf ----

    public async Task StartAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            foreach (var run in await db.M365Runs.Where(r => r.State == M365RunEntity.Running).ToListAsync(ct))
            {
                List<M365Step> steps = [.. Steps(run).Select(s => s.State is M365Step.Open or M365Step.Running ? s with { State = M365Step.Failed, Note = "Bastion wurde dabei neu gestartet. Sieh nach, ob es noch passiert ist." } : s)];
                (run.StepsJson, run.State, run.FinishedUtc) = (Write(steps), M365RunEntity.Failed, time.GetUtcNow());
            }
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "Offene Änderungen an Microsoft 365 nicht abgeschlossen"); }
    }
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    public static List<M365Step> Steps(M365RunEntity run) => M365Areas.Read<List<M365Step>>(run.StepsJson);
    private static string Write(List<M365Step> steps) => CleanText.Any(JsonSerializer.Serialize(steps, M365Areas.Json)) ?? "[]";

    private async Task<M365RunEntity> RunAsync(BastionDbContext db, Order order, Actor by, CancellationToken ct)
    {
        if (!order.Tenant.Manage) throw new MicrosoftSetupException(M365Client.ManageOff);
        List<M365Step> steps = [.. order.Steps.Select(s => new M365Step(s.Text, M365Step.Open))];
        M365RunEntity run = new() { Id = Guid.CreateVersion7(), TenantId = order.Tenant.Id, Kind = order.Kind, Subject = Cut(order.Subject, 300), By = Cut(by.Name, 64), StartedUtc = time.GetUtcNow(), StepsJson = Write(steps) };
        db.M365Runs.Add(run);
        await db.SaveChangesAsync(ct);
        var work = Task.Run(() => WorkAsync(run.Id, order, steps, by), CancellationToken.None);
        await Task.WhenAny(work, Task.Delay(Patience, ct));
        await db.Entry(run).ReloadAsync(ct);
        return run;
    }

    private async Task WorkAsync(Guid id, Order order, List<M365Step> steps, Actor by)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var broken = false;
            for (var i = 0; i < order.Steps.Count; i++)
            {
                var step = order.Steps[i];
                if (broken) { steps[i] = steps[i] with { State = M365Step.Skipped, Note = "Nicht mehr versucht." }; continue; }
                steps[i] = steps[i] with { State = M365Step.Running };
                await SaveAsync();
                steps[i] = await OneAsync(order.Tenant, step);
                broken = step.Must && steps[i].State == M365Step.Failed;
            }
            var (good, bad) = (steps.Count(s => s.State == M365Step.Ok), steps.Count(s => s.State == M365Step.Failed));
            var state = bad == 0 ? M365RunEntity.Ok : good > 0 ? M365RunEntity.Partly : M365RunEntity.Failed;
            if (good > 0) await ApplyAsync(db, order);
            await SaveAsync(state);
            var first = steps.FirstOrDefault(s => s.State == M365Step.Failed);
            await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(by.Id, by.Name, "m365." + order.Kind, order.Tenant, Cut(string.Join(", ", new[] { order.Subject }.Concat(steps.Where(s => s.State == M365Step.Ok).Select(s => s.Text)).Distinct()), 1500), CancellationToken.None, first is null ? null : $"{first.Text}: {first.Note}");
            var old = db.M365Runs.Where(r => r.TenantId == order.Tenant.Id && r.State != M365RunEntity.Running).OrderByDescending(r => r.StartedUtc).Skip(KeepRuns).Select(r => r.Id);
            await db.M365Runs.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync();

            async Task SaveAsync(string state = M365RunEntity.Running)
            {
                var (json, end) = (Write(steps), state == M365RunEntity.Running ? (DateTimeOffset?)null : time.GetUtcNow());
                await db.M365Runs.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.StepsJson, json).SetProperty(r => r.State, state).SetProperty(r => r.FinishedUtc, end));
            }
        }
        catch (Exception e) { logger.LogError(e, "Änderung {Kind} an Microsoft 365 {Tenant} abgebrochen", order.Kind, order.Tenant.Id); }
    }

    private async Task<M365Step> OneAsync(M365TenantEntity t, Step step)
    {
        for (var again = false; ; again = true)
            try { return new(step.Text, M365Step.Ok, await step.Run(CancellationToken.None)); }
            catch (SkippedException e) { return new(step.Text, M365Step.Skipped, e.Message); }
            catch (RefusedException e) { return new(step.Text, M365Step.Failed, e.Message, e.Detail); }
            // Das Recht kann neu sein. Ein neues Token kennt es, das alte nicht.
            catch (M365Exception e) when (!again && e.Forbidden) { client.Forget(t.Id); }
            catch (M365Exception e) { return new(step.Text, M365Step.Failed, Explain(e), e.Detail.Length > 0 ? Cut(e.Detail, 300) : null); }
            catch (Exception e)
            {
                logger.LogWarning(e, "Schritt an Microsoft 365 {Tenant}", t.Id);
                return new(step.Text, M365Step.Failed, "Microsoft hat etwas geantwortet, das Bastion nicht lesen kann.");
            }
    }

    /// <summary>Häufige Fehler in einfachen Worten, mit dem, was hilft.</summary>
    internal static string Explain(M365Exception e)
    {
        bool Says(string word) => e.Detail.Contains(word, StringComparison.OrdinalIgnoreCase);
        return Says("same value for property userPrincipalName") || Says("userPrincipalName already exists") ? "Diesen Anmeldenamen gibt es schon."
            : Says("proxyAddresses already exists") || Says("same value for property proxyAddresses") ? "Diese E-Mail-Adresse gehört schon jemand anderem."
            : Says("password complexity") || Says("password does not comply") || Says("PasswordProfile") || Says("weak password") || Says("banned password") ? "Das Kennwort nimmt Microsoft nicht an. Nimm ein längeres, das keine üblichen Wörter enthält."
            : Says("does not have any available licenses") || Says("CountViolation") ? "Von dieser Lizenz ist keine mehr frei. Kaufe eine dazu oder nimm sie jemand anderem weg."
            : Says("MutuallyExclusive") || Says("conflicting service plans") ? "Diese Lizenz verträgt sich nicht mit einer, die das Konto schon hat. Nimm die andere zuerst weg."
            : Says("DependencyViolation") || Says("depends on") ? "Eine andere Lizenz des Kontos braucht diese hier. Nimm die andere zuerst weg."
            : Says("usage location") ? "Dem Konto fehlt das Land. Ohne das vergibt Microsoft keine Lizenz."
            : Says("inherited from a group") ? "Diese Lizenz kommt über eine Gruppe. Nimm das Konto aus der Gruppe."
            : Says("on-premises mastered") || Says("Directory Sync") || Says("out of the current user's write scope") || Says("synchronized from your on-premises") ? "Das kommt aus dem eigenen Active Directory und lässt sich nur dort ändern."
            : Says("couldn't be found") || Says("ManagementObjectNotFound") ? "Exchange kennt dieses Postfach nicht. Ohne Lizenz für Exchange gibt es keins, und ein neues braucht ein paar Minuten."
            : Says("license for Intune") || Says("not licensed") ? "Dem Kunden fehlt dafür die Lizenz."
            : e.Forbidden ? "Microsoft erlaubt das der Anwendung nicht. Sind die Rechte gerade erst dazugekommen, warte ein paar Minuten, sonst verbinde dieses Microsoft 365 neu."
            : e.Status == HttpStatusCode.NotFound ? "Das gibt es bei Microsoft nicht mehr." : e.Message;
    }

    /// <summary>Versucht es noch einmal, solange Microsoft das neue Konto noch nicht überall kennt.</summary>
    private async Task PatientAsync(Func<Task> run, int tries, CancellationToken ct)
    {
        for (var i = 1; ; i++)
            try { await run(); return; }
            catch (M365Exception e) when (i < tries && (e.Status is HttpStatusCode.NotFound || e.Detail.Contains("couldn't be found", StringComparison.OrdinalIgnoreCase) || e.Detail.Contains("does not exist", StringComparison.OrdinalIgnoreCase))) { await Task.Delay(Pause * i, time, ct); }
    }

    private async Task ApplyAsync(BastionDbContext db, Order order)
    {
        try
        {
            await One(M365Areas.Users, order.Effects.Users);
            await One(M365Areas.Licenses, order.Effects.Licenses);
            await One(M365Areas.Mailboxes, order.Effects.Mailboxes);
            await One(M365Areas.Security, order.Effects.Security);
            await One(M365Areas.Rules, order.Effects.Rules);
        }
        // Der gespeicherte Stand kommt gleich ohnehin neu.
        catch (Exception e) { logger.LogWarning(e, "Stand von Microsoft 365 {Tenant} nicht angepasst", order.Tenant.Id); }
        tenants.ReadLater(order.Tenant.Id, order.Areas);

        async Task One<T>(string area, ConcurrentQueue<Action<T>> changes) where T : M365AreaData, new()
        {
            if (changes.IsEmpty || await db.M365Areas.FirstOrDefaultAsync(a => a.TenantId == order.Tenant.Id && a.Kind == area && a.AtUtc != null) is not { } row) return;
            var data = M365Areas.Read<T>(row.DataJson);
            foreach (var change in changes) change(data);
            row.DataJson = CleanText.Any(JsonSerializer.Serialize(data, M365Areas.Json)) ?? "{}";
            row.SummaryJson = M365Summary.Of(area, row.DataJson, time.GetUtcNow());
            await db.SaveChangesAsync();
        }
    }

    // ---- Nachsehen, wie es gerade ist ----

    public async Task<M365Person> PersonAsync(M365TenantEntity t, string id, CancellationToken ct)
    {
        var u = await client.GetAsync(t, $"/v1.0/users/{Uri.EscapeDataString(id)}?$select=id,displayName,userPrincipalName,accountEnabled,userType,onPremisesSyncEnabled,usageLocation,assignedLicenses,licenseAssignmentStates", ct);
        var key = Str(u, "id");
        if (key.Length == 0) throw new M365Exception("Das gibt es bei Microsoft nicht mehr.", HttpStatusCode.NotFound);
        var states = M365Client.Items(u, "licenseAssignmentStates").Select(s => (Sku: Str(s, "skuId"), Group: Str(s, "assignedByGroup"))).ToLookup(s => s.Sku, s => s.Group, StringComparer.OrdinalIgnoreCase);
        List<M365PersonLicense> licenses = [.. M365Client.Items(u, "assignedLicenses").Select(l => Str(l, "skuId")).Select(s => new M365PersonLicense(s, !states[s].Any() || states[s].Any(g => g.Length == 0), [.. states[s].Where(g => g.Length > 0)]))];
        var roles = await client.AllAsync(t, $"/v1.0/users/{key}/transitiveMemberOf?$select=id,displayName&$top=999", m => (Role: Str(m, "@odata.type") == "#microsoft.graph.directoryRole", Name: Str(m, "displayName")), ct);
        return new(key, Str(u, "displayName"), Str(u, "userPrincipalName"), Flag(u, "accountEnabled"), Str(u, "userType") == "Guest", Flag(u, "onPremisesSyncEnabled"), Str(u, "usageLocation"), licenses, [.. roles.Where(r => r.Role).Select(r => r.Name).Distinct()]);
    }

    /// <summary>Die Gruppen, in denen es direkt ist.</summary>
    public async Task<List<(string Id, string Name)>> GroupsOfAsync(M365TenantEntity t, string id, CancellationToken ct)
        => [.. (await client.AllAsync(t, $"/v1.0/users/{id}/memberOf?$select=id,displayName&$top=999", m => (Type: Str(m, "@odata.type"), Id: Str(m, "id"), Name: Str(m, "displayName")), ct)).Where(m => m.Type == "#microsoft.graph.group").Select(m => (m.Id, m.Name)).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];

    private async Task<M365Person> TouchableAsync(M365TenantEntity t, string id, bool sync, CancellationToken ct)
    {
        var p = await PersonAsync(t, id, ct);
        if (p.Roles.Count > 0) throw new RefusedException("Dieses Konto hat Admin-Rechte. Solche Konten ändert Bastion nicht, mach das im Admin Center von Microsoft.");
        if (sync && p.Synced) throw new RefusedException("Dieses Konto kommt aus dem eigenen Active Directory. Ändere es dort.");
        return p;
    }

    private sealed record Group(string Id, string Name, bool Mail);
    private async Task<Group> GroupAsync(M365TenantEntity t, Guid id, CancellationToken ct)
    {
        var g = await client.GetAsync(t, $"/v1.0/groups/{id}?$select=id,displayName,groupTypes,mailEnabled,onPremisesSyncEnabled,isAssignableToRole", ct);
        var types = M365Client.Items(g, "groupTypes").Select(x => x.GetString()).ToList();
        if (Flag(g, "onPremisesSyncEnabled")) throw new RefusedException("Diese Gruppe kommt aus dem eigenen Active Directory. Ändere sie dort.");
        if (types.Contains("DynamicMembership")) throw new RefusedException("In diese Gruppe kommt man nur über ihre Regel bei Microsoft, nicht einzeln.");
        if (Flag(g, "isAssignableToRole")) throw new RefusedException("Diese Gruppe kann Admin-Rechte geben. Solche Gruppen ändert Bastion nicht.");
        return new(id.ToString(), Str(g, "displayName"), Flag(g, "mailEnabled") && !types.Contains("Unified"));
    }

    private async Task MemberAsync(M365TenantEntity t, Group g, string user, bool add, CancellationToken ct)
    {
        try
        {
            if (g.Mail) await client.ExchangeChangeAsync(t, add ? "Add-DistributionGroupMember" : "Remove-DistributionGroupMember", new Dictionary<string, object?> { ["Identity"] = g.Id, ["Member"] = user, ["BypassSecurityGroupManagerCheck"] = true, ["Confirm"] = false }, ct);
            else if (add) await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/groups/{g.Id}/members/$ref", new Dictionary<string, string> { ["@odata.id"] = client.Link(user) }, ct);
            else await client.ChangeAsync(t, HttpMethod.Delete, $"/v1.0/groups/{g.Id}/members/{user}/$ref", null, ct);
        }
        catch (M365Exception e) when (add ? Has(e, "already exist", "already a member") : Has(e, "isn't a member", "is not a member") || !g.Mail && e.Status == HttpStatusCode.NotFound) { /* Dann ist es schon so. */ }
    }

    private static bool Has(M365Exception e, params string[] words) => words.Any(w => e.Detail.Contains(w, StringComparison.OrdinalIgnoreCase));

    // ---- Benutzer ----

    private static readonly Dictionary<string, object?> NoBody = [];

    /// <summary>Ein Schritt im Active Directory des Kunden.</summary>
    /// <param name="before">Steht vor der Meldung, wenn es nicht klappt.</param>
    private async Task<string?> DirectoryAsync(M365AdStep step, Actor by, string before, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        try { return await scope.ServiceProvider.GetRequiredService<M365Directory>().RunAsync(step, by, ct); }
        catch (MicrosoftSetupException e) { throw new RefusedException(before + e.Message); }
    }

    /// <summary>Was mit einem oder mehreren Konten auf einmal geht.</summary>
    private async Task<M365RunEntity> EachAsync(BastionDbContext db, M365TenantEntity t, string kind, IReadOnlyCollection<Guid> users, Actor by, Func<string, string, Effects, CancellationToken, Task<string?>> run, CancellationToken ct, params string[] areas)
    {
        var known = await NamesAsync(db, t, users, ct);
        Effects effects = new();
        List<Step> steps = [.. known.Select(u => new Step(u.Name, stop => run(u.Id, u.Upn, effects, stop)))];
        return await RunAsync(db, new(t, kind, Subject(known.Select(u => u.Name)), steps, effects, areas), by, ct);
    }

    private static string Subject(IEnumerable<string> names) => Cut(string.Join(", ", names), 300);

    private static async Task<List<(string Id, string Name, string Upn)>> NamesAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> users, CancellationToken ct)
    {
        if (users.Count == 0) throw new MicrosoftSetupException("Wähle zuerst einen Benutzer.");
        if (users.Count > MostUsers) throw new MicrosoftSetupException($"Mehr als {MostUsers} Benutzer auf einmal gehen nicht.");
        var all = (await AreaAsync<M365Users>(db, t.Id, M365Areas.Users, ct)).Users.ToDictionary(u => u.Id, StringComparer.OrdinalIgnoreCase);
        return [.. users.Select(id => all.TryGetValue(id.ToString(), out var u) ? (u.Id, u.Name, u.Upn) : throw new MicrosoftSetupException("Diesen Benutzer kennt Bastion nicht. Lies zuerst neu."))];
    }

    private static async Task<T> AreaAsync<T>(BastionDbContext db, Guid tenant, string area, CancellationToken ct) where T : new()
        => M365Areas.Read<T>(await db.M365Areas.AsNoTracking().Where(a => a.TenantId == tenant && a.Kind == area).Select(a => a.DataJson).FirstOrDefaultAsync(ct));

    public Task<M365RunEntity> BlockAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> users, bool block, IReadOnlyDictionary<string, M365AdStep> ad, Actor by, CancellationToken ct) => EachAsync(db, t, block ? "user.block" : "user.unblock", users, by, async (id, _, effects, stop) =>
    {
        var p = await TouchableAsync(t, id, false, stop);
        var here = ad.GetValueOrDefault(id);
        if (!block && here is not null) await DirectoryAsync(here, by, "", stop);
        await EnableAsync(t, id, !block, effects, stop);
        if (!block) return !p.Synced ? null : here is not null ? "Auch im Active Directory entsperrt." : "Das Konto kommt aus dem Active Directory. Ist es dort gesperrt, sperrt der nächste Abgleich es wieder.";
        // Gesperrt heißt nur, dass keine neue Anmeldung geht. Offene Sitzungen laufen sonst noch bis zu einer Stunde weiter.
        await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/users/{id}/revokeSignInSessions", NoBody, stop);
        if (here is not null) { await DirectoryAsync(here, by, "In Microsoft 365 ist das Konto gesperrt, im Active Directory nicht: ", stop); return "Auch im Active Directory gesperrt."; }
        return p.Synced ? AdBlock : null;
    }, ct, M365Areas.Users, M365Areas.Licenses);
    // Entra Connect überschreibt accountEnabled bei jedem Abgleich mit dem Stand aus dem AD.
    private const string AdBlock = "Sofort gesperrt, aber nur bis zum nächsten Abgleich. Sperre das Konto auch im Active Directory, sonst ist es bald wieder frei.";

    private async Task EnableAsync(M365TenantEntity t, string id, bool on, Effects effects, CancellationToken ct)
    {
        await client.ChangeAsync(t, HttpMethod.Patch, $"/v1.0/users/{id}", new { accountEnabled = on }, ct);
        effects.Users.Enqueue(d => Change(d.Users, u => u.Id == id, u => u with { Enabled = on }));
        effects.Security.Enqueue(d => { foreach (var m in d.Mfa ?? []) if (m.Id == id) m.Enabled = on; });
    }

    public Task<M365RunEntity> SignOutAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> users, Actor by, CancellationToken ct) => EachAsync(db, t, "user.signout", users, by, async (id, _, _, stop) =>
    {
        await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/users/{id}/revokeSignInSessions", NoBody, stop);
        return null;
    }, ct);

    public Task<M365RunEntity> PasswordAsync(BastionDbContext db, M365TenantEntity t, Guid user, string password, bool must, M365AdStep? ad, Actor by, CancellationToken ct) => EachAsync(db, t, "user.password", [user], by, async (id, _, _, stop) =>
    {
        var note = await NewPasswordAsync(t, id, password, must, ad, by, stop);
        await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/users/{id}/revokeSignInSessions", NoBody, stop);
        return note;
    }, ct);

    /// <summary>Setzt das Kennwort dort, wo das Konto herkommt.</summary>
    private async Task<string?> NewPasswordAsync(M365TenantEntity t, string id, string password, bool must, M365AdStep? ad, Actor by, CancellationToken ct)
    {
        await TouchableAsync(t, id, ad is null, ct);
        if (ad is not null) { await DirectoryAsync(ad, by, "", ct); return "Im Active Directory geändert. Bis es auch in Microsoft 365 gilt, dauert es ein paar Minuten."; }
        await client.ChangeAsync(t, HttpMethod.Patch, $"/v1.0/users/{id}", new { passwordProfile = new { password, forceChangePasswordNextSignIn = must } }, ct);
        return null;
    }

    private static readonly Dictionary<string, string> Resettable = new() { ["#microsoft.graph.phoneAuthenticationMethod"] = "phoneMethods", ["#microsoft.graph.microsoftAuthenticatorAuthenticationMethod"] = "microsoftAuthenticatorMethods", ["#microsoft.graph.softwareOathAuthenticationMethod"] = "softwareOathMethods" };

    /// <summary>Nimmt Telefon, Authenticator und Codes weg. Bei der nächsten Anmeldung richtet der Benutzer sie neu ein.</summary>
    public Task<M365RunEntity> MfaAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> users, Actor by, CancellationToken ct) => EachAsync(db, t, "user.mfa", users, by, async (id, _, effects, stop) =>
    {
        var note = await ResetMfaAsync(t, id, effects, stop);
        await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/users/{id}/revokeSignInSessions", NoBody, stop);
        return note;
    }, ct, M365Areas.Security);

    private async Task<string?> ResetMfaAsync(M365TenantEntity t, string id, Effects effects, CancellationToken stop)
    {
        await TouchableAsync(t, id, false, stop);
        var all = await client.AllAsync(t, $"/v1.0/users/{id}/authentication/methods", m => (Type: Str(m, "@odata.type"), Id: Str(m, "id")), stop);
        var open = all.Where(m => Resettable.ContainsKey(m.Type)).ToList();
        var stay = all.Any(m => m.Type is "#microsoft.graph.fido2AuthenticationMethod" or "#microsoft.graph.windowsHelloForBusinessAuthenticationMethod");
        if (open.Count == 0) throw new SkippedException(stay ? "Es gibt nur Sicherheitsschlüssel oder Windows Hello. Die lässt Bastion stehen." : "Hier ist nichts eingerichtet.");
        // Die bevorzugte Methode lässt sich erst löschen, wenn es keine andere mehr gibt.
        for (var round = 0; open.Count > 0; round++)
        {
            List<(string Type, string Id)> left = [];
            foreach (var m in open)
                try { await client.ChangeAsync(t, HttpMethod.Delete, $"/v1.0/users/{id}/authentication/{Resettable[m.Type]}/{Uri.EscapeDataString(m.Id)}", null, stop); }
                catch (M365Exception e) when (e.Status == HttpStatusCode.NotFound) { }
                catch (M365Exception e) when (round == 0 && open.Count > 1 && e.Status == HttpStatusCode.BadRequest) { left.Add(m); }
            open = left;
        }
        if (!stay) effects.Security.Enqueue(d => { if (d.Mfa is { } list) Change(list, m => m.Id == id, m => m with { Registered = false, Methods = [] }); });
        return stay ? "Sicherheitsschlüssel und Windows Hello bleiben bestehen." : null;
    }

    // ---- Lizenzen und Gruppen ----

    /// <param name="location">Land für Konten, bei denen noch keins steht.</param>
    public async Task<M365RunEntity> LicensesAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> add, IReadOnlyCollection<Guid> remove, string location, Actor by, CancellationToken ct)
    {
        if (add.Count + remove.Count == 0) throw new MicrosoftSetupException("Wähle zuerst eine Lizenz.");
        var skus = await SkusAsync(db, t, [.. add, .. remove], ct);
        return await EachAsync(db, t, "user.licenses", users, by, async (id, upn, effects, stop) =>
        {
            var p = await PersonAsync(t, id, stop);
            List<string> more = [.. add.Select(s => s.ToString()).Where(s => !p.Licenses.Any(l => l.Direct && Same(l.Sku, s)))], less = [.. remove.Select(s => s.ToString()).Where(s => p.Licenses.Any(l => Same(l.Sku, s)))];
            var stuck = less.Where(s => p.Licenses.Any(l => Same(l.Sku, s) && !l.Direct)).ToList();
            less = [.. less.Except(stuck)];
            if (more.Count + less.Count == 0) throw stuck.Count > 0 ? new RefusedException("Diese Lizenz kommt über eine Gruppe. Nimm das Konto aus der Gruppe.") : new SkippedException("Das ist schon so.");
            await AssignAsync(t, p, more, less, location, effects, stop);
            return string.Join(", ", more.Select(s => "+ " + skus[s]).Concat(less.Select(s => "− " + skus[s]))) + (stuck.Count > 0 ? ". Der Rest kommt über eine Gruppe und bleibt." : "");
        }, ct, M365Areas.Users, M365Areas.Licenses, M365Areas.Mailboxes);
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private async Task AssignAsync(M365TenantEntity t, M365Person p, List<string> add, List<string> remove, string location, Effects effects, CancellationToken ct)
    {
        if (add.Count > 0 && p.Location.Length == 0) await client.ChangeAsync(t, HttpMethod.Patch, $"/v1.0/users/{p.Id}", new { usageLocation = location }, ct);
        await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/users/{p.Id}/assignLicense", new { addLicenses = add.Select(s => new { skuId = s, disabledPlans = Array.Empty<string>() }), removeLicenses = remove }, ct);
        effects.Users.Enqueue(d => Change(d.Users, u => u.Id == p.Id, u => u with { Skus = [.. u.Skus.Where(s => !remove.Any(r => Same(r, s))).Union(add, StringComparer.OrdinalIgnoreCase)] }));
        effects.Licenses.Enqueue(d =>
        {
            Change(d.Skus, s => add.Any(a => Same(a, s.Id)), s => s with { Used = s.Used + 1 });
            Change(d.Skus, s => remove.Any(r => Same(r, s.Id)), s => s with { Used = Math.Max(0, s.Used - 1) });
            var gone = d.Skus.Where(s => remove.Any(r => Same(r, s.Id))).Select(s => s.Name).ToHashSet();
            Change(d.Idle, i => Same(i.Upn, p.Upn), i => i with { Licenses = [.. i.Licenses.Where(l => !gone.Contains(l))] });
            d.Idle.RemoveAll(i => i.Licenses.Count == 0);
        });
    }

    private static async Task<Dictionary<string, string>> SkusAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> wanted, CancellationToken ct)
    {
        var all = (await AreaAsync<M365Licenses>(db, t.Id, M365Areas.Licenses, ct)).Skus.DistinctBy(s => s.Id).ToDictionary(s => s.Id, s => s.Name, StringComparer.OrdinalIgnoreCase);
        return wanted.Select(w => w.ToString()).All(all.ContainsKey) ? all : throw new MicrosoftSetupException("Diese Lizenz gibt es hier nicht. Lies zuerst neu.");
    }

    private static async Task<List<(Guid Id, string Name)>> GroupsAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> wanted, CancellationToken ct)
    {
        if (wanted.Count == 0) return [];
        if (wanted.Count > 30) throw new MicrosoftSetupException("Mehr als 30 Gruppen auf einmal gehen nicht.");
        var all = (await AreaAsync<M365Users>(db, t.Id, M365Areas.Users, ct)).Groups.ToDictionary(g => g.Id, g => g.Name, StringComparer.OrdinalIgnoreCase);
        return [.. wanted.Select(w => all.TryGetValue(w.ToString(), out var name) ? (w, name) : throw new MicrosoftSetupException("Diese Gruppe gibt es hier nicht. Lies zuerst neu."))];
    }

    private static void Joined(Effects effects, string group, string user, bool add) => effects.Users.Enqueue(d =>
    {
        if (d.Groups.FindIndex(g => Same(g.Id, group)) is not (>= 0 and var at) || d.Users.Find(u => u.Id == user) is not { } u || u.Groups.Contains(at) == add) return;
        u.Groups = add ? [.. u.Groups, at] : [.. u.Groups.Where(g => g != at)];
        if (d.Groups[at].Members is { } n) d.Groups[at].Members = Math.Max(0, n + (add ? 1 : -1));
    });

    public async Task<M365RunEntity> MembersAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> add, IReadOnlyCollection<Guid> remove, Actor by, CancellationToken ct)
    {
        if (add.Count + remove.Count == 0) throw new MicrosoftSetupException("Wähle zuerst eine Gruppe.");
        var (people, more, less) = (await NamesAsync(db, t, users, ct), await GroupsAsync(db, t, add, ct), await GroupsAsync(db, t, remove, ct));
        Effects effects = new();
        List<Step> steps = [.. more.Select(g => (g, true)).Concat(less.Select(g => (g, false))).SelectMany(x => people.Select(u => new Step(x.Item2 ? $"{u.Name} in „{x.g.Name}“ aufnehmen" : $"{u.Name} aus „{x.g.Name}“ nehmen", async stop =>
        {
            await MemberAsync(t, await GroupAsync(t, x.g.Id, stop), u.Id, x.Item2, stop);
            Joined(effects, x.g.Id.ToString(), u.Id, x.Item2);
            return null;
        })))];
        return await RunAsync(db, new(t, "user.groups", Subject(people.Select(u => u.Name)), steps, effects, M365Areas.Users), by, ct);
    }

    // ---- Neuer Mitarbeiter ----

    [GeneratedRegex(@"^[A-Za-z0-9._\-']{1,64}@[A-Za-z0-9.\-]{1,190}$")] private static partial Regex Login();
    [GeneratedRegex("^[A-Z]{2}$")] internal static partial Regex Country();

    public async Task<M365RunEntity> CreateAsync(BastionDbContext db, M365TenantEntity t, M365NewUser n, Actor by, CancellationToken ct)
    {
        if (n.Name.Trim().Length is 0 or > 256) throw new MicrosoftSetupException("Bitte einen Namen angeben.");
        if (!Login().IsMatch(n.Upn)) throw new MicrosoftSetupException("Der Anmeldename sieht so aus: vorname.nachname@firma.de. Umlaute und Leerzeichen gehen nicht.");
        if (!Country().IsMatch(n.Location)) throw new MicrosoftSetupException("Das Land besteht aus zwei Buchstaben, zum Beispiel DE.");
        Password(n.Password);
        var (skus, groups) = (await SkusAsync(db, t, n.Skus, ct), await GroupsAsync(db, t, n.Groups, ct));
        Effects effects = new();
        var id = "";
        List<Step> steps =
        [
            new($"Konto {n.Upn} anlegen", async stop =>
            {
                var made = await client.ChangeAsync(t, HttpMethod.Post, "/v1.0/users", new Dictionary<string, object?>(new Dictionary<string, object?>
                {
                    ["accountEnabled"] = n.Enabled, ["displayName"] = n.Name.Trim(), ["givenName"] = Or(n.First), ["surname"] = Or(n.Last), ["userPrincipalName"] = n.Upn, ["mailNickname"] = n.Upn[..n.Upn.IndexOf('@')], ["usageLocation"] = n.Location, ["department"] = Or(n.Department), ["jobTitle"] = Or(n.Title),
                    ["passwordProfile"] = new { password = n.Password, forceChangePasswordNextSignIn = n.MustChange },
                }.Where(x => x.Value is not null)), stop);
                id = Str(made, "id");
                if (id.Length == 0) throw new RefusedException("Microsoft hat das Konto angelegt, aber keine Kennung genannt. Lies neu und mach dort weiter.");
                effects.Users.Enqueue(d => d.Users.Add(new(id, n.Name.Trim(), n.Upn, null, n.Enabled, false, false, time.GetUtcNow(), null, Or(n.Department), Or(n.Title), []) { Location = n.Location }));
                return null;
            }, Must: true),
        ];
        if (n.Skus.Count > 0) steps.Add(new($"Lizenzen zuweisen: {string.Join(", ", n.Skus.Select(s => skus[s.ToString()]))}", async stop =>
        {
            await PatientAsync(() => AssignAsync(t, new(id, n.Name, n.Upn, true, false, false, n.Location, [], []), [.. n.Skus.Select(s => s.ToString())], [], n.Location, effects, stop), 5, stop);
            return null;
        }));
        foreach (var g in groups) steps.Add(new($"In „{g.Name}“ aufnehmen", async stop =>
        {
            var group = await GroupAsync(t, g.Id, stop);
            // Exchange kennt ein neues Konto erst, wenn sein Postfach da ist. Das dauert ein paar Minuten.
            await PatientAsync(() => MemberAsync(t, group, id, true, stop), group.Mail ? 10 : 5, stop);
            Joined(effects, g.Id.ToString(), id, true);
            return null;
        }));
        return await RunAsync(db, new(t, "user.create", n.Name.Trim(), steps, effects, M365Areas.Users, M365Areas.Licenses, M365Areas.Mailboxes, M365Areas.Security), by, ct);
    }

    internal static void Password(string? password) { if (password is null || password.Length is < 8 or > 256) throw new MicrosoftSetupException("Das Kennwort braucht mindestens 8 Zeichen."); }

    // ---- Mitarbeiter geht ----

    /// <summary>Größer darf ein freigegebenes Postfach ohne eigene Lizenz nicht sein.</summary>
    internal const long SharedLimit = 50L * 1024 * 1024 * 1024;

    public async Task<M365RunEntity> LeaveAsync(BastionDbContext db, M365TenantEntity t, Guid user, M365Leave want, M365AdStep? ad, Actor by, CancellationToken ct)
    {
        var person = (await NamesAsync(db, t, [user], ct))[0];
        var id = person.Id;
        Effects effects = new();
        List<Step> steps = [];
        // Ohne umgewandeltes Postfach löscht Microsoft es 30 Tage nach dem Entzug der Lizenz. Darum behält das Konto sie dann.
        string? keep = null;
        M365Person? p = null;
        var none = false;
        steps.Add(new("Konto prüfen", async stop => { p = await TouchableAsync(t, id, false, stop); return null; }, Must: true));
        if (ad is not null) steps.Add(new("Im Active Directory ausscheiden lassen", stop => DirectoryAsync(ad, by, "", stop)));
        if (want.Block) steps.Add(new("Anmeldung sperren", async stop =>
        {
            await EnableAsync(t, id, false, effects, stop);
            return p!.Synced && ad?.Change.Enabled != false ? AdBlock : null;
        }));
        if (want.SignOut) steps.Add(new("Überall abmelden", async stop => { await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/users/{id}/revokeSignInSessions", NoBody, stop); return null; }));
        if (want.Reply is { Length: > 0 } text) steps.Add(new("Abwesenheit einschalten", async stop => { await ReplyAsync(t, id, new(true, text, text, "all", null, null), stop); return null; }));
        if (want.Shared) steps.Add(new("Postfach in ein freigegebenes umwandeln", async stop =>
        {
            keep = "Das Postfach ist nicht umgewandelt. Ohne Lizenz würde Microsoft es nach 30 Tagen löschen, deshalb bleibt sie.";
            if (await BoxAsync(t, id, stop) is not { } box) { (none, keep) = (true, null); throw new SkippedException("Dieses Konto hat kein Postfach."); }
            if (Str(box, "RecipientTypeDetails") != "SharedMailbox")
            {
                await client.ExchangeChangeAsync(t, "Set-Mailbox", new Dictionary<string, object?> { ["Identity"] = id, ["Type"] = "Shared" }, stop);
                for (var i = 0; ; i++)
                {
                    if (await BoxAsync(t, id, stop) is { } now && Str(now, "RecipientTypeDetails") == "SharedMailbox") break;
                    if (i >= 11) throw new RefusedException("Exchange hat das Postfach noch nicht umgewandelt. Versuch es in ein paar Minuten noch einmal.");
                    await Task.Delay(Pause, time, stop);
                }
            }
            effects.Mailboxes.Enqueue(d => Change(d.Boxes, b => Same(b.Upn, person.Upn), b => b with { Kind = "shared" }));
            var size = M365Reader.SizeOf((await client.ExchangeAsync(t, "Get-MailboxStatistics", new Dictionary<string, object?> { ["Identity"] = id }, stop)).FirstOrDefault());
            keep = size > SharedLimit ? "Das Postfach ist größer als 50 GB. So groß darf ein freigegebenes nur mit Lizenz sein, deshalb bleibt sie." : Str(box, "ArchiveStatus") == "Active" ? "Das Postfach hat ein Archiv. Das gibt es nur mit Lizenz, deshalb bleibt sie." : null;
            return null;
        }));
        if (want.Forward is { Length: > 0 } to)
        {
            Address(to);
            steps.Add(new($"E-Mails weiterleiten an {to}", async stop => { if (none) throw new SkippedException("Dieses Konto hat kein Postfach."); await SendOnAsync(t, id, person.Name, person.Upn, to, want.Keep, effects, stop); return null; }));
        }
        if (want.Access is { } heir)
        {
            var other = (await NamesAsync(db, t, [heir], ct))[0];
            if (heir == user) throw new MicrosoftSetupException("Zugriff bekommt jemand anderes, nicht das Konto selbst.");
            steps.Add(new($"{other.Name} Zugriff auf das Postfach geben", async stop => { if (none) throw new SkippedException("Dieses Konto hat kein Postfach."); await GrantAsync(t, id, other.Id, true, true, true, stop); return null; }));
        }
        if (want.Groups) steps.Add(new("Aus allen Gruppen nehmen", async stop =>
        {
            var licensing = p!.Licenses.SelectMany(l => l.Groups).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<string> stay = [];
            var done = 0;
            foreach (var g in await GroupsOfAsync(t, id, stop))
            {
                if (keep is not null && licensing.Contains(g.Id)) { stay.Add(g.Name); continue; }
                try { await MemberAsync(t, await GroupAsync(t, Guid.Parse(g.Id), stop), id, false, stop); Joined(effects, g.Id, id, false); done++; }
                catch (RefusedException) { stay.Add(g.Name); }
            }
            return stay.Count > 0 ? $"Aus {done} Gruppen genommen. Geblieben: {Cut(string.Join(", ", stay), 300)}" : done == 1 ? "1 Gruppe" : $"{done} Gruppen";
        }));
        if (want.Licenses) steps.Add(new("Lizenzen freigeben", async stop =>
        {
            if (keep is not null) throw new SkippedException(keep);
            // Wer das Postfach nicht umwandelt, verliert es. Das soll nicht aus Versehen passieren.
            if (!want.Shared && await BoxAsync(t, id, stop) is { } box && Str(box, "RecipientTypeDetails") != "SharedMailbox") throw new SkippedException("Das Postfach ist noch ein eigenes. Ohne Lizenz löscht Microsoft es nach 30 Tagen. Wandle es erst um oder entzieh die Lizenz einzeln.");
            p = await PersonAsync(t, id, stop);
            var mine = p.Licenses.Where(l => l.Direct).Select(l => l.Sku).ToList();
            var rest = p.Licenses.Any(l => !l.Direct);
            if (mine.Count == 0) throw new SkippedException(rest ? "Die Lizenzen kommen über eine Gruppe. Sie werden frei, sobald das Konto nicht mehr darin ist." : "Dieses Konto hat keine Lizenz.");
            await AssignAsync(t, p, [], mine, "", effects, stop);
            return rest ? "Ein Teil kommt über eine Gruppe und bleibt." : null;
        }));
        if (steps.Count == 1) throw new MicrosoftSetupException("Wähle, was passieren soll.");
        return await RunAsync(db, new(t, "user.leave", person.Name, steps, effects, M365Areas.Users, M365Areas.Licenses, M365Areas.Mailboxes, M365Areas.Security), by, ct);
    }

    // ---- Postfächer ----

    private async Task<JsonElement?> BoxAsync(M365TenantEntity t, string id, CancellationToken ct)
    {
        try { return (await client.ExchangeAsync(t, "Get-Mailbox", new Dictionary<string, object?> { ["Identity"] = id }, ct)).Select(b => (JsonElement?)b).FirstOrDefault(); }
        catch (M365Exception e) when (e.Status == HttpStatusCode.NotFound || Has(e, "couldn't be found", "ManagementObjectNotFound")) { return null; }
    }

    /// <summary>Eine Eigenschaft fehlt, statt die anderen mitzureißen.</summary>
    private static async Task<T?> TryAsync<T>(Func<Task<T>> read) where T : class { try { return await read(); } catch (M365Exception e) when (!e.SignIn) { return null; } }

    /// <summary>Weiterleitung, Abwesenheit und Zugriffe eines Postfachs, wie sie gerade sind.</summary>
    public async Task<object> MailboxAsync(M365TenantEntity t, string user, CancellationToken ct)
    {
        var p = await PersonAsync(t, user, ct);
        if (await BoxAsync(t, p.Id, ct) is not { } box) throw new M365Exception("Dieses Konto hat kein Postfach.");
        Dictionary<string, object?> who = new() { ["Identity"] = p.Id };
        var full = TryAsync(() => client.ExchangeAsync(t, "Get-MailboxPermission", who, ct));
        var send = TryAsync(() => client.ExchangeAsync(t, "Get-RecipientPermission", who, ct));
        var reply = TryAsync<object>(async () =>
        {
            var r = await client.GetAsync(t, $"/v1.0/users/{p.Id}/mailboxSettings/automaticRepliesSetting", ct);
            return new
            {
                on = Str(r, "status") is "alwaysEnabled" or "scheduled", planned = Str(r, "status") == "scheduled", audience = Str(r, "externalAudience") is { Length: > 0 } a ? a : "all",
                inside = new Pages.Patching.IndexModel.Raw(FromHtml(Str(r, "internalReplyMessage"))), outside = new Pages.Patching.IndexModel.Raw(FromHtml(Str(r, "externalReplyMessage"))), from = When(r, "scheduledStartDateTime"), until = When(r, "scheduledEndDateTime"),
            };
        });
        Dictionary<string, (bool Full, bool Send)> access = new(StringComparer.OrdinalIgnoreCase);
        foreach (var x in await full ?? []) if (Real(Str(x, "User")) && !Flag(x, "IsInherited") && !Flag(x, "Deny") && Holds(x, "FullAccess")) access[Str(x, "User")] = (true, false);
        foreach (var x in await send ?? []) if (Real(Str(x, "Trustee")) && Holds(x, "SendAs")) access[Str(x, "Trustee")] = (access.GetValueOrDefault(Str(x, "Trustee")).Full, true);
        return new
        {
            id = p.Id, upn = new Pages.Patching.IndexModel.Raw(p.Upn), name = new Pages.Patching.IndexModel.Raw(p.Name), kind = M365Reader.Kind(Str(box, "RecipientTypeDetails")), forward = new Pages.Patching.IndexModel.Raw(M365Reader.Forward(box)), keep = Flag(box, "DeliverToMailboxAndForward"),
            reply = await reply, readable = await full is not null, access = access.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase).Select(a => new { user = a.Key, full = a.Value.Full, send = a.Value.Send }),
        };
        static bool Real(string who) => who.Length > 0 && !who.StartsWith("NT AUTHORITY", StringComparison.OrdinalIgnoreCase) && !who.StartsWith("S-1-5-", StringComparison.Ordinal);
        static bool Holds(JsonElement x, string right) => M365Client.Items(x, "AccessRights").Any(r => r.ValueKind == JsonValueKind.String && r.GetString()!.Contains(right, StringComparison.OrdinalIgnoreCase)) || Str(x, "AccessRights").Contains(right, StringComparison.OrdinalIgnoreCase);
        static DateTimeOffset? When(JsonElement r, string key) => r.ValueKind == JsonValueKind.Object && r.TryGetProperty(key, out var d) && DateTime.TryParse(Str(d, "dateTime"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) && at.Year > 2000 ? at : null;
    }

    private async Task ReplyAsync(M365TenantEntity t, string id, M365Reply r, CancellationToken ct)
    {
        Dictionary<string, object?> set = new() { ["status"] = !r.On ? "disabled" : r.From is not null && r.Until is not null ? "scheduled" : "alwaysEnabled" };
        if (r.On)
        {
            (set["externalAudience"], set["internalReplyMessage"], set["externalReplyMessage"]) = (r.Audience, ToHtml(r.Inside), ToHtml(r.Outside));
            if (r is { From: { } from, Until: { } until }) (set["scheduledStartDateTime"], set["scheduledEndDateTime"]) = (At(from), At(until));
        }
        await client.ChangeAsync(t, HttpMethod.Patch, $"/v1.0/users/{id}/mailboxSettings", new { automaticRepliesSetting = set }, ct);
        static object At(DateTimeOffset d) => new { dateTime = d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), timeZone = "UTC" };
    }

    internal static string ToHtml(string text) => WebUtility.HtmlEncode(text.Trim()).Replace("\r", "", StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal);
    [GeneratedRegex(@"<(style|head|script)\b.*?</\1>|<!--.*?-->", RegexOptions.Singleline | RegexOptions.IgnoreCase, 1000)] private static partial Regex Hidden();
    [GeneratedRegex(@"<br\s*/?>|</p>|</div>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex("<[^>]+>")] private static partial Regex Tags();
    internal static string FromHtml(string html) => WebUtility.HtmlDecode(Tags().Replace(Breaks().Replace(Hidden().Replace(html, "").Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal), "\n"), "")).Trim();

    private static void Address(string to) { if (!AddressPattern().IsMatch(to)) throw new MicrosoftSetupException("Die Adresse sieht nicht richtig aus."); }
    [GeneratedRegex(@"^[^\s@<>""',;:]{1,64}@[A-Za-z0-9.\-]{1,190}\.[A-Za-z0-9\-]{2,}$")] private static partial Regex AddressPattern();

    private async Task SendOnAsync(M365TenantEntity t, string id, string name, string upn, string? to, bool keep, Effects effects, CancellationToken ct)
    {
        await client.ExchangeChangeAsync(t, "Set-Mailbox", new Dictionary<string, object?> { ["Identity"] = id, ["ForwardingAddress"] = null, ["ForwardingSmtpAddress"] = to is null ? null : "smtp:" + to, ["DeliverToMailboxAndForward"] = to is not null && keep }, ct);
        await using var scope = scopes.CreateAsyncScope();
        var domains = (await AreaAsync<M365Domains>(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), t.Id, M365Areas.Domains, ct)).Domains.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        effects.Mailboxes.Enqueue(d =>
        {
            d.Forwards.RemoveAll(f => f.From == "mailbox" && Same(f.Upn, upn));
            if (to is not null) d.Forwards.Add(new(name, upn, to, "mailbox", !domains.Contains(to[(to.IndexOf('@') + 1)..]), keep, true));
        });
    }

    private async Task GrantAsync(M365TenantEntity t, string box, string who, bool? full, bool? send, bool map, CancellationToken ct)
    {
        if (full == true) await client.ExchangeChangeAsync(t, "Add-MailboxPermission", new Dictionary<string, object?> { ["Identity"] = box, ["User"] = who, ["AccessRights"] = new[] { "FullAccess" }, ["InheritanceType"] = "All", ["AutoMapping"] = map, ["Confirm"] = false }, ct);
        else if (full == false) await Gone(() => client.ExchangeChangeAsync(t, "Remove-MailboxPermission", new Dictionary<string, object?> { ["Identity"] = box, ["User"] = who, ["AccessRights"] = new[] { "FullAccess" }, ["InheritanceType"] = "All", ["Confirm"] = false }, ct));
        if (send == true) await client.ExchangeChangeAsync(t, "Add-RecipientPermission", new Dictionary<string, object?> { ["Identity"] = box, ["Trustee"] = who, ["AccessRights"] = new[] { "SendAs" }, ["Confirm"] = false }, ct);
        else if (send == false) await Gone(() => client.ExchangeChangeAsync(t, "Remove-RecipientPermission", new Dictionary<string, object?> { ["Identity"] = box, ["Trustee"] = who, ["AccessRights"] = new[] { "SendAs" }, ["Confirm"] = false }, ct));
        static async Task Gone(Func<Task> run) { try { await run(); } catch (M365Exception e) when (Has(e, "isn't present", "doesn't exist on the object", "ACE doesn't exist", "Can't remove the access control entry")) { /* Dann ist es schon weg. */ } }
    }

    /// <summary>Eine Änderung an einem Postfach.</summary>
    private async Task<M365RunEntity> BoxChangeAsync(BastionDbContext db, M365TenantEntity t, string kind, string user, string what, Actor by, Func<M365Person, Effects, CancellationToken, Task<string?>> run, CancellationToken ct, params string[] areas)
    {
        M365Person p;
        try { p = await PersonAsync(t, user, ct); } catch (M365Exception e) { throw new MicrosoftSetupException(Explain(e)); }
        Effects effects = new();
        return await RunAsync(db, new(t, kind, p.Name, [new(what, stop => run(p, effects, stop))], effects, areas), by, ct);
    }

    public Task<M365RunEntity> SetReplyAsync(BastionDbContext db, M365TenantEntity t, string user, M365Reply r, Actor by, CancellationToken ct)
    {
        if (r.On && r.Inside.Trim().Length == 0) throw new MicrosoftSetupException("Schreib einen Text für die Abwesenheit.");
        if (r.Inside.Length > 8000 || r.Outside.Length > 8000) throw new MicrosoftSetupException("Der Text darf höchstens 8000 Zeichen haben.");
        if (r.From is null != r.Until is null || r.Until <= r.From) throw new MicrosoftSetupException("Gib Anfang und Ende an, das Ende muss nach dem Anfang liegen.");
        return BoxChangeAsync(db, t, "mail.reply", user, r.On ? "Abwesenheit einschalten" : "Abwesenheit ausschalten", by, async (p, _, stop) => { await ReplyAsync(t, p.Id, r, stop); return null; }, ct);
    }

    /// <param name="to">null = keine Weiterleitung mehr.</param>
    /// <param name="keep">Eine Kopie bleibt im Postfach.</param>
    public Task<M365RunEntity> SetForwardAsync(BastionDbContext db, M365TenantEntity t, string user, string? to, bool keep, Actor by, CancellationToken ct)
    {
        if (to is not null) Address(to);
        return BoxChangeAsync(db, t, "mail.forward", user, to is null ? "Weiterleitung beenden" : $"E-Mails weiterleiten an {to}", by, async (p, effects, stop) => { await SendOnAsync(t, p.Id, p.Name, p.Upn, to, keep, effects, stop); return null; }, ct, M365Areas.Mailboxes);
    }

    /// <param name="who">Wer den Zugriff bekommt oder verliert.</param>
    /// <param name="full">Öffnen und verwalten, null = so lassen.</param>
    /// <param name="send">Im Namen des Postfachs senden, null = so lassen.</param>
    public Task<M365RunEntity> SetAccessAsync(BastionDbContext db, M365TenantEntity t, string user, string who, bool? full, bool? send, bool map, Actor by, CancellationToken ct)
    {
        who = who.Trim();
        if (who.Length is 0 or > 320) throw new MicrosoftSetupException("Wähle, wer Zugriff bekommt.");
        if (full is null && send is null) throw new MicrosoftSetupException("Wähle, was passieren soll.");
        return BoxChangeAsync(db, t, "mail.access", user, full == true || send == true ? $"Zugriff für {who} setzen" : $"Zugriff für {who} entfernen", by, async (p, _, stop) => { await GrantAsync(t, p.Id, who, full, send, map, stop); return null; }, ct);
    }

    public Task<M365RunEntity> SetTypeAsync(BastionDbContext db, M365TenantEntity t, string user, bool shared, Actor by, CancellationToken ct) => BoxChangeAsync(db, t, "mail.type", user, shared ? "Postfach in ein freigegebenes umwandeln" : "Postfach in ein eigenes umwandeln", by, async (p, effects, stop) =>
    {
        await client.ExchangeChangeAsync(t, "Set-Mailbox", new Dictionary<string, object?> { ["Identity"] = p.Id, ["Type"] = shared ? "Shared" : "Regular" }, stop);
        effects.Mailboxes.Enqueue(d => Change(d.Boxes, b => Same(b.Upn, p.Upn), b => b with { Kind = shared ? "shared" : "user" }));
        return shared ? null : "Ein eigenes Postfach braucht eine Lizenz, sonst löscht Microsoft es nach 30 Tagen.";
    }, ct, M365Areas.Mailboxes);

    // ---- Geräte ----

    public static readonly IReadOnlyDictionary<string, (string Path, string Text)> DeviceActions = new Dictionary<string, (string, string)>
    {
        ["sync"] = ("syncDevice", "Jetzt abgleichen"), ["lock"] = ("remoteLock", "Bildschirm sperren"), ["retire"] = ("retire", "Firmendaten entfernen"), ["wipe"] = ("wipe", "Auf Werkseinstellungen zurücksetzen"),
    };

    /// <param name="ids">Kennungen aus Intune.</param>
    public async Task<M365RunEntity> DeviceAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> ids, string action, Actor by, CancellationToken ct)
    {
        if (!DeviceActions.TryGetValue(action, out var a)) throw new MicrosoftSetupException("Diese Aktion gibt es nicht.");
        if (ids.Count == 0) throw new MicrosoftSetupException("Wähle zuerst ein Gerät.");
        // Was Daten löscht, geht nur einzeln.
        if (ids.Count > (action is "retire" or "wipe" ? 1 : MostUsers)) throw new MicrosoftSetupException(action is "retire" or "wipe" ? "Das geht nur für ein Gerät auf einmal." : $"Mehr als {MostUsers} Geräte auf einmal gehen nicht.");
        var known = (await AreaAsync<M365Devices>(db, t.Id, M365Areas.Devices, ct)).Devices.Where(d => d.Intune is not null).DistinctBy(d => d.Intune).ToDictionary(d => d.Intune!, StringComparer.OrdinalIgnoreCase);
        List<Step> steps = [.. ids.Select(id => known.TryGetValue(id.ToString(), out var d) ? new Step($"{d.Name}: {a.Text}", async stop =>
        {
            await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/deviceManagement/managedDevices/{id}/{a.Path}", action == "wipe" ? new { keepEnrollmentData = false, keepUserData = false } : NoBody, stop);
            return action == "sync" ? null : "Beauftragt. Es passiert, sobald das Gerät online ist.";
        }) : throw new MicrosoftSetupException("Dieses Gerät gibt es in Intune nicht."))];
        return await RunAsync(db, new(t, "device." + action, Subject(ids.Select(i => known[i.ToString()].Name)), steps, new(), action == "lock" ? [] : [M365Areas.Devices]), by, ct);
    }

    // ---- Kleinkram ----

    private static void Change<T>(List<T> list, Predicate<T> which, Func<T, T> change) { for (var i = 0; i < list.Count; i++) if (which(list[i])) list[i] = change(list[i]); }
    private static string? Or(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static string Str(JsonElement e, string name) => M365Client.Str(e, name);
    private static bool Flag(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.String && Same(v.GetString()!, "true"));
    private static string Cut(string text, int most) => text.Length > most ? text[..(most - 1)] + "…" : text;
}
