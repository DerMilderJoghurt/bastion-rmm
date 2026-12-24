namespace Bastion.Shared.Contracts;

/// <summary>Eine lokale Gruppe mit ihren Mitgliedern, Antwort auf <see cref="AgentActions.LocalGroups"/>. Agent 0.75 meldet nur „Administratoren“ und „Benutzer“, ab 0.76.0 alle, auch unter Linux und Mac.</summary>
/// <param name="Sid">Die Gruppen heißen je nach Sprache anders, die Kennung der eingebauten ist überall gleich. Unter Linux und Mac „gid:27“.</param>
public sealed record LocalGroupDto(string Sid, string Name, IReadOnlyList<GroupMemberDto> Members, string? Comment = null);

/// <param name="Name">„PC\Name“, „DOMÄNE\Name“ oder „AzureAD\Name“, null = lässt sich nicht auflösen.</param>
/// <param name="Kind">user oder group.</param>
/// <param name="Source">Siehe <see cref="GroupSources"/>.</param>
/// <param name="Enabled">false nur bei abgeschalteten lokalen Konten.</param>
public sealed record GroupMemberDto(string Sid, string? Name, string Kind, string Source, bool Enabled = true);

/// <summary>Ein erlaubtes Mitglied. Lokale Konten haben auf jedem Gerät eine andere Kennung und stehen deshalb nur mit Namen (<c>.\Name</c>) da.</summary>
public sealed record GroupEntry(string Name, string? Sid = null)
{
    public bool IsLocal => Sid is null && (Name.StartsWith(@".\", StringComparison.Ordinal) || !Name.Contains('\\') && !Name.Contains('@'));
    public string Short => Name[(Name.IndexOf('\\') + 1)..];
}

public sealed record GroupWish(string Group, IReadOnlyList<GroupEntry> Allowed);

/// <param name="Managed">Konto, dessen Kennwort Bastion verwaltet.</param>
public sealed record GroupOrder(IReadOnlyList<GroupWish> Wishes, string? Managed = null);

/// <param name="Verdict">Siehe <see cref="GroupVerdicts"/>.</param>
/// <param name="Done">Der Agent hat das Mitglied gerade entfernt oder aufgenommen.</param>
public sealed record GroupStep(string Group, string Sid, string Name, string Verdict, string? Why = null, bool Done = false, string? Error = null);

/// <param name="State">ok, dc, unsupported oder failed.</param>
public sealed record GroupReply(string State, IReadOnlyList<LocalGroupDto>? Groups = null, IReadOnlyList<GroupStep>? Steps = null, string? Message = null);

public static class GroupStates { public const string Ok = "ok", DomainController = "dc", Unsupported = "unsupported", Failed = "failed"; }
public static class GroupSources { public const string Local = "local", Domain = "domain", Entra = "entra", System = "system", Unknown = "unknown"; }

public static class GroupVerdicts
{
    /// <summary>Allowed: steht in der Liste. Protected: bleibt immer. Unknown: nicht auflösbar, nur gemeldet. Last: müsste weg, dann gäbe es aber keinen Administrator mehr.
    /// Extra: nicht erlaubt. Missing: erlaubt, aber nicht Mitglied. Absent: erlaubt, aber am Gerät unbekannt.</summary>
    public const string Allowed = "allowed", Protected = "protected", Unknown = "unknown", Last = "last", Extra = "extra", Missing = "missing", Absent = "absent";
    public static bool IsDrift(string verdict) => verdict is Extra or Missing or Last or Unknown;
}

/// <summary>
/// Entscheidet, wer in einer Gruppe bleibt (ab 0.70.1). Der Server nimmt sie für die Vorschau, der Agent unmittelbar vor jeder Änderung, damit
/// beide zum selben Ergebnis kommen.
/// </summary>
public static class GroupPolicy
{
    public const string Admins = "S-1-5-32-544", Users = "S-1-5-32-545";
    public const int MaxEntries = 100;
    public const int MaxGroupName = 256, MaxUnixGroupName = 32, MaxComment = 256;

    /// <summary>Warum sich eine Gruppe nicht umbenennen oder löschen lässt (ab 0.71.0); null = sie gehört nicht zum Betriebssystem.</summary>
    public static string? BuiltIn(string platform, string sid, string name)
    {
        const string text = "Diese Gruppe gehört zum Betriebssystem. Ändern lassen sich nur ihre Mitglieder.";
        if (platform == "windows")
            // Eigene Gruppen haben eine Nummer ab 1000.
            return sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && int.TryParse(sid[(sid.LastIndexOf('-') + 1)..], out var rid) && rid >= 1000 ? null : text;
        if (!sid.StartsWith("gid:", StringComparison.Ordinal) || !long.TryParse(sid[4..], out var gid)) return text;
        return gid < (platform == "macos" ? 501 : 1000) || gid is >= 60000 and <= 65535 || name is "sudo" or "wheel" or "admin" or "staff" ? text : null;
    }

    /// <summary>Was am Namen einer neuen Gruppe nicht stimmt; null = er geht.</summary>
    public static string? NameError(string platform, string name)
    {
        if (platform != "windows")
            return name.Length is > 0 and <= MaxUnixGroupName && (name[0] is >= 'a' and <= 'z' or '_') && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-') ? null
                : $"Der Name darf nur Kleinbuchstaben, Ziffern, „-“ und „_“ enthalten, beginnt mit einem Buchstaben und hat höchstens {MaxUnixGroupName} Zeichen.";
        if (name.Length is 0 or > MaxGroupName || name.Any(c => char.IsControl(c) || "\"/\\[]:;|=,+*?<>@".Contains(c))) return "Der Name fehlt, ist zu lang oder enthält eines der Zeichen \" / \\ [ ] : ; | = , + * ? < > @.";
        return name.Trim('.', ' ').Length == 0 ? "Der Name darf nicht nur aus Punkten bestehen." : null;
    }

    /// <param name="resolve">Kennung eines erlaubten Mitglieds am Gerät, null = dort unbekannt. Fehlt die Funktion (am Server), zählt es als fehlend.</param>
    /// <param name="managedSid">Kennung des Kontos, dessen Kennwort Bastion verwaltet.</param>
    /// <param name="joins">false: Aufgenommen wurde schon. Wer dann noch fehlt, kam nicht hinein und zählt nicht als künftiger Administrator.</param>
    public static IReadOnlyList<GroupStep> Plan(LocalGroupDto group, IReadOnlyList<GroupEntry> allowed, string? managed, string? managedSid, Func<GroupEntry, GroupMemberDto?>? resolve = null, bool joins = true)
    {
        List<GroupStep> steps = [];
        List<GroupMemberDto> stay = [];
        // Gruppen, in denen jeder steckt, machen niemals jemanden zum Administrator.
        var wanted = allowed.Select(e => (Entry: e, Found: resolve?.Invoke(e) is { } f && !(group.Sid == Admins && IsEveryone(f.Sid)) ? f : null)).ToList();
        foreach (var m in group.Members)
        {
            var keep = Reason(group.Sid, m, managed, managedSid);
            var verdict = wanted.Any(w => Matches(w.Entry, m) || w.Found?.Sid == m.Sid) ? GroupVerdicts.Allowed : keep is not null ? GroupVerdicts.Protected
                : m.Source == GroupSources.Unknown || m.Name is null ? GroupVerdicts.Unknown : GroupVerdicts.Extra;
            steps.Add(new(group.Sid, m.Sid, m.Name ?? m.Sid, verdict, verdict switch { GroupVerdicts.Protected => keep, GroupVerdicts.Unknown => "Name lässt sich nicht auflösen", _ => null }));
            if (verdict != GroupVerdicts.Extra) stay.Add(m);
        }
        foreach (var (entry, found) in wanted.Where(w => !group.Members.Any(m => Matches(w.Entry, m) || w.Found?.Sid == m.Sid)))
        {
            steps.Add(new(group.Sid, found?.Sid ?? entry.Sid ?? "", found?.Name ?? entry.Name, resolve is not null && found is null ? GroupVerdicts.Absent : GroupVerdicts.Missing));
            // Nur was der Agent wirklich kennt, zählt als künftiger Administrator.
            if (found is not null && joins) stay.Add(found);
        }
        if (group.Sid == Admins && !stay.Any(m => Usable(m, managed, managedSid)))
            steps = steps.Select(s => s.Verdict == GroupVerdicts.Extra ? s with { Verdict = GroupVerdicts.Last, Why = "Sonst gäbe es keinen nutzbaren Administrator mehr" } : s).ToList();
        return steps;
    }

    /// <summary>Warum sich ein Mitglied nicht von Hand entfernen lässt; null = es darf weg. In den übrigen Gruppen darf jeder weg.</summary>
    public static string? Stays(LocalGroupDto group, GroupMemberDto m, string? managedSid)
    {
        if (group.Sid is not (Admins or Users)) return null;
        if (Reason(group.Sid, m, null, managedSid) is { } why) return $"Bleibt immer: {why}.";
        return group.Sid == Admins && Usable(m, null, managedSid) && !group.Members.Any(x => x.Sid != m.Sid && Usable(x, null, managedSid)) ? "Sonst gäbe es keinen nutzbaren Administrator mehr." : null;
    }

    public static bool Matches(GroupEntry entry, GroupMemberDto m)
        => entry.Sid is { Length: > 0 } sid ? sid == m.Sid
            : m.Name is { } name && (entry.IsLocal ? m.Source == GroupSources.Local && name[(name.IndexOf('\\') + 1)..].Equals(entry.Short, StringComparison.OrdinalIgnoreCase) : name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase));

    public static bool IsEveryone(string sid) => sid is "S-1-1-0" or "S-1-5-4" or "S-1-5-7" or "S-1-5-11" or "S-1-5-32-545" or "S-1-5-32-546" || sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && (sid.EndsWith("-513", StringComparison.Ordinal) || sid.EndsWith("-514", StringComparison.Ordinal) || sid.EndsWith("-515", StringComparison.Ordinal));

    private static bool IsManaged(GroupMemberDto m, string? managed, string? managedSid)
        => managedSid is not null && m.Sid == managedSid || !string.IsNullOrEmpty(managed) && m.Source == GroupSources.Local && Matches(new(@".\" + managed), m);

    private static bool Usable(GroupMemberDto m, string? managed, string? managedSid)
        // Das verwaltete Konto kann „nur bei Bedarf aktiv“ sein, Bastion schaltet es dann ein.
        => m.Name is not null && m.Source is GroupSources.Local or GroupSources.Domain or GroupSources.Entra && (m.Enabled || IsManaged(m, managed, managedSid));

    /// <summary>Warum ein Mitglied immer bleibt, null = es darf weg.</summary>
    public static string? Reason(string group, GroupMemberDto m, string? managed, string? managedSid)
    {
        bool Domain(string rid) => m.Sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && m.Sid.EndsWith("-" + rid, StringComparison.Ordinal);
        if (IsManaged(m, managed, managedSid)) return "Von Bastion verwaltetes Admin-Konto";
        if (Domain("500")) return "Eingebauter Administrator";
        if (Domain("512")) return "Domänen-Admins";
        if (m.Sid.StartsWith("S-1-12-1-", StringComparison.Ordinal) && m.Name is null) return "Von Entra eingetragene Rolle";
        if (m.Sid.StartsWith("S-1-5-80-", StringComparison.Ordinal) || m.Sid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20") return "Dienst von Windows";
        if (group != Users) return null;
        return m.Sid switch { "S-1-5-4" => "Interaktiv angemeldete Benutzer, von Windows eingetragen", "S-1-5-11" => "Authentifizierte Benutzer, von Windows eingetragen", _ when Domain("513") => "Domänen-Benutzer", _ => null };
    }
}
