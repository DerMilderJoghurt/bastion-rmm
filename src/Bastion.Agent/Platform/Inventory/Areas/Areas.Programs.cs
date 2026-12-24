using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

internal static partial class Areas
{
    // ---- Browser-Erweiterungen ----
    private static IEnumerable<(string Browser, string Folder)> Chromium(string home)
        => OperatingSystem.IsWindows() ? [("Chrome", Path.Combine(home, "AppData", "Local", "Google", "Chrome", "User Data")), ("Edge", Path.Combine(home, "AppData", "Local", "Microsoft", "Edge", "User Data")), ("Brave", Path.Combine(home, "AppData", "Local", "BraveSoftware", "Brave-Browser", "User Data"))]
            : OperatingSystem.IsMacOS() ? [("Chrome", Path.Combine(home, "Library", "Application Support", "Google", "Chrome")), ("Edge", Path.Combine(home, "Library", "Application Support", "Microsoft Edge")), ("Brave", Path.Combine(home, "Library", "Application Support", "BraveSoftware", "Brave-Browser"))]
            : [("Chrome", Path.Combine(home, ".config", "google-chrome")), ("Chromium", Path.Combine(home, ".config", "chromium")), ("Edge", Path.Combine(home, ".config", "microsoft-edge")), ("Brave", Path.Combine(home, ".config", "BraveSoftware", "Brave-Browser"))];

    private static string Firefox(string home)
        => OperatingSystem.IsWindows() ? Path.Combine(home, "AppData", "Roaming", "Mozilla", "Firefox", "Profiles") : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Application Support", "Firefox", "Profiles") : Path.Combine(home, ".mozilla", "firefox");

