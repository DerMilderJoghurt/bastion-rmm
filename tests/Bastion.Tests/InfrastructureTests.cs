using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Infrastructure;
using Bastion.Server.Recent;
using Bastion.Server.RustDesk;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class InfrastructureTests
{
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static DeviceViews.ChangeRequest Save(string name, string state) => new("save", name, JsonDocument.Parse(state).RootElement.Clone(), "anderer Bereich", null);

    [Fact]
    public void Sections_NeedDevicesViewAndTheirOwnPermission()
    {
        EffectiveAccess Access(params string[] permissions) => new([.. permissions.Select(p => (p, (Guid?)Customer))]);
        string[] Visible(EffectiveAccess a) => InfraSection.All.Where(s => s.Allowed(a)).Select(s => s.Key).ToArray();

        string[] own = ["software", "services", "rustdesk", "hardware", "support", "age", "printers", "bitlocker", "passwords", "groups", "network", "certificates", "shares", "roles"];
        Assert.Equal(own.Order(), InfraSection.All.Where(s => s.Area is null).Select(s => s.Key).Order());
        // Die Gruppen des Menüs stehen zusammen und in ihrer Reihenfolge.
        Assert.Equal(SystemAreas.Groups, InfraSection.All.Select(s => s.Group).Distinct());
        // Alles, was aus dem Reiter „System“ kommt, braucht dessen Recht.
        Assert.All(InfraSection.All.Where(s => s.Area is not null), s => Assert.Equal("services.view", Permissions.Find(s.Permission)!.Old));
        string[] always = ["hardware", "support", "age", "network"];
        string[] With(string key) => [.. always.Append(key).Order()];
        string[] Sorted(params string[] permissions) => [.. Visible(Access([Permissions.DevicesViewInventory, Permissions.DevicesViewHardware, Permissions.DevicesViewAge, Permissions.DevicesViewNetwork, .. permissions])).Order()];
        Assert.Equal(always.Order(), Sorted());
        Assert.Equal(With("software"), Sorted(Permissions.SoftwareView));
        Assert.Equal(With("bitlocker"), Sorted(Permissions.BitLockerViewList));
        Assert.Equal(With("passwords"), Sorted(Permissions.AdminPasswordsViewCurrent));
        Assert.Equal(With("rustdesk"), Sorted(Permissions.RustDeskPasswords));
        Assert.Empty(Visible(EffectiveAccess.None));
        // Jeder Bereich hat sein eigenes Recht, und ohne das für das Inventar geht keiner.
        Assert.Contains("age", Visible(Access(Permissions.DevicesViewInventory, Permissions.DevicesViewAge)));
        Assert.DoesNotContain("network", Visible(Access(Permissions.DevicesViewInventory, Permissions.DevicesViewAge)));
        Assert.Empty(Visible(Access(Permissions.SoftwareView)));
        Assert.Null(InfraSection.Find("terminals"));
    }

    [Theory]
    [InlineData(null, "%%")]
    [InlineData(" editor ", "%editor%")]
    [InlineData("100%_a\\b", "%100\\%\\_a\\\\b%")]
    public void Like_TakesWildcardsLiterally(string? text, string pattern) => Assert.Equal(pattern, InfraGroups.Like(text));

    [Fact]
    public void Views_AreSeparatePerSection()
    {
        var all = InfraProfile.Change([], "software", Save("Meine", """{"a":1}"""))!;
        all = InfraProfile.Change(all, "hardware", Save("Meine", """{"a":2}"""))!;
        all = InfraProfile.Change(all, "software", Save("meine", """{"a":3}"""))!;

        Assert.Equal(3, Assert.Single(InfraProfile.Of(all, "software")).State.GetProperty("a").GetInt32());
        Assert.Equal(2, Assert.Single(InfraProfile.Of(all, "hardware")).State.GetProperty("a").GetInt32());

        all = InfraProfile.Change(all, "software", new("delete", "Meine", null, null, null))!;
        Assert.Empty(InfraProfile.Of(all, "software"));
        Assert.Single(InfraProfile.Of(all, "hardware"));
        Assert.Null(InfraProfile.Change(all, "software", new("import", null, null, null, null)));
    }

    [Fact]
    public void Hardware_LeavesOutWhatIsUnknownAndOnlyTakesCustomFields()
    {
        var a = new AgentEntity { OsDescription = "Windows 11 Pro", OsPlatform = "windows", DeviceType = "Workstation", TotalMemoryBytes = 16L << 30, Manufacturer = "Muster", IsLaptop = true, HardwareJson = "kein JSON" };
        var v = InfraDevices.Hardware(a, new Dictionary<string, string> { ["cf:1"] = "Raum 5", ["notes"] = "intern" });

        Assert.Equal(16L << 30, v["ram"]);
        Assert.Equal("Ja", v["laptop"]);
        Assert.Equal("Raum 5", v["cf:1"]);
        Assert.DoesNotContain("notes", v.Keys);
        Assert.DoesNotContain("storage", v.Keys);
        Assert.DoesNotContain("model", v.Keys);
        Assert.DoesNotContain("seen", v.Keys);
    }

    [Theory]
    [InlineData("Geschützt", "Geschützt", "Geschützt")]
    [InlineData("Geschützt", "Angehalten", "Angehalten")]
    [InlineData("Nicht geschützt", "Unbekannt", "Nicht geschützt")]
    public void BitLocker_Overall(string a, string b, string expected) => Assert.Equal(expected, InfraDevices.Overall([a, b]));

    [Fact]
    public void BitLocker_OneRowPerDeviceAndMissingKeysStandOut()
    {
        var v = InfraDevices.BitLocker(new AgentEntity(),
        [
            new("D:", "Daten", true, "XTS-AES 128", false, Now), new("C:", "System", true, "XTS-AES 128", false, Now), new("C:", "System", true, "XTS-AES 128", true, Now), new("E:", null, false, null, false, Now),
        ]);

        // Ein Gerät ist eine Zeile, auch wenn ein Laufwerk mehrere Schlüssel hat.
        Assert.Equal("C: Geschützt, D: Geschützt, E: Nicht geschützt", v["drive"]);
        Assert.Equal("Teilweise geschützt", v["protection"]);
        Assert.Equal("Fehlt", v["key"]);
        Assert.Equal("XTS-AES 128", v["method"]);

        var none = InfraDevices.BitLocker(new AgentEntity(), []);
        Assert.Equal("Unbekannt", none["protection"]);
        Assert.Equal("Unbekannt", none["key"]);
    }

    [Fact]
    public void RustDesk_SaysWhetherThereIsAPasswordButNeverContainsIt()
    {
        static (object, object, object) Of(RustDeskDeviceEntity row, string access)
        {
            var v = InfraDevices.RustDesk(row, access);
            Assert.DoesNotContain(v.Values, x => x is "geheim");
            return (v["access"], v["password"], v["state"]);
        }

        Assert.Equal(("Unbeaufsichtigt", "Hinterlegt", "Bereit"), Of(new() { Wanted = true, State = RustDeskState.Ready, Secret = "geheim" }, RustDeskRule.Unattended));
        // Ein altes Passwort zählt nicht mehr, sobald das Gerät fragt.
        Assert.Equal(("Mit Abfrage", "Kein Passwort", "Bereit"), Of(new() { Wanted = true, State = RustDeskState.Ready, Secret = "geheim" }, RustDeskRule.Ask));
        Assert.Equal(("Unbeaufsichtigt", "Noch keines", "Wird installiert"), Of(new() { Wanted = true }, RustDeskRule.Unattended));
        Assert.Equal(("Vorhandenes RustDesk", "Eingetragen", "Bereit"), Of(new() { Choice = RustDeskService.UseExisting, State = RustDeskState.Ready, ExistingSecret = "geheim" }, RustDeskRule.Ask));
        Assert.Equal(("Vorhandenes RustDesk", "Nicht bekannt", "Nicht entschieden"), Of(new() { State = RustDeskState.Present }, RustDeskRule.Unattended));
        Assert.Equal(("Unbeaufsichtigt", "Kein Passwort", "Wird deinstalliert"), Of(new() { Wanted = true, Removing = true, Secret = "geheim" }, RustDeskRule.Unattended));
    }

    [Fact]
    public void RustDeskPasswords_ComeWithNoOtherPermission()
        => Assert.DoesNotContain(Permissions.All, p => p.Implies.Contains(Permissions.RustDeskPasswords));
}
