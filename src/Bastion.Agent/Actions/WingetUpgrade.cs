using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Aktualisieren mit winget (ab 0.66.0). „winget list“ zeigt alles, was es am Gerät findet, „--scope machine“ nimmt aber nur maschinenweite
/// Installationen an. Findet winget so nichts, folgt derselbe Befehl ohne Einschränkung und zuletzt im Konto des angemeldeten Benutzers.
/// </summary>
internal static class WingetUpgrade
{
    internal const int NotFound = unchecked((int)0x8A150014), NotApplicable = unchecked((int)0x8A15002B);

    /// <param name="Elsewhere">winget kommt für dieses Programm auf keinem Weg an ein passendes Update.</param>
    internal sealed record Result(int? Code, string? Error, bool Elsewhere = false);

    /// <param name="run">Führt einen Befehl aus, true = im Konto des angemeldeten Benutzers.</param>
    /// <param name="note">Zeile für die mitlaufende Ausgabe.</param>
    internal static async Task<Result> RunAsync(PackageCommand command, bool asUser, Func<PackageCommand, bool, Task<int>> run, Action<string> note)
    {
        // Kennt winget das Programm auf keinem Weg, ist es vermutlich gar nicht mehr da.
        var gone = true;
        bool Missing(int code) { gone &= code != NotApplicable; return code is NotFound or NotApplicable; }
        Result Finished(int code) => new(code, command.IsOk(code) ? null : Explain(code) ?? $"winget meldet {code}.");

        var code = await run(command, asUser);
        if (!Missing(code)) return Finished(code);
        var open = command with { Args = WithoutScope(command.Args) };
        if (open.Args.Length < command.Args.Length)
        {
            note("[hinweis] So findet winget kein passendes Update. Neuer Versuch ohne „--scope“.");
            code = await run(open, asUser);
            if (!Missing(code)) return Finished(code);
        }
        if (!asUser)
        {
            note("[hinweis] Auch so nicht. Neuer Versuch im Konto des angemeldeten Benutzers.");
            var before = code;
            try { code = await run(open, true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                note($"[hinweis] {ex.Message}");
                return new(code, "Für alle Benutzer findet winget dieses Programm nicht. Vermutlich ist es nur für einen Benutzer installiert oder wurde inzwischen entfernt. Bitte noch einmal versuchen, wenn dieser Benutzer angemeldet ist.");
            }
            // Ohne eigenes winget im Konto des Benutzers meldet cmd 1 oder 9009.
            if (!Missing(code) && code is not (1 or 9009)) return Finished(code);
            if (!Missing(code)) code = before;
        }
        if (gone) return new(code, "Winget findet dieses Programm auf dem Gerät nicht. Vermutlich wurde es inzwischen entfernt. Bastion liest die Liste der Programme neu ein.", true);
        return new(code, "Winget findet für dieses Programm kein passendes Update. " + UpdateNotes.Elsewhere + " Bastion zählt es deshalb nicht mehr als offenes Update.", true);
    }

    internal static string[] WithoutScope(string[] args)
    {
        var at = Array.IndexOf(args, "--scope");
        return at < 0 ? args : [.. args[..at], .. args.Skip(at + 2)];
    }

    /// <summary>Häufige Exit-Codes von winget in Worten, null = unbekannt. Quelle: returnCodes.md in microsoft/winget-cli.</summary>
    internal static string? Explain(int code) => unchecked((uint)code) switch
    {
        0x8A150002 => "Winget lehnt einen der Parameter oder seinen Wert ab.",
        0x8A150006 => "Das Installationsprogramm ließ sich nicht starten oder ist mit einem Fehler beendet.",
        0x8A150008 => "Das Installationsprogramm ließ sich nicht herunterladen.",
        0x8A150010 => "Für dieses Gerät gibt es kein passendes Installationsprogramm, zum Beispiel wegen der Architektur oder weil es das Paket nur je Benutzer gibt.",
        0x8A150011 => "Die heruntergeladene Datei passt nicht zur Prüfsumme von winget. Meist hat der Hersteller gerade eine neue Version veröffentlicht, dann hilft es, später noch einmal zu versuchen.",
        0x8A150014 => "Winget findet dieses Programm nicht.",
        0x8A150019 => "Dafür braucht winget Administratorrechte.",
        0x8A15002B => "Winget findet kein passendes Update für dieses Programm.",
        0x8A15002D => "Windows hat das Installationsprogramm bei der Sicherheitsprüfung abgelehnt.",
        0x8A15002E => "Die Datei wurde unvollständig heruntergeladen.",
        0x8A15003A or 0x8A15010F => "Eine Gruppenrichtlinie verbietet die Installation.",
        0x8A15004F => "Die installierte Version ist schon gleich neu oder neuer.",
        0x8A150050 => "Winget kennt die installierte Version nicht und aktualisiert das Programm deshalb nicht.",
        0x8A150056 => "Dieses Programm lässt sich nur im Konto des Benutzers installieren, nicht für alle.",
        0x8A150061 or 0x8A15010D => "Das Programm ist schon in einer anderen Version installiert.",
        0x8A150068 => "Das Programm ist in winget angeheftet und wird deshalb nicht aktualisiert.",
        0x8A150101 or 0x8A150103 or 0x8A150111 => "Das Programm läuft gerade. Bitte schließen und noch einmal versuchen.",
        0x8A150102 => "Es läuft gerade eine andere Installation. Bitte später noch einmal versuchen.",
        0x8A150104 or 0x8A150110 => "Dem Programm fehlt etwas, das es voraussetzt.",
        0x8A150105 => "Auf dem Laufwerk ist zu wenig Platz.",
        0x8A150106 => "Es ist zu wenig Arbeitsspeicher frei.",
        0x8A150107 => "Das Installationsprogramm erreicht das Internet nicht.",
        0x8A15010A => "Vor der Installation muss das Gerät neu gestartet werden.",
        0x8A15010C => "Die Installation wurde am Gerät abgebrochen.",
        0x8A15010E => "Es ist schon eine neuere Version installiert.",
        0x8A150113 => "Das Programm unterstützt dieses Windows nicht.",
        0x8A150114 => "Dieses Programm lässt sich nicht aktualisieren, nur deinstallieren und neu installieren.",
        _ => null,
    };
}

/// <summary>
/// Updates, die winget anzeigt, aber nicht einspielen kann. Sie zählen nicht als offen, stehen am Gerät aber mit einem Hinweis.
/// Gemerkt wird die Version: Erscheint eine neuere, gilt sie wieder als offen.
/// </summary>
internal sealed partial class UpdateNotes(string file)
{
    internal const string Elsewhere = "Solche Programme aktualisieren meist Windows oder der Microsoft Store.";
    private readonly Lock _gate = new();

