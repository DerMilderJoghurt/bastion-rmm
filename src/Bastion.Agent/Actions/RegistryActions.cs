using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>Registrierungs-Editor: Schlüssel lesen, Werte setzen und löschen (immer 64-Bit-Ansicht).</summary>
[SupportedOSPlatform("windows")]
public static class RegistryActions
{
    public const int MaxEntries = 5000;
    private const int MaxDisplay = 2000;
    private const int Budget = 100_000;

    private static readonly (string Name, RegistryHive Hive)[] Hives =
    [
        ("HKEY_CLASSES_ROOT", RegistryHive.ClassesRoot),
        ("HKEY_CURRENT_USER", RegistryHive.CurrentUser),
        ("HKEY_LOCAL_MACHINE", RegistryHive.LocalMachine),
        ("HKEY_USERS", RegistryHive.Users),
        ("HKEY_CURRENT_CONFIG", RegistryHive.CurrentConfig),
    ];

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["HKCR"] = "HKEY_CLASSES_ROOT", ["HKCU"] = "HKEY_CURRENT_USER", ["HKLM"] = "HKEY_LOCAL_MACHINE",
        ["HKU"] = "HKEY_USERS", ["HKCC"] = "HKEY_CURRENT_CONFIG",
    };

    /// <summary>"HKLM\SOFTWARE\x" → (Hive, "SOFTWARE\x"). Null bei unbekanntem Hauptschlüssel.</summary>
    public static (string HiveName, RegistryHive Hive, string SubPath)? Split(string path)
    {
        path = path.Trim().Replace('/', '\\').Trim('\\');
        if (path.StartsWith("Computer\\", StringComparison.OrdinalIgnoreCase)) path = path[9..];
        var i = path.IndexOf('\\');
        var head = i < 0 ? path : path[..i];
        var rest = i < 0 ? "" : path[(i + 1)..].Trim('\\');
        if (Aliases.TryGetValue(head, out var full)) head = full;
        foreach (var (name, hive) in Hives)
            if (string.Equals(name, head, StringComparison.OrdinalIgnoreCase)) return (name, hive, rest);
        return null;
    }

    /// <summary>Öffnet den Schlüssel für <paramref name="action"/>. HKEY_CURRENT_USER meint den Benutzer mit der SID <paramref name="user"/>; ohne Angabe (Server bis 0.68.3) ist es SYSTEM.</summary>
    internal static T With<T>(string path, string? user, bool writable, Func<RegistryKey, string, T> action)
    {
        try { return Open(path, user, writable, action); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { throw new UnauthorizedAccessException(Reason(ex), ex); }
    }

    private static T Open<T>(string path, string? user, bool writable, Func<RegistryKey, string, T> action)
    {
        var split = Split(path) ?? throw new ArgumentException("Unbekannter Hauptschlüssel. Erlaubt: HKEY_LOCAL_MACHINE, HKEY_CURRENT_USER, HKEY_USERS, HKEY_CLASSES_ROOT, HKEY_CURRENT_CONFIG.");
        var normalized = split.SubPath.Length == 0 ? split.HiveName : $"{split.HiveName}\\{split.SubPath}";
        if (split.Hive == RegistryHive.CurrentUser && !string.IsNullOrEmpty(user))
            return UserHives.Use(user, split.SubPath, writable, key => action(key ?? throw NotFound(), normalized));
        using var root = RegistryKey.OpenBaseKey(split.Hive, RegistryView.Registry64);
        if (split.SubPath.Length == 0) return action(root, normalized);
        using var opened = root.OpenSubKey(split.SubPath, writable) ?? throw NotFound();
        return action(opened, normalized);
    }

    /// <summary>Hauptschlüssel und was direkt darunter liegt, ist für Windows eine eigene Datei. Löschen oder Umbenennen machte das Gerät unbrauchbar.</summary>
    /// <returns>Warum es nicht geht oder null.</returns>
    public static string? Fixed(string path, string? user)
    {
        if (Split(path) is not { } split) return "Unbekannter Hauptschlüssel.";
        if (split.SubPath.Length == 0) return "Hauptschlüssel lassen sich weder löschen noch umbenennen.";
        var direct = !split.SubPath.Contains('\\');
        if (direct && split.Hive is RegistryHive.LocalMachine or RegistryHive.Users) return $"„{split.SubPath}“ gehört fest zu Windows, ohne diesen Schlüssel startet das Gerät oder der Benutzer nicht mehr. Bitte nur Schlüssel darunter ändern.";
        if (split.Hive == RegistryHive.CurrentUser && (split.SubPath.Equals("Software", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(user) && UserHives.Locate(split.SubPath) is (true, "")))
            return "Diesen Schlüssel verwaltet Windows selbst. Lösche die Unterschlüssel einzeln.";
        return null;
    }

    public static string? KeyNameError(string name)
        => name.Length == 0 ? "Bitte einen Namen eingeben." : name.Length > 255 ? "Der Name ist länger als 255 Zeichen." : name.Contains('\\') || name.Any(char.IsControl) ? "Im Namen darf kein \\ stehen." : null;

    /// <summary>Grund in Worten. Ohne Text käme bei verweigertem Zugriff nur ein englischer Satz an.</summary>
    internal static string Reason(Exception ex) => ex switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => "Windows verweigert den Zugriff, auch für SYSTEM. Der Schlüssel gehört meist TrustedInstaller oder einem Schutzprogramm.",
        _ => ex.Message,
    };

    private static ArgumentException NotFound() => new("Schlüssel nicht gefunden.");

    public static AgentActionResult List(string path, string? user = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            var top = new RegistryKeyDto("", Hives.Select(h => h.Name).ToList(), [], UserHives.List());
            return new AgentActionResult(true, "Computer", JsonSerializer.Serialize(top, EventLogActions.Json));
        }
        return With(path, user, writable: false, (key, normalized) => Read(key, normalized, user));
    }

    private static AgentActionResult Read(RegistryKey key, string normalized, string? user)
    {
        var subKeys = key.GetSubKeyNames().Where(n => normalized != "HKEY_USERS" || !UserHives.IsMount(n)).Order(StringComparer.OrdinalIgnoreCase).Take(MaxEntries).ToList();
        // Software\Classes ist bei nicht angemeldeten Benutzern eine eigene Datei und fehlt deshalb in der Liste.
        if (!string.IsNullOrEmpty(user) && normalized.Equals(@"HKEY_CURRENT_USER\Software", StringComparison.OrdinalIgnoreCase) && !subKeys.Contains("Classes", StringComparer.OrdinalIgnoreCase)) subKeys.Insert(0, "Classes");
        var values = new List<RegistryValueDto>();
        var size = subKeys.Sum(k => k.Length + 4);
        var names = key.GetValueNames();
        // Standardwert immer zuerst, wie in regedit.
        foreach (var name in names.OrderBy(n => n.Length == 0 ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (values.Count >= MaxEntries || size > Budget) break;
            var dto = Describe(key, name);
            values.Add(dto);
            size += dto.Name.Length + dto.Display.Length + dto.Data.Length + 40;
        }
        if (!names.Contains("")) values.Insert(0, new RegistryValueDto("", "REG_SZ", "(Wert nicht festgelegt)", ""));
        var result = new RegistryKeyDto(normalized, subKeys, values, normalized == "HKEY_USERS" ? UserHives.List() : null);
        return new AgentActionResult(true, normalized, JsonSerializer.Serialize(result, EventLogActions.Json));
    }

    public static RegistryValueDto Describe(RegistryKey key, string name)
    {
        var kind = key.GetValueKind(name);
        var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var type = TypeName(kind);
        string display, data;
        switch (raw)
        {
            case int i:
                var u = unchecked((uint)i);
                data = u.ToString(CultureInfo.InvariantCulture);
                display = $"0x{u:x8} ({u})";
                break;
            case long l:
                var ul = unchecked((ulong)l);
                data = ul.ToString(CultureInfo.InvariantCulture);
                display = $"0x{ul:x16} ({ul})";
                break;
            case byte[] bytes:
                data = Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 64 * 1024)));
                display = bytes.Length == 0 ? "(Binärwert der Länge Null)"
                    : string.Join(' ', bytes.Take(64).Select(b => b.ToString("x2"))) + (bytes.Length > 64 ? $" … ({bytes.Length} Bytes)" : "");
                break;
            case string[] lines:
                data = string.Join('\n', lines);
                display = string.Join(' ', lines);
                break;
            case null:
                data = ""; display = "";
                break;
            default:
                data = raw.ToString() ?? "";
                display = data;
                break;
        }
        if (display.Length > MaxDisplay) display = display[..MaxDisplay] + " …";
        if (data.Length > 64 * 1024) data = data[..(64 * 1024)];
        return new RegistryValueDto(name, type, display, data);
    }

    public static string TypeName(RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.String => "REG_SZ",
        RegistryValueKind.ExpandString => "REG_EXPAND_SZ",
        RegistryValueKind.DWord => "REG_DWORD",
        RegistryValueKind.QWord => "REG_QWORD",
        RegistryValueKind.MultiString => "REG_MULTI_SZ",
        RegistryValueKind.Binary => "REG_BINARY",
        RegistryValueKind.None => "REG_NONE",
        _ => "REG_UNKNOWN",
    };

    /// <summary>Text aus dem Browser in den passenden Registrierungswert umwandeln.</summary>
    public static (object Value, RegistryValueKind Kind) Parse(string type, string data) => type switch
    {
        "REG_SZ" => (data, RegistryValueKind.String),
        "REG_EXPAND_SZ" => (data, RegistryValueKind.ExpandString),
        "REG_MULTI_SZ" => (data.Replace("\r\n", "\n").Split('\n'), RegistryValueKind.MultiString),
        "REG_DWORD" => (unchecked((int)ParseUnsigned(data, uint.MaxValue)), RegistryValueKind.DWord),
        "REG_QWORD" => (unchecked((long)ParseUnsigned(data, ulong.MaxValue)), RegistryValueKind.QWord),
        "REG_BINARY" => (Convert.FromHexString(new string(data.Where(Uri.IsHexDigit).ToArray())), RegistryValueKind.Binary),
        _ => throw new ArgumentException("Unbekannter Typ."),
    };

    private static ulong ParseUnsigned(string text, ulong max)
    {
        text = text.Trim();
        var ok = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out v);
        if (!ok || v > max) throw new ArgumentException($"Ungültige Zahl „{text}“.");
        return v;
    }

    public static AgentActionResult Set(IReadOnlyDictionary<string, string> args)
    {
        var name = args.GetValueOrDefault("name") ?? "";
        var (value, kind) = Parse(args.GetValueOrDefault("type") ?? "REG_SZ", args.GetValueOrDefault("data") ?? "");
        return With(args.GetValueOrDefault("path") ?? "", args.GetValueOrDefault("user"), writable: true, (key, normalized) =>
        {
            // „new“ schickt der Dialog für einen neuen Wert: Dann darf er keinen vorhandenen überschreiben.
            if (args.ContainsKey("new") && key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return new AgentActionResult(false, $"Einen Wert „{(name.Length == 0 ? "(Standard)" : name)}“ gibt es hier schon.");
            key.SetValue(name, value, kind);
            return new AgentActionResult(true, $"{(name.Length == 0 ? "(Standard)" : name)} in {normalized} gespeichert.");
        });
    }

    public static AgentActionResult Delete(IReadOnlyDictionary<string, string> args)
    {
        var path = args.GetValueOrDefault("path") ?? "";
        var user = args.GetValueOrDefault("user");
        if (args.TryGetValue("name", out var name))
            return With(path, user, writable: true, (key, normalized) =>
            {
                key.DeleteValue(name, throwOnMissingValue: true);
                return new AgentActionResult(true, $"Wert {(name.Length == 0 ? "(Standard)" : name)} in {normalized} gelöscht.");
            });
        if (Fixed(path, user) is { } no) return new AgentActionResult(false, no);
        var split = Split(path)!.Value;
        var parentPath = split.SubPath.Contains('\\') ? split.SubPath[..split.SubPath.LastIndexOf('\\')] : "";
        var leaf = split.SubPath[(split.SubPath.LastIndexOf('\\') + 1)..];
        return With(parentPath.Length == 0 ? split.HiveName : $"{split.HiveName}\\{parentPath}", user, writable: true, (parent, _) =>
        {
            parent.DeleteSubKeyTree(leaf, throwOnMissingSubKey: true);
            return new AgentActionResult(true, $"Schlüssel {split.HiveName}\\{split.SubPath} gelöscht.");
        });
    }

    public static AgentActionResult CreateKey(IReadOnlyDictionary<string, string> args)
    {
        var name = (args.GetValueOrDefault("name") ?? "").Trim();
        if (KeyNameError(name) is { } wrong) return new AgentActionResult(false, wrong);
        return With(args.GetValueOrDefault("path") ?? "", args.GetValueOrDefault("user"), writable: true, (key, normalized) =>
        {
            if (key.GetSubKeyNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return new AgentActionResult(false, $"Einen Schlüssel „{name}“ gibt es hier schon.");
            using var created = key.CreateSubKey(name, writable: false);
            return new AgentActionResult(true, $"Schlüssel {normalized}\\{name} angelegt.");
        });
    }
}
