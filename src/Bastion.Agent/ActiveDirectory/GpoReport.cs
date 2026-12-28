using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>
/// Macht aus dem Bericht einer Gruppenrichtlinie (Get-GPOReport, XML) eine Liste zum Lesen. Jeder Baustein von Windows hat dort sein eigenes Format. Die häufigen
/// bekommen einen passenden Text, der Rest erscheint mit den Namen aus dem Bericht, damit nichts verschwiegen wird.
/// </summary>
internal static class GpoReport
{
    private const int MaxSettings = 1500, MaxValue = 600;

    public static GpoContentDto Parse(string xml)
    {
        XElement root;
        try { root = XDocument.Parse(xml[Math.Max(0, xml.IndexOf('<'))..]).Root!; }
        catch (System.Xml.XmlException) { return new([], [], "Der Bericht von Windows ließ sich nicht lesen."); }
        return new(Side(root, "Computer"), Side(root, "User"));
    }

    private static XElement? Child(XElement? e, string name) => e?.Elements().FirstOrDefault(c => c.Name.LocalName == name);
    private static string? Text(XElement? e, string name) => Child(e, name)?.Value.Trim() is { Length: > 0 } v ? v : null;
    private static string? Attr(XElement? e, string name) => e?.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value is { Length: > 0 } v ? v : null;

    private static List<GpoSectionDto> Side(XElement root, string side)
    {
        var sections = new List<(string Title, GpoSettingDto Setting)>();
        foreach (var data in Child(root, side)?.Elements().Where(e => e.Name.LocalName == "ExtensionData") ?? [])
        {
            var area = Area(Text(data, "Name") ?? "Weitere Einstellungen");
            if (Child(data, "Extension") is not { } extension) continue;
            foreach (var e in extension.Elements())
            {
                if (sections.Count >= MaxSettings) break;
                sections.AddRange(Read(area, e));
            }
        }
        return [.. sections.GroupBy(s => s.Title).Select(g => new GpoSectionDto(g.Key, [.. g.Select(s => s.Setting)]))];
    }

    private static string Area(string name) => name switch
    {
        "Registry" => "Administrative Vorlagen", "Security" => "Sicherheitseinstellungen", "Scripts" => "Skripts", "Software Installation" => "Softwareinstallation", "Folder Redirection" => "Ordnerumleitung", "Drive Maps" => "Laufwerke",
        "Printers" => "Drucker", "Windows Firewall" or "WindowsFirewall" => "Windows-Firewall", "Public Key" => "Zertifikate und öffentliche Schlüssel", "Files" => "Dateien", "Folders" => "Ordner", "Shortcuts" => "Verknüpfungen", "Windows Registry" => "Registrierung",
        "Scheduled Tasks" => "Geplante Aufgaben", "Local Users and Groups" => "Lokale Benutzer und Gruppen", "Environment Variables" => "Umgebungsvariablen", "Services" => "Dienste", "Power Options" => "Energieoptionen", "Internet Options" => "Interneteinstellungen",
        "Advanced Audit Configuration" or "Audit Configuration" => "Erweiterte Überwachung", _ => name,
    };

