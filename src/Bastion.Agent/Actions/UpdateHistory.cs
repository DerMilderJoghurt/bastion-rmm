using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Update-Verlauf von macOS und von Linux mit dnf (ab 0.54.0). Beide führen kein Protokoll, das sich direkt übernehmen lässt.</summary>
internal static class UpdateHistory
{
    public const string MacFile = "/Library/Receipts/InstallHistory.plist";
    /// <summary>„INSTALLTIME NAME VERSION-RELEASE“ je Paket.</summary>
    public static readonly string[] RpmArgs = ["-qa", "--qf", "%{INSTALLTIME} %{NAME} %{VERSION}-%{RELEASE}\\n"];
    private const int Max = 200;

    /// <summary>System-Updates aus InstallHistory.plist. Programme aus dem App Store und fremde Pakete zählen nicht.</summary>
    public static List<UpdateDto> ParseMac(string plist)
    {
        using var reader = XmlReader.Create(new StringReader(plist), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        var list = new List<UpdateDto>();
        foreach (var dict in XDocument.Load(reader).Descendants("array").Take(1).Elements("dict"))
        {
            var values = dict.Elements("key").ToDictionary(k => k.Value, k => (k.NextNode as XElement)?.Value ?? "");
            if (values.GetValueOrDefault("processName") is not ("softwareupdated" or "macOS Installer" or "softwareupdate")) continue;
            var name = values.GetValueOrDefault("displayName") ?? "";
            if (name.Length == 0 || !DateTimeOffset.TryParse(values.GetValueOrDefault("date"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) continue;
            var version = values.GetValueOrDefault("displayVersion")?.Trim() ?? "";
            var title = version.Length == 0 || name.Contains(version, StringComparison.Ordinal) ? name : $"{name} {version}";
            list.Add(new UpdateDto(title, title, null, "Update", null, null, "installed", at.ToUniversalTime(), false));
        }
        return list.OrderByDescending(u => u.Date).Take(Max).ToList();
    }

    /// <summary>
    /// Pakete nach Installationszeit. Was in der ersten Stunde nach dem ältesten Paket kam, gehört zur Installation des Systems.
    /// </summary>
    public static List<UpdateDto> ParseRpm(string output)
    {
        var all = output.Split('\n').Select(l => l.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries))
            .Where(f => f.Length == 3 && f[1] != "gpg-pubkey" && long.TryParse(f[0], out _))
            .Select(f => (At: DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[0], CultureInfo.InvariantCulture)), Name: f[1], Version: f[2].Trim())).ToList();
        if (all.Count == 0) return [];
        var setup = all.Min(p => p.At).AddHours(1);
        return all.Where(p => p.At > setup).OrderByDescending(p => p.At).Take(Max)
            .Select(p => new UpdateDto(p.Name, $"{p.Name} {p.Version}", null, "Update", null, null, "installed", p.At, false)).ToList();
    }
}