    // Bausteine für Store-Apps. Windows bringt sie mit den Apps auf den neuesten Stand, winget kann das nicht.
    [GeneratedRegex(@"^Microsoft\.(UI\.Xaml|VCLibs|NET\.Native)\.", RegexOptions.IgnoreCase)] private static partial Regex Framework();

    /// <summary>Merkt sich ein Programm. Welche Version gemeint ist, trägt der nächste Suchlauf ein.</summary>
    public void Add(string id)
    {
        lock (_gate) { var known = Load(); known[id] = ""; Save(known); }
    }

    /// <summary>Nimmt bei den betroffenen Programmen die neue Version heraus und erklärt sie stattdessen.</summary>
    public List<AppVersionDto> Apply(IEnumerable<AppVersionDto> apps)
    {
        lock (_gate)
        {
            var known = Load();
            var kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<AppVersionDto>();
            foreach (var app in apps)
            {
                if (string.IsNullOrEmpty(app.Available)) { list.Add(app); continue; }
                if (Framework().IsMatch(app.Id)) { list.Add(app with { Available = null, Note = $"Verfügbar wäre {app.Available}, das spielt Windows zusammen mit den Store-Apps ein." }); continue; }
                if (!known.TryGetValue(app.Id, out var version) || version.Length > 0 && version != app.Available) { list.Add(app); continue; }
                kept[app.Id] = app.Available;
                list.Add(app with { Available = null, Note = $"Verfügbar wäre {app.Available}, winget kann das hier aber nicht einspielen. {Elsewhere}" });
            }
            if (kept.Count != known.Count || kept.Any(k => known.GetValueOrDefault(k.Key) != k.Value)) Save(kept);
            return list;
        }
    }

    private Dictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) is { } known) return new(known, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private void Save(Dictionary<string, string> known)
    {
        try { File.WriteAllText(file, JsonSerializer.Serialize(known)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
