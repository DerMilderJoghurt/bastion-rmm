using Bastion.Server.Chat;
using Bastion.Server.Languages;
using Bastion.Server.Search;
using Contact = Bastion.Server.Chat.ChatTargets.Contact;
using Device = Bastion.Server.Chat.ChatTargets.Device;
using Person = Bastion.Server.Chat.ChatTargets.Person;

namespace Bastion.Tests;

/// <summary>„Neuer Chat“ (0.98.0): Wen findet die Suche an welchem Gerät?</summary>
public class ChatTargetsTests
{
    private static readonly Guid Metall = Guid.NewGuid(), Kanzlei = Guid.NewGuid(), Nord = Guid.NewGuid(), Lager = Guid.NewGuid(), Praxis = Guid.NewGuid();
    private static readonly DateTimeOffset Yesterday = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static Device At(string host, Guid customer, Guid site, bool online, string? off, params Person[] people)
        => new(Guid.NewGuid(), host, customer, customer == Metall ? "Muster Metallbau" : "Kanzlei Beispiel", site, site == Nord ? "Werk Nord" : site == Lager ? "Lager" : "Zentrale", online, Yesterday, people, off);

    private static readonly Device
        Greta = At("NORD-01", Metall, Nord, true, null, new Person(@"METALL\greta.platzhalter", "Greta Platzhalter", "active")) with { Tags = ["Büro"], Notes = "Drucker steht im Flur", Hidden = [("Seriennummer", "SN-4711"), ("IP", "192.0.2.10")] },
        Max = At("NORD-02", Metall, Nord, false, null, new Person(@"METALL\max.muster", "Max Muster", "offline", Guid.NewGuid(), true)),
        Karla = At("LAGER-01", Metall, Lager, true, null, new Person(@"METALL\karla", "Karla Probe", "locked")),
        Terminal = At("TS-01", Kanzlei, Praxis, true, null, new Person(@"KANZLEI\administrator", "Administrator", "active"), new Person(@"KANZLEI\jörg", "Jörg Entwurf", "active"), new Person(@"KANZLEI\mia", "Mia Muster", "disconnected")),
        Server = At("NORD-SRV", Metall, Nord, true, "Der Chat ist für dieses Gerät ausgeschaltet.");
    private static readonly Device[] All = [Greta, Max, Karla, Terminal, Server];
    private static readonly Contact[] Contacts =
    [
        new("Greta Platzhalter", "Empfang", "greta@metall.example", "+49 (0)30 5550-101", "", Metall, "Muster Metallbau", Nord, "Werk Nord"),
        new("Rosa Leitung", "Geschäftsführung", "rosa@kanzlei.example", "", "0151 5550202", Kanzlei, "Kanzlei Beispiel", null, null),
    ];

    private static ChatTargetList Find(string text, bool here = false, IReadOnlyDictionary<Guid, string>? places = null)
        => ChatTargets.Match(text, [.. SearchWords.Split(text).Select(w => new SearchWord(w, "", places ?? new Dictionary<Guid, string>(), []))], All, Contacts, here);
    private static string Names(ChatTargetList l) => string.Join(",", l.Rows.Select(r => r.Name));

    [Theory]
    [InlineData("metallbau", "Greta Platzhalter,Karla Probe,Max Muster")] // Kunde
    [InlineData("kanzlei", "Jörg Entwurf,Administrator,Mia Muster")] // andere Kunden bleiben draußen
    [InlineData("metallbau nord", "Greta Platzhalter,Max Muster")] // jedes Wort zählt
    [InlineData("lager-01", "Karla Probe")] // Computername
    [InlineData("muster", "Greta Platzhalter,Karla Probe,Max Muster,Mia Muster", false)] // Benutzer und Kunde
    [InlineData("joerg", "Jörg Entwurf")]
    [InlineData("gibtsnicht", "")]
    public void The_search_finds_customer_site_device_and_user(string text, string names, bool ordered = true)
        => Assert.Equal(ordered ? names : string.Join(",", names.Split(',').Order(StringComparer.Ordinal)), ordered ? Names(Find(text)) : string.Join(",", Find(text).Rows.Select(r => r.Name).Order(StringComparer.Ordinal)));

    [Fact]
    public void Who_sits_there_comes_first_and_admin_accounts_last()
    {
        var all = Find("");
        Assert.Equal(["here", "here", "here", "here", "away", "away"], all.Rows.Select(r => r.Group));
        Assert.Equal("Administrator", all.Rows[3].Name);
        Assert.Equal(["Mia Muster", "Max Muster"], all.Rows.Skip(4).Select(r => r.Name)); // getrennt vor offline
        Assert.Equal(Yesterday.ToUnixTimeMilliseconds(), all.Rows[5].Since);
        Assert.True(all.Rows[5].Running);
        Assert.Null(all.Rows[0].Since);
        Assert.Equal(["here", "here", "here", "here"], Find("", here: true).Rows.Select(r => r.Group));
    }

