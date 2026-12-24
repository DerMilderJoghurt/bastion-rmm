namespace Bastion.Shared.Contracts;

/// <summary>Suche in der Registrierung (ab Agent 0.79.0).</summary>
/// <param name="Mode">contains, exact oder wildcard (* und ?).</param>
/// <param name="Types">Nur diese Werttypen, leer = alle. Schlüsselnamen zählen nur ohne diese Angabe.</param>
/// <param name="After">Nur Schlüssel, die seitdem geändert wurden. Windows merkt sich das je Schlüssel, nicht je Wert.</param>
/// <param name="Roots">Zweige oder Schlüssel, ab denen gesucht wird.</param>
/// <param name="User">Benutzer (SID) für HKEY_CURRENT_USER.</param>
public sealed record RegistryQuery(string Text, string Mode, bool Keys, bool Names, bool Data, bool MatchCase, IReadOnlyList<string> Types,
    DateTimeOffset? After, DateTimeOffset? Before, IReadOnlyList<string> Roots, string? User)
{
    public const int MaxHits = 5000;

    /// <summary>Was an der Suche fehlt oder null.</summary>
    public string? Error()
        => Text.Length > 1000 ? "Der Suchtext ist zu lang."
            : Text.Trim().Length == 0 && After is null && Before is null ? "Bitte einen Suchtext eingeben oder einen Zeitraum wählen."
            : !(Keys || Names || Data) ? "Bitte wählen, wo gesucht wird: Schlüsselnamen, Wertnamen oder Daten."
            : Mode is not ("contains" or "exact" or "wildcard") ? "Unbekannte Art der Suche."
            : Roots.Count is 0 or > 20 ? "Bitte wählen, welche Zweige durchsucht werden."
            : After > Before ? "Der Zeitraum endet, bevor er beginnt." : null;
}

/// <param name="What">key, name oder data: Worin der Text steht.</param>
/// <param name="Name">Name des Werts, null bei einem Schlüssel.</param>
/// <param name="Changed">Letzte Änderung des Schlüssels.</param>
public sealed record RegistryHitDto(string Path, string What, string? Name, string? Type, string? Display, DateTimeOffset? Changed);

/// <summary>Stand einer Suche oder eines Exports. Hits und Text enthalten nur, was seit der letzten Abfrage dazugekommen ist.</summary>
/// <param name="Next">Mit dieser Zahl fragt der Browser nach dem nächsten Teil.</param>
/// <param name="Capped">Es gibt mehr, als angezeigt wird.</param>
public sealed record RegistryJobDto(string Id, bool Done, long Keys, long Values, string? Current, int Next, IReadOnlyList<RegistryHitDto>? Hits,
    string? Text = null, bool Capped = false, string? Error = null, long Denied = 0);

/// <summary>Berechtigungen eines Schlüssels, nur zum Ansehen.</summary>
public sealed record RegistryAccessDto(string Path, string Owner, bool Protected, IReadOnlyList<RegistryRuleDto> Rules);
/// <param name="Scope">Für welche Schlüssel der Eintrag gilt.</param>
public sealed record RegistryRuleDto(string Account, bool Allow, string Rights, string Scope, bool Inherited);
