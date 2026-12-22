using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Ein Laufwerk aus Sicht von BitLocker (ab Agent 0.54.0).</summary>
/// <param name="Protected">Schutz an; null = gesperrt oder unbekannt.</param>
/// <param name="Method">Verfahren, leer = nicht verschlüsselt, null = unbekannt.</param>
public sealed record BitLockerVolumeDto(string Drive, string? Label, bool? Protected, string? Method, IReadOnlyList<RecoveryKeyDto> Keys);

/// <summary>Wiederherstellungsschlüssel. <see cref="ToString"/> verrät ihn nicht, damit er in keinem Log landet.</summary>
public sealed partial record RecoveryKeyDto(string Id, string Key)
{
    public override string ToString() => $"RecoveryKeyDto {{ Id = {Id} }}";

    /// <summary>Acht Blöcke zu sechs Ziffern und eine GUID als Kennung.</summary>
    public static bool IsValid(string? id, string? key) => Guid.TryParse(id, out _) && key is not null && Pattern().IsMatch(key);

    [GeneratedRegex(@"^\d{6}(-\d{6}){7}\z")] private static partial Regex Pattern();
}
