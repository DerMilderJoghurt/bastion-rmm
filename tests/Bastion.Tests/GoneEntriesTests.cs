using Bastion.Server.Web;

namespace Bastion.Tests;

public class GoneEntriesTests
{
    private const string Id = "01a2b3c4-0000-7000-8000-000000000001";

    [Theory]
    [InlineData("/devices/" + Id, "/devices")]
    [InlineData("/devices/" + Id + "/remote", "/devices")]
    [InlineData("/customers/" + Id, "/customers")]
    [InlineData("/settings/roles/" + Id, "/settings/roles")]
    [InlineData("/sites/" + Id + "/outages", "/customers")]
    [InlineData("/network-devices/" + Id, "/devices")]
    [InlineData("//fremd.example/" + Id, "/")]
    public void Ein_fehlender_Eintrag_fuehrt_zur_Liste_aus_der_Adresse(string path, string list) => Assert.Equal(list, GoneEntries.ListOf(path, Id));

    [Fact]
    public void Ohne_Eintrag_in_der_Adresse_bleibt_es_bei_404()
    {
        Assert.Null(GoneEntries.ListOf("/devices", null));
        Assert.Null(GoneEntries.ListOf("/devices", Id));
        Assert.Null(GoneEntries.ListOf("/" + Id, Id));
    }
}
