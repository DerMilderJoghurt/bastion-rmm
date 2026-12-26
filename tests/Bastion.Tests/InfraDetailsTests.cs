using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Infrastructure;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class InfraDetailsTests
{
    private static string Web<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    [Fact]
    public void Programm_zeigt_nur_die_gewaehlte_Version()
    {
        SoftwareDto App(string version, string scope = "machine") => new("id-" + version, "Beispiel", version, "Muster", null, "msi", scope, "anna", new DateOnly(2026, 12, 1), 5L << 20, true);
        var agent = new AgentEntity { SoftwareJson = Web(new[] { App("1.0"), App("2.0", "user") }) };
        var facts = Assert.Single(InfraDetails.Of("software", agent, "beispiel", "Muster", "2.0")).Facts.ToDictionary(f => f.Name, f => f.Value);
        Assert.Equal(("2.0", "01.12.2026", "Benutzer anna", "MSI"), (facts["Version"], facts["Installiert am"], facts["Installiert für"], facts["Quelle"]));
        Assert.False(facts.ContainsKey("Ordner"));
        Assert.Empty(InfraDetails.Of("software", agent, "beispiel", "Muster", "3.0"));
        // Fehlt der Hersteller oder die Version, zählt jeder Eintrag, leer heißt dagegen „ohne Angabe“.
        Assert.Equal(2, InfraDetails.Of("software", agent, "beispiel", null, null).Count);
        Assert.Empty(InfraDetails.Of("software", agent, "beispiel", "", null));
    }

    [Fact]
    public void Dienst_je_Anmeldung_findet_sich_ohne_Endung()
    {
        var agent = new AgentEntity { ServicesJson = Web(new ServiceDto[] { new("Sync_1a2b3", "Sync_1a2b3", "running", "auto", 12, null), new("Sync_Hilfe", "Hilfe", "stopped", "manual", 0, null) }) };
        Assert.Equal("Sync_1a2b3", Assert.Single(InfraDetails.Of("services", agent, "Sync", null, null)).Facts.Single(f => f.Name == "Dienstname").Value);
    }

    [Fact]
    public void Ohne_Angaben_kommt_nichts_und_kein_Fehler()
    {
        foreach (var section in InfraSection.All) Assert.NotNull(InfraDetails.Of(section.Key, new AgentEntity { SoftwareJson = "kaputt", HardwareJson = "{}" }, "x", null, null));
    }
}
