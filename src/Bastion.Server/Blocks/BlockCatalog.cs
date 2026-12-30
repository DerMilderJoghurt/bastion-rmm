using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Blocks;

/// <summary>Ein fertiger Eingriff am Gerät (ab 0.113.0). Jobs, Workflows und Vorgaben benutzen denselben, ausgeführt wird er wie ein Skript aus der Bibliothek.</summary>
/// <param name="Right">Recht, ohne das niemand ihn anlegen oder ausführen darf.</param>
/// <param name="Platforms">windows, linux, macos.</param>
public sealed record DeviceBlock(string Key, string Label, string Text, string Group, string Icon, string Right, IReadOnlyList<string> Platforms, IReadOnlyList<ScriptInput> Inputs)
{
    /// <summary>Lässt sich als Vorgabe verteilen: nachsehen, durchsetzen, zurückstellen.</summary>
    public bool Holds { get; init; }
    /// <summary>Mehrere Vorgaben dieser Art ergänzen sich auf einem Gerät. Sonst gilt nur die mit der höchsten Priorität.</summary>
    public bool Adds { get; init; }
    /// <summary>Greift spürbar ein, die Oberfläche fragt deshalb vor dem Speichern nach.</summary>
    public bool Disturbs { get; init; }
    public int Seconds { get; init; } = 900;
    /// <summary>Womit er in Jobs und Workflows laufen kann, siehe <see cref="BlockModes"/>. Einer allein steht nicht zur Wahl.</summary>
    public IReadOnlyList<string> Modes { get; init; } = [BlockModes.Apply, BlockModes.Check];
    public IReadOnlyList<MaskField> Mask { get; init; } = [];
    /// <summary>Was über Pflichtfelder hinaus stimmen muss.</summary>
    public Func<IReadOnlyDictionary<string, string>, string?>? Check { get; init; }

    /// <summary>Immer dieselbe, denn Jobs und Vorgaben merken sie sich.</summary>
    public Guid Id { get; } = new(SHA256.HashData(Encoding.UTF8.GetBytes("Bastion.Block." + Key)).AsSpan(0, 16));
    public IndexedScript Script => BlockCatalog.ScriptOf(this);
}

/// <summary>So läuft ein Baustein.</summary>
public static class BlockModes
{
    public const string Input = "was", Apply = "apply", Check = "check", Revert = "revert";
    public static readonly IReadOnlyList<(string Key, string Label)> All = [(Apply, "Ausführen"), (Check, "Nur nachsehen, nichts ändern"), (Revert, "Zurückstellen, was Bastion geändert hat")];
}

/// <summary>Alle Bausteine. Die Skripte dazu stehen in Blocks/Scripts, je Baustein eins für Windows und eins für Linux und macOS.</summary>
public static class BlockCatalog
{
    public const string Settings = "Einstellungen", Site = "Vom Standort", Protect = "Schutz", Care = "Pflege", Setup = "Einrichten", Danger = "Notfall";
    public const int MaxValue = 16_000;
    /// <summary>Beim Sammeln von Adressen über „Nicht vorgeben“: So heißt überall, dass Bastion den Wert in Ruhe lässt.</summary>
    public const string Leave = "Nicht vorgeben";
    private static readonly string[] W = ["windows"], Wl = ["windows", "linux"], All3 = ["windows", "linux", "macos"];

