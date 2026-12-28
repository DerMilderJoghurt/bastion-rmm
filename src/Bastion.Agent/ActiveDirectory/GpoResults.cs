using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Xml.Linq;
using Bastion.Agent.Actions;
using Bastion.Agent.Channels;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>
/// Welche Gruppenrichtlinien auf diesem Gerät ankommen und welche nicht, samt Grund (ab 0.103.0). Das weiß nur gpresult: In der Registrierung stehen bloß die angewendeten.
/// </summary>
internal static class GpoResults
{
    private const int MaxUsers = 6;

    /// <returns>null, wenn das Gerät in keiner Domäne ist.</returns>
    [SupportedOSPlatform("windows")]
    public static async Task<AgentActionResult?> ReadAsync()
    {
        if (!Joined()) return null;
        var parts = new List<GpoResultDto>();
        string? problem = null;
        var (computer, failed) = await RunAsync(null);
        if (computer is null) problem = failed; else parts.Add(computer);
        foreach (var (name, sid) in Users().Take(MaxUsers))
        {
            var (user, why) = await RunAsync(name);
            // Wer sich lange nicht angemeldet hat, für den hat Windows keine Daten mehr. Das ist kein Fehler.
            if (user is not null) parts.Add(user); else Missing(name, why);
        }
        if (parts.Count == 0 && problem is null) problem = "Windows hat auf diesem Gerät noch keine Gruppenrichtlinien verarbeitet.";
        var first = parts.FirstOrDefault(p => p.Items.All(i => i.User is null)) ?? parts.FirstOrDefault();
        var result = new GpoResultDto(first?.Domain, Server(), computer?.Place, LastRun(), [.. parts.SelectMany(p => p.Items)], computer?.Groups, problem, DateTimeOffset.UtcNow.AddMilliseconds(-Environment.TickCount64));
        return new(true, "", JsonSerializer.Serialize(result, CleanTextConverter.Web));
    }

    private static void Missing(string name, string? why) => VerboseLog.Step("Gruppenrichtlinien", $"{name}: {why ?? "keine Daten"}");

    [SupportedOSPlatform("windows")]
    private static bool Joined()
    {
        // 3 = Mitglied einer Domäne. Ein reiner Beitritt zu Entra zählt nicht dazu.
        if (NetGetJoinInformation(null, out var name, out var status) != 0) return false;
        if (name != IntPtr.Zero) NetApiBufferFree(name);
        return status == 3;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);

    [SupportedOSPlatform("windows")]
    private static string? Server()
    {
        using var history = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\History");
        return history?.Text("DCName")?.TrimStart('\\') is { Length: > 0 } s ? s : null;
    }

    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? LastRun()
    {
        using var run = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State\Machine\Extension-List\{00000000-0000-0000-0000-000000000000}");
        return run?.GetValue("endTimeHi") is int high && run.GetValue("endTimeLo") is int low && ((long)(uint)high << 32 | (uint)low) is > 0 and var ticks ? DateTimeOffset.FromFileTime(ticks).ToUniversalTime() : null;
    }

