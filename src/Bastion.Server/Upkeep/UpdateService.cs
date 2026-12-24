using System.Diagnostics;
using System.Text.Json.Nodes;
using Bastion.Server.Upkeep.Updater;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Upkeep;

/// <summary>Was Bastion über seinen eigenen Container weiß.</summary>
/// <param name="Socket">Der Docker-Socket ist eingebunden.</param>
/// <param name="Problem">Warum das Update trotzdem nicht geht, sonst null.</param>
/// <param name="Group">Gruppe des Sockets, wenn Bastion ihn nicht benutzen darf. Sie gehört in die Compose-Datei.</param>
/// <param name="Image">Image, mit dem Bastion läuft.</param>
/// <param name="Built">Selbst gebaut statt von GitHub geladen.</param>
public sealed record DockerView(bool Socket, string? Problem = null, string? Group = null, string? Image = null, bool Built = false)
{
    public bool Ready => Socket && Problem is null;
}

/// <summary>
/// Update von Bastion aus der Oberfläche (ab 0.75.0). Geht nur, wenn der Docker-Socket in den Container eingebunden ist. Bastion lädt das Image, den Tausch erledigt
/// <see cref="UpdaterProgram"/> in einem kurzlebigen zweiten Container.
/// </summary>
public sealed class UpdateService(UpkeepFolders folders, TimeProvider time, ILogger<UpdateService> logger)
{
    public const string DefaultSource = "ghcr.io/dermilderjoghurt/bastion-rmm";
    /// <summary>Hält das bisherige Image fest, bis der Tausch vorbei ist. Sonst räumt Docker es beim Laden des neuen womöglich weg.</summary>
    internal const string Before = "bastion-rmm-vor-update", BeforeTag = "alt";
    private readonly UpdaterFiles _files = new(folders.Updater);

