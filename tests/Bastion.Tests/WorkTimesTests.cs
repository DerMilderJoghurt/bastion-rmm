using Bastion.Server.Data;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class WorkTimesTests
{
    [Theory]
    [InlineData(RemoteSession.DesktopKind, null, null, WorkTypes.Remote)]
    [InlineData(RemoteSession.BackgroundKind, null, null, WorkTypes.Background)]
    [InlineData(RemoteChannelKinds.Shell, null, null, WorkTypes.Shell)]
    [InlineData(RemoteChannelKinds.Shell, "pct:101", null, WorkTypes.Console)]
    [InlineData(RemoteChannelKinds.Files, null, null, WorkTypes.Files)]
    [InlineData(RemoteChannelKinds.Files, RemoteSession.UploadOnly, null, null)]
    [InlineData(RemoteChannelKinds.Net, null, ConnectModes.Rdp, WorkTypes.Rdp)]
    [InlineData(RemoteChannelKinds.Net, null, ConnectModes.Network, WorkTypes.Vpn)]
    [InlineData(RemoteChannelKinds.Tunnel, null, null, WorkTypes.Url)]
    public void Art_der_Sitzung(string kind, string? option, string? mode, string? expected) => Assert.Equal(expected, WorkTypes.Of(kind, option, mode));

    [Fact]
    public void Jede_Art_hat_Namen_und_Farbe() => Assert.All(WorkTypes.All, t => Assert.NotEqual(t.Key, WorkTypes.Label(t.Key)));

    [Theory]
    [InlineData("login", true, AuditActions.Info, "g")]
    [InlineData("login.failed", false, AuditActions.Critical, "r")]
    [InlineData("service.start", true, AuditActions.Info, "o")]
    [InlineData("service.start", false, AuditActions.Warning, "o")]
    [InlineData("files.delete", true, AuditActions.Warning, "r")]
    [InlineData("adminpassword.view", true, AuditActions.Warning, "v")]
    [InlineData("events.view", true, AuditActions.Info, "s")]
    [InlineData("updates.install", null, AuditActions.Info, "o")]
    [InlineData("logout", true, AuditActions.Info, "s")]
    [InlineData("settings.general", true, AuditActions.Info, "b")]
    public void Schweregrad_und_Farbe(string action, bool? success, string severity, string color)
    {
        Assert.Equal((severity, color), (AuditActions.Severity(action, success), AuditActions.Color(action)));
        // Der Filter in der Datenbank rechnet genauso.
        var entry = new AuditEntity { Action = action, Success = success };
        foreach (var (key, _) in AuditActions.Severities) Assert.Equal(key == severity, IndexModel.OfSeverity([key]).Compile()(entry));
    }

    [Fact]
    public void Nur_bekannte_Aktionen_haben_einen_Schweregrad()
        => Assert.All(AuditActions.WarningActions.Concat(AuditActions.CriticalActions), a => Assert.NotEqual(a, AuditActions.Describe(a)));

    [Fact]
    public void Bereiche_ohne_Reiter_verlinken_nicht()
    {
        Assert.Equal(("files", null), (AuditActions.Area("files.delete"), AuditActions.DeviceTab("files.delete")));
        Assert.Equal("users", AuditActions.DeviceTab("localgroup.add"));
        Assert.All(AuditActions.TabPrefixes, p => Assert.NotEqual(p.Tab, AuditActions.AreaLabel(p.Tab)));
    }
}
