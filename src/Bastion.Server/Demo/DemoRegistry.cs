using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Eine kleine Registrierung mit den Schlüsseln, die man kennt. Änderungen werden bestätigt, aber nicht gespeichert.</summary>
internal static class DemoRegistry
{
    private const string Machine = "HKEY_LOCAL_MACHINE", User = "HKEY_CURRENT_USER";
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Current = Machine + @"\SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    private static Dictionary<string, RegistryValueDto[]> Keys(DemoMachine m)
    {
        static RegistryValueDto Text(string name, string value) => new(name, "REG_SZ", value, value);
        static RegistryValueDto Number(string name, int value) => new(name, "REG_DWORD", $"0x{value:x8} ({value})", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var keys = new Dictionary<string, RegistryValueDto[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Machine + @"\HARDWARE\DESCRIPTION\System\BIOS"] = [Text("SystemManufacturer", m.Maker), Text("SystemProductName", m.Model), Text("BIOSVersion", "1.21.1")],
            [Machine + @"\SAM"] = [], [Machine + @"\SECURITY"] = [],
            [Current] = [Text("ProductName", "Windows"), Text("RegisteredOrganization", DemoData.Places[m.Site].Customer), Text("SystemRoot", @"C:\WINDOWS"), Number("InstallDate", 1_735_689_600)],
            [Current + @"\Winlogon"] = [Text("Shell", "explorer.exe"), Text("Userinit", @"C:\WINDOWS\system32\userinit.exe,"), Number("AutoRestartShell", 1)],
            [Machine + @"\" + Run] = [new("SecurityHealth", "REG_EXPAND_SZ", @"%windir%\system32\SecurityHealthSystray.exe", @"%windir%\system32\SecurityHealthSystray.exe"), Text("BeispielUpdate", "\"C:\\Program Files\\Beispiel\\Update.exe\" /start")],
            [Machine + @"\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate"] = [Number("ElevateNonAdmins", 0)], [Machine + @"\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU"] = [Number("NoAutoUpdate", 0), Number("AUOptions", 4)],
            [Machine + @"\SOFTWARE\Beispiel Software\Warenwirtschaft"] = [Text("Server", "han-srv-01"), Text("Version", "26.4.1"), Number("Port", 1433), new("Module", "REG_MULTI_SZ", "Einkauf Verkauf Lager", "Einkauf\nVerkauf\nLager")],
            [Machine + @"\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName"] = [Text("ComputerName", m.Name)], [Machine + @"\SYSTEM\CurrentControlSet\Control\Terminal Server"] = [Number("fDenyTSConnections", m.IsServer ? 0 : 1)],
            [Machine + @"\SYSTEM\CurrentControlSet\Services\Spooler"] = [Text("DisplayName", "@%systemroot%\\system32\\spoolsv.exe,-1"), Number("Start", 2), Number("Type", 272)], [Machine + @"\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters"] = [Text("Domain", m.Joined ? DemoData.DomainOf(m.Site) : ""), Text("Hostname", m.Name)],
            [User + @"\Control Panel\Desktop"] = [Text("WallPaper", @"C:\WINDOWS\web\wallpaper\Windows\img0.jpg"), Text("ScreenSaveActive", "1")], [User + @"\Environment"] = [new("TEMP", "REG_EXPAND_SZ", @"%USERPROFILE%\AppData\Local\Temp", @"%USERPROFILE%\AppData\Local\Temp")],
            [User + @"\Software\Beispiel Software\Zeiterfassung"] = [Text("Ansicht", "Woche"), Number("Erinnern", 1)], [User + @"\Software\Microsoft\Windows\CurrentVersion\Run"] = [Text("Greenshot", @"C:\Program Files\Greenshot\Greenshot.exe")],
            ["HKEY_CLASSES_ROOT\\.pdf"] = [Text("", "AcroExch.Document")], ["HKEY_CLASSES_ROOT\\.txt"] = [Text("", "txtfile")], ["HKEY_CURRENT_CONFIG\\Software\\Fonts"] = [Number("LogPixels", 96)],
        };
        foreach (var (path, values) in keys.Where(k => k.Key.StartsWith(User, StringComparison.Ordinal)).ToList()) keys["HKEY_USERS\\" + DemoAreas.Sid(m) + path[User.Length..]] = values;
        keys[@"HKEY_USERS\.DEFAULT\Environment"] = [];
        return keys;
    }

    private static List<RegistryUserDto> Users(DemoMachine m) => m.IsServer ? [] : [new(DemoAreas.Sid(m), DemoInventory.UserOf(m), true, true)];

    public static RegistryKeyDto List(DemoMachine m, string path)
    {
        path = path.Trim('\\');
        var keys = Keys(m);
        if (path.Length == 0) return new("", ["HKEY_CLASSES_ROOT", User, Machine, "HKEY_USERS", "HKEY_CURRENT_CONFIG"], [], Users(m));
        var below = keys.Keys.Where(k => k.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)).Select(k => k[(path.Length + 1)..].Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return new(path, below, keys.GetValueOrDefault(path) ?? [], Users(m));
    }

    public static AgentActionResult Tool(DemoMachine m, IReadOnlyDictionary<string, string> args, DateTimeOffset now)
    {
        static AgentActionResult Json<T>(T value) => new(true, "", JsonSerializer.Serialize(value, JsonSerializerOptions.Web));
        var path = args.GetValueOrDefault("path") ?? "";
        switch (args.GetValueOrDefault("op"))
        {
            case "permissions":
                return Json(new RegistryAccessDto(path, "Administratoren", false, [new("SYSTEM", true, "Vollzugriff", "Dieser Schlüssel und Unterschlüssel", true), new("Administratoren", true, "Vollzugriff", "Dieser Schlüssel und Unterschlüssel", true), new("Benutzer", true, "Lesen", "Dieser Schlüssel und Unterschlüssel", true)]));
            case "search" when JsonSerializer.Deserialize<RegistryQuery>(args.GetValueOrDefault("query") ?? "null", JsonSerializerOptions.Web) is { } q:
                bool Fits(string text) => q.Mode == "exact" ? text.Equals(q.Text, StringComparison.OrdinalIgnoreCase) : text.Contains(q.Text.Trim('*'), StringComparison.OrdinalIgnoreCase);
                var hits = new List<RegistryHitDto>();
                foreach (var (key, values) in Keys(m).Where(k => q.Roots.Any(r => k.Key.StartsWith(r, StringComparison.OrdinalIgnoreCase))))
                {
                    var changed = now.AddDays(-key.Length % 40).AddMinutes(-key.Length * 7);
                    if (q.After > changed || q.Before < changed) continue;
                    if (q.Keys && q.Types.Count == 0 && Fits(key.Split('\\')[^1])) hits.Add(new(key, "key", null, null, null, changed));
                    foreach (var v in values.Where(v => q.Types.Count == 0 || q.Types.Contains(v.Type)))
                        if (q.Names && Fits(v.Name) || q.Data && Fits(v.Display)) hits.Add(new(key, q.Names && Fits(v.Name) ? "name" : "data", v.Name, v.Type, v.Display, changed));
                }
                return Json(new RegistryJobDto("demo-search", true, 214_380, 481_226, null, hits.Count, hits));
            case "export":
                var text = "Windows Registry Editor Version 5.00\r\n" + string.Concat(Keys(m).Where(k => k.Key.StartsWith(path, StringComparison.OrdinalIgnoreCase)).Select(k => $"\r\n[{k.Key}]\r\n" + string.Concat(k.Value.Select(v => $"{(v.Name.Length == 0 ? "@" : $"\"{v.Name}\"")}=\"{v.Data.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"\r\n"))));
                return Json(new RegistryJobDto("demo-export", true, 12, 30, null, text.Length, null, text));
            // Suche und Export sind sofort fertig, danach kommt nichts mehr.
            case "state" or "stop": return Json(new RegistryJobDto(args.GetValueOrDefault("id") ?? "", true, 214_380, 481_226, null, 0, []));
            case "rename": return new(true, "Umbenannt (in der Demo nur nachgespielt)");
            default: return new(false, "Das geht in der Demo nicht.");
        }
    }
}