    private static List<AreaRow> Extensions()
    {
        var rows = new List<AreaRow>();
        foreach (var p in People())
        {
            foreach (var (browser, folder) in Chromium(p.Home))
                foreach (var profile in Dirs(folder).Where(d => File.Exists(Path.Combine(d, "Preferences")))) rows.AddRange(ChromiumExtensions(profile, browser, p.Name));
            foreach (var profile in Dirs(Firefox(p.Home))) rows.AddRange(FirefoxExtensions(profile, p.Name));
        }
        return rows.OrderBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Text("account"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Welche Erweiterungen es gibt und ob sie an sind, steht in „Secure Preferences“ (Windows, Mac) oder „Preferences“.</summary>
    internal static List<AreaRow> ChromiumExtensions(string profile, string browser, string account)
    {
        var name = Str(At(Json(Path.Combine(profile, "Preferences")), "profile", "name"));
        var known = new Dictionary<string, JsonElement>();
        foreach (var file in new[] { "Preferences", "Secure Preferences" })
            if (At(Json(Path.Combine(profile, file)), "extensions", "settings") is { ValueKind: JsonValueKind.Object } settings)
                foreach (var e in settings.EnumerateObject()) known[e.Name] = e.Value.Clone();
        var rows = new List<AreaRow>();
        foreach (var (id, e) in known)
        {
            // 5 = gehört fest zum Browser, 10 = ebenso.
            var location = At(e, "location") is { ValueKind: JsonValueKind.Number } l ? l.GetInt32() : 0;
            if (location is 5 or 10) continue;
            var folder = Str(At(e, "path")) is { Length: > 0 } path ? Path.IsPathFullyQualified(path) ? path : Path.Combine(profile, "Extensions", path) : null;
            var manifest = (folder is null ? null : Json(Path.Combine(folder, "manifest.json"))) ?? At(e, "manifest");
            if (manifest is null) continue;
            // Designs sind keine Programme.
            if (At(manifest, "theme") is not null) continue;
            var off = At(e, "disable_reasons") switch { { ValueKind: JsonValueKind.Number } n => n.GetInt64() != 0, { ValueKind: JsonValueKind.Array } a => a.GetArrayLength() > 0, _ => At(e, "state") is { ValueKind: JsonValueKind.Number } s && s.GetInt32() == 0 };
            var rights = new List<string>();
            foreach (var key in new[] { "permissions", "host_permissions" })
                if (At(manifest, key) is { ValueKind: JsonValueKind.Array } list) rights.AddRange(list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
            var origin = location switch { 4 => "Entwicklermodus, von Hand geladen", 7 or 9 or 12 => "Richtlinie", 2 or 3 or 6 or 11 => "Von einem Programm mitgebracht", _ => At(e, "from_webstore") is { ValueKind: JsonValueKind.False } ? "Nicht aus dem Store" : "Store" };
            var risky = location == 4 || origin == "Nicht aus dem Store";
            rows.Add(new(("title", Localized(Str(At(manifest, "name")), folder, manifest) ?? id), ("browser", browser), ("version", Str(At(manifest, "version"))), ("account", account), ("state", off ? "Aus" : risky ? "An, nicht aus dem Store" : "An"),
                ("tone", off ? null : risky ? "warn" : "ok"), ("origin", origin), ("profile", name ?? Path.GetFileName(profile)), ("ident", id), ("rights", string.Join('\n', rights.Take(60))), ("about", Localized(Str(At(manifest, "description")), folder, manifest))));
        }
        return rows;
    }

    /// <summary>„__MSG_appName__“ steht in _locales, bevorzugt auf Deutsch.</summary>
    private static string? Localized(string? text, string? folder, JsonElement? manifest)
    {
        if (text is null || !text.StartsWith("__MSG_", StringComparison.Ordinal) || folder is null) return text;
        var key = text[6..].TrimEnd('_');
        foreach (var lang in new[] { "de", Str(At(manifest, "default_locale")) ?? "en", "en", "en_US" })
            if (Json(Path.Combine(folder, "_locales", lang, "messages.json")) is { } all)
                foreach (var m in all.EnumerateObject()) if (m.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && Str(At(m.Value, "message")) is { Length: > 0 } found) return found;
        return null;
    }

    internal static List<AreaRow> FirefoxExtensions(string profile, string account)
    {
        var rows = new List<AreaRow>();
        if (At(Json(Path.Combine(profile, "extensions.json")), "addons") is not { ValueKind: JsonValueKind.Array } addons) return rows;
        foreach (var a in addons.EnumerateArray())
        {
            // Was Firefox selbst mitbringt, liegt in app-builtin oder app-system-defaults.
            var where = Str(At(a, "location")) ?? "";
            if (Str(At(a, "type")) != "extension" || where.StartsWith("app-builtin", StringComparison.Ordinal) || where.StartsWith("app-system", StringComparison.Ordinal)) continue;
            var on = At(a, "active") is { ValueKind: JsonValueKind.True };
            var signed = At(a, "signedState") is { ValueKind: JsonValueKind.Number } s && s.GetInt32() > 0;
            var rights = At(a, "userPermissions", "permissions") is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Select(x => x.ToString()) : [];
            var origins = At(a, "userPermissions", "origins") is { ValueKind: JsonValueKind.Array } hosts ? hosts.EnumerateArray().Select(x => x.ToString()) : [];
            rows.Add(new(("title", Str(At(a, "defaultLocale", "name")) ?? Str(At(a, "id"))), ("browser", "Firefox"), ("version", Str(At(a, "version"))), ("account", account), ("state", !on ? "Aus" : signed ? "An" : "An, ohne Signatur"), ("tone", !on ? null : signed ? "ok" : "warn"),
                ("origin", Str(At(a, "installTelemetryInfo", "source")) switch { "enterprise-policy" => "Richtlinie", "about:debugging" => "Entwicklermodus, von Hand geladen", _ => Str(At(a, "sourceURI"))?.Contains("addons.mozilla.org", StringComparison.Ordinal) == true ? "Store" : signed ? "Datei" : "Nicht aus dem Store" }),
                ("profile", Path.GetFileName(profile)), ("ident", Str(At(a, "id"))), ("rights", string.Join('\n', rights.Concat(origins).Take(60))), ("about", Str(At(a, "defaultLocale", "description")))));
        }
        return rows;
    }

    // ---- Andere Fernwartung ----
    /// <param name="Names">So heißt es in der Programmliste.</param>
    /// <param name="Processes">So heißen seine Prozesse, ohne .exe.</param>
    internal sealed record Tool(string Name, string[] Names, string[] Processes);
    internal static readonly Tool[] KnownTools =
    [
        new("TeamViewer", ["TeamViewer"], ["TeamViewer", "TeamViewer_Service", "teamviewerd", "TeamViewer_Host"]), new("AnyDesk", ["AnyDesk"], ["AnyDesk", "anydesk"]), new("RustDesk", ["RustDesk"], ["rustdesk"]),
        new("ScreenConnect", ["ScreenConnect", "ConnectWise Control"], ["ScreenConnect.ClientService", "ScreenConnect.WindowsClient"]), new("Splashtop", ["Splashtop"], ["SRManager", "SRService", "SRServer", "SplashtopStreamer"]),
        new("LogMeIn", ["LogMeIn"], ["LogMeIn", "LMIGuardianSvc"]), new("GoTo", ["GoToAssist", "GoToMyPC", "GoTo Resolve", "GoTo Opener"], ["g2comm", "g2svc", "GoToAssist", "GoToResolveUnattendedUpdater", "GoToResolveService"]),
        new("Chrome Remote Desktop", ["Chrome Remote Desktop"], ["remoting_host", "remote_assistance_host"]), new("VNC", ["UltraVNC", "TightVNC", "RealVNC", "TigerVNC", "VNC Server", "VNC Connect"], ["winvnc", "tvnserver", "vncserver", "x11vnc", "Xvnc", "vncserver-x11-core"]),
        new("Supremo", ["Supremo"], ["Supremo", "SupremoService"]), new("Radmin", ["Radmin"], ["rserver3", "Radmin"]), new("DWService", ["DWAgent", "DWService"], ["dwagsvc", "dwagent"]), new("MeshCentral", ["Mesh Agent", "MeshAgent", "MeshCentral"], ["MeshAgent", "meshagent"]),
        new("NoMachine", ["NoMachine"], ["nxserver", "nxd", "nxservice64"]), new("Parsec", ["Parsec"], ["parsecd", "pservice"]), new("Zoho Assist", ["Zoho Assist", "ZohoMeeting"], ["ZohoURS", "ZohoURSService", "ZA_Connect"]), new("ISL Online", ["ISL Light", "ISL AlwaysOn"], ["ISLLight", "ISLAlwaysOn"]),
        new("BeyondTrust", ["BeyondTrust Remote Support", "Bomgar", "BeyondTrust Jump"], ["bomgar-scc", "bomgar-pac"]), new("Remote Utilities", ["Remote Utilities"], ["rutserv", "rfusclient"]), new("Ammyy Admin", ["Ammyy"], ["AA_v3", "AMMYY_Admin"]), new("pcvisit", ["pcvisit"], ["pcvisit_service_client", "pcvisit"]),
        new("FastViewer", ["FastViewer", "FastMaster"], ["FastViewer", "FastClient", "FastMaster"]), new("SimpleHelp", ["SimpleHelp", "Remote Access Service (JWrapper)"], ["SimpleService", "Remote Access"]), new("HopToDesk", ["HopToDesk"], ["hoptodesk"]), new("Getscreen.me", ["Getscreen"], ["getscreen"]),
        new("Dameware", ["DameWare", "SolarWinds Take Control"], ["DWRCS", "BASupSrvc", "BASupSrvcCnfg"]), new("NetSupport", ["NetSupport"], ["client32"]), new("NinjaOne", ["NinjaRMMAgent", "NinjaOne"], ["NinjaRMMAgent", "ncstreamer"]), new("Atera", ["AteraAgent"], ["AteraAgent"]),
        new("Action1", ["Action1"], ["action1_agent"]), new("Kaseya", ["Kaseya"], ["AgentMon", "KaseyaRemoteControlHost"]), new("N-able", ["N-able", "N-central", "Windows Agent (N-able)"], ["winagent", "BASEClient"]), new("Datto RMM", ["Datto RMM", "CentraStage"], ["CagService", "AEMAgent", "gui"]),
        new("Syncro", ["Syncro"], ["Syncro.Service.Runner", "SyncroLive.Agent.Runner"]), new("Pulseway", ["Pulseway"], ["PCMonitorSrv", "pulsewayd"]), new("Tactical RMM", ["Tactical RMM"], ["tacticalrmm"]), new("NetLock RMM", ["NetLock RMM"], ["NetLock_RMM_Agent_Comm", "NetLock_RMM_Agent_Remote"]),
        new("Remotix", ["Remotix", "Acronis Cyber Protect Connect"], ["RemotixAgent", "Acronis Cyber Protect Connect Agent"]), new("Quick Assist", [], ["quickassist"]),
    ];

    private static List<AreaRow> RemoteTools()
    {
        var installed = (SoftwareActions.Collect() ?? []).Select(s => (s.Name, s.Version)).ToList();
        var running = System.Diagnostics.Process.GetProcesses().Select(p => { using (p) { try { return p.ProcessName; } catch (InvalidOperationException) { return ""; } } }).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Tools(installed, running).Select(r => r.Put("ident", ToolId(r.Text("title")))).ToList();
    }

    internal static List<AreaRow> Tools(IReadOnlyList<(string Name, string? Version)> installed, IReadOnlySet<string> running)
    {
        var rows = new List<AreaRow>();
        foreach (var t in KnownTools)
        {
            var entries = installed.Where(s => t.Names.Any(n => s.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase)) && !s.Name.Contains("Viewer", StringComparison.OrdinalIgnoreCase) | t.Name is "TeamViewer" or "FastViewer").ToList();
            // „gui“ allein kann vieles sein, deshalb zählt es nur zusammen mit dem Eintrag.
            var found = t.Processes.Where(p => running.Contains(p) && (entries.Count > 0 || p.Length > 3)).ToList();
            if (entries.Count == 0 && found.Count == 0) continue;
            rows.Add(new(("title", t.Name), ("state", found.Count > 0 ? entries.Count > 0 ? "Läuft" : "Läuft ohne Installation" : "Installiert"), ("tone", found.Count > 0 ? "warn" : "info"), ("version", entries.FirstOrDefault().Version),
                ("found", string.Join('\n', entries.Select(e => $"Programm: {e.Name}").Concat(found.Select(f => $"Prozess: {f}"))))));
        }
        return rows;
    }

    /// <summary>Nummer, unter der das Gerät im anderen Programm steht. Kein Kennwort.</summary>
    private static string? ToolId(string tool)
    {
        if (tool == "TeamViewer" && OperatingSystem.IsWindows())
            foreach (var path in new[] { @"SOFTWARE\TeamViewer", @"SOFTWARE\WOW6432Node\TeamViewer" })
                using (var key = Registry.LocalMachine.OpenSubKey(path)) if (key?.GetValue("ClientID") is int id) return ((uint)id).ToString();
        if (tool == "AnyDesk")
            foreach (var file in new[] { @"C:\ProgramData\AnyDesk\system.conf", "/etc/anydesk/system.conf" })
                if (Regex.Match(Read(file), @"^ad\.anynet\.id=(\d+)", RegexOptions.Multiline) is { Success: true } m) return m.Groups[1].Value;
        return null;
    }

    // ---- Store-Apps ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? StoreApps()
    {
        // Windows Server ohne Store-Unterbau kennt den Befehl nicht.
        return Script("""
            if (-not (Get-Command Get-AppxPackage -ErrorAction SilentlyContinue)) { 'null'; exit 0 }
            Get-AppxPackage -AllUsers | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage -and $_.SignatureKind -ne 'System' -and $_.Name -notlike 'Microsoft.VCLibs*' -and $_.Name -notlike 'Microsoft.UI.Xaml*' } |
              Group-Object Name | ForEach-Object {
                $p = $_.Group | Sort-Object { [version]$_.Version } | Select-Object -Last 1
                $title = $null; $maker = $null
                try { $m = Get-AppxPackageManifest $p.PackageFullName -ErrorAction Stop; $title = [string]$m.Package.Properties.DisplayName; $maker = [string]$m.Package.Properties.PublisherDisplayName } catch { }
                if (-not $title -or $title -like 'ms-resource:*') { $title = $p.Name }
                if (-not $maker -or $maker -like 'ms-resource:*') { $maker = ($p.Publisher -replace '^CN=([^,]+).*$', '$1') }
                $who = @($_.Group | ForEach-Object { $_.PackageUserInformation } | Where-Object { "$($_.InstallState)" -like 'Installed*' } | ForEach-Object { $u = "$($_.UserSecurityId.Username)"; if ($u) { $u } } | Sort-Object -Unique)
                $source = switch ("$($p.SignatureKind)") { 'Store' { 'Microsoft Store' } 'Enterprise' { 'Eigene Verteilung' } 'Developer' { 'Entwicklermodus' } default { 'Ohne Signatur' } }
                add @{ title = $title; maker = $maker; version = "$($p.Version)"; source = $source; accounts = $who; ident = $p.PackageFamilyName }
              }
            """, 120).OrderBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Office ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Office()
    {
        using var config = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Office\ClickToRun\Configuration");
        var products = (config?.Text("ProductReleaseIds") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var rows = new List<AreaRow>();
        // Mengenlizenzen und Schlüssel aus dem Handel: dieselbe Lizenzverwaltung wie bei Windows.
        foreach (var x in WindowsSystem.Licenses("0ff1ce15-a989-479d-af46-f275c6370663"))
        {
            // Zu Microsoft 365 gehört ein Platzhalter mit eigenem Schlüssel, der nichts über die Aktivierung sagt.
            if (x.Name.Contains("O365", StringComparison.OrdinalIgnoreCase) && x.Status != 1) continue;
            rows.Add(new(("title", OfficeName(x.Name)), ("state", LicenseState(x.Status)), ("tone", x.Status == 1 ? "ok" : x.Status == 0 ? "bad" : "warn"), ("kind", x.Channel), ("account", "Dieses Gerät"), ("key", x.Key), ("until", x.Status is 2 or 3 or 4 or 6 && x.GraceMinutes > 0 ? DateTimeOffset.UtcNow.AddMinutes(x.GraceMinutes) : null)));
        }
        // Microsoft 365: Das Konto steht beim Benutzer.
        rows.AddRange(PerUser("Office-Lizenz", @"Software\Microsoft\Office\16.0\Common", (p, key) =>
        {
            var list = new List<AreaRow>();
            using var next = key.OpenSubKey(@"Licensing\LicensingNext");
            using var identities = key.OpenSubKey(@"Identity\Identities");
            var mails = (identities?.GetSubKeyNames() ?? []).Select(n => { using var i = identities!.OpenSubKey(n); return i?.Text("EmailAddress") is { Length: > 0 } mail && mail.Contains('@') ? mail : null; }).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var name in next?.GetValueNames() ?? [])
            {
                if (next!.GetValue(name) is not int state || !name.Contains("retail", StringComparison.OrdinalIgnoreCase)) continue;
                var mail = config?.Text($"{products.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name}.EmailAddress");
                list.Add(new(("title", OfficeName(name)), ("state", state == 2 ? "Aktiviert" : state == 3 ? "Aktiviert (gemeinsam genutzter PC)" : "Nicht aktiviert"), ("tone", state is 2 or 3 ? "ok" : "warn"), ("mail", mails.Count > 0 ? string.Join(", ", mails) : mail), ("kind", "Abo mit Konto"), ("account", p.Name)));
            }
            return list;
        }));
        if (rows.Count == 0) rows.AddRange(products.Select(x => new AreaRow(("title", OfficeName(x)), ("state", "Noch nicht aktiviert"), ("tone", "warn"), ("mail", config!.Text($"{x}.EmailAddress")), ("account", "Dieses Gerät"))));
        return rows.Count == 0 && products.Length == 0 ? null : rows;
    }

    internal static string LicenseState(int status) => status switch { 0 => "Nicht lizenziert", 1 => "Aktiviert", 2 or 3 => "Testzeitraum", 4 => "Nicht echt, Kulanzzeit", 5 => "Nicht aktiviert", 6 => "Verlängerte Kulanzzeit", _ => "Unbekannt" };

    internal static string OfficeName(string id)
    {
        var name = Regex.Replace(id, @"^Office \d+, |Office\d+|(Volume|Retail|_KMS_Client|_MAK|_Subscription|_Grace|_Trial|_SubTrial|VL|R_)?\d*( edition)?$", "", RegexOptions.IgnoreCase).Trim(' ', '_', ',');
        return name.ToLowerInvariant() switch
        {
            "o365proplus" or "o365proplusretail" => "Microsoft 365 Apps for Enterprise", "o365business" or "o365businessretail" => "Microsoft 365 Apps for Business", "o365homeprem" or "o365homepremretail" => "Microsoft 365 Family oder Single",
            "projectpro" or "projectproretail" => "Project Professional", "projectstd" => "Project Standard", "visiopro" or "visioproretail" => "Visio Professional", "visiostd" => "Visio Standard",
            _ => Regex.Match(id, @"^(?:Office \d+, )?Office(\d\d)?(ProPlus|Standard|HomeBusiness|HomeStudent)(\d{4})?", RegexOptions.IgnoreCase) is { Success: true } m ? $"Office {Regex.Replace(m.Groups[2].Value, "(?<=[a-z])(?=[A-Z])", " ")} {(m.Groups[3].Success ? m.Groups[3].Value : "")}".Trim() : id,
        };
    }

    // ---- Standardprogramme ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> Defaults() => PerUser("Standardprogramme", @"Software\Microsoft\Windows", (p, key) =>
    {
        var list = new List<AreaRow>();
        foreach (var (type, title, _) in Bastion.Shared.Contracts.DefaultApps.Types)
        {
            using var choice = key.OpenSubKey(type[0] == '.' ? $@"CurrentVersion\Explorer\FileExts\{type}\UserChoice" : $@"Shell\Associations\UrlAssociations\{type}\UserChoice");
            if (choice?.Text("ProgId") is { Length: > 0 } prog) list.Add(new(("title", title), ("program", ProgramOf(prog)), ("account", p.Name), ("ident", prog), ("sid", p.Id)));
        }
        return list;
    }).ToList();

    [SupportedOSPlatform("windows")]
    private static string ProgramOf(string prog)
    {
        var known = prog switch
        {
            "ChromeHTML" or "ChromePDF" => "Google Chrome", "MSEdgeHTM" or "MSEdgePDF" or "MSEdgeMHT" => "Microsoft Edge", "BraveHTML" => "Brave", "txtfile" => "Editor", "CompressedFolder" => "Explorer",
            _ when prog.StartsWith("FirefoxURL", StringComparison.Ordinal) || prog.StartsWith("FirefoxHTML", StringComparison.Ordinal) || prog.StartsWith("FirefoxPDF", StringComparison.Ordinal) => "Mozilla Firefox",
            _ when prog.StartsWith("Acrobat.Document", StringComparison.Ordinal) || prog.StartsWith("AcroExch.Document", StringComparison.Ordinal) => "Adobe Acrobat",
            _ when prog.StartsWith("Outlook.", StringComparison.Ordinal) => "Microsoft Outlook", _ when prog.StartsWith("Word.", StringComparison.Ordinal) => "Microsoft Word", _ when prog.StartsWith("Excel.", StringComparison.Ordinal) => "Microsoft Excel", _ => null,
        };
        if (known is not null) return known;
        using var app = Registry.ClassesRoot.OpenSubKey($@"{prog}\Application");
        if (app?.Text("ApplicationName") is { Length: > 0 } name && name[0] != '@') return name;
        using var command = Registry.ClassesRoot.OpenSubKey($@"{prog}\shell\open\command");
        if (command?.Text("") is { Length: > 0 } line && Regex.Match(line, "^\"?([^\"]+?\\.exe)", RegexOptions.IgnoreCase) is { Success: true } m)
        {
            var file = Environment.ExpandEnvironmentVariables(m.Groups[1].Value);
            try { if (System.Diagnostics.FileVersionInfo.GetVersionInfo(file).FileDescription is { Length: > 0 } text) return text.Trim(); } catch (IOException) { }
            return Path.GetFileName(file);
        }
        if (prog.StartsWith("Applications\\", StringComparison.OrdinalIgnoreCase)) return prog[13..];
        return prog.StartsWith("AppX", StringComparison.Ordinal) ? "Store-App" : prog;
    }

    // ---- Container ----
    private static List<AreaRow>? Containers()
    {
        if (DockerActions.Socket() is not { } socket) return null;
        using var http = DockerActions.Client(socket, TimeSpan.FromSeconds(40));
        var images = new Dictionary<string, DateTimeOffset?>();
        var rows = new List<AreaRow>();
        foreach (var c in http.GetFromJsonAsync<JsonElement>("containers/json?all=1").GetAwaiter().GetResult().EnumerateArray())
        {
            var id = Str(At(c, "Id")) ?? "";
            JsonElement? more;
            try { more = http.GetFromJsonAsync<JsonElement>($"containers/{id}/json").GetAwaiter().GetResult(); } catch (HttpRequestException) { more = null; }
            var image = Str(At(c, "ImageID")) ?? "";
            if (!images.TryGetValue(image, out var built))
            {
                try { built = DateTimeOffset.TryParse(Str(At(http.GetFromJsonAsync<JsonElement>($"images/{image}/json").GetAwaiter().GetResult(), "Created")), out var d) ? d : null; } catch (HttpRequestException) { }
                images[image] = built;
            }
            rows.Add(Container(c, more, built));
        }
        return rows.OrderBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static AreaRow Container(JsonElement c, JsonElement? more, DateTimeOffset? built)
    {
        var state = Str(At(c, "State")) ?? "";
        var policy = Str(At(more, "HostConfig", "RestartPolicy", "Name"));
        var ports = At(c, "Ports") is { ValueKind: JsonValueKind.Array } p ? DockerActions.FormatPorts(p.Deserialize<DockerActions.Port[]>(JsonSerializerOptions.Web)) : [];
        var bad = Str(At(more, "State", "Health", "Status")) == "unhealthy";
        return new(("title", (At(c, "Names") is { ValueKind: JsonValueKind.Array } n && n.GetArrayLength() > 0 ? n[0].GetString() : Str(At(c, "Id")))?.TrimStart('/')),
            ("state", bad ? "Läuft, meldet Fehler" : state switch { "running" => "Läuft", "exited" => "Beendet", "paused" => "Angehalten", "restarting" => "Startet immer neu", "created" => "Noch nie gestartet", "dead" => "Defekt", _ => state }),
            ("tone", bad || state is "restarting" or "dead" ? "bad" : state == "running" ? "ok" : state == "paused" ? "warn" : null), ("image", Str(At(c, "Image"))), ("created", At(c, "Created") is { ValueKind: JsonValueKind.Number } t ? DateTimeOffset.FromUnixTimeSeconds(t.GetInt64()) : null), ("imageDate", built),
            ("ports", string.Join('\n', ports)), ("autostart", policy switch { "always" => "Ja, immer", "unless-stopped" => "Ja, außer er war gestoppt", "on-failure" => "Nur nach einem Fehler", null => null, _ => "Nein" }), ("ident", Str(At(c, "Id")) is { Length: > 12 } id ? id[..12] : null));
    }
}
