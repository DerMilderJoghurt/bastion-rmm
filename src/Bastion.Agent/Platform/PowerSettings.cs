using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

/// <summary>Stand der Energieeinstellungen, auf allen Systemen gleich.</summary>
/// <param name="Values">Nur, was es auf dem Gerät gibt. Schlüssel wie in <see cref="PowerRules.Settings"/>.</param>
/// <param name="Locked">Schlüssel, die eine Gruppenrichtlinie festlegt, dazu „plan“.</param>
internal sealed record PowerState(string? Plan, string PlanName, IReadOnlyList<(string Id, string Name)> Plans, Dictionary<string, int> Values, IReadOnlyList<string> Locked, bool Battery, bool CanReset = false, string? Note = null);

/// <summary>Energieeinstellungen lesen und ändern (ab 0.79.0): Windows über powrprof.dll, macOS über pmset, Linux über logind und power-profiles-daemon.</summary>
internal static class PowerSettings
{
    /// <returns>null = gibt es auf diesem Gerät nicht.</returns>
    public static PowerState? Read() => OperatingSystem.IsWindows() ? WindowsPower.Read() : OperatingSystem.IsMacOS() ? MacPower.Read() : LinuxPower.Read();

    /// <returns>Was sich hier nicht einstellen lässt.</returns>
    public static List<string> Write(PowerOrder order)
    {
        var state = Read() ?? throw new InvalidOperationException("Dieses Gerät hat keine Energieeinstellungen, die sich ändern lassen.");
        var values = new Dictionary<string, int>();
        var missing = new List<string>();
        foreach (var (key, value) in order.Values ?? [])
            if (!state.Values.ContainsKey(key)) missing.Add(key);
            else if (state.Locked.Contains(key)) throw new InvalidOperationException($"„{PowerRules.Find(key)!.Value.Setting.Title}“ legt eine Gruppenrichtlinie fest. Dort muss es auch geändert werden.");
            else if (!Allowed(key, value)) missing.Add(key);
            else values[key] = value;
        if (order.Plan is not null && state.Locked.Contains("plan")) throw new InvalidOperationException("Den Energiesparplan legt eine Gruppenrichtlinie fest. Dort muss er auch geändert werden.");
        var plan = order.Plan;
        if (plan is not null && state.Plan is null) { missing.Insert(0, "plan"); plan = null; }
        if (order.Reset && !state.CanReset) throw new InvalidOperationException("Zurücksetzen geht nur unter Windows.");
        if (plan is null && !order.Reset && values.Count == 0) throw new InvalidOperationException("Auf diesem Gerät gibt es davon nichts: " + Names(missing) + ".");
        if (OperatingSystem.IsWindows()) WindowsPower.Write(plan, order.Reset, values);
        else if (OperatingSystem.IsMacOS()) MacPower.Write(values);
        else LinuxPower.Write(plan, values);
        return missing;
    }

    /// <summary>„Sperren“ kennt nur Linux, „Bildschirm ausschalten“ nur Windows.</summary>
    private static bool Allowed(string key, int value) => PowerRules.Find(key)!.Value.Setting.Kind != "action" || value != (OperatingSystem.IsWindows() ? 5 : 4);

    public static string Names(IEnumerable<string> keys) => string.Join(", ", keys.Select(k => k == "plan" ? "Energiesparplan" : PowerRules.Find(k)?.Setting.Title ?? k).Distinct());

    internal static AreaRow Row(PowerState s)
    {
        string? Text(string key) => PowerRules.Text(PowerRules.Settings.First(x => x.Key == key), s.Values);
        var menu = new[] { ("menusleep", "Energie sparen"), ("menuhibernate", "Ruhezustand"), ("menulock", "Sperren") }.Where(m => s.Values.GetValueOrDefault(m.Item1) == 1).Select(m => m.Item2).ToList();
        var row = new AreaRow(("title", s.PlanName), ("screen", Text("screen")), ("sleep", Text("sleep")), ("hibernate", Text("hibernate")), ("button", Text("button")), ("lid", Text("lid")), ("sleepbutton", Text("sleepbutton")),
            ("fast_text", Text("fast")), ("hibernation_text", Text("hibernation")), ("menu", !s.Values.ContainsKey("menulock") ? null : menu.Count == 0 ? "Nichts davon" : string.Join(", ", menu)),
            ("state", s.Locked.Count > 0 ? "Gruppenrichtlinie" : null), ("tone", s.Locked.Count > 0 ? "info" : null), ("locked_text", string.Join("\n", s.Locked.Select(k => Names([k])).Distinct())), ("note", s.Note),
            ("plan", s.Plan), ("plans", string.Join("\n", s.Plans.Select(p => $"{p.Id}|{p.Name}"))), ("locked", string.Join(" ", s.Locked)), ("battery", s.Battery ? 1 : 0), ("reset", s.CanReset ? 1 : 0));
        foreach (var (key, value) in s.Values) row.Put(key, value);
        return row;
    }
}

