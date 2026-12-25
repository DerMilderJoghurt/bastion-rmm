using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// „Neu installieren“ (ab 0.84.0). Beim Weg über die Deinstallation wird das neue Paket zuerst geladen und geprüft. Klappt das nicht oder
/// scheitert die Deinstallation, bleibt alles, wie es ist.
/// </summary>
public sealed partial class InstallJobs
{
    internal delegate Task<(ReinstallPlan? Plan, string? Error)> Planner(string id, bool clean, bool asUser, string folder);

    internal Planner PlanReinstall { get; set; } = AppReinstall.PlanAsync;

    /// <summary>So lange darf eine Deinstallation nachlaufen, die sich schon fertig gemeldet hat.</summary>
    internal TimeSpan Settle { get; set; } = TimeSpan.FromMinutes(2);

    private static string DownloadFolder => Path.Combine(AgentPaths.DefaultDataDirectory(), "reinstall");

    private async Task RunReinstallAsync(InstallJob job)
    {
        var folder = Path.Combine(DownloadFolder, job.Id);
        PurgeDownloads();
        try
        {
            await FreeAsync(job);
            var clean = job.Args.GetValueOrDefault("mode") == Reinstall.Clean;
            job.Output.Line("[hinweis] Prüft, wie sich das Programm neu installieren lässt …");
            var (plan, error) = await PlanReinstall($"{job.Manager}:{job.Package}", clean, job.RunAs == "user", folder);
            if (plan is null) { Done(job, false, null, error); return; }
            if (plan.Note is not null) job.Output.Line("[hinweis] " + plan.Note);
            if (plan.AsUser) job.RunAs = "user";
            var outcome = await ReinstallAsync(job, plan, folder);
            Done(job, outcome.Ok, outcome.Code, outcome.Error);
        }
        finally { Delete(folder); }
    }

    private async Task<Outcome> ReinstallAsync(InstallJob job, ReinstallPlan plan, string folder)
    {
        var install = plan.Install;
        if (plan.Fetch is { } fetch)
        {
            job.Output.Line("[schritt] 1 von 3: Neues Paket herunterladen und prüfen. Das alte Programm bleibt so lange da.");
            if (fetch.Args.Contains(folder) || fetch.Args.Any(a => a.EndsWith("=" + folder, StringComparison.Ordinal))) Directory.CreateDirectory(folder);
            // Als System, auch wenn der Rest beim Benutzer läuft: Nur das System darf in den Ordner schreiben.
            var loaded = await StepAsync(job, fetch, false);
            if (loaded.Code == AppReinstall.NoInstaller && !plan.AsUser && WingetUpgrade.WithoutScope(fetch.Args) is var open && open.Length < fetch.Args.Length)
            {
                job.Output.Line("[hinweis] Das Paket sagt nicht, dass es für alle Benutzer ist. Neuer Versuch ohne „--scope“.");
                loaded = await StepAsync(job, fetch with { Args = open }, false);
                if (loaded.Ok && AppReinstall.ForUserOnly(folder)) loaded = new(false, AppReinstall.NoInstaller, "Winget hat dieses Paket nur für einzelne Benutzer, installiert ist es aber für alle.");
                install = install with { Args = WingetUpgrade.WithoutScope(install.Args) };
            }
            if (!loaded.Ok)
                return loaded with { Error = $"{(loaded.Code == AppReinstall.BadArguments ? "Dieses winget ist zu alt, um Pakete vorab herunterzuladen." : "Das neue Paket ließ sich nicht laden: " + loaded.Error)} Das Programm ist unverändert installiert." };
        }
        if (plan.Remove is { } remove)
        {
            job.Output.Line($"[schritt] {(plan.Fetch is null ? "1 von 2" : "2 von 3")}: Altes Programm deinstallieren");
            var removed = await StepAsync(job, remove, plan.AsUser);
            if (!removed.Ok) return removed with { Error = $"Die Deinstallation hat nicht geklappt, deshalb hat Bastion nichts neu installiert: {removed.Error}" };
            lock (_gate) job.Gone = true;
            Save();
            if (plan.Present is { } present) await SettleAsync(job, present);
            job.Output.Line($"[schritt] {(plan.Fetch is null ? "2 von 2" : "3 von 3")}: Neu installieren");
        }
        var result = await InstallAsync(job, install, plan.AsUser);
        if (!job.Gone) return result;
        if (!result.Ok)
        {
            // Jetzt fehlt das Programm. Ein zweiter Anlauf lohnt sich, oft war nur die Leitung kurz weg.
            job.Output.Line("[hinweis] Das Programm fehlt jetzt auf dem Gerät. Zweiter Versuch in Kürze.");
            await Task.Delay(Pause(1));
            result = await InstallAsync(job, install, plan.AsUser);
        }
        if (result.Ok) { lock (_gate) job.Gone = false; return result; }
        return result with { Error = $"„{job.Name}“ ist jetzt nicht mehr installiert. Die Deinstallation hat geklappt, die Installation danach nicht: {result.Error}" };
    }

