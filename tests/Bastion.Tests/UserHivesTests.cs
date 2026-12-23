using Bastion.Agent.Actions;

namespace Bastion.Tests;

/// <summary>Registrierung je Benutzer (Agent ab 0.68.0).</summary>
public class UserHivesTests
{
    [Theory]
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1001", true)]
    [InlineData("S-1-12-1-1111111111-2222222222-3333333333-444444444", true)]
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1001_Classes", false)]
    [InlineData("S-1-5-18", false)]
    [InlineData(@"S-1-5-21-1-2-3\..\x", false)]
    public void Registrierung_kennt_nur_echte_Benutzer(string sid, bool expected) => Assert.Equal(expected, UserHives.IsPerson(sid));

    [Fact]
    public void Registrierung_Klassen_liegen_in_eigener_Datei()
    {
        Assert.Equal((true, @".txt\Shell"), UserHives.Locate(@"software\classes\.txt\Shell"));
        Assert.Equal((true, ""), UserHives.Locate(@"Software\Classes"));
        Assert.Equal((false, @"Software\ClassesX"), UserHives.Locate(@"Software\ClassesX"));
        Assert.True(UserHives.IsMount("Bastion_S-1-5-21-1") && UserHives.IsMount("BastionInv_S-1-5-21-1"));
        Assert.False(UserHives.IsMount("S-1-5-21-1"));
    }
}
