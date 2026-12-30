using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Packages;
using Bastion.Server.Patching;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Programmpakete der Demo (ab 0.99.0): ein kleiner Katalog je Quelle, Konfigurationen, Ausnahmen und was in den letzten Wochen geschehen ist.</summary>
internal static class DemoPackages
{
    /// <summary>Im Katalog, aber auf keinem Gerät installiert.</summary>
    private static readonly (string Id, string Name, string Publisher, string Moniker, string Tags, string Description, string[] Versions)[] Winget =
    [
        ("Mozilla.Firefox", "Mozilla Firefox (en-US)", "Mozilla", "firefox", "browser internet web", "Free web browser backed by Mozilla", ["162.0", "161.0.1", "161.0", "160.0.4"]),
        ("Mozilla.Firefox.ESR.de", "Mozilla Firefox ESR (de)", "Mozilla", "", "browser internet web", "Langzeitversion von Firefox für Firmen", ["153.9.0", "153.8.0", "140.21.0"]),
        ("Brave.Brave", "Brave", "Brave Software Inc", "brave", "browser internet web", "Web browser that blocks ads and trackers", ["1.98.112", "1.97.92"]),
        ("Git.Git", "Git", "The Git Development Community", "git", "vcs scm entwicklung", "Distributed version control system", ["2.55.1", "2.55.0", "2.54.0"]),
        ("Microsoft.PowerShell", "PowerShell", "Microsoft Corporation", "pwsh", "shell konsole", "PowerShell 7 for Windows", ["7.6.3.0", "7.6.2.0", "7.5.7.0"]),
        ("Microsoft.PowerToys", "PowerToys (Preview) x64", "Microsoft Corporation", "powertoys", "werkzeuge", "Utilities for power users", ["0.105.1", "0.104.0"]),
        ("Microsoft.WindowsTerminal", "Windows Terminal", "Microsoft Corporation", "wt", "terminal konsole", "The new Windows Terminal", ["1.26.3471.0", "1.25.2911.0"]),
        ("Inkscape.Inkscape", "Inkscape", "Inkscape", "inkscape", "grafik vektor", "Professional vector graphics editor", ["1.4.4", "1.4.2"]),
        ("GIMP.GIMP.3", "GIMP", "The GIMP Team", "gimp", "grafik bilder", "GNU Image Manipulation Program", ["3.2.4", "3.2.2", "3.0.8"]),
        ("OBSProject.OBSStudio", "OBS Studio", "OBS Project", "obs", "video aufnahme streaming", "Free software for video recording and live streaming", ["33.0.2", "32.1.4"]),
        ("KeePassXCTeam.KeePassXC", "KeePassXC", "KeePassXC Team", "keepassxc", "kennwort passwort", "Cross-platform password manager", ["2.7.14", "2.7.12"]),
        ("WinSCP.WinSCP", "WinSCP", "Martin Prikryl", "winscp", "sftp ftp", "SFTP, FTP, WebDAV and SCP client", ["6.7.1", "6.5.6"]),
        ("voidtools.Everything", "Everything", "voidtools", "everything", "suche dateien", "Locate files and folders by name instantly", ["1.4.1.1032"]),
        ("PDFsam.PDFsam", "PDFsam Basic", "Sober Lemur S.r.l.", "pdfsam", "pdf", "Split, merge and rotate PDF files", ["5.4.4", "5.4.2"]),
        ("TeamViewer.TeamViewer", "TeamViewer", "TeamViewer", "teamviewer", "fernwartung", "Remote access and support", ["15.79.4", "15.78.3"]),
        ("OpenVPNTechnologies.OpenVPN", "OpenVPN", "OpenVPN Technologies", "openvpn", "vpn", "Open source VPN client", ["2.7.4", "2.6.19"]),
    ];

    private static readonly (string Id, string Name, bool Cask, string Description, string Version)[] Brew =
    [
        ("google-chrome", "Google Chrome", true, "Web browser", "159.0.8154.112"), ("firefox", "Mozilla Firefox", true, "Web browser", "162.0"), ("visual-studio-code", "Visual Studio Code", true, "Open-source code editor", "1.149.2"), ("vlc", "VLC media player", true, "Multimedia player", "3.0.23"),
        ("libreoffice", "LibreOffice", true, "Office suite", "26.2.4"), ("rectangle", "Rectangle", true, "Move and resize windows using keyboard shortcuts", "0.98"), ("the-unarchiver", "The Unarchiver", true, "Unpacks archive files", "4.3.9"),
        ("git", "git", false, "Distributed revision control system", "2.55.1"), ("wget", "wget", false, "Internet file retriever", "1.25.0"), ("jq", "jq", false, "Lightweight and flexible command-line JSON processor", "1.8.1"), ("nmap", "nmap", false, "Port scanning utility for large networks", "7.99"),
    ];

