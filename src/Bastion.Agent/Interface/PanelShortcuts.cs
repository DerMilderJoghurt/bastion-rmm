using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Agent.Channels;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Interface;

/// <summary>
/// Verknüpfungen zum Agent-Fenster auf dem Desktop und im Startmenü (ab Agent 0.77.0). Fehlt eine, legt der Agent sie neu an.
/// Er merkt sich, was er angelegt hat: Nur das ändert und entfernt er, gleichnamige Dateien anderer bleiben liegen.
/// </summary>
internal static partial class PanelShortcuts
{
    /// <summary>Erst ab dieser Version kennt das Programm den Aufruf „window“.</summary>
    private static readonly Version WindowsProgram = new(1, 14, 0);
    internal const string DefaultName = "Bastion Agent";

    /// <param name="Files">Angelegte Verknüpfungen.</param>
    /// <param name="Target">Programm samt Version, auf das sie zeigen.</param>
    internal sealed record State(IReadOnlyList<string> Files, string Target);

    // Auch beim Deinstallieren aus einem anderen Prozess muss die Datei zu finden sein, darum neben dem Programm.
    private static string StateFile => Path.Combine(AgentToolPaths.Root, "connect", "shortcuts.json");

    // ---- Windows ----
    [SupportedOSPlatform("windows")]
    public static void KeepWindows(bool desktop, bool startMenu, string? name)
    {
        var tool = (desktop || startMenu) && OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), WindowsProgram) ? AgentToolPaths.Find("connect", OwnComputer.ProgramFile) : null;
        // Wird das Programm gerade erneuert, bleibt alles, wie es ist.
        if (tool is null && (desktop || startMenu)) return;
        List<string> folders = [];
        if (desktop) folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        if (startMenu) folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
        Keep(StateFile, folders, FileName(name), tool ?? "", (path, target) => { if (OperatingSystem.IsWindows()) WriteLink(path, target); });
    }

    /// <summary>Gleicht die Verknüpfungen in diesen Ordnern ab. Was dort fehlt, legt <paramref name="write"/> an, was nicht mehr gewünscht ist, verschwindet.</summary>
    internal static void Keep(string stateFile, IReadOnlyList<string> folders, string name, string target, Action<string, string> write)
    {
        var before = Load(stateFile);
        if (folders.Count == 0 && before.Files.Count == 0) return;
        List<string> wanted = [];
        foreach (var folder in folders.Where(f => f.Length > 0))
        {
            var path = Path.Combine(folder, name + ".lnk");
            // Eine fremde Verknüpfung mit diesem Namen, etwa zur Webseite der Firma, gehört uns nicht.
            if (File.Exists(path) && !before.Files.Contains(path, StringComparer.OrdinalIgnoreCase)) path = Path.Combine(folder, $"{name} ({DefaultName}).lnk");
            wanted.Add(path);
        }
        var gone = before.Files.Where(f => !wanted.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        var stale = wanted.Where(f => before.Target != target || !File.Exists(f) || !before.Files.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        if (gone.Count == 0 && stale.Count == 0) return;
        // Erst merken, dann anlegen: So bleibt nichts liegen, wenn der Agent dazwischen endet.
        Save(stateFile, new([.. before.Files.Union(wanted, StringComparer.OrdinalIgnoreCase)], before.Target));
        foreach (var file in gone) File.Delete(file);
        foreach (var file in stale) write(file, target);
        Save(stateFile, new(wanted, target));
    }

    /// <summary>Name der Datei ohne Zeichen, die Windows darin nicht erlaubt.</summary>
    internal static string FileName(string? name)
    {
        var clean = new string([.. (name ?? "").Select(c => c < ' ' || "\\/:*?\"<>|".Contains(c) ? ' ' : c)]);
        clean = Spaces().Replace(clean, " ").Trim(' ', '.');
        if (clean.Length > 80) clean = clean[..80].Trim(' ', '.');
        return clean.Length == 0 ? DefaultName : clean;
    }

    private static State Load(string file)
    {
        try { return File.Exists(file) && JsonSerializer.Deserialize<State>(File.ReadAllText(file), JsonSerializerOptions.Web) is { Files: not null } s ? s : new([], ""); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new([], ""); }
    }

    private static void Save(string file, State state)
    {
        if (state.Files.Count == 0) { File.Delete(file); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(state, JsonSerializerOptions.Web));
    }

    /// <summary>Beim Deinstallieren des Agents.</summary>
    public static void Remove()
    {
        if (OperatingSystem.IsWindows()) KeepWindows(false, false, null);
        else if (OperatingSystem.IsLinux()) foreach (var file in Load(StateFile).Files) File.Delete(file);
    }

    [SupportedOSPlatform("windows")]
    private static void WriteLink(string path, string target)
    {
        Exception? problem = null;
        // Die Shell von Windows erwartet einen Thread mit eigenem Apartment.
        var thread = new Thread(() =>
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var link = (IShellLinkW)new ShellLink();
                    link.SetPath(target);
                    link.SetArguments("window");
                    link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
                    link.SetDescription("Dieser Computer in Bastion");
                    link.SetIconLocation(target, 0);
                    ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, true);
                    Marshal.FinalReleaseComObject(link);
                }
            }
            catch (Exception ex) { problem = ex; }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(20))) throw new TimeoutException("Windows hat nicht geantwortet.");
        if (problem is not null) throw new IOException($"Verknüpfung nicht angelegt: {problem.Message}", problem);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    // ---- Linux ----
    /// <summary>Einen gemeinsamen Desktop gibt es dort nicht, also bekommt ihn jeder, sobald er am Bildschirm angemeldet ist. Der Eintrag heißt immer gleich.</summary>
    private const string LinuxFile = "bastion-agent-window.desktop";

    [SupportedOSPlatform("linux")]
    public static async Task KeepLinuxAsync(string? tool, bool desktop, string? name)
    {
        var state = Load(StateFile);
        if (tool is null || !desktop)
        {
            foreach (var file in state.Files) File.Delete(file);
            if (state.Files.Count > 0) Save(StateFile, new([], ""));
            return;
        }
        if (ScreenUser.At() is not { Key: not 0 } who || UserPrograms.In(who) is not { } session) return;
        var home = session.Args.First(a => a.StartsWith("HOME=", StringComparison.Ordinal))[5..];
        if (LinuxDesktopFolder(home) is not { } folder || !Directory.Exists(folder)) return;
        var path = Path.Combine(folder, LinuxFile);
        var entry = UnixLinks.PanelEntry(tool, name);
        if (File.Exists(path) && await File.ReadAllTextAsync(path) == entry) return;
        if (!state.Files.Contains(path)) Save(StateFile, new([.. state.Files, path], tool));
        // Mit den Rechten des Benutzers: Der Ordner gehört ihm, ein untergeschobener Verweis brächte hier nichts. Das Vertrauen gilt für GNOME und XFCE.
        using var p = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(session.File, [.. session.Args, "/bin/sh", "-c", LinuxScript, "sh", path, entry]) { UseShellExecute = false })!;
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
    }

    private const string LinuxScript = """
        printf '%s' "$2" > "$1.new" && chmod 755 "$1.new" && mv -f "$1.new" "$1" || exit 1
        if command -v gio > /dev/null 2>&1; then
            gio set "$1" metadata::trusted true
            gio set "$1" metadata::xfce-exe-checksum "$(sha256sum "$1" | cut -d' ' -f1)"
        fi 2> /dev/null
        exit 0
        """;

    /// <summary>Ordner des Desktops, wie ihn die Sitzung kennt („Schreibtisch“, „Desktop“ …). null = Der Benutzer hat keinen.</summary>
    internal static string? LinuxDesktopFolder(string home)
    {
        var settings = Path.Combine(home, ".config/user-dirs.dirs");
        string? text = null;
        try { if (File.Exists(settings)) text = File.ReadAllText(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var folder = text is not null && DesktopLine().Match(text) is { Success: true } m ? m.Groups[1].Value.Replace("$HOME", home).TrimEnd('/') : Path.Combine(home, "Desktop");
        return folder == home.TrimEnd('/') || !Path.IsPathRooted(folder) ? null : folder;
    }

    [GeneratedRegex(@"^\s*XDG_DESKTOP_DIR=""([^""]*)""", RegexOptions.Multiline)] private static partial Regex DesktopLine();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
