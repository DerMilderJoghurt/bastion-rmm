using System.Reflection;
using Bastion.Server.Commands;
using Bastion.Server.Data;
using Bastion.Server.Firewalls;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Templates;

namespace Bastion.Tests;

/// <summary>Mitgelieferte Vorlagen ändern, löschen und zurückholen.</summary>
public class RunTemplatesTests
{
    private static readonly ShippedTemplate[] Shipped = [new(new(1, 0, 0, new byte[8]), "Ablauf A", "Erste", "a"), new(new(2, 0, 0, new byte[8]), "Ablauf B", "Zweite", "b"), new(new(3, 0, 0, new byte[8]), "Ablauf C", "Dritte", "c")];

    [Fact]
    public void Geaenderte_ersetzen_das_Original_und_geloeschte_stehen_nur_auf_Wunsch_da()
    {
        var own = Guid.NewGuid();
        FirewallTemplateEntity[] rows =
        [
            new() { Id = Shipped[0].Id, Name = "Mein Ablauf", Description = "x", ItemsJson = "neu", UpdatedBy = "admin" },
            new() { Id = Shipped[1].Id, Name = "Ablauf B", Gone = true, UpdatedBy = "admin" },
            new() { Id = own, Name = "Aaa", ItemsJson = "eigen", UpdatedBy = "admin" },
        ];
        var list = RunTemplates.Merge(rows, Shipped);
        Assert.Equal(["Aaa", "Ablauf C", "Mein Ablauf"], list.Select(t => t.Name));
        Assert.Equal((false, false, "eigen"), (list[0].BuiltIn, list[0].Changed, list[0].Body));
        Assert.Equal((true, false, "c"), (list[1].BuiltIn, list[1].Changed, list[1].Body));
        Assert.Equal((true, true, "neu"), (list[2].BuiltIn, list[2].Changed, list[2].Body));

        var gone = RunTemplates.Merge(rows, Shipped, gone: true)[^1];
        Assert.Equal((Shipped[1].Id, "Ablauf B", "b", true, false), (gone.Id, gone.Name, gone.Body, gone.Gone, gone.Changed));
    }

    /// <summary>Die Migration macht aus früheren Kopien angepasste mitgelieferte. Ändert sich ein Schlüssel, hinge die Änderung des Benutzers an nichts mehr.</summary>
    [Fact]
    public void Kennungen_der_mitgelieferten_bleiben_wie_in_der_Migration()
    {
        var copied = (ValueTuple<string, string, string, string>[])typeof(Bastion.Server.Data.Migrations.TemplatesEditable).GetField("Copied", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        foreach (var (table, shipped) in new[] { ("firewall_templates", OpnSamples.Shipped), ("mikrotik_templates", RosSamples.Shipped) })
        {
            Assert.Equal(shipped.Count, shipped.Select(s => s.Id).Distinct().Count());
            foreach (var (_, id, german, _) in copied.Where(c => c.Item1 == table)) Assert.Equal(german, shipped.Single(s => s.Id == Guid.Parse(id)).Name);
        }
    }

    [Fact]
    public void Eine_Vorlage_fuer_KI_Befehle_hat_nie_eine_Freigabe()
    {
        Assert.False(TemplateStore.CommandState("""{"aiAllowed":true,"AiAllowed":true}""").AiAllowed);
        Assert.False(TemplateStore.CommandState("kaputt").AiAllowed);
        Assert.False(TemplateStore.CommandState(null).AiAllowed);
        Assert.All(AiCommandTemplate.List, t => Assert.Null(AiCommandService.Check(t.Input(x => x)).Problem));
    }
}
