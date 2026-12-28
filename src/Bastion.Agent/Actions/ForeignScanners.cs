using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Prüfung und Aktualisierung bei Virenscannern anderer Hersteller (ab 0.100.0), nur über deren eigene Befehlszeile:
/// https://help.eset.com/ees/12/en-US/rmm_command_line.html (in ESET muss RMM eingeschaltet sein), https://support.kaspersky.com/KESWin/12.12/en-US/181236.htm,
/// https://www.bitdefender.com/business/support/en/77211-36849-using-the-command-line-interface.html, https://docs.sophos.com/esg/endpoint/help/en-us/help/Scan-from-CLI/.
/// </summary>
internal static class ForeignScanners
{
    /// <param name="Files">Mögliche Orte, der erste vorhandene zählt.</param>
    internal sealed record Tool(string Vendor, string[] Files, Func<string, string?, string[]?> Scan, string[]? Update);

    private static readonly string Root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Root32 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    internal static readonly IReadOnlyList<Tool> Tools =
    [
        new(AntivirusVendors.Eset, [@"ESET\ESET Security\ermm.exe"], (_, path) => ["start", "scan", "--profile", "Smart scan", "--target", path ?? Path.GetPathRoot(Environment.SystemDirectory)!], ["start", "update"]),
        new(AntivirusVendors.Kaspersky, ["avp.com"], (kind, path) => kind == AvArea.Path ? ["SCAN", path!] : kind == AvArea.Full ? ["SCAN", "/ALL"] : ["SCAN", "/MEMORY", "/STARTUP"], ["UPDATE"]),
        new(AntivirusVendors.Bitdefender, [@"Bitdefender\Endpoint Security\product.console.exe"], (kind, path) => kind == AvArea.Path ? ["/c", "FileScan.OnDemand.RunScanTask", "custom", $"path={path}"] : ["/c", "FileScan.OnDemand.RunScanTask", kind == AvArea.Full ? "full" : "quick"], ["/c", "StartUpdate"]),
        new(AntivirusVendors.Sophos, [@"Sophos\Endpoint Defense\sophosinterceptxcli.exe"], (kind, path) => kind == AvArea.Path ? ["scan", "--noui", path!] : ["scan", "--noui", "--system"], null),
    ];

    /// <param name="folder">Ordner des Programms aus der Programmliste.</param>
    public static string? File(string vendor, string? folder)
        => Tools.FirstOrDefault(t => t.Vendor == vendor)?.Files.SelectMany(f => new[] { folder is { Length: > 3 } ? Path.Combine(folder, Path.GetFileName(f)) : null, f.Contains('\\') ? Path.Combine(Root, f) : null, f.Contains('\\') ? Path.Combine(Root32, f) : null }).OfType<string>().FirstOrDefault(System.IO.File.Exists);

    public static IReadOnlyList<string> Can(string vendor, string? folder)
        => File(vendor, folder) is null ? [] : Tools.First(t => t.Vendor == vendor).Update is null ? [AvArea.Scan] : [AvArea.Scan, AvArea.Update];

    /// <summary>Prüft ESET nur auf Anfrage aus der Konsole, sagt es das mit diesem Hinweis.</summary>
    public static string Failed(string vendor, int code, string output)
    {
        var said = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) is { } line ? line.Length > 300 ? line[..300] : line : null;
        return $"Der Virenscanner hat den Auftrag abgelehnt (Code {code}).{(vendor == AntivirusVendors.Eset ? " Bei ESET muss dafür „RMM“ in den erweiterten Einstellungen unter „Tools“ eingeschaltet sein." : "")}{(said is null ? "" : $" Er meldet: {said}")}";
    }
}
