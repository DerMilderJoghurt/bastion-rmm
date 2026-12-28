using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Agent.Services;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Was am Gerät nicht geantwortet hat, löscht nichts. Was wirklich weg ist, verschwindet trotzdem.</summary>
public class InventoryGapsTests
{
    private static readonly SystemDetailsDto Known = new("Muster GmbH", "Tower 5", "SN-1234", "firma.example", "Server", null, DateTimeOffset.UnixEpoch, "26100.1", "24H2", "Berlin", true, "OU=PCs");
    private static InventoryDto Windows(string version, SystemDetailsDto? details, IReadOnlyList<DriveDto>? drives = null, IReadOnlyList<string>? incomplete = null)
        => new("PC-01", "windows", "Windows 11 Pro", "10.0", "x64", "CPU", 4, 8, version, Details: details, Drives: drives, Incomplete: incomplete);
    private static SystemDetailsDto Silent(string? type = null, bool? laptop = null) => new(null, null, null, null, type, null, null, null, null, null, laptop);

    [Fact]
    public void Missing_details_keep_what_is_known()
    {
        Assert.Equal(Known, InventoryGaps.Fill(Silent(), Known));
        // Agents vor 0.80.1 raten in diesem Fall „Workstation“ und kein Notebook.
        Assert.Equal(Known, InventoryGaps.Fill(Silent("Workstation", false), Known));
    }

    [Fact]
    public void New_details_replace_the_old_ones()
    {
        var now = InventoryGaps.Fill(new SystemDetailsDto("Beispiel AG", "Book 7", null, "ARBEIT (Arbeitsgruppe)", "Workstation", null, null, null, null, null, false), Known);
        Assert.Equal(("Beispiel AG", "Book 7", "SN-1234", "ARBEIT (Arbeitsgruppe)", "Workstation", false), (now.Manufacturer, now.Model, now.SerialNumber, now.Domain, now.DeviceType, now.IsLaptop));
        Assert.Null(now.AdOu); // aus der Domäne ausgetreten
    }

    [Fact]
    public void Placeholders_do_not_replace_basic_data()
    {
        var mac = new InventoryDto("mac", "macos", "macOS", "15", "arm64", "Unbekannt", 8, 0, "0.80.1");
        var kept = InventoryGaps.Fill(mac, "macOS 15.2", "Apple M3", 16);
        Assert.Equal(("macOS 15.2", "Apple M3", 16L), (kept.OsDescription, kept.CpuModel, kept.TotalMemoryBytes));
        var now = InventoryGaps.Fill(mac with { OsDescription = "macOS 15.3", CpuModel = "Apple M4", TotalMemoryBytes = 32 }, "macOS 15.2", "Apple M3", 16);
        Assert.Equal(("macOS 15.3", "Apple M4", 32L), (now.OsDescription, now.CpuModel, now.TotalMemoryBytes));
    }

    [Fact]
    public void Hardware_is_completed_part_by_part()
    {
        var firmware = new FirmwareDto("CPU", 8, 4, 1, "x64", "Hersteller", "1.2", "2025-01-01", "Hersteller", "Brett", "B-1", 3);
        var stored = JsonSerializer.Serialize(new HardwareDto(firmware, [], [new("A1", 8, "DDR5", 5600, null, null)], [new("Anzeige", 1920, 1080, 60, null, null, null, null)], [new("Grafik", "1.0", 1)]), JsonSerializerOptions.Web);
        // Arbeitsspeicher und BIOS haben nicht geantwortet, der Monitor ist wirklich abgesteckt.
        var now = InventoryGaps.Fill(new HardwareDto(new FirmwareDto("CPU", 8, 4, 1, "x64", null, null, null, null, null, null), [], null, [], [new("Grafik", "2.0", 1)]), stored);
        Assert.Equal(firmware, now.Firmware);
        Assert.Equal("A1", Assert.Single(now.Memory!).Slot);
        Assert.Empty(now.Monitors!);
        Assert.Equal("2.0", Assert.Single(now.Gpus!).Driver);
    }

