using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Programme auf dem Mac (ab 0.56.0): Apps aus /Applications und den Programmordnern der Benutzer sowie alles aus Homebrew.
/// Apps, die zu macOS selbst gehören (/System/Applications), sind nicht dabei. Gelesen werden nur Dateien, kein brew-Aufruf.
/// </summary>
public static partial class MacSoftware
{
    [GeneratedRegex(@"copyright|\(c\)|©|all rights reserved\.?|alle rechte vorbehalten\.?|\b(19|20)\d\d\b(\s*[-–,]\s*(\b(19|20)\d\d\b|present|heute))*", RegexOptions.IgnoreCase)]
    private static partial Regex CopyrightNoise();

    public static List<SoftwareDto> List() => Collect("/Applications", "/Users", ["/opt/homebrew", "/usr/local"]);

    internal static List<SoftwareDto> Collect(string applications, string users, string[] prefixes)
    {
        var list = Apps(applications, "machine", null);
        foreach (var home in Folders(users).Where(h => Path.GetFileName(h) is not ("Shared" or "Guest")))
            list.AddRange(Apps(Path.Combine(home, "Applications"), "user", Path.GetFileName(home)));

        foreach (var prefix in prefixes)
        {
            foreach (var formula in Folders(Path.Combine(prefix, "Cellar")))
                if (Newest(formula) is { } version)
                    list.Add(Brew("brew", Path.GetFileName(formula), version));
            foreach (var cask in Folders(Path.Combine(prefix, "Caskroom")))
            {
                if (Newest(cask) is not { } version) continue;
                var token = Path.GetFileName(cask);
                // Homebrew lässt an der alten Stelle einen Verweis auf die App stehen: dann ist es dieselbe App und kein zweiter Eintrag.
                var apps = Entries(version).Select(Path.GetFileName).Where(n => n!.EndsWith(".app", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var index = list.FindIndex(s => s.Source == "app" && s.Location is { } l && apps.Contains(Path.GetFileName(l)));
                if (index >= 0) list[index] = list[index] with { Id = "cask|" + token, Source = "cask" };
                else list.Add(Brew("cask", token, version));
            }
        }
        return list.GroupBy(s => (s.Id, s.User)).Select(g => g.First()).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static SoftwareDto Brew(string source, string name, string version)
        => new($"{source}|{name}", name, Path.GetFileName(version), null, version, source, "machine", null, Date(version), null, false);

    private static List<SoftwareDto> Apps(string folder, string scope, string? user)
    {
        // Auch eine Ebene tiefer, z. B. Dienstprogramme oder ein Ordner des Herstellers.
        var bundles = Folders(folder).SelectMany(f => IsApp(f) ? [f] : Folders(f).Where(IsApp)).Take(2000);
        var list = new List<SoftwareDto>();
        foreach (var bundle in bundles)
        {
            if (FromInfo(bundle, PropertyList.ReadFile(Path.Combine(bundle, "Contents", "Info.plist")), scope, user) is { } app)
                list.Add(app with { Installed = Date(bundle) });
        }
        return list;
    }

    internal static SoftwareDto? FromInfo(string bundle, IReadOnlyDictionary<string, object?>? info, string scope, string? user)
    {
        if (info is null) return null;
        string? Text(string key) => info.GetValueOrDefault(key) is string s && s.Trim() is { Length: > 0 } t ? t : null;
        var id = Text("CFBundleIdentifier");
        // Der Finder zeigt den Dateinamen, also gilt er auch hier.
        var name = Path.GetFileNameWithoutExtension(bundle);
        return new SoftwareDto("app|" + (id ?? name), name, Text("CFBundleShortVersionString") ?? Text("CFBundleVersion"),
            id?.StartsWith("com.apple.", StringComparison.Ordinal) == true ? "Apple" : Publisher(Text("NSHumanReadableCopyright")), bundle, "app", scope, user, null, null, false);
    }

    /// <summary>Hersteller aus der Copyright-Zeile, einen eigenen Eintrag dafür gibt es bei Apps nicht.</summary>
    internal static string? Publisher(string? copyright)
    {
        if (copyright is null) return null;
        var text = CopyrightNoise().Replace(copyright.Split('\n')[0], " ");
        text = Regex.Replace(text, @"\s+", " ").Trim(' ', ',', '-', '–', ';', ':');
        if (text.StartsWith("by ", StringComparison.OrdinalIgnoreCase)) text = text[3..];
        // „Beispiel GmbH.“ → ohne Punkt, „Beispiel Inc.“ behält ihn.
        if (text.EndsWith('.') && !Regex.IsMatch(text, @"\b(Inc|Ltd|Corp|Co|e\.V|B\.V|S\.A)\.$", RegexOptions.IgnoreCase)) text = text.TrimEnd('.', ' ');
        return text.Length is 0 or > 80 ? null : text;
    }

    private static bool IsApp(string path) => path.EndsWith(".app", StringComparison.OrdinalIgnoreCase);

    /// <summary>Zuletzt installierte Version; Ordner wie .metadata gehören nicht dazu.</summary>
    private static string? Newest(string folder)
        => Folders(folder).Where(f => !Path.GetFileName(f).StartsWith('.')).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();

    private static DateOnly? Date(string path)
    {
        try { return DateOnly.FromDateTime(Directory.GetCreationTime(path)) is { Year: > 1990 } d ? d : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static List<string> Folders(string path) => Read(path, Directory.GetDirectories);
    private static List<string> Entries(string path) => Read(path, Directory.GetFileSystemEntries);

    private static List<string> Read(string path, Func<string, string[]> read)
    {
        try { return Directory.Exists(path) ? [.. read(path)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