    /// <summary>Konten der Domäne mit verarbeiteten Richtlinien, die angemeldeten zuerst.</summary>
    [SupportedOSPlatform("windows")]
    private static List<(string Name, string Sid)> Users()
    {
        using var state = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State");
        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        var loaded = users.GetSubKeyNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. (state?.GetSubKeyNames() ?? []).Where(UserHives.IsPerson).OrderByDescending(loaded.Contains).Select(s => (UserHives.AccountName(s), s)).Where(u => u.Item1.Contains('\\') && !u.Item1.StartsWith(Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase))];
    }

    [SupportedOSPlatform("windows")]
    private static async Task<(GpoResultDto? Result, string? Error)> RunAsync(string? user)
    {
        var file = Path.Combine(Path.GetTempPath(), $"bastion-gp-{Guid.NewGuid():N}.xml");
        try
        {
            string[] args = user is null ? ["/scope", "computer", "/x", file, "/f"] : ["/user", user, "/scope", "user", "/x", file, "/f"];
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "gpresult.exe")) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = VerboseLog.Start(psi);
            if (p is null) return (null, "gpresult ließ sich nicht starten.");
            var error = p.StandardError.ReadToEndAsync();
            _ = p.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(75));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return (null, "gpresult hat nicht rechtzeitig geantwortet."); }
            if (!File.Exists(file)) return (null, (await error).ReplaceLineEndings(" ").Trim() is { Length: > 0 } text ? text : $"gpresult meldet Fehler {p.ExitCode}.");
            return (Parse(await File.ReadAllTextAsync(file), user), null);
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    // ---- Bericht lesen ----
    private static XElement? Child(XElement? e, string name) => e?.Elements().FirstOrDefault(c => c.Name.LocalName == name);
    private static IEnumerable<XElement> All(XElement? e, string name) => e?.Elements().Where(c => c.Name.LocalName == name) ?? [];
    private static string? Text(XElement? e, string name) => Child(e, name)?.Value.Trim() is { Length: > 0 } v ? v : null;
    private static bool Yes(XElement? e, string name, bool missing = false) => Text(e, name) is { } v ? v.Equals("true", StringComparison.OrdinalIgnoreCase) : missing;

    /// <summary>Liest den Bericht von gpresult /x. Die Namen im XML sind in jeder Sprache von Windows gleich.</summary>
    internal static GpoResultDto? Parse(string xml, string? user)
    {
        XElement root;
        try { root = XDocument.Parse(xml).Root!; } catch (System.Xml.XmlException) { return null; }
        if (Child(root, user is null ? "ComputerResults" : "UserResults") is not { } side) return null;

        // Welche Bausteine gescheitert sind. Der Fehler gehört zu jeder Richtlinie, die diesen Baustein benutzt.
        var broken = All(side, "ExtensionStatus").Where(x => Text(x, "Error") is { } code && code != "0" && Text(x, "LoggingStatus") is not "NotConfigured")
            .GroupBy(x => Text(x, "Name") ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => Message(g.Key, Text(g.First(), "Error")!), StringComparer.OrdinalIgnoreCase);
        var blocked = All(side, "SearchedSOM").Where(s => Yes(s, "Blocked")).Select(s => Text(s, "Path")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = new List<GpoStateDto>();
        foreach (var gpo in All(side, "GPO"))
        {
            var id = Child(Child(gpo, "Path"), "Identifier")?.Value.Trim().Trim('{', '}').ToLowerInvariant() ?? "";
            // Die Richtlinie des Geräts selbst ist keine der Domäne.
            if (!Guid.TryParse(id, out _)) continue;
            var links = All(gpo, "Link").ToList();
            var link = links.FirstOrDefault(l => (Text(l, "AppliedOrder") ?? "0") != "0") ?? links.FirstOrDefault(l => Yes(l, "Enabled", true)) ?? links.FirstOrDefault();
            var order = int.TryParse(Text(link, "AppliedOrder"), NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
            var place = Text(link, "SOMPath");
            var filter = Text(gpo, "FilterName");
            var error = All(gpo, "ExtensionName").Select(x => broken.GetValueOrDefault(x.Value.Trim())).OfType<string>().FirstOrDefault();
            var (state, reason) = true switch
            {
                _ when order > 0 => (error is null ? GpoStates.Applied : GpoStates.Failed, (string?)null),
                _ when link is not null && !links.Any(l => Yes(l, "Enabled", true)) => (GpoStates.Off, GpoReasons.LinkOff),
                _ when !Yes(gpo, "Enabled", true) => (GpoStates.Off, GpoReasons.PartOff),
                _ when Yes(gpo, "AccessDenied") => (GpoStates.Denied, GpoReasons.Security),
                _ when !Yes(gpo, "FilterAllowed", true) => (GpoStates.Skipped, GpoReasons.Wmi),
                _ when !Yes(gpo, "IsValid", true) => (GpoStates.Denied, GpoReasons.Missing),
                _ when place is not null && blocked.Contains(place) => (GpoStates.Skipped, GpoReasons.Blocked),
                _ when (Text(gpo, "VersionDirectory") ?? "0") == "0" => (GpoStates.Skipped, GpoReasons.Empty),
                _ => (GpoStates.Applied, null),
            };
            items.Add(new(id, Text(gpo, "Name") ?? id, user, state, reason, place, filter, state == GpoStates.Failed ? error : null, order));
        }
        // Dieselbe Richtlinie kann an mehreren Orten hängen, dann zählt der Eintrag, der gewirkt hat.
        var best = items.GroupBy(i => i.Id).Select(g => g.OrderBy(i => i.State is GpoStates.Applied or GpoStates.Failed ? 0 : 1).First()).OrderBy(i => i.Order == 0 ? int.MaxValue : i.Order).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new(Text(side, "Domain"), null, Text(side, "SOM"), null, best, user is not null ? null : [.. All(side, "SecurityGroup").Select(g => Text(g, "SID")).OfType<string>()]);
    }

    private static string Message(string extension, string code)
    {
        var number = long.TryParse(code, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? unchecked((int)n) : 0;
        var text = number != 0 && OperatingSystem.IsWindows() ? new System.ComponentModel.Win32Exception(number).Message.Trim() : "";
        return text.Length > 0 ? $"{extension}: {text} ({code})" : $"{extension}: Fehler {code}";
    }

    // ---- Neu laden ----
    /// <summary>„gpupdate“ für den Computer und alle Angemeldeten. Nichts davon startet das Gerät neu oder meldet jemanden ab.</summary>
    public static async Task<AgentActionResult> RefreshAsync()
    {
        if (!OperatingSystem.IsWindows()) return new(false, "Gruppenrichtlinien gibt es nur unter Windows.");
        if (!Joined()) return new(false, "Das Gerät ist in keiner Domäne.");
        // Als SYSTEM lädt gpupdate nur den Computerteil. Den Benutzerteil muss es in jeder Sitzung einzeln laden, ohne sichtbares Fenster.
        var tool = Path.Combine(Environment.SystemDirectory, "gpupdate.exe");
        var psi = new System.Diagnostics.ProcessStartInfo(tool) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "/target:computer", "/wait:90" }) psi.ArgumentList.Add(a);
        using var p = VerboseLog.Start(psi);
        if (p is null) return new(false, "gpupdate ließ sich nicht starten.");
        // Fragt gpupdate nach einem Neustart, lautet die Antwort Nein.
        await p.StandardInput.WriteLineAsync("N"); p.StandardInput.Close();
        _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return new(false, "gpupdate hat nicht rechtzeitig geantwortet."); }
        if (p.ExitCode != 0) return new(false, $"Windows konnte die Gruppenrichtlinien nicht laden (Fehler {p.ExitCode}). Meist ist kein Domänencontroller erreichbar.");
        var users = 0;
        foreach (var session in WindowsSessions.List().Where(s => s.User.Length > 0))
            try { if (await new WindowsUserSession(session.Id) { Hidden = true }.RunAsync(tool, ["/target:user", "/wait:60"], TimeSpan.FromSeconds(75)) == 0) users++; }
            catch (System.ComponentModel.Win32Exception ex) { Missing(session.User, ex.Message); }
        return new(true, users switch { 0 => "Gruppenrichtlinien neu geladen.", 1 => "Gruppenrichtlinien neu geladen, auch für 1 angemeldeten Benutzer.", _ => $"Gruppenrichtlinien neu geladen, auch für {users} angemeldete Benutzer." });
    }
}
