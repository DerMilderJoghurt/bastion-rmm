using System.Text.Json.Nodes;

namespace Bastion.Server.Upkeep.Updater;

/// <summary>
/// Baut aus der Beschreibung eines laufenden Containers den Auftrag für einen gleichen mit neuem Image. Was der alte nur von seinem Image geerbt hat, bleibt weg,
/// sonst gälten Vorgaben der alten Version auch in der neuen.
/// </summary>
internal static class ContainerCopy
{
    private static readonly string[] Inherited = ["Cmd", "Entrypoint", "WorkingDir", "User", "Healthcheck", "ExposedPorts", "Volumes", "StopSignal", "Shell", "OnBuild"];

    /// <param name="container">Antwort auf /containers/{id}/json.</param>
    /// <param name="oldImage">Config des alten Images.</param>
    /// <param name="imageId">Kennung des neuen Images. Compose vergleicht sie, sonst hielte es den Container für veraltet.</param>
    public static (JsonObject Create, List<(string Network, JsonObject Endpoint)> More) Of(JsonNode container, JsonNode? oldImage, string image, string imageId)
    {
        var config = (JsonObject)container["Config"]!.DeepClone();
        var host = (JsonObject)container["HostConfig"]!.DeepClone();
        var id = container["Id"]!.GetValue<string>();

        foreach (var key in Inherited) if (config[key] is { } value && JsonNode.DeepEquals(value, oldImage?[key])) config.Remove(key);
        if (config["Env"] is JsonArray env && oldImage?["Env"] is JsonArray given)
        {
            var known = given.Select(e => e!.GetValue<string>()).ToHashSet();
            config["Env"] = new JsonArray([.. env.Select(e => e!.GetValue<string>()).Where(e => !known.Contains(e)).Select(e => (JsonNode)e)]);
        }
        if (config["Labels"] is JsonObject labels)
        {
            foreach (var (name, value) in (oldImage?["Labels"] as JsonObject ?? []).ToList()) if (JsonNode.DeepEquals(labels[name], value)) labels.Remove(name);
            if (labels.ContainsKey("com.docker.compose.image")) labels["com.docker.compose.image"] = imageId;
        }
        // Von Docker vergeben, nicht vom Benutzer: der Anfang der eigenen Kennung.
        if (config["Hostname"]?.GetValue<string>() is { Length: > 0 } name1 && id.StartsWith(name1, StringComparison.Ordinal)) config.Remove("Hostname");
        config.Remove("Image");
        config["Image"] = image;

        // Anonyme Volumes gehen sonst verloren: Docker legte für den neuen Container ein leeres an.
        var bound = (host["Binds"] as JsonArray ?? []).Select(b => b!.GetValue<string>().Split(':')).Where(p => p.Length > 1).Select(p => p[1])
            .Concat((host["Mounts"] as JsonArray ?? []).Select(m => m!["Target"]?.GetValue<string>() ?? "")).ToHashSet();
        foreach (var mount in container["Mounts"] as JsonArray ?? [])
            if (mount!["Type"]?.GetValue<string>() == "volume" && mount["Name"]?.GetValue<string>() is { } volume && mount["Destination"]?.GetValue<string>() is { } target && !bound.Contains(target))
            {
                if (host["Binds"] is not JsonArray binds) host["Binds"] = binds = [];
                binds.Add($"{volume}:{target}");
            }

        var networks = (container["NetworkSettings"]?["Networks"] as JsonObject ?? []).Select(n => (Network: n.Key, Endpoint: Endpoint(n.Value as JsonObject, id))).ToList();
        var mode = host["NetworkMode"]?.GetValue<string>() ?? "default";
        if (mode is "host" or "none" || mode.StartsWith("container:", StringComparison.Ordinal)) networks = [];
        var first = networks.FindIndex(n => n.Network == mode) is var at && at >= 0 ? at : 0;
        config["HostConfig"] = host;
        if (networks.Count > 0) config["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = new JsonObject { [networks[first].Network] = networks[first].Endpoint } };
        return (config, [.. networks.Where((_, i) => i != first)]);
    }

    /// <summary>Nur was der Benutzer eingestellt hat: feste Adresse, weitere Namen, Optionen. Der Rest entsteht beim Start.</summary>
    private static JsonObject Endpoint(JsonObject? from, string id)
    {
        var to = new JsonObject();
        foreach (var key in new[] { "IPAMConfig", "Links", "DriverOpts", "GwPriority" }) if (from?[key] is { } value) to[key] = value.DeepClone();
        if (from?["Aliases"] is JsonArray aliases) to["Aliases"] = new JsonArray([.. aliases.Select(a => a!.GetValue<string>()).Where(a => !id.StartsWith(a, StringComparison.Ordinal)).Select(a => (JsonNode)a)]);
        return to;
    }
}