    private const string Gear = "M4 5h16v11H4zM9 20h6M12 16v4", Globe = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18", Print = "M7 9V4h10v5M5 9h14v8h-3v3H8v-3H5zM8 14h8", Drive = "M4 14h16v5H4zM6 5h12l2 9H4zM16 16.500h.01",
        Wifi = "M4 10a12 12 0 0 1 16 0M7 13.500a7.500 7.500 0 0 1 10 0M12 18h.01", Cert = "M6 3h9l4 4v14H6zM9 9h6M9 13h6M9 17h3", Bin = "M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3", Shield = "M12 3l8 4v5c0 5-3.500 8-8 9-4.500-1-8-4-8-9V7z",
        Wall = "M3 5h18v14H3zM3 10h18M3 14.500h18M9 5v5M15 10v4.500M9 14.500V19", Play = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM10 8.500l6 3.500-6 3.500z", Lock = "M6 11h12v9H6zM8.500 11V8a3.500 3.500 0 0 1 7 0v3", Broom = "M14 4l6 6M13 5l-3 3 6 6 3-3M10 8L4 20l12-6",
        Wrench = "M14.700 6.300a4 4 0 0 0-5.400 5.400L3 18l3 3 6.300-6.300a4 4 0 0 0 5.400-5.400l-2.500 2.500-2.500-.500-.500-2.500z", Back = "M4 12a8 8 0 1 0 2.300-5.700M4 4v5h5M12 8v4l3 2", Name = "M4 5h16v14H4zM8 10h8M8 14h5", Cut = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM6 6l12 12", Files = "M5 3h9l5 5v13H5zM14 3v5h5M12 11v6M9 14l3 3 3-3";

    private static ScriptInput Text(string name, string label, string usual = "", bool must = false, string hint = "") => new(name, label, ScriptTypes.Text, usual, must, "", hint);
    private static ScriptInput Number(string name, string label, string usual = "", string hint = "") => new(name, label, ScriptTypes.Number, usual, false, "", hint);
    private static ScriptInput On(string name, string label, bool usual = false, string hint = "") => new(name, label, ScriptTypes.Bool, usual ? "true" : "false", false, "", hint);
    private static ScriptInput Pick(string name, string label, string hint, params string[] options) => new(name, label, ScriptTypes.Choice, options[0], false, "", hint) { Options = options };
    private static ScriptInput Secret(string name, string label, string hint = "") => new(name, label, ScriptTypes.Password, "", false, "", hint);
    private static MaskField[] Long(IReadOnlyList<ScriptInput> inputs, params string[] rows) => [.. inputs.Select(i => new MaskField(i.Name, Kind: rows.Contains(i.Name) ? "long" : "auto"))];

    private static DeviceBlock Block(string key, string label, string text, string group, string icon, string right, string[] platforms, ScriptInput[] inputs, params string[] rows) => new(key, label, text, group, icon, right, platforms, inputs) { Mask = Long(inputs, rows) };
    private static readonly string[] Hold = [BlockModes.Apply, BlockModes.Check, BlockModes.Revert];
    private static string V(IReadOnlyDictionary<string, string> values, string key) => values.GetValueOrDefault(key) ?? "";

