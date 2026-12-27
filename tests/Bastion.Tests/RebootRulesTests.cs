using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Infrastructure;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Neustart-Gründe, BitLocker im Menü und Schlüsselverlauf, Filter im Spaltenkopf (ab 0.68.8).</summary>
public class RebootRulesTests
{
    private static AgentHealthDto Health(bool? pending, params string[] reasons)
        => JsonSerializer.Deserialize<AgentHealthDto>(JsonSerializer.Serialize(new { rebootPending = pending, rebootReasons = reasons }), JsonSerializerOptions.Web)!;

    [Fact]
    public void Reasons_CountUntilTheyAreHidden()
    {
        var rules = new RebootRules();
        Assert.Null(rules.Pending(null));
        Assert.Null(rules.Pending(Health(null)));
        Assert.False(rules.Pending(Health(false)));
        Assert.True(rules.Pending(Health(true, "Dateiersetzungen")));
        rules.Set(["Dateiersetzungen", "gibt es nicht"]);
        Assert.Equal(["Dateiersetzungen"], rules.Ignored);
        Assert.False(rules.Pending(Health(true, "Dateiersetzungen")));
        Assert.Equal(["Dateiersetzungen"], rules.Hidden(Health(true, "Dateiersetzungen")));
        Assert.True(rules.Pending(Health(true, "Dateiersetzungen", "Windows-Update")));
        Assert.Equal(["Windows-Update"], rules.Counting(Health(true, "Dateiersetzungen", "Windows-Update")));
        // Beim Darüberfahren stehen alle Gründe da, auch die ausgeblendeten.
        Assert.Equal("Grund für den Neustart\nWindows-Update\nGemeldet, zählt aber nicht\nDateien beim Neustart ersetzen", rules.Tip(Health(true, "Dateiersetzungen", "Windows-Update")));
        Assert.Equal("2 Gründe für den Neustart\nWindows-Update\nWindows-Komponenten", rules.Tip(Health(true, "Windows-Update", "Windows-Komponenten")));
        Assert.Null(rules.Tip(Health(false)));
        // Ohne Grund oder mit einem, den Bastion nicht kennt, zählt die Meldung.
        Assert.True(rules.Pending(Health(true)));
        Assert.True(rules.Pending(Health(true, "Neuer Grund")));
    }

    [Fact]
    public void Inventory_IntervalOnlyBindsAgentsThatKnowIt()
    {
        var settings = new InventorySettings();
        Assert.Equal(60, settings.Minutes);
        settings.Set(4);
        Assert.Equal(60, settings.Minutes);
        settings.Set(240);
        var now = DateTimeOffset.UtcNow;
        Assert.False(settings.Overdue(now.AddHours(-8), "0.72.0", now));
        Assert.True(settings.Overdue(now.AddHours(-9), "0.72.0", now));
        Assert.True(settings.Overdue(now.AddHours(-3), "0.71.0", now));
        Assert.True(settings.Overdue(null, "0.72.0", now));
        InventoryState After(double lastHours, double connectedMinutes) => settings.StateOf(now.AddHours(-lastHours), now.AddMinutes(-connectedMinutes), "0.72.0", now);
        Assert.Equal([InventoryState.Ready, InventoryState.Soon, InventoryState.Overdue], new[] { After(1, 1), After(9, 5), After(9, 7) });
        Assert.Equal(InventoryState.Soon, settings.StateOf(null, now, "0.72.0", now));
        Assert.Equal(["Alle 15 Minuten", "Jede Stunde", "Alle 4 Stunden", "Einmal am Tag"], new[] { 15, 60, 240, 1440 }.Select(InventorySettings.Text));
        Assert.Equal([60, 60, 5, 1440, 15], new[] { null, new ServerInfoDto("", ""), new("", "", null, 0), new("", "", null, 99999), new("", "", null, 15) }.Select(Bastion.Agent.Services.AgentConnectionService.IntervalOf));
    }

    [Fact]
    public void BitLocker_GrundStehtImDialogUndImInventar()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Null(BitLockerIssue.Write(null, now));
        Assert.Null(BitLockerIssue.Write(new("fremd"), now));
        var missing = BitLockerIssue.Read(BitLockerIssue.Write(new(BitLockerIssueDto.Feature), now))!;
        Assert.Equal("Feature fehlt", missing.Label);
        var error = BitLockerIssue.Read(BitLockerIssue.Write(new(BitLockerIssueDto.Error, "Zugriff verweigert."), now))!;
        Assert.EndsWith("Windows meldet: Zugriff verweigert.", error.Sentence);
        Assert.Null(BitLockerIssue.Read("kaputt"));
    }

    [Fact]
    public void BitLocker_HistoryNeverNamesTheKey()
    {
        BitLockerKeyEntity Row(string id, bool current, string? state) => new() { Drive = "C:", KeyId = id, Current = current, State = state, Secret = "geheim-verpackt" };
        var before = BitLockerKeys.Snapshot([Row("AAAA", true, BitLockerStates.On)]);
        Assert.Empty(BitLockerKeys.Compare(before, [Row("AAAA", true, BitLockerStates.On)]));
        var changes = BitLockerKeys.Compare(before, [Row("AAAA", false, null), Row("BBBB", true, BitLockerStates.On)]);
        Assert.NotEmpty(changes);
        Assert.Contains("BBBB", JsonSerializer.Serialize(changes));
        Assert.DoesNotContain("geheim", JsonSerializer.Serialize(changes));
        Assert.NotEmpty(BitLockerKeys.Compare(before, [Row("AAAA", true, BitLockerStates.Off)]));
    }

    [Fact]
    public void Audit_FiltersWholeDaysInServerTime()
    {
        var hit = Bastion.Server.Pages.Audit.AuditPage.OnDays<AuditEntity>(a => a.TimeUtc, ["2026-12-23", "2026-12-24", "2026-12-28", "unsinn"]).Compile();
        AuditEntity At(int day, int hour) => new() { TimeUtc = new DateTimeOffset(new DateTime(2026, 12, day, hour, 0, 0, DateTimeKind.Local)).ToUniversalTime() };
        Assert.Equal([false, true, true, false, false, true, false], new[] { At(22, 23), At(23, 0), At(24, 23), At(25, 0), At(27, 12), At(28, 12), At(29, 0) }.Select(hit));
        Assert.False(Bastion.Server.Pages.Audit.AuditPage.OnDays<AuditEntity>(a => a.TimeUtc, ["unsinn"]).Compile()(At(23, 1)));
    }

    [Fact]
    public void Infrastructure_TakesOnlyKnownColumns()
    {
        var cols = Bastion.Server.Pages.Infrastructure.IndexModel.ColumnValues("""{"sub":["(leer)","Muster GmbH"],"x; DROP":["a"],"title":[]}""");
        Assert.Equal(["(leer)", "Muster GmbH"], Assert.Single(cols!).Value);
        Assert.Null(Bastion.Server.Pages.Infrastructure.IndexModel.ColumnValues("kein json"));
        Assert.False(InfraGroups.CanFilter("text"));
    }
}