    private async Task<Outcome> InstallAsync(InstallJob job, PackageCommand install, bool asUser)
    {
        Outcome result;
        try
        {
            result = await StepAsync(job, install, asUser);
            if (result.Code != AppReinstall.NoInstaller || asUser || install.Tool != "winget" || WingetUpgrade.WithoutScope(install.Args) is var open && open.Length == install.Args.Length) return result;
            var folder = Path.Combine(DownloadFolder, job.Id);
            Directory.CreateDirectory(folder);
            job.Output.Line("[hinweis] Für alle Benutzer findet winget nichts Passendes. Schaut nach, für wen das Paket ist.");
            var probe = await StepAsync(job, AppReinstall.Probe(install, job.Package, folder), false);
            return !probe.Ok || AppReinstall.ForUserOnly(folder) ? result with { Error = "Winget hat dieses Paket nur für einzelne Benutzer, installiert ist es aber für alle." } : await StepAsync(job, install with { Args = open }, false);
        }
        catch (Exception ex) when (job.Gone && ex is not OutOfMemoryException) { return new(false, null, ex.Message); }
    }

    /// <summary>Ein Schritt für sich. Wartet und wiederholt, wenn am Gerät jemand anderes installiert; die Schritte davor laufen dann nicht noch einmal.</summary>
    private async Task<Outcome> StepAsync(InstallJob job, PackageCommand command, bool asUser)
    {
        var own = new OutputLog(60_000);
        job.Output.Watch = own.Add;
        return await RepeatAsync(job, async () =>
        {
            own.Clear();
            var code = await RunCommandAsync(job, command, asUser);
            var text = own.ToString();
            var failure = AppReinstall.Skipped(command, text) ?? AppManagers.Failure(command, code, LastLine(text), text);
            return new Outcome(failure is null, code, failure);
        }, o => !o.Ok && IsBusy(job.Manager, o.Code, o.Error, own.ToString()));
    }

    /// <summary>Manche Deinstallationen starten eine Kopie von sich und melden sich fertig, während die noch aufräumt. Sie nähme die neuen Dateien gleich wieder mit.</summary>
    private async Task SettleAsync(InstallJob job, Func<Task<bool>> present)
    {
        for (var end = DateTimeOffset.UtcNow + Settle; ;)
        {
            bool there;
            try { there = await present(); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return; }
            if (!there) return;
            if (DateTimeOffset.UtcNow >= end) { job.Output.Line("[hinweis] Das alte Programm steht immer noch in der Liste. Bastion installiert trotzdem darüber."); return; }
            await Task.Delay(Pause(0) / 2);
        }
    }

    private static void PurgeDownloads()
    {
        try
        {
            if (!Directory.Exists(DownloadFolder)) return;
            foreach (var old in new DirectoryInfo(DownloadFolder).EnumerateDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) Delete(old.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