    private static readonly (string Name, string Version, string Description)[] Apt =
    [
        ("htop", "3.3.0-4build1", "interactive processes viewer"), ("tmux", "3.4-1ubuntu0.1", "terminal multiplexer"), ("fail2ban", "1.0.2-3ubuntu0.1", "ban hosts that cause multiple authentication errors"), ("ncdu", "1.19-0.1", "ncurses disk usage viewer"),
        ("smartmontools", "7.4-2build1", "control and monitor storage systems using S.M.A.R.T."), ("chrony", "4.5-1ubuntu4.2", "Versatile implementation of the Network Time Protocol"), ("nfs-common", "1:2.6.4-3ubuntu5.1", "NFS support files common to client and server"),
        ("git", "1:2.43.0-1ubuntu7.3", "fast, scalable, distributed revision control system"), ("jq", "1.7.1-3ubuntu0.24.04.1", "lightweight and flexible command-line JSON processor"), ("borgbackup", "1.2.8-1", "deduplicating and compressing backup program"),
    ];

    private static readonly (string Name, string Version, string Description)[] Dnf =
    [
        ("nginx", "2:1.26.3-2.fc42", "A high performance web server and reverse proxy server"), ("htop", "3.4.1-1.fc42", "Interactive process viewer"), ("podman", "5:5.8.1-1.fc42", "Manage Pods, Containers and Container Images"), ("cockpit", "351-1.fc42", "Web Console for Linux servers"), ("vim-enhanced", "2:9.1.2005-1.fc42", "A version of the VIM editor which includes recent enhancements"),
    ];

    private static readonly (string Id, string Name, string Version, string Description)[] Flathub =
    [
        ("org.libreoffice.LibreOffice", "LibreOffice", "26.2.4.2", "The LibreOffice productivity suite"), ("org.mozilla.firefox", "Firefox", "162.0", "Fast, Private & Safe Web Browser"), ("org.gimp.GIMP", "GNU Image Manipulation Program", "3.2.4", "High-end image creation and manipulation"),
        ("org.videolan.VLC", "VLC", "3.0.23", "VLC media player, the open-source multimedia player"), ("org.keepassxc.KeePassXC", "KeePassXC", "2.7.14", "Community-driven port of the Windows application KeePass"),
    ];

    private static readonly (string Id, string Name, string Version, string Publisher, bool Classic, string Description)[] Snaps =
    [
        ("firefox", "Firefox", "162.0-1", "Mozilla", false, "Mozilla Firefox web browser"), ("code", "Visual Studio Code", "1.128.0", "Visual Studio Code", true, "Code editing. Redefined."), ("nextcloud", "Nextcloud Server", "33.0.2snap1", "Nextcloud", false, "Nextcloud Server, a safe home for all your data"),
        ("certbot", "certbot", "5.4.0", "Certbot Project", true, "Automatically configure HTTPS using Let's Encrypt"), ("thunderbird", "Mozilla Thunderbird", "150.0-2", "Canonical", false, "Mozilla Thunderbird email application"),
    ];

