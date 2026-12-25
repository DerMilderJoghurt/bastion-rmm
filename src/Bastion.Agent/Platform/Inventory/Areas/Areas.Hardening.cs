using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>Secure-Boot-Zertifikate, Härtung, Überwachungsrichtlinien und App-Rechte (ab 0.83.0). Bastion liest hier nur, es ändert nichts.</summary>
internal static partial class Areas
{
    /// <summary>Liest einen Wert unter HKEY_LOCAL_MACHINE, null = nicht gesetzt.</summary>
    [SupportedOSPlatform("windows")]
    private static object? Machine(string path, string name) { using var key = Registry.LocalMachine.OpenSubKey(path); var value = key?.GetValue(name); return value is string ? key!.Text(name) : value; }

    // ---- Secure Boot ----
    /// <param name="Has">Zertifikat → vorhanden, null = ließ sich nicht lesen.</param>
    /// <param name="Capable">1 = neues Zertifikat ist da, 2 = und Windows hat damit gestartet.</param>
    internal sealed record SecureBootFacts(bool On, string? Status, int Error, int Capable, IReadOnlyDictionary<string, bool>? Has);

    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? SecureBoot()
    {
        const string Root = @"SYSTEM\CurrentControlSet\Control\SecureBoot";
        // Ohne UEFI gibt es den Schlüssel nicht.
        if (Machine(Root + @"\State", "UEFISecureBootEnabled") is not int on) return null;
        Dictionary<string, bool>? has = null;
        try
        {
            // In den Listen der Firmware stehen die Zertifikate im Klartext mit ihrem Namen.
            var row = Script("""
                function names($v) { [System.Text.Encoding]::ASCII.GetString((Get-SecureBootUEFI $v -ErrorAction Stop).bytes) }
                $db = names 'db'; $kek = names 'kek'
                add @{ windows = $db.Contains('Windows UEFI CA 2023'); uefi = $db.Contains('Microsoft UEFI CA 2023'); rom = $db.Contains('Microsoft Option ROM UEFI CA 2023'); old = $db.Contains('Microsoft Corporation UEFI CA 2011'); kek = $kek.Contains('KEK 2K CA 2023') }
                """, 60).FirstOrDefault();
            if (row is not null) has = new[] { "windows", "uefi", "rom", "old", "kek" }.ToDictionary(k => k, k => row.Text(k) == "Ja");
        }
        // Manche Firmware gibt die Listen nicht heraus. Dann bleibt, was Windows selbst zur Umstellung notiert.
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.Text.Json.JsonException) { SystemInventory.Notice?.Invoke("Secure-Boot-Zertifikate", ex.Message); }
        return [SecureBootRow(new(on == 1, Machine(Root + @"\Servicing", "UEFICA2023Status") as string, Machine(Root + @"\Servicing", "UEFICA2023Error") as int? ?? 0, Machine(Root + @"\Servicing", "WindowsUEFICA2023Capable") as int? ?? 0, has))];
    }

    internal static AreaRow SecureBootRow(SecureBootFacts f)
    {
        bool? Has(string key) => f.Has?.GetValueOrDefault(key);
        static string? Word(bool? there) => there switch { true => "Vorhanden", false => "Fehlt", null => null };
        var windows = f.Has is null ? f.Capable > 0 ? true : null : Has("windows");
        // Das Zertifikat für Programme anderer Hersteller kommt nur auf Geräte, die schon dem alten vertrauen.
        var foreign = Has("old") == true || Has("uefi") == true;
        var updated = f.Status == "Updated" || windows == true && Has("kek") == true && f.Capable == 2 && (!foreign || Has("uefi") == true);
        var (state, tone, note) = !f.On ? ("Secure Boot ist aus", "warn", "Solange Secure Boot aus ist, stellt Windows die Zertifikate nicht um.")
            : updated ? ("Vorhanden", "ok", null)
            : f.Error != 0 ? ("Fehler bei der Umstellung", "bad", "Windows konnte die Zertifikate nicht eintragen. Oft hilft eine neue Firmware (BIOS) vom Hersteller.")
            : f.Status == "InProgress" ? ("Umstellung läuft", "info", "Windows stellt gerade um, dafür sind mehrere Neustarts nötig.")
            : windows == true ? ("Teilweise", "warn", "Das Zertifikat für Windows ist da, die Umstellung ist aber noch nicht abgeschlossen.")
            : windows is null && f.Status is null ? ("Unbekannt", null, "Windows meldet dazu nichts. Es fehlen vermutlich neuere Windows-Updates.")
            : ("Fehlen", "bad", (string?)"Das Gerät hat nur die Zertifikate von 2011. Nötig sind aktuelle Windows-Updates und oft eine neue Firmware (BIOS).");
        return new(("title", f.On ? "An" : "Aus"), ("state", state), ("tone", tone), ("windows", Word(windows)), ("kek", Word(Has("kek"))), ("uefi", f.Has is not null && !foreign ? "Nicht nötig" : Word(Has("uefi"))),
            ("rom", f.Has is not null && !foreign ? "Nicht nötig" : Word(Has("rom"))), ("boot", f.Capable == 2 ? "Neu (2023)" : f.Status is null && f.Capable == 0 ? null : "Alt (2011)"), ("note", note),
            ("step", f.Status switch { "Updated" => "Abgeschlossen", "InProgress" => "Läuft", "NotStarted" => "Nicht begonnen", _ => null }), ("error", f.Error == 0 ? null : "0x" + f.Error.ToString("X8", CultureInfo.InvariantCulture)));
    }

    // ---- Härtung ----
    private const string Accounts = "Anmeldung", Names = "Namensauflösung", AsrRules = "ASR-Regel", ByPolicy = "Gruppenrichtlinie", ByIntune = "Intune", ByDevice = "Dieses Gerät", ByDefault = "Vorgabe von Windows";

    [SupportedOSPlatform("windows")]
    private static List<AreaRow> Hardening()
    {
        bool? netbios = null;
        using (var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces"))
            foreach (var name in cards?.GetSubKeyNames() ?? []) { using var card = cards!.OpenSubKey(name); netbios = netbios == true || card?.GetValue("NetbiosOptions") is not 2; }
        var rows = HardeningRows(Machine, netbios);
        // Ohne Defender gibt es die Regeln nicht.
        if (!HasService("WinDefend")) return rows;
        var set = new Dictionary<string, (int Mode, string Origin)>(StringComparer.OrdinalIgnoreCase);
        void From(string path, string origin) { using var key = Registry.LocalMachine.OpenSubKey(path); foreach (var id in key?.GetValueNames() ?? []) if (int.TryParse(key!.GetValue(id)?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var mode)) set[id.Trim('{', '}')] = (mode, origin); }
        From(@"SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\ASR\Rules", ByDevice);
        foreach (var (id, mode) in IntuneRules(Machine(@"SOFTWARE\Policies\Microsoft\Windows Defender\Policy Manager", "ASRRules") as string)) set[id] = (mode, ByIntune);
        From(@"SOFTWARE\Policies\Microsoft\Windows Defender\Windows Defender Exploit Guard\ASR\Rules", ByPolicy);
        rows.AddRange(AsrRows(set));
        return rows;
    }

    /// <summary>„Kennung=1|Kennung=2“.</summary>
    internal static IEnumerable<(string Id, int Mode)> IntuneRules(string? text)
        => (text ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Split('=')).Where(p => p.Length == 2 && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .Select(p => (p[0].Trim('{', '}', ' '), int.Parse(p[1], CultureInfo.InvariantCulture)));

    /// <param name="netbios">Mindestens eine Netzwerkkarte nutzt NetBIOS, null = keine Netzwerkkarten.</param>
    internal static List<AreaRow> HardeningRows(Func<string, string, object?> read, bool? netbios)
    {
        const string System = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", Lsa = @"SYSTEM\CurrentControlSet\Control\Lsa";
        int? Of(string path, string name) => read(path, name) as int?;
        var rows = new List<AreaRow>();
        void Add(string title, string kind, (string State, string? Tone) x, string note, string? origin = null) => rows.Add(new(("title", title), ("kind", kind), ("state", x.State), ("tone", x.Tone), ("note", note), ("origin", origin)));

        var asks = Of(System, "ConsentPromptBehaviorAdmin") ?? 5;
        Add("Benutzerkontensteuerung (UAC)", Accounts, Of(System, "EnableLUA") == 0 ? ("Aus", "bad") : asks == 0 ? ("An, fragt aber nie nach", "bad") : Of(System, "PromptOnSecureDesktop") == 0 ? ("An, ohne abgedunkelten Bildschirm", "warn") : asks is 1 or 2 ? ("An, fragt immer nach", "ok") : ("An", "ok"),
            "Fragt nach, bevor ein Programm Administratorrechte bekommt.");

        var level = Of(Lsa, "LmCompatibilityLevel");
        Add("NTLM bei der Anmeldung", Accounts, level switch { null => ("Sendet nur NTLMv2", "ok"), < 3 => ("Sendet auch altes LM oder NTLM", "bad"), 5 => ("Nur NTLMv2", "ok"), _ => ("Sendet nur NTLMv2", "ok") },
            "Die alten Verfahren LM und NTLMv1 lassen sich in kurzer Zeit knacken.", level is null ? ByDefault : null);
        Add("NTLM zu anderen Servern", Accounts, Of(Lsa + @"\MSV1_0", "RestrictSendingNTLMTraffic") switch { 2 => ("Blockiert", "ok"), 1 => ("Wird nur protokolliert", "info"), _ => ("Erlaubt", null) },
            "NTLM lässt sich an andere Server weiterreichen. Sicherer ist Kerberos, manche ältere Geräte brauchen aber NTLM.");
        Add("Kennwörter im Arbeitsspeicher (WDigest)", Accounts, Of(@"SYSTEM\CurrentControlSet\Control\SecurityProviders\WDigest", "UseLogonCredential") == 1 ? ("Im Klartext", "bad") : ("Geschützt", "ok"),
            "Mit WDigest liegt das Kennwort lesbar im Arbeitsspeicher und lässt sich dort stehlen.");

        var multicast = Of(@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "EnableMulticast");
        Add("LLMNR", Names, multicast == 0 ? ("Aus", "ok") : ("An", "warn"), "Fragt im ganzen Netz nach Namen, die der DNS-Server nicht kennt. Angreifer antworten darauf und fangen Anmeldungen ab.", multicast is null ? ByDefault : ByPolicy);
        if (netbios is { } on) Add("NetBIOS über TCP/IP", Names, on ? ("An", "warn") : ("Aus", "ok"), "Vorgänger von LLMNR mit derselben Schwäche. Nur sehr alte Geräte brauchen es noch.");

        const string Signed = "RequireSecuritySignature";
        const string Why = "Ohne Pflicht zur Signatur lassen sich Zugriffe auf Freigaben unterwegs verändern oder weiterreichen.";
        (string, string?) Signature(int? value) => value switch { 1 => ("Pflicht", "ok"), 0 => ("Nicht Pflicht", "warn"), _ => ("Wie von Windows vorgegeben", null) };
        Add("SMB-Signatur, eigene Freigaben", "Netzwerk", Signature(Of(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", Signed)), Why);
        Add("SMB-Signatur, fremde Freigaben", "Netzwerk", Signature(Of(@"SYSTEM\CurrentControlSet\Services\LanmanWorkstation\Parameters", Signed)), Why);
        return rows;
    }

    /// <summary>Alle Regeln aus „Attack surface reduction rules reference“ von Microsoft, Stand Dezember 2026. Basic: von Microsoft immer empfohlen.</summary>
    internal static readonly (string Id, string Title, bool Basic)[] Asr =
    [
        ("56a863a9-875e-4185-98a7-b882c64b5ce5", "Angreifbare signierte Treiber", true),
        ("9e6c4e1f-7d60-472f-ba1a-a39ef669e4b2", "Diebstahl von Anmeldedaten aus Windows (LSASS)", true),
        ("e6db77e5-3df2-4cf1-b95a-636979351e5b", "Dauerhaftes Einnisten über WMI", true),
        ("7674ba52-37eb-4a4f-a9a1-f0f9a1619a2c", "Adobe Reader startet andere Programme", false),
        ("d4f940ab-401b-4efc-aadc-ad5f3c50688a", "Office startet andere Programme", false),
        ("be9ba2d9-53ea-4cdc-84e5-9b1eeee46550", "Ausführbare Dateien aus E-Mails", false),
        ("01443614-cd74-433a-b99e-2ecdc07bfc25", "Unbekannte und seltene Programme", false),
        ("5beb7efe-fd9a-4556-801d-275e5ffc04cc", "Verschleierte Skripte", false),
        ("d3e037e1-3eb8-44c8-a917-57927947596d", "JavaScript und VBScript starten Heruntergeladenes", false),
        ("3b576869-a4ec-4529-8536-b80a7769e899", "Office legt ausführbare Dateien an", false),
        ("75668c1f-73b5-4cf0-bb93-3ecf5cb7cc84", "Office greift in andere Programme ein", false),
        ("26190899-1602-49e8-8b27-eb1d0a1ce869", "Outlook startet andere Programme", false),
        ("d1e49aac-8f56-4280-b9ba-993a6d77406c", "Programmstarts über PsExec und WMI", false),
        ("33ddedf1-c6e0-47cb-833e-de6133960387", "Neustart in den abgesicherten Modus", false),
        ("b2b3f03d-6a65-4f7b-a9c7-1c7ef74a9ba4", "Unsignierte Programme von USB-Sticks", false),
        ("c0033c00-d16d-4114-a5a0-dc9b3a7d2ceb", "Kopierte oder nachgemachte Systemprogramme", false),
        ("a8f5898e-1dc8-49a9-9878-85004b8a61e6", "Webshells auf Servern", false),
        ("92e97fa1-2edf-4476-bdd6-9dd0b4dddc7b", "Office-Makros rufen Windows-Funktionen auf", false),
        ("c1db55ab-c21a-4637-bb3f-a12568109d35", "Zusätzlicher Schutz vor Erpressungssoftware", false),
    ];

    internal static IEnumerable<AreaRow> AsrRows(IReadOnlyDictionary<string, (int Mode, string Origin)> set) => Asr.Select(r =>
    {
        var there = set.TryGetValue(r.Id, out var rule);
        var (state, tone) = !there || rule.Mode == 5 ? ("Nicht eingerichtet", r.Basic ? "warn" : null) : rule.Mode switch { 1 => ("Blockiert", "ok"), 6 => ("Warnt", "ok"), 2 => ("Nur protokolliert", "info"), _ => ("Aus", r.Basic ? "warn" : null) };
        return new AreaRow(("title", r.Title), ("kind", AsrRules), ("state", state), ("tone", tone), ("origin", there ? rule.Origin : null), ("ident", r.Id),
            ("note", r.Basic ? "Von Microsoft für alle Geräte empfohlen. Wirkt nur, wenn Defender der aktive Virenschutz ist." : "Wirkt nur, wenn Defender der aktive Virenschutz ist. Vor dem Blockieren erst protokollieren lassen."));
    });

    // ---- Überwachungsrichtlinien ----
    private const string Logons = "An- und Abmeldung", Konten = "Konten verwalten", Objects = "Zugriffe", Changes = "Richtlinien", Processes = "Programme", Systems = "System", Verify = "Anmeldungen prüfen", Directory_ = "Active Directory", Rights = "Rechte";

    /// <summary>Unterkategorien nach [MS-GPAC], die letzten zwei Stellen der ersten Gruppe unterscheiden sie. Want: 1 = Erfolg, 2 = Fehler, 3 = beides nach der Sicherheitsbasis von Microsoft, 0 = keine Empfehlung.</summary>
    internal static readonly (int Id, string Title, string Kind, int Want, string? Why)[] Audits =
    [
        (0x3F, "Kennwort geprüft", Verify, 3, "Zeigt Versuche, Kennwörter zu erraten."), (0x42, "Kerberos-Anmeldung", Verify, 0, null), (0x40, "Kerberos-Ticket für Dienste", Verify, 0, null), (0x41, "Andere Prüfungen", Verify, 0, null),
        (0x15, "Anmeldung", Logons, 3, "Wer hat sich wann angemeldet, und welche Versuche schlugen fehl."), (0x16, "Abmeldung", Logons, 0, null), (0x17, "Kontosperrung", Logons, 2, "Zeigt gesperrte Konten nach zu vielen falschen Kennwörtern."),
        (0x1B, "Anmeldung mit besonderen Rechten", Logons, 1, "Zeigt Anmeldungen von Administratoren."), (0x1C, "Andere An- und Abmeldungen", Logons, 3, "Zum Beispiel Remotedesktop-Sitzungen, die getrennt und wieder verbunden werden."), (0x49, "Gruppenmitgliedschaft", Logons, 1, "Zeigt, in welchen Gruppen das Konto bei der Anmeldung war."),
        (0x43, "Netzwerkrichtlinienserver", Logons, 0, null), (0x47, "Ansprüche von Benutzern und Geräten", Logons, 0, null), (0x18, "IPsec-Hauptmodus", Logons, 0, null), (0x19, "IPsec-Schnellmodus", Logons, 0, null), (0x1A, "IPsec, erweiterter Modus", Logons, 0, null),
        (0x35, "Benutzerkonten", Konten, 3, "Neue, geänderte und gelöschte Benutzer."), (0x37, "Sicherheitsgruppen", Konten, 1, "Zeigt zum Beispiel, wer zu den Administratoren hinzukam."), (0x36, "Computerkonten", Konten, 0, null), (0x38, "Verteilergruppen", Konten, 0, null), (0x39, "Anwendungsgruppen", Konten, 0, null), (0x3A, "Andere Kontoänderungen", Konten, 0, null),
        (0x2B, "Programmstarts", Processes, 1, "Jedes gestartete Programm. Die wichtigste Spur bei einem Schadprogramm."), (0x2C, "Programm beendet", Processes, 0, null), (0x48, "Geräte angesteckt (Plug and Play)", Processes, 1, "Zeigt zum Beispiel angesteckte USB-Sticks."), (0x2D, "Verschlüsselte Benutzerdaten (DPAPI)", Processes, 0, null), (0x2E, "Aufrufe aus dem Netz (RPC)", Processes, 0, null), (0x4A, "Geänderte Rechte eines Programms", Processes, 0, null),
        (0x2F, "Änderung an der Überwachung", Changes, 1, "Zeigt, wenn jemand diese Protokollierung verstellt."), (0x30, "Änderung an der Anmeldung", Changes, 1, "Zum Beispiel geänderte Kennwortregeln."), (0x32, "Regeln der Windows-Firewall", Changes, 3, "Neue und geänderte Regeln der Firewall."), (0x34, "Andere Richtlinien", Changes, 2, "Fehlgeschlagene Änderungen an Richtlinien."), (0x31, "Änderung an Berechtigungen", Changes, 0, null), (0x33, "Regeln der Filterplattform", Changes, 0, null),
        (0x27, "Aufgaben und andere Zugriffe", Objects, 3, "Zeigt neue und geänderte Aufgaben der Aufgabenplanung."), (0x24, "Freigaben", Objects, 3, "Zugriffe auf freigegebene Ordner."), (0x44, "Freigaben, jede Datei", Objects, 2, "Verweigerte Zugriffe auf Dateien in Freigaben."), (0x45, "Wechselmedien", Objects, 3, "Zugriffe auf USB-Sticks und externe Platten."), (0x1D, "Dateien und Ordner", Objects, 0, null), (0x1E, "Registrierung", Objects, 0, null),
        (0x1F, "Kernelobjekte", Objects, 0, null), (0x20, "Kontendatenbank (SAM)", Objects, 0, null), (0x21, "Zertifikatdienste", Objects, 0, null), (0x22, "Von Anwendungen gemeldet", Objects, 0, null), (0x23, "Geöffnete Objekte", Objects, 0, null), (0x25, "Verworfene Pakete der Firewall", Objects, 0, null), (0x26, "Verbindungen durch die Firewall", Objects, 0, null), (0x46, "Zentrale Zugriffsrichtlinien", Objects, 0, null),
        (0x28, "Besondere Rechte benutzt", Rights, 3, "Wenn ein Programm weitreichende Rechte einsetzt."), (0x29, "Einfache Rechte benutzt", Rights, 0, null), (0x2A, "Andere Rechte benutzt", Rights, 0, null),
        (0x10, "Start, Ende und Uhrzeit", Systems, 1, "Start und Herunterfahren, dazu geänderte Uhrzeit."), (0x11, "Neue Dienste und Erweiterungen", Systems, 1, "Neu installierte Dienste, ein häufiger Weg für Schadprogramme."), (0x12, "Unversehrtheit des Systems", Systems, 3, "Beschädigte oder veränderte Systemdateien."), (0x13, "IPsec-Treiber", Systems, 0, null), (0x14, "Andere Systemereignisse", Systems, 3, "Zum Beispiel, ob die Firewall lief."),
        (0x3B, "Verzeichnis gelesen", Directory_, 0, null), (0x3C, "Verzeichnis geändert", Directory_, 0, null), (0x3D, "Replikation", Directory_, 0, null), (0x3E, "Replikation, ausführlich", Directory_, 0, null),
    ];

    [SupportedOSPlatform("windows")]
    private static List<AreaRow> AuditPolicy()
    {
        var found = ReadAuditPolicy([.. Audits.Select(a => a.Id)]);
        var rows = AuditRows(found);
        // Ohne die Befehlszeile und den Inhalt der Skripte fehlt bei einem Vorfall das Wichtigste.
        var line = Machine(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit", "ProcessCreationIncludeCmdLine_Enabled") is 1;
        rows.Add(new(("title", "Befehlszeile bei Programmstarts"), ("kind", Processes), ("state", line ? "Ja" : "Nein"), ("tone", line ? "ok" : "warn"), ("wanted", "Ja"), ("note", "Mit welchen Angaben ein Programm gestartet wurde. Kann Kennwörter enthalten, die jemand in einen Befehl schreibt.")));
        var blocks = Machine(@"SOFTWARE\Policies\Microsoft\Windows\PowerShell\ScriptBlockLogging", "EnableScriptBlockLogging") is 1;
        rows.Add(new(("title", "Inhalt von PowerShell-Skripten"), ("kind", Processes), ("state", blocks ? "Ja" : "Nein"), ("tone", blocks ? "ok" : "warn"), ("wanted", "Ja"), ("note", "Hält fest, was ein PowerShell-Skript tut, auch wenn es verschleiert ist.")));
        var size = Machine(@"SOFTWARE\Policies\Microsoft\Windows\EventLog\Security", "MaxSize") is int kb && kb > 0 ? kb * 1024L : Machine(@"SYSTEM\CurrentControlSet\Services\EventLog\Security", "MaxSize") is int bytes ? (uint)bytes : 20L << 20;
        rows.Add(new(("title", "Größe des Sicherheitsprotokolls"), ("kind", Systems), ("state", size >> 20 is var mb && mb >= 1024 ? $"{mb / 1024} GB" : $"{mb} MB"), ("tone", size >= 192L << 20 ? "ok" : "warn"), ("wanted", "Mindestens 192 MB"), ("note", "Ist es voll, überschreibt Windows die ältesten Einträge. Bei wenig Platz reicht es oft nur für Stunden.")));
        return rows;
    }

    /// <param name="found">Nummer → 0 = nichts, 1 = Erfolg, 2 = Fehler, 3 = beides.</param>
    internal static List<AreaRow> AuditRows(IReadOnlyDictionary<int, int> found)
    {
        static string Word(int mode) => mode switch { 1 => "Erfolg", 2 => "Fehlschlag", 3 => "Erfolg und Fehlschlag", _ => "Nichts" };
        return [.. Audits.Where(a => found.ContainsKey(a.Id)).Select(a =>
        {
            var mode = found[a.Id] & 3;
            return new AreaRow(("title", a.Title), ("kind", a.Kind), ("state", Word(mode)), ("tone", a.Want == 0 ? null : (mode & a.Want) == a.Want ? "ok" : "warn"), ("wanted", a.Want == 0 ? null : Word(a.Want)), ("note", a.Why));
        })];
    }

    [StructLayout(LayoutKind.Sequential)] private struct AuditInformation { public Guid SubCategory; public uint Mode; public Guid Category; }
    [DllImport("advapi32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.U1)] private static extern bool AuditQuerySystemPolicy([In] Guid[] categories, uint count, out IntPtr policy);
    [DllImport("advapi32.dll")] private static extern void AuditFree(IntPtr buffer);

    /// <summary>Direkt aus Windows, denn auditpol gibt alles in der Sprache des Systems aus.</summary>
    [SupportedOSPlatform("windows")]
    private static Dictionary<int, int> ReadAuditPolicy(int[] ids)
    {
        var result = new Dictionary<int, int>();
        // Einzeln, weil ältere Ausgaben von Windows nicht jede Unterkategorie kennen und sonst die ganze Abfrage scheitert.
        foreach (var id in ids)
        {
            if (!AuditQuerySystemPolicy([AuditGuid(id)], 1, out var policy) || policy == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                if (error is 5 or 1314) throw new InvalidOperationException("Windows verweigert den Zugriff auf die Überwachungsrichtlinien.");
                continue;
            }
            try { result[id] = (int)Marshal.PtrToStructure<AuditInformation>(policy).Mode; } finally { AuditFree(policy); }
        }
        return result;
    }

    internal static Guid AuditGuid(int id) => new($"0CCE92{id:X2}-69AE-11D9-BED3-505054503030");

    // ---- Kamera, Mikrofon, Standort ----
    private static readonly (string Key, string Title)[] Senses = [("webcam", "Kamera"), ("microphone", "Mikrofon"), ("location", "Standort")];

    /// <param name="Person">null = gilt für das ganze Gerät.</param>
    /// <param name="App">null = der Schalter für alle Apps, „NonPackaged“ = der für alle Desktop-Programme.</param>
    internal sealed record Consent(string Sense, string? Person, string? App, bool Desktop, string? Value);

    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? AppAccess()
    {
        const string Store = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
        using (var root = Registry.LocalMachine.OpenSubKey(Store)) if (root is null) return null;
        var all = new List<Consent>();
        foreach (var (key, _) in Senses) all.Add(new(key, null, null, false, Machine($@"{Store}\{key}", "Value") as string));
        all.AddRange(PerUser("App-Zugriffe", Store, (p, root) =>
        {
            var list = new List<Consent>();
            foreach (var (key, _) in Senses)
            {
                using var sense = root.OpenSubKey(key);
                if (sense is null) continue;
                list.Add(new(key, p.Name, null, false, sense.Text("Value")));
                foreach (var app in sense.GetSubKeyNames())
                {
                    using var entry = sense.OpenSubKey(app);
                    if (app == "NonPackaged")
                    {
                        list.Add(new(key, p.Name, app, true, entry?.Text("Value")));
                        foreach (var program in entry?.GetSubKeyNames() ?? []) { using var x = entry!.OpenSubKey(program); list.Add(new(key, p.Name, program, true, x?.Text("Value"))); }
                    }
                    else list.Add(new(key, p.Name, app, false, entry?.Text("Value")));
                }
            }
            return list;
        }));
        return AccessRows(all);
    }

    internal static List<AreaRow> AccessRows(IReadOnlyList<Consent> all)
    {
        var rows = new List<AreaRow>();
        foreach (var (key, title) in Senses)
        {
            var part = all.Where(c => c.Sense == key).ToList();
            if (part.FirstOrDefault(c => c is { Person: null, App: null })?.Value == "Deny")
                rows.Add(new(("title", "Alle Apps"), ("kind", title), ("state", "Für das ganze Gerät blockiert"), ("tone", "ok"), ("accounts", "Alle Benutzer")));
            foreach (var app in part.Where(c => c is { Person: not null, App: not null and not "NonPackaged" }).GroupBy(c => (App: c.App!.ToUpperInvariant(), c.Desktop, State: State(c))).OrderBy(g => AppName(g.First()), StringComparer.OrdinalIgnoreCase))
            {
                var first = app.First();
                rows.Add(new(("title", AppName(first)), ("kind", title), ("state", app.Key.State.Item1), ("tone", app.Key.State.Item2), ("accounts", string.Join('\n', app.Select(c => c.Person).Distinct().Order(StringComparer.OrdinalIgnoreCase))),
                    ("type", first.Desktop ? "Desktop-Programm" : "Store-App"), ("ident", first.Desktop ? first.App!.Replace('#', '\\') : first.App)));
            }

            // Der Schalter für das ganze Gerät sperrt alles, danach zählt der des Benutzers, bei Desktop-Programmen dazu der gemeinsame.
            (string, string?) State(Consent c)
                => part.Any(x => x is { Person: null, App: null, Value: "Deny" }) ? ("Blockiert, für alle aus", "ok")
                    : part.Any(x => x.Person == c.Person && x.App is null && x.Value == "Deny") || c.Desktop && part.Any(x => x.Person == c.Person && x.App == "NonPackaged" && x.Value == "Deny") ? ("Blockiert, beim Benutzer aus", "ok")
                    : c.Value switch { "Deny" => ("Blockiert", "ok"), "Prompt" => ("Fragt nach", null), "Allow" => ("Erlaubt", "info"), _ when c.Desktop => ("Erlaubt", "info"), _ => ("Fragt nach", null) };
        }
        return rows;
    }

    private static readonly Dictionary<string, string> KnownApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.WindowsCamera"] = "Windows-Kamera", ["MSTeams"] = "Microsoft Teams", ["Microsoft.WindowsMaps"] = "Karten", ["Microsoft.BingWeather"] = "Wetter", ["Microsoft.WindowsSoundRecorder"] = "Audiorekorder",
        ["Microsoft.Windows.Photos"] = "Fotos", ["Microsoft.YourPhone"] = "Smartphone-Link", ["Microsoft.549981C3F5F10"] = "Cortana", ["Microsoft.Copilot"] = "Microsoft Copilot", ["Microsoft.ScreenSketch"] = "Snipping Tool",
        ["Microsoft.XboxGamingOverlay"] = "Xbox Game Bar", ["microsoft.windowscommunicationsapps"] = "Mail und Kalender", ["Microsoft.OutlookForWindows"] = "Outlook (neu)", ["Microsoft.Win32WebViewHost"] = "WebView-Host", ["Microsoft.WebMediaExtensions"] = "Webmedien",
    };

    /// <summary>„Hersteller.App_kennung“ → „App“, „C:#Program Files#App#app.exe“ → „app.exe“.</summary>
    internal static string AppName(Consent c)
    {
        if (c.Desktop) return c.App!.Split('#')[^1];
        var name = c.App!.Split('_')[0];
        return KnownApps.GetValueOrDefault(name) ?? (name.IndexOf('.') is > 0 and var dot && dot < name.Length - 1 ? name[(dot + 1)..] : name);
    }
}