[SupportedOSPlatform("windows")]
internal static partial class WindowsPower
{
    private static readonly Guid Video = new("7516b95f-f776-4464-8c53-06167f40cc99"), Sleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20"), Buttons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static readonly Dictionary<string, (Guid Group, Guid Id)> Ids = new()
    {
        ["screen"] = (Video, new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e")), ["sleep"] = (Sleep, new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da")), ["hibernate"] = (Sleep, new("9d7815a6-7ee4-497e-8888-515a05f02364")),
        ["button"] = (Buttons, new("7648efa3-dd9c-4e3e-b566-50f929386280")), ["sleepbutton"] = (Buttons, new("96996bc0-ad50-47ec-923b-6f41874dd9eb")), ["lid"] = (Buttons, new("5ca83367-6e45-459f-a27b-476b1d01c936")),
    };
    private const string Fast = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", FastPolicy = @"SOFTWARE\Policies\Microsoft\Windows\System", Policy = @"SOFTWARE\Policies\Microsoft\Power\PowerSettings";
    private const string Menu = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FlyoutMenuSettings", MenuPolicy = @"SOFTWARE\Policies\Microsoft\Windows\Explorer";
    /// <summary>Name in der Registrierung und was Windows ohne Eintrag annimmt.</summary>
    private static readonly Dictionary<string, (string Name, int Default)> MenuValues = new() { ["menusleep"] = ("ShowSleepOption", 1), ["menuhibernate"] = ("ShowHibernateOption", 0), ["menulock"] = ("ShowLockOption", 1) };
    private const int AcIndex = 0, DcIndex = 1, ActiveScheme = 19, DisabledByPolicy = 1260;

    /// <summary>SYSTEM_POWER_CAPABILITIES. Gelesen werden nur einzelne Bytes, die Reihenfolge ist seit Windows 8 gleich.</summary>
    internal readonly record struct Capabilities(bool SleepButton, bool Lid, bool Sleep, bool HibernateSupported, bool HiberFile, bool Battery)
    {
        public static Capabilities From(ReadOnlySpan<byte> b) => new(b[1] != 0, b[2] != 0, b[3] != 0 || b[4] != 0 || b[5] != 0 || b[20] != 0, b[6] != 0, b[8] != 0, b[30] != 0);
    }

    public static PowerState? Read()
    {
        var buffer = new byte[256];
        if (GetPwrCapabilities(buffer) == 0) return null;
        var can = Capabilities.From(buffer);
        var active = Active();
        var plans = Schemes();
        if (!plans.Exists(p => p.Id == active)) plans.Add((active, Name(active)));
        var (values, locked) = (new Dictionary<string, int>(), new List<string>());
        if (PowerSettingAccessCheck(ActiveScheme, 0) == DisabledByPolicy || Number(Policy, "ActivePowerScheme") is not null || Text(Policy, "ActivePowerScheme") is not null) locked.Add("plan");
        var hibernate = can.HibernateSupported && can.HiberFile;
        foreach (var (key, (group, id)) in Ids)
        {
            if (key switch { "sleep" => !can.Sleep, "hibernate" => !hibernate, "sleepbutton" => !can.Sleep && !can.SleepButton, "lid" => !can.Lid, _ => false }) continue;
            foreach (var battery in can.Battery ? new[] { false, true } : [false])
            {
                var name = key + (battery ? "_dc" : "_ac");
                var rule = Number($@"{Policy}\{id}", battery ? "DCSettingIndex" : "ACSettingIndex");
                if (rule is null && !TryGet(active, group, id, battery, out var value)) continue;
                else if (rule is { } fixed_) value = fixed_;
                else TryGet(active, group, id, battery, out value);
                values[name] = value;
                if (rule is not null || Blocked(id, battery)) locked.Add(name);
            }
        }
        if (can.HibernateSupported)
        {
            values["hibernation"] = can.HiberFile ? 1 : 0;
            if (hibernate)
            {
                var rule = Number(FastPolicy, "HiberbootEnabled");
                values["fast"] = rule ?? Number(Fast, "HiberbootEnabled") ?? 1;
                if (rule is not null) locked.Add("fast");
            }
        }
        foreach (var (key, (name, standard)) in MenuValues)
        {
            if (key == "menusleep" && !can.Sleep || key == "menuhibernate" && !hibernate) continue;
            var rule = Number(MenuPolicy, name);
            values[key] = rule ?? Number(Menu, name) ?? standard;
            if (rule is not null) locked.Add(key);
        }
        return new(active.ToString(), Name(active), plans.Select(p => (p.Id.ToString(), p.Name)).ToList(), values, locked, can.Battery, true, can.Sleep ? null : "Dieses Gerät kennt keinen Energiesparmodus. Meist fehlt der Grafiktreiber, oder es ist eine virtuelle Maschine.");
    }

    public static void Write(string? plan, bool reset, Dictionary<string, int> values)
    {
        var scheme = plan is null ? Active() : Resolve(plan);
        if (reset) Check(PowerRestoreIndividualDefaultPowerScheme(ref scheme), "Zurücksetzen");
        foreach (var (key, value) in values)
        {
            if (PowerRules.Find(key) is not { } found) continue;
            if (Ids.TryGetValue(found.Setting.Key, out var id))
            {
                var (group, setting) = id;
                Check(found.Battery ? PowerWriteDCValueIndex(0, ref scheme, ref group, ref setting, (uint)value) : PowerWriteACValueIndex(0, ref scheme, ref group, ref setting, (uint)value), found.Setting.Title);
            }
            else if (MenuValues.TryGetValue(key, out var menu)) Set(Menu, menu.Name, value);
            else if (key == "hibernation") Hibernation(value != 0);
        }
        // Der Schnellstart braucht den Ruhezustand, deshalb erst danach.
        if (values.TryGetValue("fast", out var fast)) Set(Fast, "HiberbootEnabled", fast);
        // Windows übernimmt geänderte Werte erst, wenn der Plan noch einmal gewählt wird.
        Check(PowerSetActiveScheme(0, ref scheme), "Energiesparplan");
    }

    /// <summary>Ein Plan nach Kennung oder Namen. Fehlt ein mitgelieferter (bei vielen Notebooks steht nur „Ausbalanciert“ in der Liste), legt Windows ihn neu an.</summary>
    private static Guid Resolve(string plan)
    {
        var all = Schemes();
        var known = PowerRules.Plans.TryGetValue(plan, out var p);
        if (!Guid.TryParse(known ? p.Id : plan, out var id)) throw new InvalidOperationException("Diesen Energiesparplan gibt es auf dem Gerät nicht.");
        if (all.Exists(s => s.Id == id)) return id;
        var title = PowerRules.Plans.Values.FirstOrDefault(x => Guid.Parse(x.Id) == id).Title;
        if (title is null) throw new InvalidOperationException("Diesen Energiesparplan gibt es auf dem Gerät nicht mehr.");
        var template = FriendlyName(id);
        if (all.FirstOrDefault(s => template is not null && s.Name == template) is { Name: not null } copy) return copy.Id;
        var error = PowerDuplicateScheme(0, ref id, out var created);
        if (error != 0 || created == 0) throw new InvalidOperationException($"Windows bietet „{title}“ auf diesem Gerät nicht an.");
        try { return Marshal.PtrToStructure<Guid>(created); } finally { LocalFree(created); }
    }

    private static void Hibernation(bool on)
    {
        using var p = Actions.VerboseLog.Start(new(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), on ? "/hibernate on" : "/hibernate off") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true });
        if (p is null) throw new InvalidOperationException("powercfg ließ sich nicht starten.");
        var error = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(30_000)) { p.Kill(true); throw new TimeoutException("powercfg antwortet nicht."); }
        if (p.ExitCode != 0) throw new InvalidOperationException("Windows hat den Ruhezustand nicht umgestellt: " + Regex.Replace(CleanText.Of(error.GetAwaiter().GetResult()) ?? "", @"\s+", " ").Trim());
    }

    private static Guid Active()
    {
        Check(PowerGetActiveScheme(0, out var pointer), "Energiesparplan lesen");
        try { return Marshal.PtrToStructure<Guid>(pointer); } finally { LocalFree(pointer); }
    }

    private static List<(Guid Id, string Name)> Schemes()
    {
        var list = new List<(Guid, string)>();
        for (uint i = 0; i < 100; i++)
        {
            var (bytes, size) = (new byte[16], 16u);
            if (PowerEnumerate(0, 0, 0, 16, i, bytes, ref size) != 0) break;
            var id = new Guid(bytes);
            list.Add((id, Name(id)));
        }
        return list;
    }

    private static string Name(Guid id) => PowerRules.Plans.Values.FirstOrDefault(p => Guid.Parse(p.Id) == id).Title ?? FriendlyName(id) ?? "Eigener Plan";

    private static string? FriendlyName(Guid id)
    {
        uint size = 0;
        if (PowerReadFriendlyName(0, ref id, 0, 0, null, ref size) is not (0 or 234) || size is 0 or > 4096) return null;
        var bytes = new byte[size];
        return PowerReadFriendlyName(0, ref id, 0, 0, bytes, ref size) != 0 ? null : CleanText.Of(Encoding.Unicode.GetString(bytes))?.Replace('|', ' ').ReplaceLineEndings(" ").Trim() is { Length: > 0 } name ? name : null;
    }

    private static bool TryGet(Guid scheme, Guid group, Guid id, bool battery, out int value)
    {
        var error = battery ? PowerReadDCValueIndex(0, ref scheme, ref group, ref id, out var raw) : PowerReadACValueIndex(0, ref scheme, ref group, ref id, out raw);
        value = raw > int.MaxValue ? 0 : (int)raw;
        return error == 0;
    }

    private static bool Blocked(Guid id, bool battery)
    {
        var pointer = Marshal.AllocHGlobal(16);
        try { Marshal.StructureToPtr(id, pointer, false); return PowerSettingAccessCheck(battery ? DcIndex : AcIndex, pointer) == DisabledByPolicy; } finally { Marshal.FreeHGlobal(pointer); }
    }

    private static int? Number(string path, string name) { using var key = Registry.LocalMachine.OpenSubKey(path); return key?.GetValue(name) as int?; }
    private static string? Text(string path, string name) { using var key = Registry.LocalMachine.OpenSubKey(path); return key?.Text(name); }
    private static void Set(string path, string name, int value) { using var key = Registry.LocalMachine.CreateSubKey(path, true); key.SetValue(name, value, RegistryValueKind.DWord); }
    private static void Check(uint error, string what) { if (error != 0) throw new InvalidOperationException(error == DisabledByPolicy ? $"{what}: Das legt eine Gruppenrichtlinie fest." : $"{what}: {new Win32Exception((int)error).Message}"); }

    [LibraryImport("powrprof.dll")] private static partial byte GetPwrCapabilities([Out] byte[] capabilities);
    [LibraryImport("powrprof.dll")] private static partial uint PowerGetActiveScheme(nint root, out nint scheme);
    [LibraryImport("powrprof.dll")] private static partial uint PowerSetActiveScheme(nint root, ref Guid scheme);
    [LibraryImport("powrprof.dll")] private static partial uint PowerEnumerate(nint root, nint scheme, nint group, uint access, uint index, [Out] byte[] buffer, ref uint size);
    [LibraryImport("powrprof.dll")] private static partial uint PowerReadFriendlyName(nint root, ref Guid scheme, nint group, nint setting, [Out] byte[]? buffer, ref uint size);
    [LibraryImport("powrprof.dll")] private static partial uint PowerReadACValueIndex(nint root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerReadDCValueIndex(nint root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerWriteACValueIndex(nint root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerWriteDCValueIndex(nint root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerRestoreIndividualDefaultPowerScheme(ref Guid scheme);
    [LibraryImport("powrprof.dll")] private static partial uint PowerDuplicateScheme(nint root, ref Guid source, out nint destination);
    [LibraryImport("powrprof.dll")] private static partial uint PowerSettingAccessCheck(int access, nint setting);
    [LibraryImport("kernel32.dll")] private static partial nint LocalFree(nint memory);
}

/// <summary>macOS: pmset zählt in Minuten. Tasten und Deckel lassen sich dort nicht einstellen.</summary>
internal static partial class MacPower
{
    private const string Tool = "/usr/bin/pmset";

    public static PowerState? Read() => SystemTool.Run(Tool, "-g", "custom") is { Length: > 0 } text ? new(null, "macOS", [], Parse(text), [], text.Contains("Battery Power", StringComparison.Ordinal)) : null;

    internal static Dictionary<string, int> Parse(string text)
    {
        var (values, side) = (new Dictionary<string, int>(), "_ac");
        foreach (var line in text.Split('\n'))
            if (!line.StartsWith(' ')) side = line.StartsWith("Battery", StringComparison.Ordinal) ? "_dc" : line.StartsWith("AC", StringComparison.Ordinal) ? "_ac" : side;
            else if (Value().Match(line) is { Success: true } m && int.TryParse(m.Groups[2].Value, out var minutes)) values[(m.Groups[1].Value == "sleep" ? "sleep" : "screen") + side] = minutes * 60;
        return values;
    }

    public static void Write(Dictionary<string, int> values)
    {
        foreach (var side in values.Where(v => v.Key.StartsWith("sleep_", StringComparison.Ordinal) || v.Key.StartsWith("screen_", StringComparison.Ordinal)).GroupBy(v => v.Key[^3..]))
        {
            var args = new List<string> { side.Key == "_ac" ? "-c" : "-b" };
            foreach (var (key, seconds) in side) { args.Add(key.StartsWith("sleep_", StringComparison.Ordinal) ? "sleep" : "displaysleep"); args.Add(((seconds + 59) / 60).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            LinuxPower.Call(Tool, args);
        }
    }

    [GeneratedRegex(@"^\s+(sleep|displaysleep)\s+(\d+)")] private static partial Regex Value();
}

/// <summary>Linux: Tasten und Deckel über eine eigene Datei für logind, der Plan über power-profiles-daemon. Zeiten für den Bildschirm verwaltet dort jede Oberfläche selbst.</summary>
internal static partial class LinuxPower
{
    private const string Tool = "/usr/bin/powerprofilesctl", Own = "/etc/systemd/logind.conf.d/90-bastion.conf";
    private static readonly Dictionary<string, int> Actions = new(StringComparer.OrdinalIgnoreCase) { ["ignore"] = 0, ["suspend"] = 1, ["hibernate"] = 2, ["poweroff"] = 3, ["lock"] = 5 };

    public static PowerState? Read()
    {
        var logind = File.Exists("/usr/lib/systemd/systemd-logind") || File.Exists("/lib/systemd/systemd-logind");
        var profiles = File.Exists(Tool) ? ParseProfiles(SystemTool.Run(Tool, "list")) : ([], null);
        if (!logind && profiles.All.Count == 0) return null;
        var (battery, lid) = (Exists("/sys/class/power_supply", "BAT*"), Exists("/proc/acpi/button/lid", "*"));
        var values = logind ? Values(Config(Files().Select(f => { try { return File.ReadAllText(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } })), battery, lid) : [];
        return new(profiles.Active, profiles.Active is { } a ? Title(a) : "Vom System verwaltet", profiles.All.Select(p => (p, Title(p))).ToList(), values, [], battery,
            Note: "Zeiten für Bildschirm und Energiesparmodus verwaltet unter Linux die Oberfläche jedes Benutzers selbst. Auch die Tasten kann sie an sich ziehen, solange jemand angemeldet ist.");
    }

    private static string Title(string profile) => PowerRules.Plans.Values.FirstOrDefault(p => p.Linux == profile).Title ?? profile;
    private static bool Exists(string directory, string pattern) { try { return Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory, pattern).Any(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } }

    /// <summary>In der Reihenfolge, in der systemd sie liest: erst die Hauptdatei, dann alle Ergänzungen nach Namen. Die spätere gewinnt.</summary>
    private static IEnumerable<string> Files()
    {
        var main = new[] { "/etc/systemd/logind.conf", "/run/systemd/logind.conf", "/usr/lib/systemd/logind.conf" }.FirstOrDefault(File.Exists);
        var parts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in new[] { "/usr/lib/systemd/logind.conf.d", "/usr/local/lib/systemd/logind.conf.d", "/run/systemd/logind.conf.d", "/etc/systemd/logind.conf.d" })
            if (Directory.Exists(folder)) foreach (var file in Directory.EnumerateFiles(folder, "*.conf")) parts[Path.GetFileName(file)] = file;
        return (main is null ? [] : new[] { main }).Concat(parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value));
    }

    internal static Dictionary<string, string> Config(IEnumerable<string> files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in files.SelectMany(f => f.Split('\n')).Select(l => l.Trim()))
            if (line.IndexOf('=') is var at && at > 0 && line[0] is not ('#' or ';')) if (line[(at + 1)..].Trim() is { Length: > 0 } value) all[line[..at].Trim()] = value; else all.Remove(line[..at].Trim());
        return all;
    }

    internal static Dictionary<string, int> Values(Dictionary<string, string> config, bool battery, bool lid)
    {
        var values = new Dictionary<string, int>();
        void Add(string key, string? text) { if (text is not null && Actions.TryGetValue(text, out var value)) values[key] = value; }
        Add("button_ac", config.GetValueOrDefault("HandlePowerKey", "poweroff"));
        Add("sleepbutton_ac", config.GetValueOrDefault("HandleSuspendKey", "suspend"));
        if (!lid) return values;
        var closed = config.GetValueOrDefault("HandleLidSwitch", "suspend");
        Add("lid_ac", battery ? config.GetValueOrDefault("HandleLidSwitchExternalPower", closed) : closed);
        if (battery) Add("lid_dc", closed);
        return values;
    }

    /// <summary>„* balanced:“ ist das gewählte Profil.</summary>
    internal static (List<string> All, string? Active) ParseProfiles(string text)
    {
        var found = Profile().Matches(text);
        return (found.Select(m => m.Groups[2].Value).ToList(), found.FirstOrDefault(m => m.Groups[1].Value == "*")?.Groups[2].Value);
    }

    public static void Write(string? plan, Dictionary<string, int> values)
    {
        if (plan is not null)
        {
            var name = PowerRules.Plans.TryGetValue(plan, out var known) ? known.Linux : plan;
            if (name is null || !ParseProfiles(SystemTool.Run(Tool, "list")).All.Contains(name)) throw new InvalidOperationException("Diesen Energiesparplan gibt es auf dem Gerät nicht.");
            Call(Tool, ["set", name]);
        }
        if (values.Count == 0) return;
        var current = Config([File.Exists(Own) ? File.ReadAllText(Own) : ""]);
        var battery = Exists("/sys/class/power_supply", "BAT*");
        foreach (var (key, value) in values)
        {
            var text = Actions.First(a => a.Value == value).Key;
            current[key switch { "button_ac" => "HandlePowerKey", "sleepbutton_ac" => "HandleSuspendKey", "lid_ac" when battery => "HandleLidSwitchExternalPower", _ => "HandleLidSwitch" }] = text;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own + ".neu", Compose(current));
        File.Move(Own + ".neu", Own, true);
        // logind liest seine Einstellungen dabei neu ein, angemeldete Benutzer merken davon nichts. Ein Neustart des Dienstes würde sie trennen.
        if (Directory.Exists("/run/systemd/system")) Call("/usr/bin/systemctl", ["kill", "-s", "HUP", "systemd-logind"]);
    }

    internal static string Compose(Dictionary<string, string> values)
        => "# Angelegt von Bastion. Änderungen in Bastion überschreiben diese Datei.\n[Login]\n" + string.Concat(values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}\n"));

    internal static void Call(string file, IEnumerable<string> args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(file) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Bastion.Agent.Actions.VerboseLog.Start(psi) ?? throw new InvalidOperationException($"{Path.GetFileName(file)} ließ sich nicht starten.");
        var error = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(20_000)) { p.Kill(true); throw new TimeoutException($"{Path.GetFileName(file)} antwortet nicht."); }
        if (p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(file)}: {CleanText.Of(error.GetAwaiter().GetResult())?.Trim()}");
    }

    [GeneratedRegex(@"^\s*(\*?)\s*([a-z][a-z-]+):\s*$", RegexOptions.Multiline)] private static partial Regex Profile();
}