    /// <summary>Was die Suche über ein Gerät findet.</summary>
    internal static IEnumerable<AppVersionDto> Store(string manager, string q) => manager == "flatpak"
        ? Flathub.Where(p => (p.Id + p.Name).Contains(q, StringComparison.OrdinalIgnoreCase)).Select(p => new AppVersionDto(p.Name, p.Id, p.Version, null, manager, false, p.Description, Origin: "flathub"))
        : Snaps.Where(p => (p.Id + p.Name).Contains(q, StringComparison.OrdinalIgnoreCase)).Select(p => new AppVersionDto(p.Name, p.Id, p.Version, null, manager, false, p.Description, Origin: "Snap Store, " + p.Publisher, Classic: p.Classic ? true : null));

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        await CatalogAsync(db, w);
        Configs(db, w);
        await DemoOwnPackages.CreateAsync(services, db, w);
        await db.SaveChangesAsync();
        var packages = services.GetRequiredService<PackageService>();
        await packages.LoadAsync(db);
        await HistoryAsync(db, w, packages);
        await DemoOwnPackages.HistoryAsync(db, w, packages.Book.Configs.First(c => c.Source == OwnPackaging.Manager));
    }

    private static async Task CatalogAsync(BastionDbContext db, DemoData.World w)
    {
        await PackageCatalog.StoreAsync(db, "winget", [.. DemoInventory.Catalog(), .. Winget.Select(p => new PackageCatalogEntity { Manager = "winget", PackageId = p.Id, Name = p.Name, Publisher = p.Publisher, Moniker = p.Moniker, Commands = p.Moniker, Tags = p.Tags, Description = p.Description, Versions = [.. p.Versions] })], default);
        foreach (var cask in new[] { true, false })
            await PackageCatalog.StoreAsync(db, cask ? "cask" : "brew", [.. Brew.Where(p => p.Cask == cask).Select(p => new PackageCatalogEntity { Manager = cask ? "cask" : "brew", PackageId = p.Id, Name = p.Name, Description = p.Description, Versions = [p.Version] })], default);
        await PackageCatalog.StoreAsync(db, "apt", [.. DemoInventory.AptCatalog().Concat(Apt).DistinctBy(p => p.Name).Select(p => new PackageCatalogEntity { Manager = "apt", PackageId = p.Name, Name = p.Name, Description = p.Description, Versions = [p.Version], Systems = ["Debian 13", "Ubuntu 24.04"], Origin = "Debian trixie/main, Ubuntu noble/main" }),
            new() { Manager = "apt", PackageId = "docker-ce", Name = "docker-ce", Description = "Docker: the open-source application container engine", Versions = ["5:29.2.1-1~ubuntu.24.04~noble", "5:29.2.0-1~ubuntu.24.04~noble"], Systems = ["Ubuntu 24.04"], Origin = "Docker noble/stable" }], default);
        await PackageCatalog.StoreAsync(db, "dnf", [.. Dnf.Select(p => new PackageCatalogEntity { Manager = "dnf", PackageId = p.Name, Name = p.Name, Description = p.Description, Versions = [p.Version], Systems = ["Fedora 42"], Origin = "Fedora 42 - x86_64" })], default);
        db.PackageCatalog.AddRange(Flathub.Select(p => new PackageCatalogEntity { Manager = "flatpak", PackageId = p.Id, Name = p.Name, Description = p.Description, Versions = [p.Version] }));
        db.PackageCatalog.AddRange(Snaps.Select(p => new PackageCatalogEntity { Manager = "snap", PackageId = p.Id, Name = p.Name, Description = p.Description, Versions = [p.Version], Publisher = p.Publisher, Moniker = p.Classic ? "classic" : "" }));
        void Feed(string id, string manager, string label, params string[] systems) => db.PackageFeeds.Add(new() { Id = id, Manager = manager, Label = label, Systems = [.. systems], FetchedUtc = w.Now.AddMinutes(-95), CheckedUtc = w.Now.AddMinutes(-35), SeenUtc = w.Now, Count = 1, Foreign = label == "Docker" });
        Feed("winget", "winget", "WinGet"); Feed("brew", "brew", "Homebrew"); Feed("cask", "cask", "Homebrew (Apps)");
        Feed("apt|Ubuntu|noble|main", "apt", "Ubuntu", "Ubuntu 24.04"); Feed("apt|Debian|trixie|main", "apt", "Debian", "Debian 13"); Feed("apt|Docker|noble|stable", "apt", "Docker", "Ubuntu 24.04"); Feed("dnf|fedora", "dnf", "Fedora", "Fedora 42");
        foreach (var feed in db.PackageFeeds.Local) feed.Count = await db.PackageCatalog.CountAsync(p => p.Manager == feed.Manager);
    }

    private static ConfigPackage App(string id, string? version = null, string? parameters = null, string? installedAs = null) => new("winget:" + id, Name(id), version, parameters, installedAs);
    private static string Name(string id) => DemoInventory.Catalog().FirstOrDefault(p => p.PackageId == id)?.Name ?? Winget.First(p => p.Id == id).Name;

    private static void Configs(BastionDbContext db, DemoData.World w)
    {
        void Config(string source, string name, string rule, Action<PackageConfigEntity> change, params ConfigPackage[] packages)
        {
            var c = PackageRules.Fresh(source);
            (c.Id, c.Name, c.Enabled, c.Rules, c.PackagesJson, c.CreatedUtc, c.CreatedBy, c.UpdatedUtc, c.UpdatedBy) = (DemoData.Id("packages:" + name), name, true, [DemoData.Id("rule:" + rule)], PackageRules.ToJson(packages), w.Now.AddDays(-40), DemoMode.UserName, w.Now.AddDays(-6), "k.probe");
            change(c);
            db.PackageConfigs.Add(c);
        }
        Config("winget", "Standardprogramme", "Arbeitsplätze Demo Logistik", c => (c.Times, c.Days, c.AtBoot, c.Tags) = ([9 * 60, 12 * 60 + 30, 16 * 60], 31, true, ["Arbeitsplatz"]),
            App("Google.Chrome"), App("Mozilla.Firefox.de"), App("7zip.7zip", installedAs: "7-Zip*"), App("Adobe.Acrobat.Reader.64-bit", parameters: "--locale de-DE"), App("VideoLAN.VLC"));
        Config("winget", "Browser aktuell halten", "Notebooks", c => (c.What, c.Schedule, c.Every, c.FromBoot) = (PackageRules.Update, Timetable.Every, 240, true), App("Google.Chrome"), App("Mozilla.Firefox.de"), App("Microsoft.Edge"));
        Config("winget", "Programme zum Selbstinstallieren", "Arbeitsplätze Demo Logistik", c => (c.Auto, c.Kiosk, c.KioskRemove) = (false, true, true), App("Greenshot.Greenshot"), App("Notepad++.Notepad++"), App("GIMP.GIMP.3"), App("KeePassXCTeam.KeePassXC"), App("Zoom.Zoom"), App("PDFsam.PDFsam"));
        Config("winget", "Werkzeuge für Server", "Alle Windows-Server", c => (c.What, c.Times, c.Repeat, c.Days, c.MonthWeek) = (PackageRules.Update, [22 * 60 + 30], MaintenanceWindows.Monthly, 8, 2), App("Notepad++.Notepad++"), App("PuTTY.PuTTY"), App("7zip.7zip"));
        Config("apt", "Sicherheit für Linux-Server", "Linux-Server", c => (c.What, c.Times, c.AtBoot) = (PackageRules.Update, [3 * 60], false), new ConfigPackage("apt:openssl", "openssl"), new("apt:openssh-server", "openssh-server"), new("apt:nginx", "nginx"), new("apt:curl", "curl"));

        void Except(string source, string id, string name, string reason, Guid? customer = null, string? rule = null) => db.PackageExceptions.Add(new()
        {
            Id = DemoData.Id("exception:" + id), Source = source, PackageId = id, Name = name, Reason = reason, CustomerId = customer, RuleId = rule is null ? null : DemoData.Id("rule:" + rule), CreatedUtc = w.Now.AddDays(-id.Length), CreatedBy = "k.probe",
        });
        Except("winget", "winget:TeamViewer.TeamViewer", "TeamViewer", "Fernwartung läuft nur über Bastion.");
        Except("winget", "winget:TheDocumentFoundation.LibreOffice", "LibreOffice", "Die Vorlagen der Verwaltung laufen erst mit 25.8. Nach der Umstellung wieder freigeben.", w.Customers.First(c => c.Name == "Demo Logistik AG").Id);
        Except("winget", "winget:PuTTY.PuTTY", "PuTTY", "Auf Domänencontrollern nichts installieren.", rule: "Domänencontroller");
        Config("snap", "Certbot aus Snap", "Linux-Server", c => (c.What, c.Times, c.AtBoot) = (PackageRules.Keep, [4 * 60], false), new ConfigPackage("snap:certbot", "certbot", Parameters: "--classic"));
        Except("apt", "apt:postgresql-16", "postgresql-16", "Die Datenbank aktualisiert der Hersteller der Warenwirtschaft.");
    }

    private static async Task HistoryAsync(BastionDbContext db, DemoData.World w, PackageService packages)
    {
        var jobs = new List<PackageJobEntity>();
        PackageJobEntity Add(DemoMachine m, PackageConfigEntity? c, string id, string name, string action, string state, DateTimeOffset at, string? from, string? to, string occasion = "slot", string by = DemoMode.UserName)
        {
            var job = new PackageJobEntity
            {
                Id = Guid.CreateVersion7(at), AgentId = m.Id, ConfigId = c?.Id, By = occasion == PackageRules.Kiosk ? "Kiosk: " + m.UserAccount : c?.Name ?? by, Occasion = occasion, Source = c?.Source ?? "winget", PackageId = id, Name = name, Action = action, FromVersion = from, Version = to,
                State = state, CreatedUtc = at.AddMinutes(-4), StartedUtc = state == PackageJobEntity.Skipped ? null : at.AddMinutes(-3), AtUtc = at, UntilUtc = at.AddHours(6),
            };
            jobs.Add(job);
            return job;
        }

        foreach (var m in w.Machines.Where(m => m.Windows))
        {
            var stand = PackageStand.Of(DemoInventory.Updates(m, w.Now), DemoInventory.Software(m, w.Now));
            foreach (var hit in packages.Book.Active(m.Id).Where(h => h.Config.Auto && h.Config.Source != OwnPackaging.Manager))
                foreach (var (p, i) in PackageRules.Packages(hit.Config).Select((p, i) => (p, i)))
                {
                    var (c, last) = (hit.Config, w.Now.AddHours(m.Online ? -3 : -m.OfflineHours - 3).AddMinutes(-m.Index % 9 - i));
                    if (stand.Find(p.Id) is not { } here) { if (c.What == PackageRules.Update) Add(m, c, p.Id, p.Name, PackageRules.Upgrade, PackageJobEntity.Skipped, last, null, null).Reason = PackageRules.Absent; continue; }
                    if (here.Available is null) Add(m, c, p.Id, p.Name, PackageRules.Upgrade, PackageJobEntity.Skipped, last, here.Version, null).Reason = PackageRules.Current;
                    var versions = DemoInventory.Versions(PackageRules.Bare(p.Id));
                    if (here.Version != versions[^1] && (m.Index + i) % 2 == 0) Add(m, c, p.Id, p.Name, PackageRules.Upgrade, PackageJobEntity.Ok, w.Now.AddDays(-2 - (m.Index * 5 + i * 3) % 24).AddMinutes(-(m.Index * 37 + i * 11) % 500), versions[^1], here.Version, (m.Index + i) % 3 == 0 ? PatchRules.Booted : "slot");
                }
        }
        // Ursache und Protokoll stehen bei den fehlgeschlagenen Installationen, der Eintrag hier verweist darauf.
        var config = packages.Book.Configs.First(c => c.Name == "Browser aktuell halten");
        foreach (var f in await db.InstallFailures.Where(f => f.Source == "winget" && f.Action != InstallActions.Uninstall).ToListAsync())
        {
            if (w.Machines.FirstOrDefault(m => m.Id == f.AgentId) is not { } m) continue;
            f.JobId ??= "demo" + f.Id.ToString("N")[..12];
            var job = Add(m, PackageRules.Packages(config).Exists(p => p.Id == f.Key) && m.Laptop ? config : null, f.Key, f.Title, f.Action == InstallActions.Install ? PackageRules.Install : PackageRules.Upgrade, PackageJobEntity.Failed, f.AtUtc, null, f.Version, m.Laptop ? "slot" : PackageRules.Manual);
            (job.JobId, job.Code, job.Inner, job.Cause, job.Message) = (f.JobId, f.Code, f.Inner, f.Cause, f.Message);
        }
        var kiosk = packages.Book.Configs.First(c => c.Kiosk && c.Source == "winget");
        Add(w.Machine("DO-PC-01"), kiosk, "winget:Greenshot.Greenshot", "Greenshot", PackageRules.Install, PackageJobEntity.Ok, w.Now.AddDays(-5).AddHours(-2), null, "1.3.312", PackageRules.Kiosk);
        Add(w.Machine("DO-PC-03"), kiosk, "winget:Zoom.Zoom", "Zoom Workplace (64-bit)", PackageRules.Uninstall, PackageJobEntity.Ok, w.Now.AddDays(-3).AddHours(-1), "6.6.10.2208", null, PackageRules.Kiosk);
        Add(w.Machine("HAN-PC-03"), null, "winget:Inkscape.Inkscape", "Inkscape", PackageRules.Install, PackageJobEntity.Reboot, w.Now.AddHours(-20), null, "1.4.4", PackageRules.Manual, "k.probe").Code = 3010;
        var waiting = Add(w.Machine("HH-NB-03"), null, "winget:WinSCP.WinSCP", "WinSCP", PackageRules.Install, PackageJobEntity.Waiting, w.Now.AddMinutes(-50), null, "6.7.1", PackageRules.Manual);
        (waiting.StartedUtc, waiting.UntilUtc) = (null, waiting.CreatedUtc + PackageRules.ManualLimit);
        db.PackageJobs.AddRange(jobs);
        await db.SaveChangesAsync();
    }
}
