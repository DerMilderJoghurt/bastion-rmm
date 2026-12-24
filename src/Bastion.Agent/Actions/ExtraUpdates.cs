using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Sammelt die weiteren Update-Quellen (ab 0.67.0) und führt aus, was darin per Klick geht. Jede Quelle ist eigenständig: Fällt eine
/// aus, steht das als Hinweis in der Liste und die übrigen erscheinen trotzdem.
/// </summary>
internal sealed partial class ExtraUpdates(ILogger logger)
{
    [GeneratedRegex(@"^(macos|adopt|msproducts|store|vendor):[A-Za-z0-9][A-Za-z0-9.+_-]{0,127}$")] private static partial Regex Runnable();

    /// <summary>Nur Einträge, die ein Auftrag auslösen darf. Dienste startet der Weg für Dienste neu, mit dessen eigenem Recht.</summary>
    public static bool ValidId(string id) => Runnable().IsMatch(id);

    public async Task<(List<ExtraUpdateDto> Items, List<string> Notes, List<string> Compared)> ScanAsync(IReadOnlyList<AppVersionDto> apps)
    {
        var items = new List<ExtraUpdateDto>();
        var notes = new List<string>();
        var compared = new HashSet<string>(StringComparer.Ordinal);
        async Task Source(string name, Func<Task<IEnumerable<ExtraUpdateDto>>> scan)
        {
            try { items.AddRange(await scan()); }
            catch (Exception ex)
            {
                logger.LogInformation(ex, "Update-Quelle {Name} nicht geprüft", name);
                notes.Add($"{name}: {ex.Message}");
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            await Source("macOS", async () => (await MacUpdates.SystemAsync()).Select(MacUpdates.ToDto));
            await Source("Apps ohne Homebrew", async () => await MacUpdates.AppsAsync(apps.Where(a => a.Source == "cask").Select(a => a.Id).ToHashSet(StringComparer.Ordinal), notes, compared));
        }
        else if (OperatingSystem.IsLinux())
        {
            await Source("Dienste mit altem Stand", () => Task.FromResult<IEnumerable<ExtraUpdateDto>>(LinuxUpdates.Services()));
            await Source("Docker-Images", async () => await DockerImages.ScanAsync(notes));
            await Source("Firmware", async () => await LinuxUpdates.FirmwareAsync(notes));
        }
        else if (OperatingSystem.IsWindows())
        {
            await Source("Andere Microsoft-Produkte", async () => await WindowsProducts.OtherProductsAsync() is { } p ? [p] : []);
            await Source("Microsoft Store", () => Task.FromResult<IEnumerable<ExtraUpdateDto>>(OperatingSystem.IsWindows() && WindowsProducts.Store() is { } s ? [s] : []));
            await Source("BIOS und Treiber", () => Task.FromResult<IEnumerable<ExtraUpdateDto>>(OperatingSystem.IsWindows() ? VendorUpdates.List() : []));
        }
        return (items, notes, [.. compared]);
    }

    /// <summary>Führt einen Eintrag aus. Gibt die Fehlermeldung zurück oder null.</summary>
    public static async Task<string?> RunAsync(string id, OutputLog log, QuitMode quit = QuitMode.Leave)
    {
        if (!ValidId(id)) return "Unbekannter Eintrag.";
        if (OperatingSystem.IsMacOS())
            return id.StartsWith("macos:", StringComparison.Ordinal) ? await MacUpdates.InstallSystemAsync(id, log)
                : id.StartsWith("adopt:", StringComparison.Ordinal) ? await MacUpdates.AdoptAsync(id[6..], log, quit) : "Das gibt es auf dem Mac nicht.";
        if (!OperatingSystem.IsWindows()) return "Das gibt es auf diesem System nicht.";
        switch (id)
        {
            case WindowsProducts.EnableId:
                return await WindowsProducts.EnableAsync();
            case WindowsProducts.StoreId:
                var error = await WindowsProducts.UpdateStoreAsync();
                if (error is null) log.Line("Der Microsoft Store sucht jetzt nach Updates und lädt sie im Hintergrund.");
                return error;
            case VendorUpdates.SetupId:
                // Nach dem Einrichten gleich suchen, sonst wäre dafür ein zweiter Klick nötig.
                return await VendorUpdates.SetupAsync(log) ?? await VendorUpdates.ScanAsync();
            case VendorUpdates.ScanId: return await VendorUpdates.ScanAsync();
            case VendorUpdates.BiosId: return await VendorUpdates.InstallAsync(true, log);
            case VendorUpdates.DriverId: return await VendorUpdates.InstallAsync(false, log);
            default: return "Unbekannter Eintrag.";
        }
    }
}
