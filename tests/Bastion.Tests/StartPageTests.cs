using System.Text.RegularExpressions;
using Bastion.Server.Pages;
using Bastion.Server.Users;

namespace Bastion.Tests;

/// <summary>Das Cockpit ist die Startseite, die Geräteliste liegt unter /devices (ab 0.90.0).</summary>
public class StartPageTests
{
    [Theory]
    [InlineData(Permissions.DevicesView, null, "/cockpit")]
    [InlineData(Permissions.DevicesView, "?", "/cockpit")]
    [InlineData(Permissions.DevicesView, "?tag=Server", "/devices?tag=Server")] // Lesezeichen von früher
    [InlineData(Permissions.CustomersView, "?tag=Server", "/customers")]
    [InlineData(Permissions.UsersView, null, "/settings/users")]
    [InlineData(Permissions.AuditView, null, "/audit")]
    public void Start_leads_to_the_first_allowed_page(string permission, string? query, string expected)
        => Assert.Equal(expected, StartModel.Target(new EffectiveAccess([(permission, null)]), query));

    [Fact]
    public void Without_any_right_only_the_own_account_is_left() => Assert.Equal("/account", StartModel.Target(EffectiveAccess.None));

    /// <summary>Verweise auf die Geräteliste mit Filter gehen direkt dorthin, nicht über die Startseite.</summary>
    [Fact]
    public void Links_with_a_filter_name_the_device_list()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "BastionRmm.slnx"))) root = Path.GetDirectoryName(root)!;
        var files = new[] { "Pages", "wwwroot/js", "Dashboard", "Search" }.SelectMany(f => Directory.EnumerateFiles(Path.Combine(root, "src/Bastion.Server", f), "*", SearchOption.AllDirectories));
        Assert.Empty(files.Where(f => Regex.IsMatch(File.ReadAllText(f), """["'`]/\?[a-z]""")).Select(Path.GetFileName));
    }
}
