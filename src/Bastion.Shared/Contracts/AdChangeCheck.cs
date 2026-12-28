using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Prüft die Angaben einer Änderung am Verzeichnis, gleich für Server und Agent (ab 0.103.0). Der Server antwortet damit sofort, der Agent verlässt sich nicht darauf.</summary>
public static partial class AdChangeCheck
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9-]{0,63}$")] private static partial Regex AttributeName();
    [GeneratedRegex(@"^[^""/\\\[\]:;|=,+*?<>@\x00-\x1f]{1,256}$")] private static partial Regex AccountName();
    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,13}[A-Za-z0-9])?$")] private static partial Regex HostName();
    [GeneratedRegex(@"^[^\s@""\\/\[\]:;|=,+*?<>\x00-\x1f]{1,64}@[A-Za-z0-9.-]{1,190}$")] private static partial Regex Upn();
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")] private static partial Regex Day();

    /// <summary>Was an den Angaben nicht geht, sonst null.</summary>
    public static string? Wrong(string op, AdChangeDto d)
    {
        if (op is AdOps.Create or AdOps.Rename && (d.Name is not { } name || name.Trim().Length is 0 or > 64 || name.Any(char.IsControl))) return "Der Name fehlt oder ist länger als 64 Zeichen.";
        if (op is AdOps.Create or AdOps.Move && !Guid.TryParse(d.Target, out _)) return "Der Ordner fehlt.";
        if (d.Target is { Length: > 0 } && !Guid.TryParse(d.Target, out _)) return "Unbekannter Ordner.";
        if (op == AdOps.Create)
        {
            if (d.Kind is not (AdObjectKinds.User or AdObjectKinds.Group or AdObjectKinds.Computer or AdObjectKinds.Contact or AdObjectKinds.Unit)) return "Diese Art lässt sich nicht anlegen.";
            if (d.Kind is AdObjectKinds.User or AdObjectKinds.Group or AdObjectKinds.Computer && string.IsNullOrEmpty(d.Sam)) return "Der Anmeldename fehlt.";
            if (d.Kind == AdObjectKinds.Computer && !HostName().IsMatch(d.Name!)) return "Ein Computername hat höchstens 15 Zeichen: Buchstaben, Ziffern und Bindestriche.";
        }
        // Windows lässt bei Benutzern 20 Zeichen zu, bei Gruppen 256. Das Dollarzeichen am Ende gehört zu Computern.
        if (d.Sam is { } sam && (!AccountName().IsMatch(sam) || sam.Trim('.', ' ').Length == 0 || op == AdOps.Create && d.Kind == AdObjectKinds.User && sam.Length > 20)) return "Der Anmeldename vor Windows 2000 ist zu lang oder enthält Zeichen, die Windows nicht erlaubt.";
        if (d.Upn is { Length: > 0 } upn && !Upn().IsMatch(upn)) return "Der Anmeldename muss aussehen wie name@firma.example.";
        if (d.Expires is { Length: > 0 } day && (!Day().IsMatch(day) || !DateOnly.TryParseExact(day, "yyyy-MM-dd", out _))) return "Das Datum ist ungültig.";
        if (d.Hours is { Length: > 0 } hours && !(Span(hours) == 21)) return "Die Anmeldezeiten sind ungültig.";
        if (d.Computers is { Length: > 0 } computers && (computers.Length > 1024 || computers.Split(',').Any(c => !HostName().IsMatch(c)))) return "Eine der Computer-Angaben ist ungültig.";
        if (d.Scope is not (null or "global" or "local" or "universal")) return "Unbekannter Gruppenbereich.";
        if (d.Note is { Length: > 1000 }) return "Die Notiz ist zu lang.";
        foreach (var list in new[] { d.Groups, d.QuitGroups, d.Members, d.QuitMembers, d.Rule?.For })
            if (list is not null && (list.Count > AdOps.MaxIds || list.Any(i => !Guid.TryParse(i, out _)))) return "Unbekanntes Objekt.";
        if (d.Primary is { } p && !Guid.TryParse(p, out _) || d.Boss is { Length: > 0 } b && !Guid.TryParse(b, out _)) return "Unbekanntes Objekt.";
        foreach (var (field, values) in d.Fields ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            if (!AttributeName().IsMatch(field)) return "Unbekanntes Attribut.";
            if (values is null || values.Count > 200 || values.Any(v => v is null || v.Length > 4000)) return $"Zu viel Text im Attribut „{field}“.";
        }
        if (op is AdOps.Join or AdOps.Quit && d.Groups is not { Count: > 0 }) return "Die Gruppe fehlt.";
        if (op == AdOps.Roles && (d.Roles is not { Count: > 0 } roles || roles.Any(r => !AdRoles.All.Contains(r)))) return "Unbekannte Rolle.";
        return op == AdOps.RuleSave ? d.Rule is { Id: not null, Name: not null } rule ? AdRuleCheck.Wrong(rule) : "Die Regel fehlt oder hat keine Kennung. Leer heißt Regel der Domäne, „new“ heißt neue Regel." : null;
    }

    private static int Span(string base64) { try { return Convert.FromBase64String(base64).Length; } catch (FormatException) { return -1; } }
}
