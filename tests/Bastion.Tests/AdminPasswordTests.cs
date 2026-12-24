using Bastion.Agent.Actions;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

public sealed class AdminPasswordTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "bastion-kw-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _agent = Guid.NewGuid();

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private PasswordVault Vault() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bastion:Tls:DataDirectory"] = _folder }).Build(), NullLogger<PasswordVault>.Instance);

    [Fact]
    public void Ein_Kennwort_ist_nur_mit_Schluessel_und_nur_fuer_sein_Geraet_lesbar()
    {
        var vault = Vault();
        var secret = vault.Protect(_agent, "Beispiel-1234");
        Assert.DoesNotContain("Beispiel", secret);
        Assert.Equal("Beispiel-1234", Vault().Reveal(_agent, secret)); // nach einem Neustart aus der Datei
        Assert.Null(vault.Reveal(Guid.NewGuid(), secret));
        Assert.Null(vault.Reveal(_agent, "Klartext"));
        File.Delete(vault.KeyFile);
        Assert.Null(Vault().Reveal(_agent, secret)); // neuer Schlüssel
    }

    [Fact]
    public void Eine_beschaedigte_Schluesseldatei_wird_nie_ueberschrieben()
    {
        var file = Vault().KeyFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "kaputt");
        var vault = Vault();
        Assert.False(vault.Ready);
        Assert.NotNull(vault.Problem);
        Assert.Throws<InvalidOperationException>(() => vault.Protect(_agent, "x"));
        Assert.Equal("kaputt", File.ReadAllText(file));
    }

    [Theory, InlineData(12), InlineData(20), InlineData(32)]
    public void Kennwoerter_haben_alle_Zeichenarten_und_nichts_Verwechselbares(int length)
    {
        for (var i = 0; i < 200; i++)
        {
            var password = PasswordVault.NewPassword(length);
            Assert.Equal(length, password.Count(c => c != '-'));
            Assert.All(password.Split('-'), g => Assert.Equal(4, g.Length));
            Assert.Contains(password, char.IsAsciiLetterUpper);
            Assert.Contains(password, char.IsAsciiLetterLower);
            Assert.Contains(password, char.IsAsciiDigit);
            Assert.DoesNotContain(password, c => "0O1lI".Contains(c));
        }
    }

    [Fact]
    public void Unsinnige_Regeln_werden_geradegerueckt()
    {
        var rule = new PasswordRule { Mode = PasswordRule.Existing, Account = "  ", Days = -3, Hours = -2, Length = 4 }.Clean();
        Assert.Equal((PasswordRule.Own, "", PasswordRule.DefaultDays, PasswordRule.DefaultHours, PasswordRule.DefaultLength), (rule.Mode, rule.Account, rule.Days, rule.Hours, rule.Length));
        var existing = new PasswordRule { Mode = PasswordRule.Existing, Account = " Chef " }.Clean();
        Assert.Equal("Chef", existing.AccountFor("windows"));
        Assert.Equal("bastion-admin", existing.AccountFor("linux")); // ein vorhandenes Konto gibt es nur unter Windows
        Assert.False(new PasswordRule().Enabled);
    }

    [Fact]
    public void Gewechselt_wird_nach_Ablauf_und_nach_dem_Ansehen()
    {
        var now = DateTimeOffset.UtcNow;
        var rule = new PasswordRule { Enabled = true, Days = 7, Hours = 4 };
        var current = new AdminPasswordEntity { AgentId = _agent, CreatedUtc = now.AddDays(-3), FromUtc = now.AddDays(-3), Secret = "" };
        var regular = AdminPasswordService.Regular(rule, current)!.Value;
        Assert.InRange((regular - current.FromUtc!.Value).TotalDays, 6, 7.5);
        Assert.Null(AdminPasswordService.Regular(rule with { Days = 0 }, current));
        Assert.Equal(now.AddHours(4), AdminPasswordService.AfterView(new AdminAccountEntity { ViewedUtc = now }, rule, current));
        Assert.Null(AdminPasswordService.AfterView(new AdminAccountEntity { ViewedUtc = now }, rule with { Hours = 0 }, current));
        Assert.Null(AdminPasswordService.AfterView(new AdminAccountEntity { ViewedUtc = now.AddDays(-5) }, rule, current)); // das war noch das vorige
    }

    [Theory]
    [InlineData("bastion-admin", true, true, true)]
    [InlineData("root", true, false, false)]
    [InlineData("Chef", false, true, true)]
    [InlineData("Chef", false, false, false)]
    [InlineData("a\"b", false, true, false)]
    public void Der_Agent_nimmt_nur_erlaubte_Konten(string account, bool own, bool windows, bool ok) => Assert.Equal(ok, AdminAccountActions.Invalid(account, own, windows) is null);

    [Fact]
    public void Der_Fehler_vom_Mac_enthaelt_nie_das_Kennwort()
    {
        var text = AdminAccountActions.MacError("passwd bastion-admin Geheim-1234\n<dscl_cmd> DS Error: -14090 (eDSAuthFailed)");
        Assert.Equal("DS Error: -14090", text);
        Assert.DoesNotContain("Geheim", AdminAccountActions.MacError("etwas mit Geheim-1234"));
    }
}
