using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Lücken im Inventar (ab 0.75.1). Kurz nach dem Start und beim Herunterfahren antwortet am Gerät manches nicht. Was deshalb fehlt, ist nicht weg:
/// Einzelne Angaben und die Hardware füllt der Server aus dem gespeicherten Stand auf, von den übrigen Bereichen behält er den ganzen vorigen Stand.
/// </summary>
internal static class InventoryGaps
{
    /// <summary>Bereiche, denen etwas fehlt. Agents vor 0.80.1 sagen es nicht dazu, bei ihnen zählt, was nur bei einem Fehler vorkommt.</summary>
    public static IReadOnlySet<string> Of(InventoryDto inventory, bool partial)
    {
        var gaps = (inventory.Incomplete ?? []).ToHashSet(StringComparer.Ordinal);
        if (inventory.OsPlatform != "windows" || AgentFeatures.Supports(inventory.AgentVersion, AgentFeatures.GapsMinVersion)) return gaps;
        // Eine Domäne oder Arbeitsgruppe hat jedes Windows. Wer keine Seriennummer meldet, hat noch nie eine gemeldet.
        if (inventory.Details is { } d && (d.Domain is null || d.SerialNumber is null)) gaps.Add(InventorySections.Details);
        // Die einfache Laufwerksliste nimmt der Agent nur, wenn die Speicherverwaltung nicht antwortet.
        if (partial && inventory.Drives is { } drives && drives.All(x => !x.Ssd && x.Kind is null)) gaps.Add(InventorySections.Drives);
        return gaps;
    }

    public static async Task<bool> HasAsync(BastionDbContext db, Guid id, string section)
    {
        var agent = db.Agents.AsNoTracking().Where(a => a.Id == id);
        return section switch
        {
            InventorySections.Drives => await agent.AnyAsync(a => a.DrivesJson != null),
            AgentActions.Software => await agent.AnyAsync(a => a.SoftwareJson != null),
            AgentActions.Services => await agent.AnyAsync(a => a.ServicesJson != null),
            AgentActions.LocalUsers => await agent.AnyAsync(a => a.UsersJson != null),
            _ => await db.AgentSnapshots.AsNoTracking().AnyAsync(s => s.AgentId == id && s.Kind == section),
        };
    }

    /// <summary>Grunddaten. „macOS“ ohne Version und „Unbekannt“ als Prozessor sind die Ersatzwerte des Agents.</summary>
    public static InventoryDto Fill(InventoryDto now, string? os, string? cpu, long memory) => now with
    {
        OsDescription = os is { Length: > 0 } && (now.OsDescription.Length == 0 || os.StartsWith(now.OsDescription + " ", StringComparison.Ordinal)) ? os : now.OsDescription,
        CpuModel = now.CpuModel is "" or "Unbekannt" && cpu is { Length: > 0 } ? cpu : now.CpuModel,
        TotalMemoryBytes = now.TotalMemoryBytes > 0 ? now.TotalMemoryBytes : memory,
    };

    public static SystemDetailsDto Fill(SystemDetailsDto now, SystemDetailsDto was)
    {
        // Agents vor 0.80.1 melden ohne Antwort „Workstation“ und kein Notebook.
        var guessed = now is { Domain: null, Manufacturer: null, DeviceType: "Workstation", IsLaptop: false };
        var kind = now.Virtualization ?? was.Virtualization;
        var inside = VirtualKinds.IsContainer(kind);
        return now with
        {
            // Ein Container hat keine eigene Hardware. Was ältere Agents dort meldeten, gehört dem Host.
            Manufacturer = inside ? null : Or(now.Manufacturer, was.Manufacturer), Model = inside ? null : Or(now.Model, was.Model), SerialNumber = inside ? null : Or(now.SerialNumber, was.SerialNumber),
            Virtualization = kind,
            // Aus der Domäne ausgetreten ist das Gerät nur, wenn es eine neue Angabe nennt.
            Domain = Or(now.Domain, was.Domain), AdOu = string.IsNullOrWhiteSpace(now.Domain) ? Or(now.AdOu, was.AdOu) : now.AdOu,
            DeviceType = guessed ? was.DeviceType ?? now.DeviceType : Or(now.DeviceType, was.DeviceType), IsLaptop = guessed ? was.IsLaptop ?? now.IsLaptop : now.IsLaptop ?? was.IsLaptop,
            BootTimeUtc = now.BootTimeUtc ?? was.BootTimeUtc, OsBuild = Or(now.OsBuild, was.OsBuild), OsDisplayVersion = Or(now.OsDisplayVersion, was.OsDisplayVersion), TimeZone = Or(now.TimeZone, was.TimeZone),
        };
    }

