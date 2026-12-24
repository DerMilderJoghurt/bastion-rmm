using System.Net;
using System.Text.Json.Nodes;

namespace Bastion.Server.Upkeep.Updater;

/// <summary>
/// Tauscht den Container von Bastion gegen einen mit neuem Image (ab 0.75.0). Ein Container kann sich nicht selbst ersetzen, deshalb startet Bastion dafür kurz einen
/// zweiten aus seinem bisherigen Image. Er hat kein Netzwerk und entfernt sich danach selbst. Startet die neue Version nicht, kommt die alte zurück.
/// </summary>
internal sealed class UpdaterProgram(string dataFolder, DockerApi docker, ILogger logger)
{
    public const string Argument = "updater", Label = "bastion.updater", Socket = "/var/run/docker.sock";
    private static readonly TimeSpan HealthLimit = TimeSpan.FromMinutes(20);
    private readonly UpdaterFiles _files = new(Path.Combine(dataFolder, BackupContent.UpdaterFolder));
    private readonly string _restore = Path.Combine(dataFolder, BackupContent.RestoreFolder);

    public static async Task RunAsync(string dataFolder)
    {
        using var logs = LoggerFactory.Create(l => l.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "yyyy-MM-dd HH:mm:ss "; }));
        var logger = logs.CreateLogger("Bastion.Updater");
        using var docker = new DockerApi(Socket);
        // Endet der Tausch mit einem Fehler, startet Docker ihn neu, und er macht dort weiter, wo er war.
        await docker.ConnectAsync(default);
        await new UpdaterProgram(dataFolder, docker, logger).SwapAsync();
        await docker.DeleteAsync($"/containers/{DockerApi.OwnId()}?force=1", default);
    }

    internal async Task SwapAsync()
    {
        if (UpkeepFolders.Load<Swapping>(_files.Swap) is not { } swap) { logger.LogInformation("Es gibt nichts zu tun"); return; }
        var state = swap.State;
        void Say(string phase) => UpdaterFiles.Save(_files.State, state = state with { Phase = phase, Percent = null, AtUtc = DateTimeOffset.UtcNow });
        void Keep(Swapping now) => UpdaterFiles.Save(_files.Swap, swap = now);
        try
        {
            if (swap.Name is not null) logger.LogWarning("Das Update auf {Version} wurde unterbrochen, es geht weiter", state.Version);
            else
            {
                logger.LogWarning("Update auf {Version} beginnt", state.Version);
                Say(UpdatePhase.Swap);
                Keep(swap with { Name = (await InspectAsync(swap.OldId))["Name"]!.GetValue<string>().TrimStart('/') });
            }
            if (!swap.Started)
            {
                var old = await InspectAsync(swap.OldId);
                await docker.PostAsync($"/containers/{swap.OldId}/stop?t=30", null, default);
                // Angelegt, aber nicht mehr gestartet: noch einmal von vorn, die alte Fassung ist unberührt.
                if (swap.NewId is { } half) { await RemoveAsync(half); Keep(swap with { NewId = null }); }
                await RenameAsync(swap.OldId, OldName(swap.Name!));
                var (create, more) = ContainerCopy.Of(old, swap.OldImage, swap.Image, swap.ImageId);
                var id = (await docker.PostAsync($"/containers/create?name={Uri.EscapeDataString(swap.Name!)}", create, default))!["Id"]!.GetValue<string>();
                Keep(swap with { NewId = id });
                foreach (var (network, endpoint) in more) await docker.PostAsync($"/networks/{Uri.EscapeDataString(network)}/connect", new JsonObject { ["Container"] = id, ["EndpointConfig"] = endpoint }, default);
                Keep(swap with { Started = true });
                await docker.PostAsync($"/containers/{id}/start", null, default);
            }
            Say(UpdatePhase.Wait);
            if (await HealthyAsync(swap.NewId!) is { } problem) throw new DockerException(HttpStatusCode.OK, problem);
        }
        catch (Exception ex) { await BackAsync(swap with { State = state }, ex.Message); return; }

        // Erst den Rückweg schließen. Ein übrig gebliebener alter Container schadet nicht, eine später eingespielte alte Datenbank schon.
        File.Delete(Path.Combine(_restore, "rollback.json"));
        Say(UpdatePhase.Finished);
        File.Delete(_files.Swap);
        logger.LogWarning("Update auf {Version} fertig", state.Version);
        try { await RemoveAsync(swap.OldId); } catch (Exception ex) when (ex is DockerException or HttpRequestException) { logger.LogWarning("Der alte Container ließ sich nicht entfernen: {Message}", ex.Message); }
    }

    private static string OldName(string name) => name + "-vor-update";
    private async Task<JsonNode> InspectAsync(string id) => (await docker.GetAsync($"/containers/{id}/json", default))!;

    private async Task RemoveAsync(string id)
    {
        try { await docker.DeleteAsync($"/containers/{id}?force=1", default); } catch (DockerException ex) when (ex.Status == HttpStatusCode.NotFound) { }
    }

    private async Task RenameAsync(string id, string name)
    {
        if ((await InspectAsync(id))["Name"]?.GetValue<string>().TrimStart('/') != name) await docker.PostAsync($"/containers/{id}/rename?name={Uri.EscapeDataString(name)}", null, default);
    }

    /// <summary>Zurück zur alten Version. Hat die neue die Datenbank schon umgebaut, spielt die alte beim Start die Sicherung von vorher ein.</summary>
    private async Task BackAsync(Swapping swap, string message)
    {
        logger.LogError("Update auf {Version} misslungen, es geht zurück zur alten Version: {Message}", swap.State.Version, message);
        UpdaterFiles.Save(_files.State, swap.State with { Phase = UpdatePhase.Back, Percent = null, AtUtc = DateTimeOffset.UtcNow });
        string? log = null;
        if (swap.NewId is { } id)
        {
            try { log = await docker.LogsAsync(id, 60, default); if (log.Length > 12_000) log = log[^12_000..]; } catch (Exception ex) when (ex is DockerException or HttpRequestException) { }
            await RemoveAsync(id);
        }
        // Das misslungene Image belegt sonst nur Platz.
        try { await docker.DeleteAsync($"/images/{UpdateService.Split(swap.Image).Repository}:{swap.State.Version}", default); } catch (Exception ex) when (ex is DockerException or HttpRequestException) { }
        var (fallback, order) = (Path.Combine(_restore, "rollback.json"), Path.Combine(_restore, "pending.json"));
        if (File.Exists(fallback)) { if (swap.Started) File.Move(fallback, order, overwrite: true); else File.Delete(fallback); }
        if (swap.Image == swap.State.From) await docker.TagBackAsync(swap.Image);
        if (swap.Name is { } name) await RenameAsync(swap.OldId, name);
        await docker.PostAsync($"/containers/{swap.OldId}/start", null, default);
        UpdaterFiles.Save(_files.State, swap.State with { Phase = UpdatePhase.Failed, Percent = null, Error = message, Log = log, Hint = null, AtUtc = DateTimeOffset.UtcNow });
        File.Delete(_files.Swap);
    }

    /// <returns>null = läuft und meldet sich gesund, sonst was nicht stimmt.</returns>
    private async Task<string?> HealthyAsync(string id)
    {
        var until = DateTimeOffset.UtcNow + HealthLimit;
        DateTimeOffset? running = null;
        while (DateTimeOffset.UtcNow < until)
        {
            var c = await InspectAsync(id);
            var s = c["State"]!;
            if (c["RestartCount"]?.GetValue<int>() >= 3 || s["Status"]?.GetValue<string>() is "exited" or "dead") return "Die neue Version ist nach dem Start wieder abgestürzt.";
            if (s["Health"]?["Status"]?.GetValue<string>() is { } health && health != "none")
            {
                if (health == "healthy") return null;
            }
            // Ohne Prüfung in der Compose-Datei zählt, dass der Container eine Weile durchhält.
            else if (s["Running"]?.GetValue<bool>() == true && s["Restarting"]?.GetValue<bool>() != true) { running ??= DateTimeOffset.UtcNow; if (DateTimeOffset.UtcNow - running > TimeSpan.FromSeconds(90)) return null; }
            else running = null;
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
        return $"Die neue Version war nach {HealthLimit.TotalMinutes:0} Minuten noch nicht bereit.";
    }
}
