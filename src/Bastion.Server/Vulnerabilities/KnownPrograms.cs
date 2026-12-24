using System.Text.RegularExpressions;

namespace Bastion.Server.Vulnerabilities;

/// <summary>
/// Übersetzt Programmnamen vom Gerät in die Namen der CVE-Listen. Bekannte Programme sind fest hinterlegt, bei allen übrigen müssen Name und
/// Hersteller zusammenpassen.
/// </summary>
public static partial class KnownPrograms
{
    /// <param name="Products">hersteller:produkt, wie es in den Listen steht.</param>
    /// <param name="NameVersion">Die Version steht zuverlässiger im Namen als im Versionsfeld (z. B. Python 3.12.4 mit 3.12.4150.0).</param>
    private sealed record Rule(Regex Name, string[] Products, bool NameVersion = false);

    private static Rule R(string name, string products, bool nameVersion = false)
        => new(new Regex($"^(?:{name})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled), products.Split(' '), nameVersion);

    // Reihenfolge zählt: das Genauere zuerst.
    private static readonly Rule[] Rules =
    [
        R(@"Mozilla Maintenance|Microsoft Edge (?:Update|WebView2 Runtime.*Installer)|Google Update|Teams Machine-Wide|Microsoft Update Health", ""),
        R(@"Mozilla Firefox.* ESR|Firefox ESR|firefox@esr", "mozilla:firefox_esr mozilla:firefox"),
        R(@"Mozilla Firefox|Firefox$", "mozilla:firefox"),
        R(@"Mozilla Thunderbird.* ESR", "mozilla:thunderbird_esr mozilla:thunderbird"),
        R(@"Mozilla Thunderbird|Thunderbird$", "mozilla:thunderbird"),
        R(@"Google Chrome|google-chrome", "google:chrome"),
        R(@"Microsoft Edge|microsoft-edge", "microsoft:edge_chromium microsoft:microsoft_edge_chromium_based"),
        R(@"Brave", "brave:brave brave:browser"),
        R(@"Opera (?:Stable|\d)|Opera$", "opera:opera_browser"),
        R(@"Vivaldi", "vivaldi:vivaldi"),
        R(@"7-Zip|7-zip|p7zip", "7_zip:7_zip"),
        R(@"WinRAR", "rarlab:winrar win.rar_gmbh:winrar"),
        R(@"PeaZip", "peazip:peazip giorgio_tani:peazip"),
        R(@"WinSCP", "winscp:winscp"),
        R(@"PuTTY", "putty:putty simon_tatham:putty"),
        R(@"FileZilla(?! Server)", "filezilla_project:filezilla_client filezilla_project:filezilla"),
        R(@"FileZilla Server", "filezilla_project:filezilla_server"),
        R(@"Notepad\+\+", "notepad_plus_plus:notepad++ notepad++:notepad++"),
        R(@"VLC media player|VLC$|vlc$", "videolan:vlc_media_player videolan:vlc"),
        R(@"KeePassXC", "keepassxc:keepassxc"),
        R(@"KeePass Password Safe|KeePass$", "keepass:keepass"),
        R(@"Wireshark", "wireshark:wireshark wireshark_foundation:wireshark"),
        R(@"Greenshot", "getgreenshot:greenshot greenshot:greenshot"),
        R(@"GIMP|gimp$", "gimp:gimp"),
        R(@"Inkscape", "inkscape:inkscape"),
        R(@"Audacity", "audacityteam:audacity"),
        R(@"LibreOffice", "libreoffice:libreoffice the_document_foundation:libreoffice"),
        R(@"(?:Apache )?OpenOffice", "apache:openoffice apache_software_foundation:apache_openoffice"),
        R(@"TeamViewer Host", "teamviewer:teamviewer_host teamviewer:host teamviewer:teamviewer"),
        R(@"TeamViewer", "teamviewer:teamviewer teamviewer:remote teamviewer:full_client"),
        R(@"AnyDesk", "anydesk:anydesk anydesk_software_gmbh:anydesk"),
        R(@"RustDesk", "rustdesk:rustdesk"),
        R(@"TightVNC", "tightvnc:tightvnc"),
        R(@"UltraVNC|UltraVnc", "uvnc:ultravnc ultravnc:ultravnc"),
        R(@"RealVNC|VNC (?:Server|Viewer)", "realvnc:vnc_server realvnc:vnc_viewer"),
        R(@"Zoom(?: Workplace| Rooms)?(?: \(|$| \d)|zoom\.us|Zoom$", "zoom:zoom zoom:workplace zoom:workplace_desktop zoom:meetings zoom_communications_inc.:zoom_workplace"),
        R(@"(?:Cisco )?Webex(?: Meetings)?$|Cisco Webex", "cisco:webex_meetings cisco:webex_teams"),
        R(@"Cisco (?:AnyConnect )?Secure (?:Mobility )?Client|Cisco AnyConnect", "cisco:secure_client cisco:anyconnect_secure_mobility_client cisco:cisco_secure_client"),
        R(@"FortiClient", "fortinet:forticlient fortinet:forticlientwindows"),
        R(@"OpenVPN Connect", "openvpn:connect"),
        R(@"OpenVPN", "openvpn:openvpn", true),
        R(@"WireGuard$", "wireguard:wireguard_windows"),
        R(@"Adobe Acrobat Reader|Adobe Reader|Adobe Acrobat(?: DC| \(|$)|Acrobat Reader", "adobe:acrobat_reader_dc adobe:acrobat_dc adobe:acrobat_reader adobe:acrobat"),
        R(@"Foxit (?:PDF )?Reader", "foxit:pdf_reader foxitsoftware:foxit_reader foxit:foxit_reader"),
        R(@"Foxit (?:PDF Editor|PhantomPDF)", "foxit:pdf_editor foxitsoftware:phantompdf"),
        R(@"PDF24", "geeksoftware:pdf24 pdf24:pdf24_creator geek_software_gmbh:pdf24_creator"),
        R(@"IrfanView", "irfanview:irfanview"),
        R(@"ImageMagick", "imagemagick:imagemagick"),
        R(@"Paint\.NET|paint\.net", "getpaint:paint.net"),
        R(@"Python (?!Launcher)(?:\d|.*\d+\.\d+\.\d+)|python@3", "python:python python_software_foundation:cpython", true),
        R(@"Node\.js|node$|nodejs$", "nodejs:node.js nodejs:node"),
        R(@"Git(?: version|$)|git$", "git_scm:git git_for_windows_project:git_for_windows git:git"),
        R(@"GitHub Desktop", "github:desktop"),
        R(@"TortoiseGit", "tortoisegit:tortoisegit"),
        R(@"TortoiseSVN", "tortoisesvn:tortoisesvn"),
        R(@"Microsoft Visual Studio Code|Visual Studio Code|code$", "microsoft:visual_studio_code"),
        R(@"PowerShell 7|PowerShell-7|powershell$", "microsoft:powershell microsoft:powershell_7.4 microsoft:powershell_7.5 microsoft:powershell_7.6"),
        R(@"Microsoft ASP\.NET Core", "microsoft:asp.net_core microsoft:.net microsoft:.net_core", true),
        R(@"Microsoft \.NET SDK", "microsoft:.net microsoft:.net_core microsoft:asp.net_core", true),
        R(@"Microsoft (?:\.NET|Windows Desktop) (?:Runtime|Host)", "microsoft:.net microsoft:.net_core", true),
        R(@"Microsoft Office LTSC .*2021", "microsoft:office_ltsc_2021"),
        R(@"Microsoft Office LTSC .*2024", "microsoft:office_ltsc_2024"),
        R(@"Microsoft Teams", "microsoft:teams"),
        R(@"Docker Desktop", "docker:docker_desktop docker:desktop"),
        R(@"docker-ce$|docker-ce-cli$", "docker:docker docker:engine mobyproject:moby moby:moby"),
        R(@"Oracle VM VirtualBox|Oracle VirtualBox|VirtualBox$", "oracle:vm_virtualbox oracle_corporation:vm_virtualbox"),
        R(@"VMware Workstation", "vmware:workstation vmware:workstation_pro"),
        R(@"VMware Player", "vmware:workstation_player vmware:player"),
        R(@"VMware Tools", "vmware:tools vmware:vmware_tools"),
        R(@"Veeam Backup & Replication$|Veeam Backup & Replication \d", "veeam:veeam_backup_&_replication veeam:backup_and_replication"),
        R(@"Veeam Agent for (?:Microsoft )?Windows", "veeam:agent_for_windows veeam:veeam_agent_for_windows"),
        R(@"MySQL Server", "oracle:mysql_server oracle:mysql"),
        R(@"MariaDB", "mariadb:mariadb"),
        R(@"PostgreSQL \d+", "postgresql:postgresql"),
        R(@"Apache Tomcat", "apache:tomcat apache_software_foundation:apache_tomcat"),
        R(@"OpenSSL", "openssl:openssl", true),
        R(@"curl$", "haxx:curl curl:curl"),
        R(@"Nextcloud(?: Desktop|$)", "nextcloud:desktop nextcloud:desktop_client"),
        R(@"ownCloud", "owncloud:owncloud_desktop_client owncloud:desktop_client"),
        R(@"Dropbox$", "dropbox:dropbox"),
        R(@"Signal(?: \d|$)", "signal:signal_desktop signal:signal_desktop"),
        R(@"Slack(?: \(|$)", "slack:slack"),
        R(@"WhatsApp", "whatsapp:whatsapp_desktop facebook:whatsapp_desktop_for_windows"),
        R(@"Telegram Desktop", "telegram:telegram_desktop"),
        R(@"iTunes$", "apple:itunes"),
        R(@"iCloud$", "apple:icloud"),
        R(@"Bonjour$", "apple:bonjour"),
        R(@"Safari$", "apple:safari"),
        R(@"Xcode$", "apple:xcode"),
        R(@"Citrix Workspace", "citrix:workspace citrix:workspace_app"),
        R(@"SumatraPDF", "sumatrapdfreader:sumatrapdf"),
        R(@"HeidiSQL", "heidisql:heidisql"),
        R(@"MobaXterm", "mobatek:mobaxterm"),
        R(@"mRemoteNG", "mremoteng:mremoteng"),
        R(@"Royal TS", "royalapps:royal_ts"),
        R(@"Plex Media Server", "plex:media_server"),
        R(@"OBS Studio", "obsproject:obs_studio"),
        R(@"grafana$", "grafana:grafana"),
        R(@"CrystalDiskInfo|CrystalDiskMark|CPU-Z|HWiNFO", ""),
    ];

    private static readonly HashSet<string> Fixed = [.. Rules.SelectMany(r => r.Products)];
    /// <summary>Ist das Programm hier fest hinterlegt? Dann erkennt Bastion es am Namen, und sein Fehlen ist sicher.</summary>
    internal static bool Knows(string vendor, string product) => Fixed.Contains(vendor + ":" + product);

    [GeneratedRegex(@"\d+(?:\.\d+)+[\w-]*")] private static partial Regex Dotted();
    [GeneratedRegex(@"\s*(?:\((?:[^()]*(?:x64|x86|64|32|bit|arm|user|machine|de|en|de-DE|en-US|deutsch|german|english)[^()]*)\)|\b(?:x64|x86|amd64|arm64|64-?bit|32-?bit)\b|\b[a-z]{2}-[A-Z]{2}\b|\s-\s*$)", RegexOptions.IgnoreCase)] private static partial Regex Noise();
    [GeneratedRegex(@"[\s\-_]+(?:v(?:ersion)?\.?\s*)?\d+(?:\.\d+)*[\w.]*(?=\s|$)|\s+version$", RegexOptions.IgnoreCase)] private static partial Regex VersionInName();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();

    /// <summary>„7-Zip 23.01 (x64)“ → 7-Zip, „Mozilla Firefox (x64 de)“ → Mozilla Firefox. Nur Zahlen mit Punkt gelten als Version, „Office 2021“ bleibt.</summary>
    public static string Group(string name)
    {
        var text = Noise().Replace(name, " ");
        text = VersionInName().Replace(text, m => m.Value.Contains('.') || !m.Value.Any(char.IsAsciiDigit) ? "" : m.Value);
        text = Spaces().Replace(text, " ").Trim(' ', '-', ',', '–', '_');
        return text.Length > 0 ? text.Length > 200 ? text[..200] : text : name.Trim();
    }

    /// <summary>Kandidaten für den Vergleich.</summary>
    /// <param name="Vendor">null: Der Hersteller muss noch zum Herausgeber passen.</param>
    public sealed record Candidate(string? Vendor, string Product);
    public sealed record Result(IReadOnlyList<Candidate> Candidates, string Version, bool Certain);

    public static Result? Find(string name, string? version, string? publisher)
    {
        name = name.Trim();
        if (Rules.FirstOrDefault(r => r.Name.IsMatch(name)) is { } rule)
        {
            var found = rule.NameVersion && Dotted().Match(name) is { Success: true } m ? m.Value : version;
            var known = rule.Products.Where(p => p.Length > 0).Select(p => p.Split(':', 2)).Select(p => new Candidate(p[0], p[1])).ToList();
            return known.Count == 0 || string.IsNullOrWhiteSpace(found) ? null : new Result(known, found, true);
        }
        if (string.IsNullOrWhiteSpace(version) || !version.Any(char.IsAsciiDigit)) return null;
        var group = Group(name);
        var key = VulnNames.Key(group);
        if (key.Length < 3) return null;
        var list = new List<Candidate> { new(null, key) };
        // „Beispiel Editor“ von „Beispiel GmbH“ steht in den Listen oft nur als „editor“.
        if (VulnNames.Key(publisher).Split('_')[0] is { Length: > 2 } first && key.StartsWith(first + "_", StringComparison.Ordinal) && key.Length > first.Length + 3) list.Add(new(null, key[(first.Length + 1)..]));
        return new Result(list, version, false);
    }

    // ---- Beiwerk eines Programms ----
    [GeneratedRegex(@"[\\/](?:(?:Edge|Google|Brave|Chrome|Chromium|Opera|Vivaldi|Yandex|Mozilla|Firefox)[ _-]?(?:Auto)?Updat(?:e|er)|(?:Google|BraveSoftware|Yandex|Vivaldi|CocCoc|AVAST Software|AVG)[\\/](?:Browser[\\/])?Update|Omaha)[\\/]", RegexOptions.IgnoreCase)] private static partial Regex UpdaterFolders();
    [GeneratedRegex(@"[\\/](?:\w*(?:Auto)?Updater?(?:Broker|Core|OnDemand|ComRegisterShell(?:64|ARM64)?|Service|Helper)?|\w*UpdateComRegisterShell\w*|\w*EdgeComRegisterShell\w*|psmachine\w*|psuser\w*|\w*CrashHandler(?:64|ARM64)?)\.exe$", RegexOptions.IgnoreCase)] private static partial Regex UpdaterFiles();
    [GeneratedRegex(@"helper|proxy|service|crash|report|elevat|notif|updat|unins|launcher|broker|exporter|[\\/](?:chrome_pwa\w*|setup|install\w*)\.exe$", RegexOptions.IgnoreCase)] private static partial Regex HelperFiles();

    /// <summary>Chromium-Browser zählen seit Jahren dreistellig, ihr Updater „Omaha“ aber 1.3.x. Der trägt trotzdem den Namen des Browsers.</summary>
    private static readonly HashSet<string> Chromium = ["edge_chromium", "chrome", "brave"];

    /// <summary>Updater mit eigener Versionszählung, der sich nur so nennt wie das Programm, das er aktualisiert.</summary>
    internal static bool IsUpdater(string? path, Result known)
        => path is not null && (UpdaterFolders().IsMatch(path) || UpdaterFiles().IsMatch(path))
            || known.Candidates.Any(c => Chromium.Contains(c.Product)) && int.TryParse(known.Version.Split('.')[0], out var major) && major < 20;

    /// <summary>Hilfsprogramm neben dem eigentlichen, z. B. notification_helper.exe neben msedgewebview2.exe.</summary>
    internal static bool IsHelper(string path) => HelperFiles().IsMatch(path[(path.LastIndexOfAny(['\\', '/']) + 1)..] is { Length: > 0 } file ? "/" + file : path);

    private static readonly string[] Forms = ["inc", "gmbh", "ltd", "llc", "corp", "corporation", "software", "the", "project", "team", "technologies", "company", "limited", "foundation", "ag", "kg", "co"];

    /// <summary>Passt der Hersteller aus der Liste zum Herausgeber am Gerät?</summary>
    public static bool SameVendor(string vendor, string? publisher, string product)
    {
        static HashSet<string> Words(string text) => VulnNames.Key(text).Split('_', '.').Where(w => w.Length > 2 && !Forms.Contains(w)).ToHashSet();
        var mine = Words(publisher ?? "");
        var theirs = Words(vendor);
        if (mine.Count == 0 || theirs.Count == 0) return false;
        // Ein sehr allgemeiner Name (z. B. „client“) reicht nur zusammen mit demselben Hersteller.
        return theirs.Overlaps(mine) || product.Length > 5 && theirs.SetEquals(Words(product)) && mine.Overlaps(Words(product));
    }
}
