using Bastion.Shared.Contracts;

namespace Bastion.Server.Updates;

/// <summary>
/// Größe von Windows-Updates (ab 0.87.0). Windows Update meldet mit MaxDownloadSize die Summe aller Dateien, die irgendein Gerät brauchen könnte,
/// und lädt davon nur, was hier fehlt. Bei kumulativen Updates stehen dort über 90 GB, bei den Defender-Signaturen über 1 GB. Solche Angaben zeigt
/// Bastion nicht, die übrigen als Obergrenze.
/// </summary>
public static class UpdateSizes
{
    /// <summary>Selbst ein vollständiges Funktionsupdate bleibt darunter.</summary>
    public const long Max = 10L << 30;
    /// <summary>Das vollständige Paket der Defender-Signaturen bleibt darunter.</summary>
    public const long MaxDefinitions = 300L << 20;

    /// <summary>Programme tragen eine Quelle, ihre Größe kommt nicht von Windows Update.</summary>
    public static UpdateDto Known(UpdateDto u)
        => string.IsNullOrEmpty(u.Source) && u.SizeBytes > (Definitions(u) ? MaxDefinitions : Max) ? u with { SizeBytes = null } : u;

    public static UpdateStateDto Known(UpdateStateDto state) => state.Available is null ? state : state with { Available = [.. state.Available.Select(Known)], Optional = state.Optional?.Select(Known).ToList() };

    // Der Name der Kategorie folgt je nach Quelle der Sprache des Geräts, die Nummer der Signaturen bleibt gleich.
    private static bool Definitions(UpdateDto u) => u.Kb == "KB2267602" || u.Category is "Definition Updates" or "Definitionsupdates";
}
