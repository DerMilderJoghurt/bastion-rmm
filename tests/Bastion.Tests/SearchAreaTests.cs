using Bastion.Server.Search;
using Bastion.Server.Users;

namespace Bastion.Tests;

/// <summary>Bereiche der globalen Suche (0.76.1): Namen nach dem „/“, Rechte und die beiden Schalter im Profil.</summary>
public class SearchAreaTests
{
    private static readonly EffectiveAccess Admin = new([(Permissions.FullAccess, null)]);

    [Fact]
    public void Keys_and_names_are_unique()
    {
        Assert.Equal(SearchAreas.All.Count, SearchAreas.All.Select(a => a.Key).Distinct().Count());
        Assert.Equal(SearchAreas.All.Count, SearchAreas.All.Select(a => a.Slug).Distinct().Count());
        Assert.All(SearchAreas.All, a => Assert.Matches(@"^[\p{Ll}\d-]+$", a.Slug));
        Assert.All(SearchAreas.All, a => Assert.InRange(a.Stage, 1, 3));
        Assert.Contains(SearchAreas.All, a => a.Slug == "geräte");
        Assert.Contains(SearchAreas.All, a => a.Slug == "vms-und-container");
    }

    [Fact]
    public void Areas_need_their_permission()
    {
        Assert.All(SearchAreas.All, a => Assert.True(a.May(Admin), a.Key));
        var guest = new EffectiveAccess([(Permissions.DevicesView, null)]);
        Assert.True(SearchAreas.Find(SearchAreas.Device)!.May(guest));
        foreach (var key in new[] { SearchAreas.User, SearchAreas.Role, SearchAreas.Permission, SearchAreas.Token, SearchAreas.Feed }) Assert.False(SearchAreas.Find(key)!.May(guest), key);
    }

    [Fact]
    public void Only_what_is_switched_off_is_stored()
    {
        Assert.Empty(SearchAreas.Off(SearchAreas.All, SearchAreas.All.Select(a => a.Key), Admin, []));
        Assert.Equal([SearchAreas.Check], SearchAreas.Off(SearchAreas.All, SearchAreas.All.Select(a => a.Key).Where(k => k != SearchAreas.Check), Admin, []));
        // Ohne das Recht bleibt die alte Einstellung, statt still umzuschalten.
        var guest = new EffectiveAccess([(Permissions.DevicesView, null)]);
        var off = SearchAreas.Off(SearchAreas.All, [SearchAreas.Device], guest, [SearchAreas.User]);
        Assert.Contains(SearchAreas.User, off);
        Assert.DoesNotContain(SearchAreas.Role, off);
        Assert.DoesNotContain(SearchAreas.Device, off);
        Assert.Null(SearchAreas.Find("gibt-es-nicht"));
    }
}
