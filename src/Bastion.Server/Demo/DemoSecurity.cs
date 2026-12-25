using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Beispiele für die Bereiche ab 0.78.0: Laufzeitumgebungen, Programmnutzung, Akku, Secure-Boot-Zertifikate, Härtung, Überwachungsrichtlinien, App-Zugriffe.</summary>
internal static partial class DemoAreas
{
    private static void Newer(DemoMachine m, DateTimeOffset now, Dictionary<string, object> d)
    {
        d[SystemAreas.RuntimeArea] = Runtimes(m);
        if (m.Windows && !m.IsServer || m.Mac) d[SystemAreas.UsageArea] = Usage(m, now);
        if (m.Laptop || m.Windows && !m.IsServer) d["sys.battery"] = Battery(m);
        if (!m.Windows) return;
        d["sys.secureboot"] = SecureBoot(m);
        d["sys.hardening"] = Hardening(m);
        d["sys.audit"] = Audit(m);
        d["sys.privacy"] = Privacy(m);
    }

    private static JsonArray Runtimes(DemoMachine m)
    {
        const string Columns = "title kind version arch maker path product cycle system";
        if (m.Mac) return Rows(Columns, ["Python 3.14", "Python", "3.14.2", "64", "Python Software Foundation", "/Library/Frameworks/Python.framework/Versions/3.14", "python", "3.14"]);
        if (!m.Windows)
            return Rows(Columns, [["Python 3", "Python", m.Os == "ubuntu" ? "3.12.3" : "3.13.5", null, null, "/usr/bin/python3", "python", m.Os == "ubuntu" ? "3.12" : "3.13", "1"],
                .. When(m.Has("docker"), [".NET-Laufzeit 8", ".NET", "8.0.22", null, "Microsoft", "/usr/share/dotnet/shared/Microsoft.NETCore.App/8.0.22", "dotnet", "8"])]);
        const string Shared = @"C:\Program Files\dotnet\shared\";
        return Rows(Columns, [
            .. When(m.Index % 2 == 0, [".NET Desktop 10", ".NET", "10.0.1", "64", "Microsoft", Shared + @"Microsoft.WindowsDesktop.App\10.0.1", "dotnet", "10"]),
            .. When(m.Index % 3 != 1, [".NET Desktop 8", ".NET", "8.0.22", "64", "Microsoft", Shared + @"Microsoft.WindowsDesktop.App\8.0.22", "dotnet", "8"]),
            .. When(m.Behind > 0, [".NET Desktop 6", ".NET", "6.0.36", "64", "Microsoft", Shared + @"Microsoft.WindowsDesktop.App\6.0.36", "dotnet", "6"]),
            .. When(m.Has("iis"), ["ASP.NET Core 8", ".NET", "8.0.22", "64", "Microsoft", Shared + @"Microsoft.AspNetCore.App\8.0.22", "dotnet", "8"]),
            [m.Os is "w10" or "s2019" ? ".NET Framework 4.8" : ".NET Framework 4.8.1", ".NET Framework", m.Os is "w10" or "s2019" ? "4.8.04084" : "4.8.09221", null, "Microsoft", null, "netfx", m.Os is "w10" or "s2019" ? "4.8" : "4.8.1"],
            .. When(m.Index % 4 == 3, ["Java 21", "Java", "21.0.9", "64", "Eclipse Adoptium", @"C:\Program Files\Eclipse Adoptium\jre-21.0.9.10-hotspot", "temurin", "21"]),
            .. When(m.Behind == 2 || m.Has("sql"), ["Java 8", "Java", "1.8.0_391", "32", "Oracle Corporation", @"C:\Program Files (x86)\Java\jre-1.8", "oracle", "8"]),
            ["Windows PowerShell 5.1", "PowerShell", m.IsServer ? "5.1.20348.4294" : "5.1.26100.7462", null, "Microsoft", @"C:\Windows\System32\WindowsPowerShell\v1.0", "winps", "5.1", "1"],
            .. When(m.IsServer, m.Behind > 0 ? ["PowerShell 7.4", "PowerShell", "7.4.6", null, "Microsoft", @"C:\Program Files\PowerShell\7", "pwsh", "7.4"] : ["PowerShell 7.6", "PowerShell", "7.6.1", null, "Microsoft", @"C:\Program Files\PowerShell\7", "pwsh", "7.6"]),
            .. When(m.Cores == 24, ["Python 3.13", "Python", "3.13.11", "64", "Python Software Foundation", @"C:\Program Files\Python313", "python", "3.13"]),
            .. When(m.Index % 7 == 4, ["Python 3.9", "Python", "3.9.13", "64", "Python Software Foundation", @"C:\Program Files\Python39", "python", "3.9"]),
            ["Visual C++ v14", "Visual C++", m.Behind == 2 ? "14.42.34433.0" : "14.50.35719.0", "64", "Microsoft Corporation", null, "vcredist", "14"],
            .. When(m.Index % 5 == 2 || m.Behind == 2, ["Visual C++ 2013", "Visual C++", "12.0.40664.0", "32", "Microsoft Corporation", null, "vcredist", "12"])]);
    }

