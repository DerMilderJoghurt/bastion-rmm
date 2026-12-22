using Bastion.Agent.Actions;

namespace Bastion.Tests;

public class AdminTabTests
{
    private static Dictionary<string, string> A(params (string K, string V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    [Fact]
    public void Users_Validate_Names()
    {
        Assert.Null(LocalUserActions.Validate(A(("op", "enable"), ("name", "Max")), true, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "enable"), ("name", "a\"b")), true, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "enable"), ("name", new string('x', 21))), true, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "enable"), ("name", "Max")), false, out _));
        Assert.Null(LocalUserActions.Validate(A(("op", "enable"), ("name", "max-1")), false, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "enable"), ("name", "-rf")), false, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "rm"), ("name", "max")), false, out _));
    }

    [Fact]
    public void Users_Validate_PasswordAndAd()
    {
        Assert.NotNull(LocalUserActions.Validate(A(("op", "password"), ("name", "max"), ("password", "")), false, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "password"), ("name", "max"), ("password", "a\nb")), false, out _));
        Assert.Null(LocalUserActions.Validate(A(("op", "create"), ("name", "max"), ("password", "Muster-Pass-1"), ("admin", "1"), ("mustchange", "1")), false, out var env));
        Assert.Equal("1", env["admin"]);
        Assert.Equal("1", env["mustchange"]);
        Assert.NotNull(LocalUserActions.Validate(A(("op", "create"), ("name", "max"), ("password", "x"), ("fullname", "a:b")), false, out _));
        // Auf DCs nur Kennwort, Entsperren, Aktivieren, Deaktivieren
        Assert.NotNull(LocalUserActions.Validate(A(("op", "create"), ("name", "max"), ("password", "x")), true, out _, ad: true));
        Assert.Null(LocalUserActions.Validate(A(("op", "unlock"), ("name", "max.mustermann")), true, out _, ad: true));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "unlock"), ("name", "max")), true, out _));
    }

    [Fact]
    public void Users_LinuxList()
    {
        var passwd = new[] { "root:x:0:0:root:/root:/bin/bash", "max:x:1000:1000:Max Muster,,,:/home/max:/bin/bash", "svc:x:1001:1001::/home/svc:/usr/sbin/nologin", "nobody:x:65534:65534::/:/usr/sbin/nologin" };
        var group = new[] { "sudo:x:27:max", "max:x:1000:" };
        var shadow = new[] { "max:$6$abc:20000:0:99999:7:::", "svc:!:19000::::::" };
        var list = LocalUserActions.LinuxList(passwd, group, shadow, new Dictionary<string, DateTimeOffset>());
        Assert.Equal(["max", "root", "svc"], list.Select(u => u.Name));
        Assert.True(list[0].Admin);
        Assert.True(list[0].Enabled);
        Assert.False(list[0].BuiltIn);
        Assert.Equal("Max Muster", list[0].FullName);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddDays(20000), list[0].PasswordChanged);
        Assert.True(list[1].BuiltIn);
        Assert.True(list[1].Admin);
        Assert.False(list[2].Enabled);
    }

    [Fact]
    public void Users_PveList()
    {
        var users = """
            [{"userid":"root@pam","enable":1,"expire":0,"firstname":"","lastname":""},
             {"userid":"max@pve","enable":1,"expire":0,"firstname":"Max","lastname":"Muster","groups":"admins","comment":"Technik"},
             {"userid":"alt@pve","enable":0,"expire":0},
             {"userid":"bad user@pve","enable":1}]
            """;
        var acl = """[{"path":"/","roleid":"Administrator","type":"group","ugid":"admins","propagate":1}]""";
        var list = LocalUserActions.PveList("Warnung: irgendwas\n" + users, acl);
        Assert.Equal(["alt@pve", "max@pve", "root@pam"], list.Select(u => u.Name));
        Assert.All(list, u => Assert.Equal("pve", u.Source));
        Assert.False(list[0].Enabled);
        Assert.True(list[1].Admin);
        Assert.Equal("Max Muster", list[1].FullName);
        Assert.True(list[2].BuiltIn);
        Assert.Empty(LocalUserActions.PveList("kaputt", "[]"));
    }

    [Theory]
    [InlineData("max@pve", "password", true)]
    [InlineData("max@pam", "password", false)]
    [InlineData("max@pve", "admin", false)]
    [InlineData("root@pam", "delete", false)]
    [InlineData("root@pam", "disable", false)]
    [InlineData("max@pve", "delete", true)]
    [InlineData("root", "admin", false)]
    public void Users_PveValidate(string name, string op, bool ok)
    {
        var args = new Dictionary<string, string> { ["op"] = op, ["name"] = name, ["password"] = "Muster-Pass-1" };
        Assert.Equal(ok, LocalUserActions.Validate(args, windows: false, out _) is null);
    }

    [Fact]
    public void Users_ContainerPath()
    {
        Assert.Equal("Firma/Vertrieb", LocalUserActions.ContainerPath("CN=Max Muster,OU=Vertrieb,OU=Firma,DC=example,DC=local"));
        Assert.Equal("Users", LocalUserActions.ContainerPath("CN=Muster\\, Max,CN=Users,DC=example,DC=local"));
        Assert.Null(LocalUserActions.ContainerPath(null));
    }

    [Fact]
    public void Updates_ParseApt()
    {
        var list = UpdateManager.ParseAptUpgradable("Listing...\nopenssl/noble-updates,noble-security 3.0.13-0ubuntu3.5 amd64 [upgradable from: 3.0.13-0ubuntu3.4]\ncurl/noble-updates 8.5.0-2ubuntu10.6 amd64 [upgradable from: 8.5.0-2ubuntu10.5]\n");
        Assert.Equal(2, list.Count);
        Assert.Equal("openssl", list[0].Id);
        Assert.Equal("Important", list[0].Severity);
        Assert.Null(list[1].Severity);
        var hist = UpdateManager.ParseAptHistory("Start-Date: 2026-12-01  10:00:00\nCommandline: apt-get upgrade\nUpgrade: curl:amd64 (8.5.0-1, 8.5.0-2), libcurl4:amd64 (8.5.0-1, 8.5.0-2)\nEnd-Date: 2026-12-01  10:01:00\n\nStart-Date: 2026-12-05  09:00:00\nInstall: htop:amd64 (3.3.0-4)\nEnd-Date: 2026-12-05  09:00:10\n");
        Assert.Equal(3, hist.Count);
        Assert.Equal("htop", hist[0].Id);
        Assert.Equal("curl 8.5.0-1 → 8.5.0-2", hist.First(h => h.Id == "curl").Title);
    }

    [Fact]
    public void Updates_ParseDnf()
    {
        var list = UpdateManager.ParseDnf("\nkernel.x86_64    5.14.0-503.el9   baseos\nopenssl-libs.x86_64  1:3.2.2-6.el9  baseos\nObsoleting Packages\n");
        Assert.Equal(["kernel", "openssl-libs"], list.Select(u => u.Id));
    }
}
