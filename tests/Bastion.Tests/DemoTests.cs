using Bastion.Server.Agents;
using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Server.Demo;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class DemoTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Lazy<List<(DemoMachine Machine, InventoryDto Inventory)>> Devices = new(() => [.. DemoMachine.All().Select(m => (m, DemoInventory.Build(m, Now)))]);
    private static string RepoRoot() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!File.Exists(Path.Combine(d.FullName, "CHANGELOG.md"))) d = d.Parent!; return d.FullName; }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("off", false)]
    [InlineData("0", false)]
    [InlineData("true", true)]
    [InlineData(" True ", true)]
    [InlineData("ON", true)]
    [InlineData("1", true)]
    public void Switch_understands_the_usual_words(string? value, bool on) => Assert.Equal(on, DemoMode.Parse(value));

    [Fact]
    public void Switch_reports_a_typo() => Assert.Throws<InvalidOperationException>(() => DemoMode.Parse("ture"));

    [Fact]
    public void Demo_never_starts_on_real_data_and_real_use_never_on_demo_data()
    {
        Assert.NotNull(DemoMode.Check(enabled: true, marked: false, used: true));
        Assert.NotNull(DemoMode.Check(enabled: false, marked: true, used: true));
        Assert.NotNull(DemoMode.Check(enabled: false, marked: true, used: false));
        Assert.Null(DemoMode.Check(enabled: true, marked: false, used: false));
        Assert.Null(DemoMode.Check(enabled: true, marked: true, used: true));
        Assert.Null(DemoMode.Check(enabled: false, marked: false, used: true));
    }

    [Fact]
    public void Fixed_code_counts_only_in_the_demo()
    {
        Assert.True(new DemoMode(true).AcceptsCode("123 456"));
        Assert.False(new DemoMode(true).AcceptsCode("654321"));
        Assert.False(new DemoMode(false).AcceptsCode(DemoMode.Code));
    }

    [Theory]
    [InlineData("POST", "/api/agent/enroll", null)]
    [InlineData("GET", "/hubs/agent", null)]
    [InlineData("GET", "/install/windows", null)]
    [InlineData("POST", "/settings/users", "Create")]
    [InlineData("POST", "/settings/users/x", null)]
    [InlineData("POST", "/account", "Password")]
    [InlineData("POST", "/account", null)]
    [InlineData("POST", "/settings/branding", null)]
    [InlineData("POST", "/settings/roles", "Save")]
    [InlineData("POST", "/settings/signin", null)]
    [InlineData("POST", "/settings/mibs", "Upload")]
    [InlineData("POST", "/api/chat/file/1", null)]
    [InlineData("POST", "/api/maintenance/restart", null)]
    [InlineData("POST", "/api/maintenance/update", null)]
    [InlineData("GET", "/api/maintenance/backups/x.bastion-backup", null)]
    [InlineData("POST", "/api/setup/restore", null)]
    [InlineData("POST", "/customers/x", "Logo")]
    [InlineData("POST", "/patch-management/packages", "OwnUpload")]
    [InlineData("POST", "/patch-management/packages", "OwnPiece")]
    [InlineData("POST", "/settings/package-storage", "Try")]
    [InlineData("POST", "/devices/24d217a0-b394-3caa-acd4-137f48bb3ddf", "Connect")]
    [InlineData("POST", "/devices/24d217a0-b394-3caa-acd4-137f48bb3ddf/shell", null)]
    [InlineData("POST", "/DEVICES/24d217a0-b394-3caa-acd4-137f48bb3ddf/Remote/", null)]
    public void Visitors_cannot_lock_out_others_or_reach_out(string method, string path, string? handler) => Assert.Equal(DemoGuard.Answer.Refuse, DemoGuard.Check(method, path, handler));

    [Theory]
    [InlineData("GET", "/settings/users", null)]
    [InlineData("GET", "/settings/branding", null)]
    [InlineData("GET", "/settings/package-storage", null)]
    [InlineData("POST", "/patch-management/packages", "OwnRelease")]
    [InlineData("GET", "/api/connect", null)]
    [InlineData("POST", "/account", "Open")]
    [InlineData("POST", "/account", "Display")]
    [InlineData("POST", "/login", null)]
    [InlineData("POST", "/devices/24d217a0-b394-3caa-acd4-137f48bb3ddf", "Service")]
    [InlineData("POST", "/api/demo/reset", null)]
    public void Visitors_can_look_and_try(string method, string path, string? handler) => Assert.Equal(DemoGuard.Answer.Allow, DemoGuard.Check(method, path, handler));

    [Theory]
    [InlineData("remote")]
    [InlineData("shell")]
    [InlineData("files")]
    [InlineData("background")]
    [InlineData("console")]
    [InlineData("tunnel")]
    public void Live_pages_explain_themselves(string page)
    {
        Assert.Equal(DemoGuard.Answer.Page, DemoGuard.Check("GET", $"/devices/24d217a0-b394-3caa-acd4-137f48bb3ddf/{page}", null));
        Assert.NotNull(DemoGuard.Feature(page));
    }

    [Fact]
    public void Resets_every_night_at_four_local_time()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 3, 0, 0, TimeSpan.Zero), DemoReset.Next(Now, berlin));
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 2, 0, 0, TimeSpan.Zero), DemoReset.Next(new(2026, 7, 1, 1, 59, 0, TimeSpan.Zero), berlin));
        // Genau um vier ist der nächste Tag gemeint, sonst startet der Server zweimal.
        Assert.Equal(new DateTimeOffset(2026, 7, 2, 2, 0, 0, TimeSpan.Zero), DemoReset.Next(new(2026, 7, 1, 2, 0, 0, TimeSpan.Zero), berlin));
    }

    [Fact]
    public async Task Server_calls_nobody()
    {
        using var http = new HttpClient(new DemoNetwork { InnerHandler = new HttpClientHandler() });
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("https://example.com/"));
    }

    /// <summary>Wer einen neuen Bereich baut, denkt hier an die Beispieldaten für die Demo.</summary>
    [Fact]
    public void Every_inventory_area_has_example_data()
    {
        var empty = SystemAreas.All.Where(a => !Devices.Value.Any(d => d.Inventory.Snapshots!.TryGetValue(a.Kind, out var json) && Filled(JsonNode.Parse(json)))).Select(a => a.Title).ToList();
        Assert.True(empty.Count == 0, "In der Demo leer (Demo/DemoAreas.cs): " + string.Join(", ", empty));

        static bool Filled(JsonNode? node) => node switch { JsonArray list => list.Count > 0, JsonObject o => o.Count > 0, _ => false };
    }

    [Fact]
    public void Every_part_of_the_inventory_has_example_data()
    {
        var empty = typeof(InventoryDto).GetProperties().Where(p => p.Name is not (nameof(InventoryDto.Sync) or nameof(InventoryDto.SnapshotErrors) or nameof(InventoryDto.Incomplete)) && !Devices.Value.Any(d => p.GetValue(d.Inventory) switch { null => false, string s => s.Length > 0, ICollection c => c.Count > 0, _ => true })).Select(p => p.Name).ToList();
        Assert.True(empty.Count == 0, "In der Demo leer (Demo/DemoInventory.cs): " + string.Join(", ", empty));
    }

    [Fact]
    public void Inventories_fit_what_the_server_accepts()
    {
        Assert.All(Devices.Value, d => Assert.InRange(d.Inventory.Snapshots!.Count, 1, SnapshotStore.MaxKinds));
        Assert.Equal(DemoMachine.All().Count, DemoMachine.All().Select(m => m.Id).Distinct().Count());
        Assert.Equal(DemoMachine.All().Count, DemoMachine.All().Select(m => m.Ip).Distinct().Count());
    }

    [Fact]
    public void Demo_devices_run_the_current_agent()
        => Assert.Contains($"<AgentVersion>{DemoInventory.AgentVersion}</AgentVersion>", File.ReadAllText(Path.Combine(RepoRoot(), "AgentVersion.props")));

    /// <summary>Öffentlich zu sehen: nur Adressen und Domänen, die für Beispiele reserviert sind.</summary>
    [Fact]
    public void Example_data_names_only_reserved_addresses()
    {
        var text = JsonSerializer.Serialize(Devices.Value.Select(d => d.Inventory)) + string.Concat(Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Bastion.Server", "Demo"), "*.cs").Select(File.ReadAllText));
        // Vierteilige Versionsnummern sehen genauso aus, deshalb zählen Adressen nur dort, wo keine Versionen stehen.
        Assert.DoesNotContain("192.168.", text);
        var network = string.Concat(Devices.Value.Select(d => JsonSerializer.Serialize(d.Inventory.Network) + d.Inventory.Snapshots![AgentActions.SystemNetwork] + d.Inventory.Snapshots![AgentActions.SystemPorts]));
        var addresses = Regex.Matches(network, @"(?<![\d.])\d{1,3}(\.\d{1,3}){3}(?![\d.])").Select(m => m.Value).Distinct().Where(a => !Regex.IsMatch(a, @"^(10\.|127\.|0\.|255\.|169\.254\.|192\.0\.2\.|198\.51\.100\.|203\.0\.113\.|224\.|239\.)")).ToList();
        Assert.True(addresses.Count == 0, string.Join(", ", addresses));
        var mails = Regex.Matches(text, @"[\w.+-]+@([\w-]+\.)+\w+").Select(m => m.Value).Distinct().Where(m => !Regex.IsMatch(m, @"\.example(\.ost)?$|@example\.com$")).ToList();
        Assert.True(mails.Count == 0, string.Join(", ", mails));
    }
}
