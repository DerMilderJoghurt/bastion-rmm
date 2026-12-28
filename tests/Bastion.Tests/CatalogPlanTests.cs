using Bastion.Server.Packages;

namespace Bastion.Tests;

/// <summary>Wie oft Bastion die Paketkataloge neu holt (ab 0.106.0).</summary>
public class CatalogPlanTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private static CatalogPlan Plan(params (string, int)[] hours) { var p = new CatalogPlan(); p.Set(hours); return p; }

    [Fact]
    public void AbWerkEinmalAmTag()
    {
        var p = Plan();
        Assert.All(CatalogPlan.Sources, s => Assert.Equal(24, p.Hours(s)));
        Assert.True(p.Due("winget", null, false, Now));
        Assert.False(p.Due("winget", Now.AddHours(-23), false, Now));
        Assert.True(p.Due("winget", Now.AddHours(-24), false, Now));
    }

    [Fact]
    public void AbstandGiltJeQuelle()
    {
        var p = Plan(("winget", 1), ("apt", 72));
        Assert.True(p.Due("winget", Now.AddHours(-1), false, Now));
        Assert.False(p.Due("apt", Now.AddHours(-48), false, Now));
        Assert.False(p.Due("brew", Now.AddHours(-1), false, Now));
        Assert.Equal(Now.AddHours(1), p.Next("winget", Now, false));
    }

    /// <summary>Der Server sieht alle fünf Minuten nach. Ein paar Sekunden zu wenig dürfen den Abruf nicht um eine Runde verschieben.</summary>
    [Fact]
    public void KleinerVersatzZaehltNicht() => Assert.True(Plan(("winget", 1)).Due("winget", Now.AddMinutes(-59), false, Now));

    [Fact]
    public void NurVonHandHoltNieVonSelbst()
    {
        var p = Plan(("dnf", 0));
        Assert.False(p.Due("dnf", null, false, Now));
        Assert.False(p.Due("dnf", Now.AddYears(-1), true, Now));
        Assert.Null(p.Next("dnf", Now, false));
    }

    [Fact]
    public void NachEinemFehlerSchonNachEinerStunde()
    {
        var p = Plan();
        Assert.True(p.Due("brew", Now.AddHours(-1), true, Now));
        Assert.Equal(Now.AddHours(1), p.Next("brew", Now, true));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(720, true)]
    [InlineData(721, false)]
    public void Grenzen(int hours, bool valid) => Assert.Equal(valid, CatalogPlan.Valid(hours));

    /// <summary>Unlesbare und fremde Werte zählen nicht, weitere Paketquellen haben keinen Katalog.</summary>
    [Fact]
    public void UnbekanntesBleibtBeimStandard()
    {
        var p = Plan(("winget", 9999), ("extra", 1));
        Assert.Equal(24, p.Hours("winget"));
        Assert.Equal(24, p.Hours("extra"));
        Assert.False(CatalogPlan.Has("extra"));
    }
}