    private static IEnumerable<(string, GpoSettingDto)> Read(string area, XElement e)
    {
        switch (e.Name.LocalName)
        {
            case "Blocked": yield break;
            case "Policy":
                // Administrative Vorlagen: Name, Zustand und die gewählten Werte.
                var values = e.Elements().Where(c => c.Name.LocalName is "DropDownList" or "Numeric" or "EditText" or "CheckBox" or "ListBox" or "MultiText").Select(Choice).Where(v => v.Length > 0);
                yield return (Text(e, "Category") is { } c ? $"{area} › {c.Replace("/", " › ")}" : area, new(Text(e, "Name") ?? "?", Clip(string.Join(", ", new[] { State(Text(e, "State")) }.Concat(values))), Text(e, "Supported")));
                yield break;
            case "RegistrySetting":
                yield return (area, new($"{Text(e, "KeyPath")}\\{Text(Child(e, "Value"), "Name")}".TrimEnd('\\'), Clip(Text(Child(e, "Value"), "String") ?? Text(Child(e, "Value"), "Number") ?? Text(e, "AdmSetting") ?? "Gesetzt")));
                yield break;
            case "Account":
                yield return ($"{area} › Kontorichtlinien", new(AccountName(Text(e, "Name")), Clip(Text(e, "SettingNumber") ?? OnOff(Text(e, "SettingBoolean")) ?? "")));
                yield break;
            case "UserRightsAssignment":
                yield return ($"{area} › Zuweisen von Benutzerrechten", new(Text(e, "Name") ?? "?", Clip(string.Join(", ", e.Elements().Where(m => m.Name.LocalName == "Member").Select(m => Text(m, "Name") ?? Text(m, "SID"))))));
                yield break;
            case "SecurityOptions":
                var display = Child(e, "Display");
                yield return ($"{area} › Sicherheitsoptionen", new(Text(display, "Name") ?? Text(e, "KeyName") ?? Text(e, "SystemAccessPolicyName") ?? "?", Clip(Text(display, "DisplayString") ?? OnOff(Text(display, "DisplayBoolean")) ?? Text(display, "DisplayNumber") ?? Text(e, "SettingString") ?? Text(e, "SettingNumber") ?? "")));
                yield break;
            case "Script":
                yield return (area, new($"{ScriptType(Text(e, "Type"))}: {Text(e, "Command")}", Clip(Text(e, "Parameters") ?? "")));
                yield break;
            case "MsiApplication":
                yield return (area, new(Text(e, "Name") ?? "?", Clip(Text(e, "Path") ?? ""), Text(e, "DeploymentType")));
                yield break;
            case "AuditSetting":
                yield return (area, new(Text(e, "SubcategoryName") ?? "?", (Text(e, "SettingValue") ?? "") switch { "1" => "Erfolg", "2" => "Fehler", "3" => "Erfolg und Fehler", _ => "Keine" }));
                yield break;
        }
        // Einstellungen (Preferences): eine Hülle wie DriveMapSettings, darin je Eintrag ein Element mit „Properties“.
        var items = e.DescendantsAndSelf().Where(x => Child(x, "Properties") is not null).ToList();
        if (items.Count > 0)
        {
            foreach (var item in items)
            {
                var p = Child(item, "Properties")!;
                var name = Attr(item, "name") ?? item.Name.LocalName;
                var note = new List<string>();
                if (Action(Attr(p, "action")) is { } act) note.Add(act);
                if (Attr(item, "disabled") == "1") note.Add("ausgeschaltet");
                if (Child(item, "Filters")?.HasElements == true) note.Add("mit Zielgruppenadressierung");
                yield return (area, new(name, Clip(Value(p)), note.Count > 0 ? string.Join(", ", note) : null));
            }
            yield break;
        }
        // Unbekannt: alle Blätter mit Namen, damit man sieht, was drinsteht.
        var leaves = e.DescendantsAndSelf().Where(x => !x.HasElements && x.Value.Trim().Length > 0).Take(12).Select(x => x.Name.LocalName == "Name" ? null : $"{x.Name.LocalName}: {x.Value.Trim()}").OfType<string>();
        yield return (area, new(Text(e, "Name") ?? Attr(e, "name") ?? e.Name.LocalName, Clip(string.Join(", ", leaves))));
    }

