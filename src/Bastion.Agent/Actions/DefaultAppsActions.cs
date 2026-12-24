using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Xml.Linq;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Standardprogramme über die Zuordnungsdatei von Windows (ab 0.79.0). In einer Domäne oder in Entra ID wendet Windows sie bei jeder Anmeldung an (Richtlinie
/// „Datei zur Konfiguration von Standardzuordnungen festlegen“), sonst nur für Benutzer, die sich zum ersten Mal anmelden (DISM). Die Auswahl eines vorhandenen
/// Benutzers schützt Windows mit einer Prüfsumme, die nachzumachen wäre ein Umgehen dieses Schutzes und unterbleibt.
/// https://learn.microsoft.com/windows/client-management/mdm/policy-csp-applicationdefaults
/// </summary>
internal static partial class DefaultAppsActions
{
    private const string Policy = @"SOFTWARE\Policies\Microsoft\Windows\System", PolicyValue = "DefaultAssociationsConfiguration";
    /// <summary>Ab hier kennt Windows „Suggested“ (einmal setzen).</summary>
    private const int OnceBuild = 22621;

    public static async Task<AgentActionResult> RunAsync(string op, string data)
    {
        if (!OperatingSystem.IsWindows()) return new(false, "Standardprogramme stellt Bastion nur unter Windows um.");
        if (op == "inspect") return new(true, "", JsonSerializer.Serialize(Inspect(), JsonSerializerOptions.Web));
        if (op != "save") return new(false, "Diese Aktion kennt der Agent nicht.");
        var order = JsonSerializer.Deserialize<DefaultAppsOrder>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        return DefaultApps.Error(order) is { } error ? new(false, error) : await SaveAsync(order);
    }

    /// <summary>Alle Benutzer müssen die Datei lesen, aber nur Administratoren dürfen sie ändern. Im Datenordner des Agents dürfte sie niemand lesen.</summary>
    [SupportedOSPlatform("windows")]
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Bastion", "Standardprogramme.xml");

    /// <summary>Ein Programm, das sich als mögliches Standardprogramm angemeldet hat, mit seinen Zuordnungen (Endung oder Adresse → ProgId).</summary>
    internal sealed record Program(string Id, string Name, IReadOnlyDictionary<string, string> Associations);

    [SupportedOSPlatform("windows")]
    private static DefaultAppsDto Inspect()
    {
        var programs = Programs();
        var (chosen, once) = Read(File.Exists(FilePath) ? File.ReadAllText(FilePath) : null);
        return new(DefaultApps.Types.Select(t => new DefaultAppType(t.Key, t.Title, programs.Where(p => p.Associations.ContainsKey(t.Key)).Select(p => new DefaultAppProgram(p.Id, p.Name)).ToList(),
            chosen.TryGetValue(t.Key, out var prog) ? programs.FirstOrDefault(p => p.Associations.GetValueOrDefault(t.Key) == prog)?.Id : null)).ToList(), Joined(), Environment.OSVersion.Version.Build >= OnceBuild, once, Locked());
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> SaveAsync(DefaultAppsOrder order)
    {
        if (Locked() is { } locked) return new(false, locked);
        var joined = Joined();
        if (order.Choices!.Count == 0)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(Policy, true)) key?.DeleteValue(PolicyValue, false);
            if (!joined) await DismAsync("/Remove-DefaultAppAssociations");
            File.Delete(FilePath);
            return new(true, "Vorgabe entfernt. Was die Benutzer jetzt eingestellt haben, bleibt.");
        }
        var programs = Programs();
        var list = new List<(string Identifier, string ProgId, string Name)>();
        foreach (var (type, id) in order.Choices)
        {
            if (programs.FirstOrDefault(p => p.Id == id) is not { } program) return new(false, $"„{id}“ ist auf dem Gerät nicht mehr installiert.");
            var before = list.Count;
            foreach (var identifier in DefaultApps.Types.First(t => t.Key == type).Identifiers) if (program.Associations.TryGetValue(identifier, out var prog)) list.Add((identifier, prog, program.Name));
            if (list.Count == before) return new(false, $"„{program.Name}“ kann das nicht öffnen.");
        }
        var once = order.Once && Environment.OSVersion.Version.Build >= OnceBuild;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, Compose(list, once, DateTimeOffset.UtcNow));
        if (joined)
        {
            using var key = Registry.LocalMachine.CreateSubKey(Policy, true);
            key.SetValue(PolicyValue, FilePath, RegistryValueKind.String);
            return new(true, once ? "Gespeichert. Windows stellt die Programme bei der nächsten Anmeldung jedes Benutzers einmal um." : "Gespeichert. Windows stellt die Programme bei jeder Anmeldung um.");
        }
        await DismAsync("/Import-DefaultAppAssociations:" + FilePath);
        return new(true, "Gespeichert für alle, die sich zum ersten Mal an diesem Gerät anmelden. Vorhandene Benutzer behalten ihre Auswahl.");
    }

    /// <summary>„Version“ zählt hoch, damit Windows eine geänderte einmalige Vorgabe noch einmal anwendet.</summary>
    internal static string Compose(IEnumerable<(string Identifier, string ProgId, string Name)> list, bool once, DateTimeOffset now)
        => new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement("DefaultAssociations", once ? new XAttribute("Version", now.ToUnixTimeSeconds() / 60) : null,
            list.Select(a => new XElement("Association", new XAttribute("Identifier", a.Identifier), new XAttribute("ProgId", a.ProgId), new XAttribute("ApplicationName", a.Name), once ? new XAttribute("Suggested", "true") : null)))) is var doc ? doc.Declaration + "\r\n" + doc : "";

    internal static (Dictionary<string, string> Chosen, bool Once) Read(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return ([], true);
        try
        {
            var all = XDocument.Parse(xml).Root!.Elements("Association").Where(e => e.Attribute("Identifier") is not null && e.Attribute("ProgId") is not null).ToList();
            return (all.DistinctBy(e => e.Attribute("Identifier")!.Value).ToDictionary(e => e.Attribute("Identifier")!.Value, e => e.Attribute("ProgId")!.Value), all.Count == 0 || all.Any(e => (string?)e.Attribute("Suggested") == "true"));
        }
        catch (System.Xml.XmlException) { return ([], true); }
    }

    /// <summary>Eine fremde Richtlinie überschreibt Bastion nicht.</summary>
    [SupportedOSPlatform("windows")]
    private static string? Locked()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Policy);
        if (key?.Text(PolicyValue) is { Length: > 0 } path && !path.Equals(FilePath, StringComparison.OrdinalIgnoreCase)) return "Die Standardprogramme legt schon eine Gruppenrichtlinie fest. Dort müssen sie auch geändert werden.";
        using var mdm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\PolicyManager\current\device\ApplicationDefaults");
        return mdm?.Text(PolicyValue) is { Length: > 0 } ? "Die Standardprogramme legt schon Intune fest. Dort müssen sie auch geändert werden." : null;
    }

    [SupportedOSPlatform("windows")]
    private static List<Program> Programs()
    {
        var list = new List<Program>();
        using var registered = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\RegisteredApplications");
        foreach (var id in registered?.GetValueNames() ?? [])
        {
            if (registered!.GetValue(id) is not string { Length: > 0 } path) continue;
            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key is null) continue;
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in new[] { "FileAssociations", "URLAssociations" })
                using (var sub = key.OpenSubKey(part))
                    foreach (var name in sub?.GetValueNames() ?? []) if (sub!.Text(name) is { Length: > 0 } prog) all[name] = prog;
            var title = key.Text("ApplicationName")?.Trim();
            if (title is ['@', ..]) title = Resolve(title);
            if (all.Count > 0) list.Add(new(id, title is { Length: > 0 } ? title : id, all));
        }
        return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static bool Joined()
    {
        if (NetGetJoinInformation(null, out var name, out var status) == 0) { NetApiBufferFree(name); if (status == 3) return true; }
        using var entra = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CloudDomainJoin\JoinInfo");
        return entra?.SubKeyCount > 0;
    }

    private static string? Resolve(string text)
    {
        var buffer = new char[512];
        return SHLoadIndirectString(text, buffer, (uint)buffer.Length, 0) == 0 ? new string(buffer).Split('\0')[0] : null;
    }

    private static async Task DismAsync(string argument)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "Dism.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "/Online", "/English", argument }) psi.ArgumentList.Add(a);
        using var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException("DISM ließ sich nicht starten.");
        var output = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { p.Kill(true); throw new TimeoutException("DISM antwortet nicht."); }
        if (p.ExitCode != 0) throw new InvalidOperationException($"DISM hat die Vorgabe abgelehnt (Code {p.ExitCode}): {(CleanText.Of(await output) ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0)}");
    }

    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int NetGetJoinInformation(string? server, out nint name, out int status);
    [LibraryImport("netapi32.dll")] private static partial int NetApiBufferFree(nint buffer);
    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHLoadIndirectString(string source, [Out] char[] buffer, uint size, nint reserved);
}
