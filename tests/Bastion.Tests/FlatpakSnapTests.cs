using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Extensions;

namespace Bastion.Tests;

public class FlatpakSnapTests
{
    [Fact]
    public void Reads_flatpak_tables()
    {
        var apps = Flatpak.ParseApps("org.example.Maler\t3.0.6\tMaler\tflathub\t512.3\u00A0MB\r\norg.example.Ohne\t\t\tfirma\t?\nkaputt\nboese@max.example\t1\tx\ty\t1 MB\n");
        Assert.Equal(["org.example.Maler", "org.example.Ohne"], apps.Select(a => a.Id));
        Assert.Equal(("Maler", "3.0.6", "flathub", 512_300_000L), (apps[0].Name, apps[0].Version, apps[0].Origin, apps[0].Size!.Value));
        Assert.Equal(("org.example.Ohne", ""), (apps[1].Name, apps[1].Version));
        Assert.Null(apps[1].Size);

        var hits = Flatpak.ParseSearch("org.example.Maler\tMaler\tBilder malen\t3.0.6\tflathub,firma, --boese\nNo matches found\n");
        var hit = Assert.Single(hits);
        Assert.Equal(("Maler", "Bilder malen", "3.0.6", "flathub,firma"), (hit.Name, hit.Description, hit.Version, hit.Origin));
        Assert.Equal((1500L, 2_000_000_000L, (long?)null), (Flatpak.Bytes("1.5 kB"), Flatpak.Bytes("2,0 GB"), Flatpak.Bytes("viel")));
        Assert.Equal(900L, Flatpak.Bytes("900 B"));
    }

    [Fact]
    public void Lists_only_real_people()
    {
        string[] passwd = ["root:x:0:0:root:/root:/bin/bash", "max.muster:x:1000:1000::/home/max.muster:/bin/bash", "dienst:x:1001:1001::/home/dienst:/usr/sbin/nologin",
            "nobody:x:65534:65534::/nonexistent:/bin/sh", "ohne:x:1002:1002::/home/ohne:/bin/bash", "tina@firma.example:x:90001:1::/home/tina:/bin/bash", "-u:x:1003:1::/home/max.muster:/bin/bash"];
        Assert.Equal(["max.muster", "tina@firma.example"], Flatpak.People(passwd, p => p is "/home/max.muster" or "/home/tina").Select(u => u.Name));
    }

    [Fact]
    public void Runs_in_the_name_of_the_user_without_the_environment_of_the_agent()
    {
        var (app, user) = Flatpak.Split("org.example.Maler@tina@firma.example");
        Assert.Equal(("org.example.Maler", "tina@firma.example"), (app, user));
        Assert.Equal("org.example.Maler@max", Flatpak.Join("org.example.Maler", "max"));
        Assert.True(AppManagers.ValidId("flatpak:org.example.Maler@max.muster"));

        var (file, args) = Flatpak.Call(new("max", "1000", "/home/max"), p => p is "/usr/sbin/runuser" or "/run/user/1000", new Dictionary<string, string?> { ["https_proxy"] = "http://proxy:3128", ["no_proxy"] = null }, "list", "--user");
        Assert.Equal("/usr/sbin/runuser", file);
        Assert.Equal(["-u", "max", "--", "/usr/bin/env", "-i"], args[..5]);
        Assert.Contains("HOME=/home/max", args);
        Assert.Contains("XDG_RUNTIME_DIR=/run/user/1000", args);
        Assert.Contains("https_proxy=http://proxy:3128", args);
        Assert.DoesNotContain(args, a => a.StartsWith("DBUS_") || a.StartsWith("no_proxy"));
        Assert.Equal(["/usr/bin/flatpak", "list", "--user"], args[^3..]);
        Assert.Equal(("/usr/bin/flatpak", 1), Flatpak.Call(null, _ => true, new Dictionary<string, string?>(), "list") is var (f, a2) ? (f, a2.Length) : default);
    }

    [Fact]
    public void Accepts_only_a_plain_source_name()
    {
        Assert.Null(Flatpak.Remote([]));
        Assert.Equal("flathub", Flatpak.Remote(["--from=flathub"]));
        Assert.Equal("", Flatpak.Remote(["--from=--reinstall"]));
        Assert.Equal("", Flatpak.Remote(["--from=a", "--from=b"]));
        Assert.Equal("", Flatpak.Remote(["--force"]));
        // Sonst hielte der Server „Flathub einrichten“ für eine fehlende Erweiterung.
        Assert.False(ExtensionPackage.IsId("flathub"));
    }

    [Fact]
    public void Reads_answers_of_snapd()
    {
        using var list = JsonDocument.Parse("""
            [{"name":"notiz","title":"Notizbuch","summary":"Notizen schreiben","version":"2.1","type":"app","status":"active","install-date":"2026-12-01T10:00:00Z","installed-size":1000},
             {"name":"alt","title":"alt","summary":"Alte Fassung","version":"1","type":"app","status":"installed"},
             {"name":"core24","title":"core24","summary":"Grundlage","version":"20251210","type":"base","status":"active"},
             {"name":"nix\u0000da","title":"x","status":"active"}, {"title":"ohne Namen"}]
            """);
        var snaps = SnapStore.ParseList(list.RootElement);
        Assert.Equal(["snap|notiz", "snap|core24", "snap|nixda"], snaps.Select(s => s.Id));
        Assert.Equal(("Notizbuch", true, 1000L, "Snap Store"), (snaps[0].Detail, snaps[0].CanUninstall, snaps[0].SizeBytes, snaps[0].Publisher));
        Assert.Equal(("Grundlage", false), (snaps[1].Detail, snaps[1].CanUninstall));

        using var find = JsonDocument.Parse("""[{"name":"code","title":"Editor","summary":"s","version":"1.1","type":"app","confinement":"classic","publisher":{"display-name":"Beispiel"}},{"name":"n","version":"1","confinement":"strict"}]""");
        var hits = SnapStore.ParseFind(find.RootElement);
        Assert.Equal((true, "Snap Store, Beispiel"), (hits[0].Classic, hits[0].Origin));
        Assert.Null(hits[1].Classic);
    }

    [Fact]
    public void Classic_snaps_need_the_confirmation()
    {
        Assert.Equal(["install", "notiz"], SnapStore.Command("notiz", "install", []).Command!.Args);
        Assert.Equal(["install", "--classic", "code"], SnapStore.Command("code", "install", ["--classic"]).Command!.Args);
        Assert.Equal(["remove", "code"], SnapStore.Command("code", "uninstall", []).Command!.Args);
        Assert.Null(SnapStore.Command("code", "install", ["--dangerous"]).Command);
    }

    [Fact]
    public void Names_everything_apt_would_remove()
        => Assert.Equal(["flatpak", "ostree", "libostree-1-1"], SoftwareActions.AptRemovals("Reading package lists...\nThe following packages will be REMOVED:\n  flatpak\nRemv flatpak [1.14.6-1]\nRemv ostree [2024.5]\nPurg libostree-1-1 [2024.5] []\nRemv ostree [2024.5]\n"));
}