    public static HardwareDto Fill(HardwareDto now, string? stored)
    {
        HardwareDto? was;
        try { was = stored is null ? null : JsonSerializer.Deserialize<HardwareDto>(stored, JsonSerializerOptions.Web); }
        catch (JsonException) { was = null; }
        if (was is null) return now;
        return new(now.Firmware is not { } f || was.Firmware is not { } o ? now.Firmware ?? was.Firmware : f with
        {
            Cpu = Or(f.Cpu, o.Cpu), LogicalCores = f.LogicalCores > 0 ? f.LogicalCores : o.LogicalCores, PhysicalCores = f.PhysicalCores > 0 ? f.PhysicalCores : o.PhysicalCores,
            Sockets = f.LogicalCores > 0 ? f.Sockets : o.Sockets, BiosVendor = Or(f.BiosVendor, o.BiosVendor), BiosVersion = Or(f.BiosVersion, o.BiosVersion), BiosDate = Or(f.BiosDate, o.BiosDate),
            BoardVendor = Or(f.BoardVendor, o.BoardVendor), BoardModel = Or(f.BoardModel, o.BoardModel), BoardSerial = Or(f.BoardSerial, o.BoardSerial), ChassisType = f.ChassisType ?? o.ChassisType,
        }, now.Adapters?.Select(n => n with { Metric = n.Metric ?? was.Adapters?.FirstOrDefault(a => a.Name == n.Name)?.Metric }).ToList() ?? was.Adapters, now.Memory ?? was.Memory, now.Monitors ?? was.Monitors, now.Gpus ?? was.Gpus);
    }

    /// <summary>Zustand aus einer Live-Abfrage der Karte (ab 0.106.0): Was der Agent dabei nicht nennt, gilt weiter. Ob ein Neustart aussteht, sagt er immer.</summary>
    public static AgentHealthDto Fill(AgentHealthDto now, AgentHealthDto was) => now with
    {
        WindowsUpdate = now.WindowsUpdate ?? was.WindowsUpdate, RebootPending = now.RebootPending ?? was.RebootPending, RebootReasons = now.RebootPending is null ? was.RebootReasons : now.RebootReasons,
        HyperV = now.HyperV ?? was.HyperV, Server = now.Server ?? was.Server, Docker = now.Docker ?? was.Docker, Proxmox = now.Proxmox ?? was.Proxmox, ProxmoxVersion = now.ProxmoxVersion ?? was.ProxmoxVersion,
        TerminalServer = now.TerminalServer ?? was.TerminalServer, Security = now.Security ?? was.Security, FailedServices = now.FailedServices ?? was.FailedServices, Desktop = now.Desktop ?? was.Desktop,
        Firewall = now.Firewall ?? was.Firewall, Office = now.Office ?? was.Office, Extensions = now.Extensions ?? was.Extensions, PackageTool = now.PackageTool ?? was.PackageTool,
        UpdatesHeld = now.UpdatesHeld ?? was.UpdatesHeld, Wsus = now.Wsus ?? was.Wsus,
    };

    private static string? Or(string? now, string? was) => string.IsNullOrWhiteSpace(now) ? was : now;
}