    private static string Choice(XElement e)
    {
        var name = Text(e, "Name")?.TrimEnd(':');
        var value = e.Name.LocalName switch
        {
            "DropDownList" => Text(Child(e, "Value"), "Name"),
            "CheckBox" => State(Text(e, "State")) == "Aktiviert" ? "ja" : "nein",
            "ListBox" or "MultiText" => string.Join("; ", (Child(e, "Value") ?? e).Elements().Where(v => v.Name.LocalName is "Element" or "string").Select(v => Text(v, "Data") is { } d ? Text(v, "Name") is { } n ? $"{n} = {d}" : d : Text(v, "Name") ?? v.Value.Trim())),
            _ => Text(e, "Value"),
        };
        return value is null or "" ? "" : name is null ? value : $"{name}: {value}";
    }

    /// <summary>Kennwörter in alten Einstellungen (cpassword) gibt Bastion nie weiter, sagt aber, dass eins darin steht.</summary>
    private static string Value(XElement p)
    {
        var known = Attr(p, "path") ?? Attr(p, "targetPath") ?? Attr(p, "key") ?? Attr(p, "groupName") ?? Attr(p, "userName") ?? Attr(p, "serviceName") ?? Attr(p, "appName");
        var parts = new List<string>();
        if (known is not null) parts.Add(known);
        if (Attr(p, "letter") is { } letter) parts.Add($"Laufwerk {letter}:");
        if (Attr(p, "name") is { } n && n != known) parts.Add(n);
        if (Attr(p, "value") is { } value) parts.Add($"= {value}");
        if (Attr(p, "arguments") is { } args) parts.Add(args);
        if (Attr(p, "default") == "1") parts.Add("Standarddrucker");
        if (Attr(p, "cpassword") is not null) parts.Add("Achtung: Hier ist ein Kennwort gespeichert, das jeder in der Domäne lesen kann. Bitte entfernen und das Kennwort wechseln.");
        if (parts.Count == 0) parts.AddRange(p.Attributes().Where(a => a.Value.Length > 0 && !a.Name.LocalName.Contains("password", StringComparison.OrdinalIgnoreCase)).Take(6).Select(a => $"{a.Name.LocalName}: {a.Value}"));
        return string.Join(", ", parts);
    }

    private static string? Action(string? a) => a switch { "C" => "Erstellen", "R" => "Ersetzen", "U" => "Aktualisieren", "D" => "Löschen", _ => null };
    private static string State(string? s) => s switch { "Enabled" => "Aktiviert", "Disabled" => "Deaktiviert", "Not Configured" => "Nicht konfiguriert", null => "", _ => s };
    private static string? OnOff(string? s) => s switch { "true" => "Aktiviert", "false" => "Deaktiviert", _ => s };
    private static string ScriptType(string? t) => t switch { "Startup" => "Beim Hochfahren", "Shutdown" => "Beim Herunterfahren", "Logon" => "Beim Anmelden", "Logoff" => "Beim Abmelden", _ => t ?? "Skript" };
    private static string AccountName(string? n) => n switch
    {
        "MinimumPasswordLength" => "Minimale Kennwortlänge", "MaximumPasswordAge" => "Maximales Kennwortalter (Tage)", "MinimumPasswordAge" => "Minimales Kennwortalter (Tage)", "PasswordHistorySize" => "Kennwortchronik", "PasswordComplexity" => "Komplexes Kennwort",
        "ClearTextPassword" => "Kennwörter umkehrbar speichern", "LockoutBadCount" => "Sperre nach falschen Kennwörtern", "LockoutDuration" => "Sperrdauer (Minuten)", "ResetLockoutCount" => "Zähler zurücksetzen (Minuten)",
        "MaxTicketAge" => "Kerberos: Gültigkeit des Benutzertickets (Stunden)", "MaxRenewAge" => "Kerberos: Verlängerung (Tage)", "MaxServiceAge" => "Kerberos: Gültigkeit des Diensttickets (Minuten)", "MaxClockSkew" => "Kerberos: Abweichung der Uhr (Minuten)", "TicketValidateClient" => "Kerberos: Anmeldung prüfen", _ => n ?? "?",
    };
    private static string Clip(string s) => s.Length > MaxValue ? s[..MaxValue] + "…" : s;
}
