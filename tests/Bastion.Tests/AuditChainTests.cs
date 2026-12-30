using Bastion.Server.Data;
using Bastion.Server.Users;

namespace Bastion.Tests;

/// <summary>Versiegelter Activity Feed, ab 0.113.0.</summary>
public sealed class AuditChainTests
{
    private static readonly DateTimeOffset At = new(2030, 1, 1, 8, 0, 0, TimeSpan.Zero);
    private static AuditEntity Entry() => new() { Id = 7, TimeUtc = At, UserName = "anna", Action = "script.run", Target = "PC-1", Details = "Neustart", Success = true };

    [Fact]
    public void Jede_Aenderung_am_Eintrag_aendert_die_Pruefsumme()
    {
        var before = AuditChain.Hash(Entry(), AuditChainEntity.Entry, false);
        Assert.Equal(before, AuditChain.Hash(Entry(), AuditChainEntity.Entry, false));
        foreach (var change in new Action<AuditEntity>[] { a => a.UserName = "bert", a => a.Action = "x", a => a.Target = "PC-2", a => a.TimeUtc = At.AddSeconds(1), a => a.Details = "", a => a.Success = false, a => a.Id = 8, a => a.Ip = "192.0.2.1", a => a.Error = "x" })
        {
            var entry = Entry();
            change(entry);
            Assert.NotEqual(before, AuditChain.Hash(entry, AuditChainEntity.Entry, false));
        }
    }

    [Fact]
    public void Das_Ergebnis_eines_laufenden_Auftrags_bricht_den_ersten_Teil_nicht()
    {
        var entry = Entry();
        var open = AuditChain.Hash(entry, AuditChainEntity.Entry, true);
        var result = AuditChain.Hash(entry, AuditChainEntity.Result, true);
        (entry.Success, entry.Error, entry.FinishedUtc) = (false, "Zeit abgelaufen", At.AddMinutes(1));
        Assert.Equal(open, AuditChain.Hash(entry, AuditChainEntity.Entry, true));
        Assert.NotEqual(result, AuditChain.Hash(entry, AuditChainEntity.Result, true));
    }

    [Fact]
    public void Das_Siegel_haengt_am_Vorgaenger_an_der_Nummer_und_am_Schluessel()
    {
        var row = new AuditChainEntity { Seq = 2, EntryId = 7, Kind = AuditChainEntity.Entry, TimeUtc = At, Hash = new byte[32] };
        var (key, previous) = (new byte[32], new byte[32]);
        var mac = AuditChain.Mac(key, previous, row);
        Assert.NotEqual(mac, AuditChain.Mac([1, .. new byte[31]], previous, row));
        Assert.NotEqual(mac, AuditChain.Mac(key, [1, .. new byte[31]], row));
        row.Seq = 3;
        Assert.NotEqual(mac, AuditChain.Mac(key, previous, row));
    }
}