    [Theory]
    [InlineData("büro", "Tag: Büro")]
    [InlineData("sn-4711", "Seriennummer: SN-4711")]
    [InlineData("192.0.2.10", "IP: 192.0.2.10")]
    [InlineData("flur", "Notiz: Drucker steht im Flur")]
    [InlineData("nord-01", null)] // steht sichtbar da
    public void A_hit_explains_itself(string text, string? why) => Assert.Equal(why, Assert.Single(Find(text).Rows).Why);

    [Fact]
    public void Own_fields_count_too()
    {
        var hit = Assert.Single(Find("kasse", places: new Dictionary<Guid, string> { [Karla.Id] = "Aufgabe: Kasse" }).Rows);
        Assert.Equal(("Karla Probe", "Aufgabe: Kasse"), (hit.Name, hit.Why));
    }

    [Fact]
    public void A_contact_brings_the_devices_of_the_site()
    {
        var greta = Find("greta");
        Assert.Equal("Greta Platzhalter", Assert.Single(greta.Contacts).Name);
        Assert.Equal(["here", "more"], greta.Rows.Select(r => r.Group));
        Assert.Equal(("Greta Platzhalter", "Name passt zum Ansprechpartner"), (greta.Rows[0].Name, greta.Rows[0].Why));
        Assert.Equal("Weitere Geräte am Standort Werk Nord", greta.More);
        // Ohne Standort gehört der Ansprechpartner zum ganzen Kunden. Niemand heißt so, also sind dessen Geräte das Ergebnis.
        var rosa = Find("rosa");
        Assert.Equal(["here", "here", "away"], rosa.Rows.Select(r => r.Group));
        Assert.All(rosa.Rows, r => Assert.Equal("Kanzlei Beispiel", r.Customer));
        Assert.Null(rosa.More);
    }

    [Theory]
    [InlineData("030 5550101", "Greta Platzhalter")]
    [InlineData("+49 30 5550-101", "Greta Platzhalter")]
    [InlineData("0049305550101", "Greta Platzhalter")]
    [InlineData("0151/5550202", "Rosa Leitung")]
    [InlineData("rosa@kanzlei.example", "Rosa Leitung")]
    [InlineData("rosa kanzlei", "Rosa Leitung")]
    [InlineData("555", "")] // zu kurz
    [InlineData("empfang", "")] // eine Aufgabe allein meint niemanden
    [InlineData("example", "")]
    public void Contacts_by_phone_mail_and_name(string text, string names) => Assert.Equal(names, string.Join(",", Find(text).Contacts.Select(c => c.Name)));

    [Fact]
    public void Devices_without_chat_say_why()
    {
        var off = Assert.Single(Find("nord").Off);
        Assert.Equal(("NORD-SRV", "Der Chat ist für dieses Gerät ausgeschaltet."), (off.Hostname, off.Reason));
        Assert.True(off.Disabled);
        Assert.Empty(Find("kanzlei").Off);
    }

    [Theory]
    [InlineData("olga.vorlage", "Olga Vorlage")]
    [InlineData("anna-lena.muster", "Anna-Lena Muster")]
    [InlineData("o.vorlage", "o.vorlage")]
    [InlineData("kasse01", "kasse01")]
    [InlineData("svc.backup.2", "svc.backup.2")]
    public void A_missing_name_is_read_from_the_account(string account, string name) => Assert.Equal(name, ChatTargets.Guess(account));

    [Fact]
    public void Long_lists_are_cut_but_counted()
    {
        var many = Enumerable.Range(0, ChatTargets.MaxRows + 20).Select(i => At($"PC-{i:000}", Metall, Nord, true, null, new Person($"PC\\u{i:000}", $"U{i:000}", "active"))).ToList();
        var found = ChatTargets.Match("", [], many, [], false);
        Assert.Equal((ChatTargets.MaxRows, many.Count), (found.Rows.Count, found.Total));
    }

    [Fact]
    public void Names_of_devices_and_people_stay_as_they_are()
    {
        var before = Texts.Current;
        try
        {
            Texts.Current = new(new LanguageStore().Find("en")!, DateStyle.German);
            var greta = Find("büro").Rows[0];
            Assert.Equal("Tag: Büro", greta.Why);
            Assert.Equal("Name matches the contact", Find("greta").Rows[0].Why);
            var json = System.Text.Json.JsonSerializer.Serialize(greta with { Hostname = "Drucker", Name = "Alle Kunden" }, Texts.Web);
            Assert.Contains("\"Drucker\"", json);
            Assert.Contains("\"Alle Kunden\"", json);
        }
        finally { Texts.Current = before; }
    }
}