    public static readonly IReadOnlyList<DeviceBlock> All =
    [
        // ---- Einstellungen ----
        Block("windows", "Windows-Einstellungen", "Energiesparen, Bildschirmsperre, Schnellstart und Standardprogramme", Settings, Gear, Permissions.BlocksSettings, W,
        [
            Number("bildschirmNetz", "Bildschirm aus nach Minuten, am Netz", hint: "Leer = nicht vorgeben, 0 = nie."), Number("bildschirmAkku", "Bildschirm aus nach Minuten, mit Akku"), Number("standbyNetz", "Energiesparen nach Minuten, am Netz", hint: "Leer = nicht vorgeben, 0 = nie."),
            Number("standbyAkku", "Energiesparen nach Minuten, mit Akku"), Number("sperreNach", "Bildschirm sperren nach Minuten ohne Eingabe", hint: "Gilt für alle Benutzer nach dem nächsten Neustart."), Pick("schnellstart", "Schnellstart", "Aus heißt: Herunterfahren beendet Windows ganz.", Leave, "Aus", "An"),
            Pick("letzterBenutzer", "Letzter Benutzer bei der Anmeldung", "", Leave, "Ausblenden", "Anzeigen"), On("werbung", "Vorschläge und Werbung von Windows ausschalten"),
            Pick("standardBrowser", "Standardbrowser", "Windows übernimmt ihn nur bei neuen Benutzern, in einer Domäne bei jeder Anmeldung.", Leave, "Microsoft Edge", "Google Chrome", "Mozilla Firefox"),
            Pick("standardPdf", "PDF-Dateien öffnen mit", "", Leave, "Microsoft Edge", "Google Chrome", "Mozilla Firefox", "Adobe Acrobat"),
        ]) with { Holds = true, Modes = Hold, Check = v => new[] { "bildschirmNetz", "bildschirmAkku", "standbyNetz", "standbyAkku", "sperreNach" }.Any(k => V(v, k) is { Length: > 0 } n && !(int.TryParse(n, out var m) && m is >= 0 and <= 1440)) ? "Bitte 0 bis 1440 Minuten angeben." : null },
        Block("browser", "Browser", "Startseite, Lesezeichen und Erweiterungen für Edge, Chrome und Firefox", Settings, Globe, Permissions.BlocksSettings, Wl,
        [
            On("edge", "Microsoft Edge", true), On("chrome", "Google Chrome und Chromium", true), On("firefox", "Mozilla Firefox", true), Text("startseite", "Startseite", hint: "Leer = nicht vorgeben."),
            Text("lesezeichen", "Lesezeichen", hint: "Je Zeile: Name; https://…"), Text("lesezeichenOrdner", "Ordner für die Lesezeichen", "Firma"),
            Text("edgeErweiterungen", "Erweiterungen für Edge", hint: "Je Zeile die Kennung aus dem Store, 32 Buchstaben. Sie werden installiert und lassen sich nicht entfernen."), Text("chromeErweiterungen", "Erweiterungen für Chrome", hint: "Je Zeile die Kennung aus dem Store, 32 Buchstaben."),
            Text("firefoxErweiterungen", "Erweiterungen für Firefox", hint: "Je Zeile die Kennung des Add-ons, zum Beispiel uBlock0@raymondhill.net"), On("nurErlaubte", "Alle anderen Erweiterungen sperren"),
        ], "lesezeichen", "edgeErweiterungen", "chromeErweiterungen", "firefoxErweiterungen") with { Holds = true, Modes = Hold, Check = BrowserProblem },
        Block("services", "Dienste müssen laufen", "Bastion startet einen Dienst, der steht, oder hält einen aus", Settings, Play, Permissions.BlocksSettings, All3,
        [
            Text("dienste", "Dienste", must: true, hint: "Je Zeile der kurze Name, zum Beispiel Spooler. Mit einem ! davor muss der Dienst aus sein."), On("autostart", "Beim Systemstart automatisch starten", true),
        ], "dienste") with { Holds = true, Adds = true, Disturbs = true, Modes = Hold },
        // ---- Vom Standort ----
        Block("printers", "Drucker", "Netzwerkdrucker einrichten", Site, Print, Permissions.BlocksSettings, All3,
        [
            Text("drucker", "Drucker", must: true, hint: @"Je Zeile: Name; Adresse; Treiber. Oder eine Freigabe: \\server\drucker. Ohne Treiber nimmt Bastion den allgemeinen Treiber von Windows oder den Druck ohne Treiber unter Linux und macOS."),
        ], "drucker") with { Holds = true, Adds = true, Modes = Hold },
        Block("drives", "Netzlaufwerke", "Werden bei jeder Anmeldung mit dem Konto des Benutzers verbunden", Site, Drive, Permissions.BlocksSettings, W,
        [
            Text("laufwerke", "Netzlaufwerke", must: true, hint: @"Je Zeile: P; \\server\freigabe; Beschriftung"),
        ], "laufwerke") with { Holds = true, Adds = true, Modes = Hold },
        Block("wifi", "WLAN", "Netz und Schlüssel hinterlegen, das Gerät verbindet sich von selbst", Site, Wifi, Permissions.BlocksSettings, All3,
        [
            Text("ssid", "Name des Netzes (SSID)", must: true), Pick("sicherheit", "Sicherheit", "", "WPA2", "WPA3", "Offen"), Secret("schluessel", "Schlüssel", "Bleibt verschlüsselt und steht nie im Verlauf."), On("verborgen", "Das Netz ist verborgen"),
        ]) with { Holds = true, Adds = true, Modes = Hold, Check = v => V(v, "sicherheit") != "Offen" && V(v, "schluessel").Length is 0 or > 0 and < 8 ? "Der Schlüssel braucht mindestens 8 Zeichen." : null },
        Block("certs", "Zertifikate", "Zum Beispiel das eigene Stammzertifikat", Site, Cert, Permissions.BlocksSettings, All3,
        [
            Text("zertifikate", "Zertifikate im Format PEM", must: true, hint: "Beginnt mit -----BEGIN CERTIFICATE-----. Mehrere einfach untereinander. Ein privater Schlüssel gehört hier nicht hinein."),
            Pick("ablage", "Ablage", "Unter Linux und macOS gibt es nur die Stammzertifikate.", "Stammzertifikate", "Zwischenstelle", "Vertrauenswürdige Herausgeber", "Persönlich"),
        ], "zertifikate") with { Holds = true, Adds = true, Modes = Hold, Check = v => V(v, "zertifikate").Contains("PRIVATE KEY", StringComparison.Ordinal) ? "Hier steht ein privater Schlüssel. Bitte nur das Zertifikat einfügen." : V(v, "zertifikate").Contains("BEGIN CERTIFICATE", StringComparison.Ordinal) ? null : "Hier steht kein Zertifikat im Format PEM." },
        // ---- Schutz ----
        Block("programs", "Unerwünschte Programme", "Melden, wenn sie da sind, oder gleich deinstallieren", Protect, Bin, Permissions.BlocksProtect, W,
        [
            Text("programme", "Programme", must: true, hint: "Je Zeile ein Name, so wie er in der Softwareliste steht. Ein * steht für beliebigen Text, zum Beispiel: *Toolbar*"), Text("ausnahmen", "Ausnahmen", hint: "Je Zeile ein Name, auch mit *."),
        ], "programme", "ausnahmen") with { Holds = true, Adds = true, Disturbs = true, Seconds = 3600 },
        Block("defender", "Microsoft Defender", "Schutz einschalten und Ausnahmen für viele Geräte", Protect, Shield, Permissions.BlocksProtect, W,
        [
            On("echtzeit", "Echtzeitschutz einschalten", true), On("cloud", "Schutz über die Cloud einschalten", true), Pick("proben", "Verdächtige Dateien an Microsoft senden", "", Leave, "Nur sichere", "Alle", "Nie"), On("pua", "Unerwünschte Apps blockieren", true),
            On("netzschutz", "Netzwerkschutz einschalten", false, "Blockiert bekannte schädliche Adressen in allen Programmen."), On("usb", "USB-Sticks beim Suchlauf prüfen"),
            Text("pfade", "Ausnahmen: Ordner und Dateien", hint: "Je Zeile ein Pfad. Was hier steht, prüft der Virenscanner nicht mehr."), Text("programme", "Ausnahmen: Programme", hint: "Je Zeile der ganze Pfad zur EXE."), Text("endungen", "Ausnahmen: Dateiendungen", hint: "Je Zeile eine, zum Beispiel .bak"),
        ], "pfade", "programme", "endungen") with { Holds = true, Modes = Hold },
        Block("firewall", "Windows-Firewall", "Einschalten und eigene Regeln verteilen", Protect, Wall, Permissions.BlocksProtect, W,
        [
            On("domaene", "Im Domänennetz einschalten", true), On("privat", "In privaten Netzen einschalten", true), On("oeffentlich", "In öffentlichen Netzen einschalten", true), On("eingehend", "Eingehende Verbindungen ohne Regel blockieren", true),
            Text("regeln", "Eingehend erlauben", hint: "Je Zeile: Name; Port; TCP oder UDP; Adressen. Zum Beispiel: Datenbank; 5432; TCP; 192.168.1.0/24"),
        ], "regeln") with { Holds = true, Modes = Hold, Disturbs = true },
        Block("bitlocker", "BitLocker", "Verschlüsselt erst, wenn der Wiederherstellungsschlüssel in Bastion gespeichert ist", Protect, Lock, Permissions.BlocksProtect, W,
        [
            Pick("verfahren", "Verfahren", "", "XTS-AES 128", "XTS-AES 256"), On("nurBelegt", "Nur belegten Speicher verschlüsseln", true, "Geht viel schneller. Bei gebrauchten Datenträgern lieber alles verschlüsseln."), On("datenlaufwerke", "Auch eingebaute Datenlaufwerke"),
        ]) with { Holds = true, Disturbs = true },
        // ---- Pflege ----
        Block("cleanup", "Aufräumen", "Temporäre Dateien, Papierkorb, Update-Reste und alte Profile. „Nur nachsehen“ zeigt, wie viel frei würde", Care, Broom, Permissions.BlocksCare, All3,
        [
            On("temp", "Temporäre Dateien", true), On("papierkorb", "Papierkorb aller Benutzer"), On("updates", "Reste von Updates", true, "Unter Linux auch Pakete, die niemand mehr braucht."), On("abbilder", "Speicherabbilder, Fehlerberichte und altes Systemprotokoll", true),
            On("windowsAlt", "Vorherige Windows-Installation (Windows.old)", false, "Danach geht der Weg zurück zur alten Version nicht mehr."), On("alteProfile", "Alte Benutzerprofile löschen", false, "Samt allen Dateien darin. Nie ein angemeldetes Profil. Nur unter Windows."),
            Number("profilTage", "Profil unbenutzt seit Tagen", "180"), Text("profileBehalten", "Profile immer behalten", hint: "Je Zeile der Name des Ordners unter C:\\Users."),
        ], "profileBehalten") with { Disturbs = true, Seconds = 3600, Check = v => V(v, "alteProfile") == "true" && !(int.TryParse(V(v, "profilTage") is { Length: > 0 } t ? t : "180", out var days) && days is >= 30 and <= 3650) ? "Alte Profile löscht Bastion erst nach 30 bis 3650 Tagen." : null },
        Block("repair", "Windows reparieren", "Abbild und Systemdateien prüfen und reparieren (DISM und sfc)", Care, Wrench, Permissions.BlocksCare, W,
        [
            On("abbild", "Windows-Abbild reparieren (DISM)", true, "Lädt fehlende Teile von Windows Update."), On("systemdateien", "Systemdateien reparieren (sfc)", true), On("pruefenPlatte", "Dateisystem prüfen"), On("updateDienst", "Windows Update zurücksetzen", false, "Hilft, wenn Updates immer wieder scheitern."),
        ]) with { Seconds = 3600 },
        Block("restorepoint", "Wiederherstellungspunkt", "Vor einer größeren Änderung anlegen", Care, Back, Permissions.BlocksCare, W, [Text("text", "Beschreibung", hint: "Leer = nur „Bastion“.")]) with { Modes = [BlockModes.Apply] },
        // ---- Einrichten ----
        Block("rename", "Umbenennen und Domäne", "Name nach Muster, auf Wunsch gleich in die Domäne", Setup, Name, Permissions.BlocksJoin, All3,
        [
            Text("muster", "Name nach Muster", hint: "Zum Beispiel {Kunde:3}-{Art}-{Seriennummer:6}. Es gehen {Kunde}, {Standort}, {Art} (PC, NB oder SRV) und {Seriennummer}. Die Zahl kürzt, bei der Seriennummer bleibt das Ende. Leer = Name bleibt."),
            Text("domaene", "Domäne beitreten", hint: "Zum Beispiel firma.local. Leer = nicht beitreten."), Text("ou", "Ordner in der Domäne (OU)", hint: "Zum Beispiel OU=PCs,DC=firma,DC=local"), Text("benutzer", "Benutzer für den Beitritt", hint: @"Zum Beispiel FIRMA\beitritt"), Secret("kennwort", "Kennwort", "Bleibt verschlüsselt und steht nie im Verlauf."),
            On("neustart", "Danach neu starten", false, "Der Benutzer sieht eine Minute vorher einen Hinweis."),
        ]) with { Disturbs = true, Check = v => V(v, "muster").Length + V(v, "domaene").Length == 0 ? "Bitte ein Muster oder eine Domäne angeben." : null },
        Block("files", "Dateien verteilen", "Dateien auf Geräte legen, auf Wunsch entpacken und danach etwas ausführen", Setup, Files, Permissions.BlocksFiles, All3,
        [
            Text("dateien", "Dateien", must: true), Text("ziel", "Ordner am Gerät", must: true, hint: "Zum Beispiel C:\\Firma\\Vorlagen. Es gehen %ProgramData% und {Kunde}, {Standort}, {Gerät}. Fehlt der Ordner, legt Bastion ihn an."),
            On("desktop", "Auf den Schreibtisch aller Benutzer", false, "Statt in einen Ordner."), On("entpacken", "ZIP-Dateien entpacken", false, "So lässt sich auch ein ganzer Ordner verteilen."), Pick("vorhanden", "Wenn es die Datei schon gibt", "", "Ersetzen, wenn sie anders ist", "Behalten"),
            On("weiterreichen", "Im Standort weiterreichen", false, "Ein Windows-Gerät lädt vom Server, die anderen am selben Standort holen die Dateien von ihm. Jede Datei wird geprüft."), Text("danach", "Danach ausführen", hint: "Ein Befehl, läuft mit vollen Rechten im Zielordner."),
        ], "danach") with { Holds = true, Adds = true, Modes = Hold, Seconds = 3600, Check = v => BlockFiles.Problem(V(v, "dateien")) },
        // ---- Notfall ----
        Block("isolate", "Gerät isolieren", "Trennt das Gerät vom Netz, nur Bastion bleibt erreichbar. Endet von selbst", Danger, Cut, Permissions.BlocksIsolate, Wl,
        [
            Number("minuten", "Endet von selbst nach Minuten", "240", "Mindestens 5. Am Gerät hebt ein Administrator sie mit der geplanten Aufgabe „Bastion Isolierung aufheben“ auf, unter Linux auch mit einem Neustart."), Text("nachricht", "Nachricht an den Benutzer", "Dieses Gerät wurde aus Sicherheitsgründen vom Netz getrennt. Bitte wende dich an deine IT."),
        ]) with { Disturbs = true, Modes = Hold, Check = v => V(v, "minuten") is { Length: > 0 } m && !(int.TryParse(m, out var n) && n is >= 5 and <= 43200) ? "Bitte 5 Minuten bis 30 Tage angeben." : null },
    ];