    public UpdateState? State => UpkeepFolders.Load<UpdateState>(_files.State);
    public static bool InContainer => string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase);
    public static bool IsNewer(string? version) => UpdaterFiles.IsVersion(version) && UpdateSignature.CompareVersions(version!, AppInfo.Version) > 0;

    public async Task<DockerView> ViewAsync(CancellationToken ct)
    {
        if (!File.Exists(UpdaterProgram.Socket)) return new(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var docker = new DockerApi(UpdaterProgram.Socket);
            await docker.ConnectAsync(limit.Token);
            var me = (await docker.GetAsync($"/containers/{DockerApi.OwnId()}/json", limit.Token))!;
            var image = me["Config"]!["Image"]!.GetValue<string>();
            var problem = DataMount(me) is null ? $"{folders.Data} ist kein Volume. Ohne Volume gingen beim Update alle Dateien verloren." : null;
            return new(true, problem, null, image, await IsBuiltAsync(docker, me, limit.Token));
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AccessDenied })
        {
            return new(true, "Bastion darf den Docker-Socket nicht benutzen.", await GroupAsync(limit.Token));
        }
        catch (DockerException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound) { return new(true, "Bastion findet seinen eigenen Container nicht in Docker."); }
        catch (Exception ex) when (ex is HttpRequestException or DockerException or IOException or OperationCanceledException) { return new(true, $"Docker antwortet nicht: {ex.Message}"); }
    }

    /// <summary>
    /// Kennung, die Compose sich am Container merkt. Weicht sie ab, legt das nächste „up“ ihn unnötig neu an. Speichert Docker seine Images in containerd, ist es die
    /// der eigenen Plattform und nicht die des ganzen Images.
    /// </summary>
    private static async Task<string> ComposeIdAsync(DockerApi docker, JsonNode container, string image)
    {
        var found = (await docker.GetAsync($"/images/{image}/json", default))!;
        var id = found["Id"]!.GetValue<string>();
        if (container["Config"]?["Labels"]?["com.docker.compose.image"]?.GetValue<string>() is not { } known || known == container["Image"]?.GetValue<string>()) return id;
        try
        {
            var all = (await docker.GetAsync($"/images/{image}/json?manifests=1", default))?["Manifests"] as JsonArray ?? [];
            return all.FirstOrDefault(m => m!["Kind"]?.GetValue<string>() == "image" && m["ImageData"]?["Platform"] is { } p && p["architecture"]?.GetValue<string>() == found["Architecture"]?.GetValue<string>() && p["os"]?.GetValue<string>() == found["Os"]?.GetValue<string>())?["ID"]?.GetValue<string>() ?? id;
        }
        catch (DockerException) { return id; }
    }

    private static async Task<string?> GroupAsync(CancellationToken ct)
    {
        try
        {
            using var stat = Process.Start(new ProcessStartInfo("stat", ["-c", "%g", UpdaterProgram.Socket]) { RedirectStandardOutput = true })!;
            var group = (await stat.StandardOutput.ReadToEndAsync(ct)).Trim();
            return group.Length > 0 && group.All(char.IsAsciiDigit) ? group : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or OperationCanceledException) { return null; }
    }

    private JsonNode? DataMount(JsonNode container) => (container["Mounts"] as JsonArray)?.FirstOrDefault(m => m!["Destination"]?.GetValue<string>() == folders.Data);

    /// <summary>Images von GitHub tragen das Repository als Etikett, selbst gebaute nicht.</summary>
    private static async Task<bool> IsBuiltAsync(DockerApi docker, JsonNode container, CancellationToken ct)
        => !((await docker.GetAsync($"/images/{container["Image"]}/json", ct))?["Config"]?["Labels"]?["org.opencontainers.image.source"]?.GetValue<string>() ?? "").EndsWith("/bastion-rmm", StringComparison.OrdinalIgnoreCase);

    internal static (string Repository, string? Tag) Split(string image)
    {
        if (image.IndexOf('@') is >= 0 and var at) image = image[..at];
        var colon = image.LastIndexOf(':');
        return colon > image.LastIndexOf('/') ? (image[..colon], image[(colon + 1)..]) : (image, null);
    }

    /// <summary>Lädt das Image und startet den Tausch. Klappt er, endet dieser Prozess mittendrin.</summary>
    /// <param name="fallback">Sicherung von eben, falls die neue Version die Datenbank umbaut und dann nicht startet.</param>
    /// <exception cref="BackupException">Mit einem Text für die Oberfläche. Es läuft weiter die bisherige Version.</exception>
    public async Task RunAsync(string version, RestoreOrder fallback, Action<JobProgress> progress)
    {
        using var docker = new DockerApi(UpdaterProgram.Socket);
        var moved = false;
        var state = new UpdateState(Guid.NewGuid(), version, "", UpdatePhase.Pull, null, time.GetUtcNow());
        try
        {
            progress(new(UpdatePhase.Text(UpdatePhase.Pull), null));
            await docker.ConnectAsync(default);
            var me = (await docker.GetAsync($"/containers/{DockerApi.OwnId()}/json", default))!;
            var data = DataMount(me) ?? throw new BackupException($"{folders.Data} ist kein Volume. Ohne Volume gingen beim Update alle Dateien verloren.");
            var current = me["Config"]!["Image"]!.GetValue<string>();
            state = state with { From = current };
            var built = await IsBuiltAsync(docker, me, default);
            var oldImage = (await docker.GetAsync($"/images/{me["Image"]}/json", default))?["Config"]?.DeepClone();
            var (repository, tag) = Split(current);
            var source = built ? DefaultSource : repository;
            var image = $"{source}:{version}";
            await docker.PostAsync($"/images/{me["Image"]}/tag?repo={Before}&tag={BeforeTag}", null, default);
            await docker.PullAsync(source, version, p => progress(new(UpdatePhase.Text(UpdatePhase.Pull), p)), default);
            var imageId = await ComposeIdAsync(docker, me, image);

            // Steht in der Compose-Datei eine mitlaufende Marke wie „latest“, zeigt sie danach auf das neue Image. Ein späteres „up“ ändert dann nichts mehr.
            if (string.Equals(repository, source, StringComparison.OrdinalIgnoreCase) && !UpdaterFiles.IsVersion(tag))
            {
                moved = true;
                await docker.PostAsync($"/images/{image}/tag?repo={Uri.EscapeDataString(repository)}&tag={Uri.EscapeDataString(tag ?? "latest")}", null, default);
                image = current;
            }
            else state = state with { Hint = $"Trag in der Compose-Datei als Image {image} ein. Sonst startet das nächste „docker compose up“ wieder {current}." };

            UpkeepFolders.Save(folders.Fallback, fallback);
            UpdaterFiles.Save(_files.State, state = state with { Phase = UpdatePhase.Swap, AtUtc = time.GetUtcNow() });
            UpdaterFiles.Save(_files.Swap, new Swapping(state, DockerApi.OwnId(), image, imageId, oldImage));
            var socket = (me["Mounts"] as JsonArray)!.FirstOrDefault(m => m!["Destination"]?.GetValue<string>() == UpdaterProgram.Socket)?["Source"]?.GetValue<string>() ?? UpdaterProgram.Socket;
            var volume = data["Type"]?.GetValue<string>() == "volume" ? data["Name"]!.GetValue<string>() : data["Source"]!.GetValue<string>();
            var helper = (await docker.PostAsync($"/containers/create?name={Uri.EscapeDataString(me["Name"]!.GetValue<string>().TrimStart('/') + "-update-" + state.Id.ToString("N")[..8])}", new JsonObject
            {
                ["Image"] = $"{Before}:{BeforeTag}", ["Cmd"] = new JsonArray(UpdaterProgram.Argument, folders.Data), ["User"] = "0", ["Labels"] = new JsonObject { [UpdaterProgram.Label] = version },
                ["HostConfig"] = new JsonObject
                {
                    ["NetworkMode"] = "none", ["Binds"] = new JsonArray($"{socket}:{UpdaterProgram.Socket}", $"{volume}:{folders.Data}"),
                    // Startet der Host mitten im Tausch neu, geht es danach weiter.
                    ["RestartPolicy"] = new JsonObject { ["Name"] = "unless-stopped" },
                },
            }, default))!["Id"]!.GetValue<string>();
            await docker.PostAsync($"/containers/{helper}/start", null, default);
            logger.LogWarning("Update auf {Version}: Der Tausch läuft in Container {Helper}", version, helper[..12]);
        }
        catch (Exception ex)
        {
            if (moved) await docker.TagBackAsync(state.From);
            foreach (var file in new[] { folders.Fallback, _files.Swap }) if (File.Exists(file)) File.Delete(file);
            var message = ex is DockerException or HttpRequestException ? $"Das Update ließ sich nicht starten: {ex.Message}" : ex.Message;
            UpdaterFiles.Save(_files.State, state with { Phase = UpdatePhase.Failed, Error = message, AtUtc = time.GetUtcNow() });
            throw ex is BackupException ? ex : new BackupException(message);
        }

        // Ab hier hält der zweite Container diesen hier an. Kommt es nicht dazu, steht der Grund in der Datei.
        for (var until = time.GetUtcNow().AddMinutes(5); time.GetUtcNow() < until; await Task.Delay(TimeSpan.FromSeconds(1)))
        {
            if (State is not { } s || s.Id != state.Id) continue;
            if (s.Error is { } error) throw new BackupException(error);
            progress(new(UpdatePhase.Text(s.Phase), null));
        }
        throw new BackupException("Der Tausch des Containers hat nicht begonnen. Schau mit „docker ps -a“ nach dem Container mit „-update-“ im Namen.");
    }

    /// <summary>Lässt Docker den eigenen Container neu starten. Das geht auch, wenn er keine Regel zum Neustarten hat.</summary>
    /// <returns>false = ohne Docker-Socket nicht möglich.</returns>
    public async Task<bool> RestartAsync()
    {
        if (!(await ViewAsync(default)).Ready) return false;
        try
        {
            using var docker = new DockerApi(UpdaterProgram.Socket);
            await docker.ConnectAsync(default);
            await docker.PostAsync($"/containers/{DockerApi.OwnId()}/restart?t=20", null, default);
            return true;
        }
        catch (Exception ex) when (ex is DockerException or HttpRequestException or IOException) { return false; }
    }

    /// <summary>Nach einem Update: das alte Image wird nicht mehr gebraucht. Während des Tauschs hängt noch der zweite Container daran.</summary>
    public async Task CleanUpAsync(CancellationToken ct)
    {
        try
        {
            for (var i = 0; i < 60; i++, await Task.Delay(TimeSpan.FromSeconds(20), ct))
            {
                if (File.Exists(_files.Swap)) continue;
                if (!(await ViewAsync(ct)).Ready) return;
                using var docker = new DockerApi(UpdaterProgram.Socket);
                await docker.ConnectAsync(ct);
                try { await docker.DeleteAsync($"/images/{Before}:{BeforeTag}", ct); logger.LogInformation("Altes Image nach dem Update entfernt"); return; }
                catch (DockerException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound) { return; }
                catch (DockerException ex) when (ex.Status == System.Net.HttpStatusCode.Conflict) { }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or DockerException or HttpRequestException or IOException) { }
    }
}