    [Fact]
    public void Older_agents_are_recognised_by_what_is_missing()
    {
        DriveDto plain = new("C:", null, "NTFS", 100, 50, true), full = plain with { Ssd = true };
        Assert.Equal([InventorySections.Details, InventorySections.Drives], InventoryGaps.Of(Windows("0.80.0", Silent("Workstation", false), [plain]), partial: true).Order());
        Assert.Empty(InventoryGaps.Of(Windows("0.80.0", Known, [full]), partial: true));
        // Neue Agents sagen selbst, was fehlt.
        Assert.Empty(InventoryGaps.Of(Windows("0.80.1", Silent(), [plain]), partial: true));
        Assert.Equal([AgentActions.Software], InventoryGaps.Of(Windows("0.80.1", Known, incomplete: [AgentActions.Software]), partial: false));
        // Ältere Agents schicken das Feld gar nicht mit.
        Assert.Null(JsonSerializer.Deserialize<InventoryDto>("""{"hostname":"a","osPlatform":"linux","osDescription":"","osVersion":"","architecture":"","cpuModel":"","cpuCores":1,"totalMemoryBytes":1,"agentVersion":"0.1.0"}""", JsonSerializerOptions.Web)!.Incomplete);
    }

    [Fact]
    public void A_lasting_gap_is_accepted_after_a_few_tries()
    {
        var collector = new InventoryCollector(null!, NullLogger<InventoryCollector>.Instance);
        string[] found = [AgentActions.Services, InventorySections.Details];
        for (var i = 0; i < InventoryCollector.MaxGaps; i++)
        {
            Assert.Equal(found, collector.Doubtful(found));
            Assert.True(collector.Unfinished);
        }
        Assert.Equal([InventorySections.Details], collector.Doubtful(found));
        Assert.False(collector.Unfinished);
        // Hat es einmal wieder geklappt, zählt der nächste Ausfall von vorn.
        Assert.Empty(collector.Doubtful([]));
        Assert.Equal(found, collector.Doubtful(found));
    }

    [Fact]
    public async Task Gaps_reach_the_outer_area_but_not_the_next_one()
    {
        Gaps.Note(); // ohne laufende Abfrage folgenlos
        var outer = Gaps.Watch(() => (Gaps.Watch(() => 1).Gap, Gaps.Watch(() => { Gaps.Note(); return 2; }).Gap));
        Assert.Equal(((false, true), true), outer);
        Assert.False(Gaps.Watch(() => 3).Gap);
        Assert.True((await Gaps.WatchAsync(async () => { await Task.Yield(); Gaps.Note(); return 4; })).Gap);
        Assert.False(Gaps.Noted);
    }

    [Fact]
    public void A_missing_program_is_no_gap_but_a_killed_one_is()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.True(Gaps.Watch(() => Bastion.Agent.Platform.Inventory.SystemTool.Run("/bin/sh", "-c", "echo halb; kill -TERM $$")).Gap);
        Assert.Equal(("ganz\n", false), Gaps.Watch(() => Bastion.Agent.Platform.Inventory.SystemTool.Run("/bin/sh", "-c", "echo ganz; exit 3")));
    }

    /// <summary>Kurz nach dem Start hat Windows zu manchem Fehler keinen Text. Im Log stand dann „noch einmal ()“.</summary>
    [Fact]
    public void Reason_is_never_empty()
    {
        Assert.Equal("Zugriff verweigert", Gaps.Reason(new UnauthorizedAccessException(" Zugriff verweigert\0")));
        Assert.Equal("UnauthorizedAccessException, 0x80070005", Gaps.Reason(new UnauthorizedAccessException("")));
        Assert.Equal("COMException, 0x800706BA", Gaps.Reason(new InvalidOperationException("", new System.Runtime.InteropServices.COMException("", unchecked((int)0x800706BA)))));
        Assert.Equal("innen", Gaps.Reason(new InvalidOperationException("außen", new Exception("innen"))));
    }
}