    private static string? BrowserProblem(IReadOnlyDictionary<string, string> v)
    {
        bool Address(string t) => Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
        if (V(v, "startseite") is { Length: > 0 } home && !Address(home)) return "Die Startseite braucht eine ganze Adresse mit https://.";
        foreach (var line in Lines(V(v, "lesezeichen"))) if (!Address(line.Split(';')[^1].Trim())) return $"Beim Lesezeichen „{line}“ fehlt die Adresse mit https://.";
        foreach (var line in Lines(V(v, "edgeErweiterungen")).Concat(Lines(V(v, "chromeErweiterungen")))) if (line.Length != 32 || !line.All(c => c is >= 'a' and <= 'p')) return $"„{line}“ ist keine Kennung aus dem Store, sie hat 32 kleine Buchstaben.";
        return null;
    }

    public static IReadOnlyList<string> Lines(string? text) => [.. (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#'))];

    private static readonly Dictionary<string, DeviceBlock> ByKey = All.ToDictionary(b => b.Key);
    private static readonly Dictionary<Guid, DeviceBlock> ById = All.ToDictionary(b => b.Id);
    public static DeviceBlock? Find(string? key) => ByKey.GetValueOrDefault(key ?? "");
    public static DeviceBlock? Find(Guid? id) => id is { } x ? ById.GetValueOrDefault(x) : null;

    /// <summary>Was ein Baustein vom Server braucht, der Benutzer aber nicht eingeben kann.</summary>
    public static readonly IReadOnlyList<ScriptInput> System =
    [
        Text("baustein", "baustein"), Text("modus", "modus"), On("aufraeumen", "aufraeumen"), Text("bekannt", "bekannt"), Secret("quellen", "quellen"), Text("nachbarn", "nachbarn"),
    ];

    private static readonly ConcurrentDictionary<string, IndexedScript> Made = new();
    internal static IndexedScript ScriptOf(DeviceBlock b) => Made.GetOrAdd(b.Key, _ =>
    {
        ScriptInput[] inputs = b.Modes.Count > 1 ? [new(BlockModes.Input, "Was", ScriptTypes.Choice, b.Modes[0]) { Options = b.Modes }, .. b.Inputs] : [.. b.Inputs];
        ScriptDefinition Of(string shell, string end) => new()
        {
            Shell = shell, Seconds = b.Seconds, Platforms = b.Platforms, Script = Read("kopf." + end) + "\n" + Read($"{b.Key}.{end}"), Inputs = inputs, System = System, Mask = [.. b.Modes.Count > 1 ? [new MaskField(BlockModes.Input)] : Array.Empty<MaskField>(), .. b.Mask],
            View = [new("status"), new("table", "rows") { Columns = [new("name", "Was"), new("state", "Ergebnis"), new("text", "Einzelheiten")] }],
        };
        var windows = b.Platforms.Contains("windows") ? Of(ScriptShells.PowerShell, "ps1") : null;
        var unix = b.Platforms.Any(p => p != "windows") ? Of(ScriptShells.Bash, "sh") : null;
        return new IndexedScript(b.Id, b.Label, b.Text, b.Group, true, false, Data.ScriptEntity.Released, "", 0, windows is null ? unix : windows with { Unix = unix }) { Block = b };
    });

    private static string Read(string name)
    {
        using var stream = typeof(BlockCatalog).Assembly.GetManifestResourceStream("block/" + name) ?? throw new InvalidOperationException($"Das Skript {name} fehlt.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    /// <summary>Prüft die Angaben, Kennwörter dürfen dabei fehlen.</summary>
    /// <param name="secret">Eingaben, zu denen ein Kennwort gespeichert ist oder erst beim Lauf kommt.</param>
    public static string? Problem(DeviceBlock b, IReadOnlyDictionary<string, ScriptValue> values)
    {
        // Werte aus Feldern und mit Platzhaltern stehen erst am Gerät fest.
        if (b.Check is null || values.Values.Any(v => v.Mode == ScriptValue.Field || ScriptVault.Sealed(v.Value) || v.Mode == ScriptValue.Fixed && v.Value.Contains('{') && b.Key != "rename")) return null;
        Dictionary<string, string> plain = new(StringComparer.OrdinalIgnoreCase);
        foreach (var i in b.Inputs) plain[i.Name] = values.FirstOrDefault(v => v.Key.Equals(i.Name, StringComparison.OrdinalIgnoreCase)).Value is { Mode: ScriptValue.Fixed } v ? v.Value : i.Default;
        return b.Check(plain);
    }

    /// <summary>Was das Fenster braucht, um nach den Werten zu fragen, schon in der Sprache des Benutzers.</summary>
    /// <param name="mode">false bei Vorgaben, dort entscheidet die Stufe.</param>
    public static object Asking(DeviceBlock b, bool mode = true)
    {
        var d = b.Script.Definition!;
        static string Say(string t) => t.Length == 0 ? t : Texts.Say(t);
        return new
        {
            block = b.Key,
            inputs = d.Inputs.Where(i => mode || i.Name != BlockModes.Input).Select(i => new { i.Name, label = Say(i.Label), i.Type, i.Default, i.Required, i.Field, hint = Say(i.Hint), i.Options, titles = i.Name == BlockModes.Input ? i.Options.Select(o => Say(BlockModes.All.First(m => m.Key == o).Label)) : i.Options.Select(Say) }),
            mask = d.Mask.Where(m => mode || m.Input != BlockModes.Input),
        };
    }
}
