using Bastion.Server.Snmp;
using Bastion.Server.Upkeep;

namespace Bastion.Tests;

/// <summary>Wartung → Updates zeigt immer, was gerade läuft (0.96.0), dazu MIBs nach Hersteller.</summary>
public class UpdateStandTests
{
    private static UpdateRow Row(string installed, string latest, string state, string note = "") => new("x", "Beispiel", "", installed, latest, state, note);

    [Theory]
    [InlineData("0.95.0", "0.95.2", "update", "0.95.2", "0.95.2", "ok")] // inzwischen aktualisiert
    [InlineData("0.95.0", "0.95.1", "update", "0.96.0", "0.96.0", "ok")] // neuer als der letzte Fund
    [InlineData("0.95.0", "0.95.2", "update", "0.95.1", "0.95.2", "update")]
    [InlineData("0.95.2", "0.95.2", "ok", "0.95.1", "0.95.2", "update")] // zurückgesetzt
    [InlineData("0.95.0", "", "error", "0.95.2", "", "error")]
    public void The_installed_version_is_always_the_running_one(string was, string latest, string state, string now, string shown, string expected)
    {
        var row = UpdateChecks.Now(Row(was, latest, state), now);
        Assert.Equal((now, shown, expected), (row.Installed, row.Latest, row.State));
    }

    [Fact]
    public void A_note_about_the_update_goes_away_with_it()
        => Assert.Equal("", UpdateChecks.Now(Row("1.0", "1.1", "update", "Bitte freigeben."), "1.1").Note);

    [Fact]
    public void Data_shows_its_live_state()
    {
        var row = Row("", "", "loading");
        Assert.Equal("loading", UpdateChecks.Data(row, "", busy: true, []).State);
        Assert.Equal("waiting", UpdateChecks.Data(row, "", busy: false, []).State);
        var done = UpdateChecks.Data(row, "12.2026", busy: false, []);
        Assert.Equal(("ok", "12.2026", "12.2026", ""), (done.State, done.Installed, done.Latest, done.Note));
        var broken = UpdateChecks.Data(row, "11.2026", busy: false, ["a", "b", "c"]);
        Assert.Equal(("error", "11.2026"), (broken.State, broken.Installed));
        Assert.Contains("Dazu 1 weitere.", broken.Note);
    }

    private static MibIndex Index(params string[] files) => new([.. files.SelectMany(f => MibParser.Parse(f))]);
    private static string Mib(string name, string root) => $$"""
        {{name}} DEFINITIONS ::= BEGIN
        IMPORTS enterprises FROM SNMPv2-SMI beispielRoot FROM FEHLT-SMI;
        teil{{name[..2].ToLowerInvariant()}} OBJECT IDENTIFIER ::= { {{root}} 1 }
        END
        """;

    [Theory]
    [InlineData("SYNOLOGY-DISK-MIB", "enterprises 6574", "Synology")]
    [InlineData("EIGENES-MIB", "enterprises 9", "Cisco")] // die Nummer zählt, nicht der Name
    [InlineData("FIRMA-MIB", "enterprises 32473", "Hersteller 32473")]
    [InlineData("MIKROTIK-MIB", "beispielRoot", "MikroTik")] // Modul darüber fehlt, der Name verrät es
    [InlineData("ALLES-MIB", "beispielRoot", MibVendors.General)]
    public void Mibs_find_their_manufacturer(string module, string root, string vendor)
        => Assert.Equal(vendor, MibVendors.Of(Index(Mib(module, root)), module));
}
