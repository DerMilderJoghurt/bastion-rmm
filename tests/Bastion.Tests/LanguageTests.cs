using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Languages;

namespace Bastion.Tests;

/// <summary>Deutsch und Englisch (0.73.0): Der deutsche Text ist der Schlüssel, übersetzt wird erst beim Ausgeben.</summary>
public partial class LanguageTests
{
    private static readonly Language English = new LanguageStore().Find("en")!;
    private static readonly string Server = Path.Combine(Root(), "src", "Bastion.Server");

    private static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!System.IO.File.Exists(Path.Combine(d.FullName, "CHANGELOG.md"))) d = d.Parent!; return d.FullName; }

    private static Language Sample(params (string De, string En)[] texts) => new("en", "English", "en-GB", texts.ToDictionary(t => t.De, t => t.En));

    private static string InEnglish(Func<string> act, Language? language = null, DateStyle? dates = null)
    {
        var before = Texts.Current;
        try { Texts.Current = new(language ?? English, dates ?? DateStyle.For(null, language ?? English)); return act(); }
        finally { Texts.Current = before; }
    }

    // ---- Mitgelieferte Datei ----

    /// <summary>Steht ein Text zweimal in der Sprachdatei, gewinnt still der letzte.</summary>
    /// <summary>Was in beiden Sprachen gleich heißt, darf kein Muster verändern.</summary>
    [Theory]
    [InlineData("SQL Server")]
    [InlineData("Active Directory")]
    public void Names_stay_as_they_are(string name) => Assert.Equal(name, English.Say(name));

    [Fact]
    public void Kein_Text_steht_doppelt_in_der_Sprachdatei()
    {
        using var file = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(Path.Combine(Root(), "src", "Bastion.Server", "Languages", "en.json")));
        var twice = file.RootElement.GetProperty("texts").EnumerateObject().GroupBy(p => p.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(twice.Count == 0, string.Join("\n", twice));
    }

    [Fact]
    public void Every_english_text_keeps_its_places_and_adds_no_html()
    {
        Assert.True(English.Entries.Count > 9000);
        var bad = English.Entries.Where(e => !LanguageStore.IsSafe(e.Key, e.Value)).Select(e => e.Key).ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Theory]
    [InlineData("Geräte", "Devices", true)]
    [InlineData("Geräte", "<img src=x onerror=alert(1)>", false)]
    [InlineData("Geräte", "\" onmouseover=\"alert(1)", false)]
    [InlineData("Verboten sind < > und \"", "Not allowed: < > and \"", true)]
    [InlineData("Verboten sind < > und \"", "<b onclick=\"alert(1)\">", false)]
    [InlineData("Noch {0} Geräte", "Some devices left", false)]
    public void Uploaded_texts_bring_no_html(string german, string other, bool ok) => Assert.Equal(ok, LanguageStore.IsSafe(german, other));

    [GeneratedRegex("[äöüß]|(?<![A-Za-z])(der|die|das|und|nicht|kein|keine|wird|werden|für|mit|bitte|wurde|noch|auf|ist|alle|aus|neu|neue|neuen|zuerst|jeder|nur|bei|beim|zum|zur|von|ohne|keins|eigenes?|ein|eine|einen|einmal|danach|liste)(?![A-Za-z])", RegexOptions.IgnoreCase)] private static partial Regex LooksGerman();

    // Stehen im Code, nicht auf der Seite.
    private static readonly HashSet<string> NoText = ["ohne.", "nur"];

    /// <summary>Neue Texte in Skripten brauchen eine englische Fassung in Languages/en.json.</summary>
    [Fact]
    public void Every_german_text_in_a_script_has_an_english_one()
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Server, "wwwroot", "js"), "*.js"))
        {
            if (Path.GetFileName(file) is "language.js") continue;
            ScriptTexts.Replace(System.IO.File.ReadAllText(file), t =>
            {
                if (LooksGerman().IsMatch(t) && !NoText.Contains(t) && !LanguageStore.Known.Contains(t)) missing.Add($"{Path.GetFileName(file)}: {t}");
                return null;
            });
        }
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    /// <summary>Dasselbe für feste Texte auf Seiten. Stücke mit eingesetzten Werten prüft das hier nicht.</summary>
    [Fact]
    public void Every_german_text_on_a_page_has_an_english_one()
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Server, "Pages"), "*.cshtml", SearchOption.AllDirectories))
            foreach (Match m in FixedText().Matches(RazorIcon().Replace(RazorComment().Replace(System.IO.File.ReadAllText(file), ""), "")))
            {
                var (from, to) = HtmlTexts.Core(m.Groups[1].Value);
                var text = HtmlTexts.Clean(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value[from..to]));
                if (from < to && text.IndexOfAny(['=', '[']) < 0 && LooksGerman().IsMatch(text) && !LanguageStore.Known.Contains(text)) missing.Add($"{Path.GetFileName(file)}: {text}");
            }
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    [GeneratedRegex(@"(?:</?[a-z][a-z0-9]*(?: [^<>]*)?>|(?:placeholder|title|aria-label)="")([^<>@{}""]+)(?=</?[a-z]|"")")] private static partial Regex FixedText();
    // Ein Symbol vor dem Text: der Text dahinter ist trotzdem fest.
    [GeneratedRegex(@"@Html\.Raw\((?:[^()""]|""[^""]*""|\((?:[^()""]|""[^""]*"")*\))*\)")] private static partial Regex RazorIcon();
    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)] private static partial Regex RazorComment();

    [Fact]
    public void Every_page_shell_sets_the_language()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Server, "Pages"), "*.cshtml", SearchOption.AllDirectories))
        {
            var source = System.IO.File.ReadAllText(file);
            if (!source.Contains("<html", StringComparison.Ordinal)) continue;
            Assert.Contains("lang=\"@Texts.Current.Language.Code\"", source);
            if (source.Contains("<script src", StringComparison.Ordinal)) Assert.True(source.IndexOf("_Language", StringComparison.Ordinal) is var at and > 0 && at < source.IndexOf("<script src", StringComparison.Ordinal), file);
        }
    }

    // ---- Texte erkennen ----

    [Theory]
    [InlineData("Dienst Spooler wurde beendet.", "Service Spooler was stopped.")]
    [InlineData("Fehlgeschlagen: Zeitüberschreitung", "Failed: Timeout")]
    [InlineData("Gelöscht · Fertig", "Deleted · Done")]
    [InlineData("Fertig, Gelöscht", "Done, Deleted")]
    [InlineData("Fertig, Unbekannt", "Fertig, Unbekannt")] // Aufzählung nur, wenn jedes Wort bekannt ist
    [InlineData("Netzplan und Zugänge", "Netzplan und Zugänge")] // ein Name, kein Text
    [InlineData("3 und 4", "3 and 4")]
    [InlineData("Nur die Kasse nicht anfassen", "Nur die Kasse nicht anfassen")] // lieber ganz deutsch als halb
    [InlineData("  Fertig: ", "  Done: ")]
    [InlineData("Tag „Fertig“ gelöscht.", "Tag “Fertig” deleted.")] // in Anführungszeichen stehen Namen
    [InlineData("4 und 5 · Fertig", "4 and 5 · Done")]
    [InlineData("", "")]
    public void Finds_texts_with_values(string german, string expected)
    {
        var language = Sample(("Dienst {0} wurde beendet.", "Service {0} was stopped."), ("Fehlgeschlagen: {0}", "Failed: {0}"), ("Zeitüberschreitung", "Timeout"), ("Gelöscht", "Deleted"), ("Fertig", "Done"),
            ("{0} und {1}", "{0} and {1}"), ("Nur {0}", "Only {0}"), ("Tag „{0}“ gelöscht.", "Tag “{0}” deleted."));
        Assert.Equal(expected, language.Say(german));
        Assert.Equal(german, Language.German.Say(german));
    }

    [Fact]
    public void Several_sentences_are_translated_one_by_one()
        => Assert.Equal("Ubuntu 24.04 LTS gets updates until 01.04.2029 (without Ubuntu Pro). New version: Ubuntu 26.04 LTS.", English.Say("Ubuntu 24.04 LTS bekommt Updates bis zum 01.04.2029 (ohne Ubuntu Pro). Neue Version: Ubuntu 26.04 LTS."));

    [Fact] // ab 0.105.0
    public void A_value_does_not_swallow_the_next_sentence()
    {
        var language = Sample(("Zusammen {0}.", "{0} in total."), ("Sie bleiben.", "They stay."), ("{0} nicht {1}", "{0} not {1}"), ("Der zweite Server ist {0}.", "The second server is {0}."), ("Grund: {0}", "Reason: {0}"));
        Assert.Equal("9,2 GB in total. They stay.", language.Say("Zusammen 9,2 GB. Sie bleiben."));
        Assert.Equal("The second server is DC-02. They stay.", language.Say("Der zweite Server ist DC-02. Sie bleiben."));
        // Was der Hersteller schreibt, darf mehrere Sätze lang sein.
        Assert.Equal("Reason: Access denied. Try again.", language.Say("Grund: Access denied. Try again."));
    }

    [Theory] // ab 0.89.0
    [InlineData("Mindestens 10 Zeichen → Mindestens 12 Zeichen, darin mindestens 1 Großbuchstabe, 2 Zahlen, 1 Sonderzeichen", "At least 10 characters → At least 12 characters, including at least 1 uppercase letter, 2 digits, 1 special character")]
    [InlineData("nach 5 Fehlversuchen für 15 Minuten → nach 3 Fehlversuchen bis zur Freigabe", "after 5 failed attempts for 15 minutes → after 3 failed attempts until unlocked")]
    [InlineData("alle 6 Stunden → täglich um 03:30 Uhr", "every 6 hours → daily at 03:30")]
    [InlineData("die gerade benutzte Adresse → https://rmm.example.de", "the address currently in use → https://rmm.example.de")]
    [InlineData("Büro Nord → Büro Süd", "Büro Nord → Büro Süd")]
    public void Before_and_after_are_translated_part_by_part(string german, string expected) => Assert.Equal(expected, English.Say(german));

    [Theory]
    [InlineData("am 05.03.2026 um 14:07", "gb", "on 05/03/2026, 14:07")]
    [InlineData("am 05.03.2026 um 14:07", "us", "on 03/05/2026, 2:07 PM")]
    [InlineData("am 05.03.2026 um 14:07", "iso", "on 2026-03-05 14:07")]
    [InlineData("am 05.03.2026 um 14:07", "de", "on 05.03.2026 um 14:07")]
    [InlineData("am 05.03.2026.", "gb", "on 05/03/2026.")]
    [InlineData("am 10.0.19045.1", "gb", "on 10.0.19045.1")]
    [InlineData("am 1.234 GB", "gb", "on 1,234 GB")]
    [InlineData("am 1,5 GB", "gb", "on 1.5 GB")]
    public void Dates_and_numbers_follow_the_language(string german, string style, string expected)
        => Assert.Equal(expected, InEnglish(() => Texts.Say(german), Sample(("am {0}", "on {0}")), DateStyle.All.First(d => d.Key == style)));

    // ---- HTML und Skripte ----

    [Fact]
    public void Html_translates_only_what_people_read()
    {
        var language = Sample(("Speichern", "Save"), ("Name", "Label"), ("Mehr & weniger", "More & less"));
        var state = new HtmlTexts.State();
        Assert.Equal("<button class=\"Speichern\" title=\"Save\" data-x='Name'> Save </button><!-- Speichern --><p>More &amp; less</p><style>Name{}</style>",
            language.Html("<button class=\"Speichern\" title=\"Speichern\" data-x='Name'> Speichern </button><!-- Speichern --><p>Mehr &amp; weniger</p><style>Name{}</style>", ref state));
        // Ein Stück darf mitten in einem Attribut enden.
        state = new();
        Assert.Equal("<a title=\"", language.Html("<a title=\"", ref state));
        Assert.Equal("Save\" href=\"Name\">Label", language.Html("Speichern\" href=\"Name\">Name", ref state));
    }

    [Theory]
    [InlineData("a('Name')", "a('Label')")]
    [InlineData("if (x === 'Name') y = 'Name';", "if (x === 'Name') y = 'Label';")]
    [InlineData("q.closest('Name'); x['Name']; ({ 'Name': 'Name', z: 'Name' })", "q.closest('Name'); x['Name']; ({ 'Name': 'Label', z: 'Label' })")]
    [InlineData("for (const [a, b] of [['Name', 1], ['Name', 2]]) {}", "for (const [a, b] of [['Label', 1], ['Label', 2]]) {}")]
    [InlineData("b.append(...[['Name', 1]]); return ['Name'];", "b.append(...[['Label', 1]]); return ['Label'];")]
    [InlineData("x ? 'Name' : 'Name'", "x ? 'Label' : 'Label'")]
    [InlineData("// 'Name'\n/Name'/.test(x); /* 'Name' */ 'Name'", "// 'Name'\n/Name'/.test(x); /* 'Name' */ 'Label'")]
    [InlineData("`${n} Dateien von ${`${m}`}`", "`${n} files of ${`${m}`}`")]
    [InlineData("`<b title=\"Name\">${x}</b>`", "`<b title=\"Label\">${x}</b>`")]
    [InlineData("'Das geht'", "'It\\'s fine'")]
    public void Scripts_keep_names_and_comparisons(string source, string expected)
    {
        var language = Sample(("Name", "Label"), ("{0} Dateien von {1}", "{0} files of {1}"), ("Das geht", "It's fine"));
        Assert.Equal(expected, ScriptTexts.Replace(source, language.Find));
    }

    /// <summary>Razor teilt lange Stücke alle 1024 Zeichen, auch mitten im Wort.</summary>
    [Fact]
    public void A_text_split_by_razor_is_still_found()
    {
        var html = "<p>" + new string('x', 1000) + "</p><b>Diese Seite ist gesperrt.</b>";
        var language = Sample(("Diese Seite ist gesperrt.", "This page is locked."));
        var done = InEnglish(() => { var texts = new PageTexts(); return texts.Literal(html[..1024]) + texts.Literal(html[1024..]) + texts.Rest(); }, language);
        Assert.Equal(html.Replace("Diese Seite ist gesperrt.", "This page is locked."), done);
    }

    [Fact]
    public void Json_translates_texts_but_no_names()
    {
        var language = Sample(("Drucker", "Printers"), ("Fertig", "Done"));
        Assert.Equal("""{"name":"Drucker","label":"Printers","raw":"Fertig","message":"Done"}""", InEnglish(() => Texts.Json(new Reply("Drucker", "Drucker", "Fertig", "Fertig")), language));
        Assert.Equal("""{"name":"Drucker","label":"Drucker","raw":"Fertig","message":"Fertig"}""", Texts.Json(new Reply("Drucker", "Drucker", "Fertig", "Fertig")));
    }

    private sealed record Reply(string Name, string Label, [property: AsIs] string Raw, string Message);

    // ---- Eigene Dateien ----

    private static byte[] File(string language, string? name, Dictionary<string, string> texts) => JsonSerializer.SerializeToUtf8Bytes(new { language, name, locale = "", texts });

    [Fact]
    public void An_uploaded_file_only_brings_safe_texts()
    {
        var (file, error, skipped) = LanguageStore.Check(File("fr", " Français ", new() { ["Speichern"] = "Enregistrer", ["Gibt es nicht"] = "x", ["Gerät"] = "<b>Appareil</b>", ["{0} Geräte"] = "Appareils", ["Kunde"] = "" }));
        Assert.Null(error);
        Assert.Equal(("fr", "Français", 1), (file!.Language, file.Name, file.Texts.Count));
        Assert.Equal(["Gibt es nicht", "Gerät", "{0} Geräte"], skipped);
    }

    [Theory]
    [InlineData("{", "kein gültiges JSON")]
    [InlineData("[]", "kein gültiges JSON")]
    [InlineData("{}", "keine Sprachdatei")]
    [InlineData("""{"language":"","texts":{"Speichern":"x"}}""", "Kennung")]
    [InlineData("""{"language":"../x","texts":{"Speichern":"x"}}""", "Kennung")]
    [InlineData("""{"language":"de","texts":{"Speichern":"x"}}""", "fest eingebaut")]
    [InlineData("""{"language":"fr","texts":{"Speichern":""}}""", "keine einzige")]
    public void A_broken_file_says_why(string json, string part)
    {
        var (file, error, _) = LanguageStore.Check(Encoding.UTF8.GetBytes(json));
        Assert.Null(file);
        Assert.Contains(part, error);
    }

    /// <summary>Auswahl in Workflows, Zuweisungen, fertigen Aktionen und Jobs steht nur als Daten im Code, nicht in einer Seite.</summary>
    [Fact]
    public void Choices_from_the_catalogs_are_translated()
    {
        IEnumerable<string?> texts =
        [
            .. Bastion.Server.Workflows.WorkflowCatalog.Triggers.SelectMany(t => new[] { t.Label, t.Group }),
            .. Bastion.Server.Workflows.WorkflowCatalog.Steps.SelectMany(t => new[] { t.Label, t.Group }),
            .. Bastion.Server.Jobs.JobHolidays.Modes.Select(m => m.Label), Bastion.Server.Jobs.JobHolidays.Regions[1].Label,
            .. Bastion.Server.Assignments.AssignmentFilter.Fields.SelectMany(f => new[] { f.Label, f.Group }),
        ];
        Assert.Empty(texts.OfType<string>().Where(t => t.Length > 0 && NeedsWords(t) && English.Say(t) == t).Distinct());
        static bool NeedsWords(string t) => System.Text.RegularExpressions.Regex.IsMatch(t, @"\b(und|oder|der|die|das|mit|für|nicht|ist|läuft|jedes|Gerät|neues|eigenes)\b|[äöüß]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>Was in einem mehrzeiligen Feld steht, kommt beim Speichern zurück. Übersetzt wäre „24.12.“ danach „24/12“.</summary>
    [Fact]
    public void Text_fields_show_what_was_saved()
    {
        List<string> wrong = [];
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Server, "Pages"), "*.cshtml", SearchOption.AllDirectories))
        {
            // Fertige Vorschläge auf Deutsch dürfen übersetzt werden.
            if (Path.GetFileName(file) is "_ChatRule.cshtml" or "Outages.cshtml") continue;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(System.IO.File.ReadAllText(file), "<textarea[^<]*?>@(?!Data\\()[^<\n]+</textarea>"))
                wrong.Add($"{Path.GetFileName(file)}: {m.Value}");
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public void The_template_holds_every_text_and_can_be_uploaded_again()
    {
        var store = new LanguageStore();
        using var template = JsonDocument.Parse(store.Export(null)!);
        Assert.Equal(LanguageStore.Known.Count, template.RootElement.GetProperty("texts").EnumerateObject().Count());
        var (file, error, skipped) = LanguageStore.Check(store.Export("en"));
        Assert.Null(error);
        Assert.Empty(skipped);
        Assert.Equal(LanguageStore.Known.Count, file!.Texts.Count);
        Assert.Null(store.Export("de"));
        Assert.Empty(store.State(English).Missing);
    }
}