    private static JsonArray Usage(DemoMachine m, DateTimeOffset now) => Rows("title last version maker installed size", [.. DemoInventory.Software(m, now)
        .Where(s => !s.Name.StartsWith("Bastion", StringComparison.Ordinal) && !s.Name.Contains("Redistributable", StringComparison.Ordinal) && !s.Name.StartsWith("Druckertreiber", StringComparison.Ordinal))
        .Select((s, i) =>
        {
            // Die meisten Programme laufen täglich, ein paar liegen seit Monaten brach, von einem kennt Windows keinen Start.
            int? days = ((i * 5 + m.Index * 3) % 11) switch { 7 => 118 + m.Index % 40, 8 => 214 + m.Index % 70, 9 => 395 + m.Index * 3, 10 => null, var n => n % 4 };
            return new object?[] { s.Name, days is { } ago ? now.AddDays(-ago) : null, s.Version, s.Publisher, s.Installed is { } day ? new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero) : null, s.SizeBytes };
        }).OrderBy(r => r[1] is DateTimeOffset at ? at.ToUnixTimeMilliseconds() : 0)]);

    private static JsonArray Battery(DemoMachine m)
    {
        if (!m.Laptop) return [];
        var health = m.Mac ? 91 : new[] { 97, 88, 74, 52 }[m.Index % 4];
        var design = m.Mac ? 72_400 : m.Cores == 16 ? 80_000 : 57_000;
        return Rows("title state tone health cycles full design maker kind serial", [m.Mac ? "Akku" : "BX-57WH", health >= 80 ? "Gut" : health >= 60 ? "Nachgelassen" : "Verbraucht", health >= 80 ? "ok" : health >= 60 ? "warn" : "bad", health,
            m.Mac ? 143 : (100 - health) * 17 + 21, design * health / 100, design, m.Mac ? "Apple" : "Beispiel Akkutechnik", "Lithium-Polymer", $"{40210 + m.Index * 7}"]);
    }

    private static JsonArray SecureBoot(DemoMachine m)
    {
        const string Columns = "title state tone windows kek uefi boot note rom step";
        if (m.Behind == 2) return Rows(Columns, ["Aus", "Secure Boot ist aus", "warn", "Fehlt", "Fehlt", "Fehlt", "Alt (2011)", "Solange Secure Boot aus ist, stellt Windows die Zertifikate nicht um.", "Fehlt", "Nicht begonnen"]);
        if (m.Virtual) return Rows(Columns, ["An", "Vorhanden", "ok", "Vorhanden", "Vorhanden", "Nicht nötig", "Neu (2023)", null, "Nicht nötig", "Abgeschlossen"]);
        if (m.Behind == 0) return Rows(Columns, ["An", "Vorhanden", "ok", "Vorhanden", "Vorhanden", "Vorhanden", "Neu (2023)", null, "Vorhanden", "Abgeschlossen"]);
        return m.Index % 2 == 0
            ? Rows(Columns, ["An", "Teilweise", "warn", "Vorhanden", "Fehlt", "Vorhanden", "Alt (2011)", "Das Zertifikat für Windows ist da, die Umstellung ist aber noch nicht abgeschlossen.", "Fehlt", "Läuft"])
            : Rows(Columns, ["An", "Fehlen", "bad", "Fehlt", "Fehlt", "Fehlt", "Alt (2011)", "Das Gerät hat nur die Zertifikate von 2011. Nötig sind aktuelle Windows-Updates und oft eine neue Firmware (BIOS).", "Fehlt", "Nicht begonnen"]);
    }

    private static JsonArray Hardening(DemoMachine m)
    {
        var (good, old) = (m.Joined && m.Behind == 0, m.Behind == 2);
        const string Signature = "Ohne Pflicht zur Signatur lassen sich Zugriffe auf Freigaben unterwegs verändern oder weiterreichen.";
        object?[] Asr(string title, string id, bool basic) => [title, "ASR-Regel", good ? "Blockiert" : m.Joined ? "Nur protokolliert" : "Nicht eingerichtet", good ? "ok" : m.Joined ? "info" : basic ? "warn" : null,
            basic ? "Von Microsoft für alle Geräte empfohlen. Wirkt nur, wenn Defender der aktive Virenschutz ist." : "Wirkt nur, wenn Defender der aktive Virenschutz ist. Vor dem Blockieren erst protokollieren lassen.", m.Joined ? "Gruppenrichtlinie" : null, id];
        return Rows("title kind state tone note origin ident", [
            ["Benutzerkontensteuerung (UAC)", "Anmeldung", m.Has("pos") ? "An, fragt aber nie nach" : "An", m.Has("pos") ? "bad" : "ok", "Fragt nach, bevor ein Programm Administratorrechte bekommt."],
            ["NTLM bei der Anmeldung", "Anmeldung", old ? "Sendet auch altes LM oder NTLM" : good ? "Nur NTLMv2" : "Sendet nur NTLMv2", old ? "bad" : "ok", "Die alten Verfahren LM und NTLMv1 lassen sich in kurzer Zeit knacken.", good || old ? null : "Vorgabe von Windows"],
            ["NTLM zu anderen Servern", "Anmeldung", good ? "Wird nur protokolliert" : "Erlaubt", good ? "info" : null, "NTLM lässt sich an andere Server weiterreichen. Sicherer ist Kerberos, manche ältere Geräte brauchen aber NTLM."],
            ["Kennwörter im Arbeitsspeicher (WDigest)", "Anmeldung", "Geschützt", "ok", "Mit WDigest liegt das Kennwort lesbar im Arbeitsspeicher und lässt sich dort stehlen."],
            ["LLMNR", "Namensauflösung", good ? "Aus" : "An", good ? "ok" : "warn", "Fragt im ganzen Netz nach Namen, die der DNS-Server nicht kennt. Angreifer antworten darauf und fangen Anmeldungen ab.", good ? "Gruppenrichtlinie" : "Vorgabe von Windows"],
            ["NetBIOS über TCP/IP", "Namensauflösung", good && m.IsServer ? "Aus" : "An", good && m.IsServer ? "ok" : "warn", "Vorgänger von LLMNR mit derselben Schwäche. Nur sehr alte Geräte brauchen es noch."],
            ["SMB-Signatur, eigene Freigaben", "Netzwerk", m.Has("dc") || good ? "Pflicht" : "Nicht Pflicht", m.Has("dc") || good ? "ok" : "warn", Signature],
            ["SMB-Signatur, fremde Freigaben", "Netzwerk", m.Os is "w11" or "s2025" ? "Pflicht" : "Nicht Pflicht", m.Os is "w11" or "s2025" ? "ok" : "warn", Signature],
            Asr("Angreifbare signierte Treiber", "56a863a9-875e-4185-98a7-b882c64b5ce5", true), Asr("Diebstahl von Anmeldedaten aus Windows (LSASS)", "9e6c4e1f-7d60-472f-ba1a-a39ef669e4b2", true),
            Asr("Dauerhaftes Einnisten über WMI", "e6db77e5-3df2-4cf1-b95a-636979351e5b", true), Asr("Office startet andere Programme", "d4f940ab-401b-4efc-aadc-ad5f3c50688a", false),
            Asr("Ausführbare Dateien aus E-Mails", "be9ba2d9-53ea-4cdc-84e5-9b1eeee46550", false), Asr("Verschleierte Skripte", "5beb7efe-fd9a-4556-801d-275e5ffc04cc", false)]);
    }

    private static JsonArray Audit(DemoMachine m)
    {
        var good = m.Joined && m.IsServer;
        object?[] Row(string title, string kind, string wanted, string normal, string? why) => [title, kind, good ? wanted : normal, good || normal == wanted ? "ok" : "warn", wanted, why];
        return Rows("title kind state tone wanted note", [
            Row("Kennwort geprüft", "Anmeldungen prüfen", "Erfolg und Fehlschlag", "Nichts", "Zeigt Versuche, Kennwörter zu erraten."), Row("Anmeldung", "An- und Abmeldung", "Erfolg und Fehlschlag", "Erfolg", "Wer hat sich wann angemeldet, und welche Versuche schlugen fehl."),
            ["Abmeldung", "An- und Abmeldung", "Erfolg"], Row("Kontosperrung", "An- und Abmeldung", "Fehlschlag", "Erfolg", "Zeigt gesperrte Konten nach zu vielen falschen Kennwörtern."),
            Row("Anmeldung mit besonderen Rechten", "An- und Abmeldung", "Erfolg", "Erfolg", "Zeigt Anmeldungen von Administratoren."), Row("Benutzerkonten", "Konten verwalten", "Erfolg und Fehlschlag", "Erfolg", "Neue, geänderte und gelöschte Benutzer."),
            Row("Sicherheitsgruppen", "Konten verwalten", "Erfolg", "Erfolg", "Zeigt zum Beispiel, wer zu den Administratoren hinzukam."), Row("Programmstarts", "Programme", "Erfolg", "Nichts", "Jedes gestartete Programm. Die wichtigste Spur bei einem Schadprogramm."),
            Row("Änderung an der Überwachung", "Richtlinien", "Erfolg", "Erfolg", "Zeigt, wenn jemand diese Protokollierung verstellt."), Row("Aufgaben und andere Zugriffe", "Zugriffe", "Erfolg und Fehlschlag", "Nichts", "Zeigt neue und geänderte Aufgaben der Aufgabenplanung."),
            Row("Neue Dienste und Erweiterungen", "System", "Erfolg", "Nichts", "Neu installierte Dienste, ein häufiger Weg für Schadprogramme."), Row("Befehlszeile bei Programmstarts", "Programme", "Ja", "Nein", "Mit welchen Angaben ein Programm gestartet wurde. Kann Kennwörter enthalten, die jemand in der Befehlszeile übergibt."),
            Row("Inhalt von PowerShell-Skripten", "Programme", "Ja", "Nein", "Hält fest, was ein PowerShell-Skript tut, auch wenn es verschleiert ist."),
            ["Größe des Sicherheitsprotokolls", "System", good ? "1 GB" : "20 MB", good ? "ok" : "warn", "Mindestens 192 MB", "Ist das Protokoll voll, überschreibt Windows die ältesten Einträge."]]);
    }

    private static JsonArray Privacy(DemoMachine m)
    {
        if (m.IsServer) return [];
        var person = m.UserAccount;
        const string Desktop = "Desktop-Programm", Store = "Store-App";
        return Rows("title kind state tone accounts type ident", [
            .. When(!m.Has("pos"), ["Microsoft Teams", "Kamera", "Erlaubt", "info", person, Store, "MSTeams_8wekyb3d8bbwe"], ["Zoom.exe", "Kamera", m.Index % 4 == 1 ? "Blockiert" : "Erlaubt", m.Index % 4 == 1 ? "ok" : "info", person, Desktop, @"C:\Program Files\Zoom\bin\Zoom.exe"],
                ["Microsoft Teams", "Mikrofon", "Erlaubt", "info", person, Store, "MSTeams_8wekyb3d8bbwe"], ["Zoom.exe", "Mikrofon", "Erlaubt", "info", person, Desktop, @"C:\Program Files\Zoom\bin\Zoom.exe"], ["Audiorekorder", "Mikrofon", "Fragt nach", null, person, Store, "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe"]),
            .. When(m.Behind == 2, ["AnyDesk.exe", "Mikrofon", "Erlaubt", "info", person, Desktop, @"C:\Program Files (x86)\AnyDesk\AnyDesk.exe"]),
            .. m.Laptop ? When(true, ["Karten", "Standort", "Erlaubt", "info", person, Store, "Microsoft.WindowsMaps_8wekyb3d8bbwe"], ["Wetter", "Standort", "Fragt nach", null, person, Store, "Microsoft.BingWeather_8wekyb3d8bbwe"])
                : When(true, ["Alle Apps", "Standort", "Für das ganze Gerät blockiert", "ok", "Alle Benutzer"])]);
    }
}
