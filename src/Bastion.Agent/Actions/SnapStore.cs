using System.Net.Sockets;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Snap unter Linux (ab 0.78.0): Liste und Suche über die örtliche Schnittstelle von snapd, die mehr verrät als die Tabellen von „snap“.
/// Snaps gelten immer für alle Benutzer.
/// </summary>
public static class SnapStore
{
    public const string Exe = "/usr/bin/snap";
    internal static string Socket { get; set; } = "/run/snapd.socket";

    public static bool Installed => OperatingSystem.IsLinux() && File.Exists(Exe) && File.Exists(Socket);

    private static async Task<JsonElement?> GetAsync(string path, TimeSpan timeout)
    {
        using var http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try { await socket.ConnectAsync(new UnixDomainSocketEndPoint(Socket), ct); return new NetworkStream(socket, true); }
                catch { socket.Dispose(); throw; }
            },
        }) { Timeout = timeout, BaseAddress = new Uri("http://localhost") };
        // snapd antwortet auch bei Fehlern mit JSON („result“ ist dann ein Objekt mit „message“ statt einer Liste).
        using var answer = await http.GetAsync(path);
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Array ? result.Clone() : null;
    }

    public static async Task<List<SoftwareDto>> ListAsync()
    {
        if (!Installed) return [];
        try { return await GetAsync("/v2/snaps", TimeSpan.FromSeconds(20)) is { } list ? ParseList(list) : Missing(); }
        catch (Exception ex) when (Failed(ex)) { return Missing(); }
        static List<SoftwareDto> Missing() { Platform.Gaps.Note(); return []; }
    }

    public static async Task<(List<AppVersionDto> Hits, string? Error)> SearchAsync(string q)
    {
        try
        {
            if (await GetAsync("/v2/find?q=" + Uri.EscapeDataString(q), TimeSpan.FromSeconds(38)) is not { } found) return ([], null);
            var installed = (await ListAsync()).ToDictionary(s => s.Id[5..], s => s.Version ?? "");
            return (ParseFind(found).Select(h => installed.TryGetValue(h.Id, out var v) ? h with { Installed = true, Version = v } : h).ToList(), null);
        }
        catch (Exception ex) when (Failed(ex)) { return ([], "Der Snap Store antwortet nicht: " + ex.Message); }
    }

    private static bool Failed(Exception ex) => ex is HttpRequestException or TaskCanceledException or JsonException or IOException or SocketException;

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? CleanText.Of(v.GetString()) is { } s && s.Trim().Length > 0 ? s.Trim() : null : null;

    internal static List<SoftwareDto> ParseList(JsonElement list)
        => list.EnumerateArray().Where(s => Text(s, "name") is { } n && UnixPackages.ValidName(n) && Text(s, "status") is null or "active").Select(s =>
        {
            var name = Text(s, "name")!;
            var title = Text(s, "title");
            return new SoftwareDto("snap|" + name, name, Text(s, "version"), "Snap Store", null, "snap", "machine", null,
                DateTimeOffset.TryParse(Text(s, "install-date"), out var at) ? DateOnly.FromDateTime(at.LocalDateTime) : null,
                s.TryGetProperty("installed-size", out var size) && size.TryGetInt64(out var bytes) && bytes > 0 ? bytes : null,
                // Grundsysteme und snapd selbst gehören zu anderen Snaps, snapd räumt sie von sich aus auf.
                Text(s, "type") is null or "app",
                Detail: title is not null && !title.Equals(name, StringComparison.OrdinalIgnoreCase) ? title : Text(s, "summary"));
        }).DistinctBy(s => s.Id).ToList();

    internal static List<AppVersionDto> ParseFind(JsonElement list)
        => list.EnumerateArray().Where(s => Text(s, "name") is { } n && UnixPackages.ValidName(n) && Text(s, "type") is null or "app").Select(s =>
        {
            var name = Text(s, "name")!;
            var publisher = s.TryGetProperty("publisher", out var p) && p.ValueKind == JsonValueKind.Object ? Text(p, "display-name") : null;
            return new AppVersionDto(Text(s, "title") ?? name, name, Text(s, "version") ?? "", null, "snap", false, Text(s, "summary"),
                Origin: publisher is null ? "Snap Store" : "Snap Store, " + publisher, Classic: Text(s, "confinement") == "classic" ? true : null);
        }).DistinctBy(s => s.Id).ToList();

    /// <summary>„--classic“ nur, wenn es im Dialog bestätigt wurde. Solche Snaps haben vollen Zugriff auf das System.</summary>
    public static (PackageCommand? Command, string? Error) Command(string package, string verb, string[] extra)
    {
        if (extra is not ([] or ["--classic"])) return (null, "Diese Parameter gibt es bei Snap nicht.");
        return (new PackageCommand(Exe, [verb switch { "uninstall" => "remove", "upgrade" => "refresh", _ => "install" }, .. extra, package], "snap", c => c == 0), null);
    }

    /// <summary>Neu installieren aus demselben Kanal. „snap download“ prüft die Signatur, bevor das alte Programm geht.</summary>
    internal static async Task<(ReinstallPlan? Plan, string? Error)> ReinstallAsync(string package, PackageCommand install, PackageCommand remove, string folder)
    {
        JsonElement? list;
        try { list = await GetAsync("/v2/snaps", TimeSpan.FromSeconds(20)); }
        catch (Exception ex) when (Failed(ex)) { return (null, "Snap antwortet nicht: " + ex.Message); }
        return list?.EnumerateArray().Where(s => Text(s, "name") == package).ToList() is [.., var snap] ? (Reinstalled(snap, package, install, remove, folder), null) : (null, "Snap findet dieses Programm auf dem Gerät nicht.");
    }

    internal static ReinstallPlan Reinstalled(JsonElement snap, string package, PackageCommand install, PackageCommand remove, string folder)
    {
        string[] channel = Text(snap, "tracking-channel") is { } c && c.All(x => char.IsAsciiLetterOrDigit(x) || "./_-".Contains(x)) ? ["--channel=" + c] : [];
        string[] classic = Text(snap, "confinement") == "classic" ? ["--classic"] : [];
        return new ReinstallPlan(install with { Args = ["download", .. channel, "--target-directory=" + folder, package] }, remove, install with { Args = ["install", .. classic, .. channel, package] });
    }
}
