using System.Text.Json;
using Bastion.Server.Languages;

namespace Bastion.Server.Library;

/// <summary>Skript in einer Quelle, noch nicht geholt.</summary>
/// <param name="Path">Pfad ab dem Anfang des Repositorys.</param>
/// <param name="Hash">Prüfsumme der Datei bei GitHub. Ändert sie sich, gibt es eine neue Fassung.</param>
/// <param name="Meta">Angaben aus dem Verzeichnis der Community, sonst null.</param>
public sealed record SourceFile([property: AsIs] string Path, string Hash, long Size, SourceMeta? Meta = null)
{
    public static IReadOnlyList<SourceFile> Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<List<SourceFile>>(json ?? "[]", JsonSerializerOptions.Web)?.Where(f => f?.Path is not null).ToList() ?? []; }
        catch (JsonException) { return []; }
    }
    public static string Write(IReadOnlyList<SourceFile> files) => JsonSerializer.Serialize(files, JsonSerializerOptions.Web);
}

/// <summary>Angaben zu einem Skript der Community, so wie sie in deren Verzeichnis stehen. Geprüft hat sie niemand.</summary>
public sealed record SourceMeta(Guid Key, [property: AsIs] string Name, [property: AsIs] string Description, [property: AsIs] string Author, string Category, string Language, bool Checks, bool Jobs, IReadOnlyList<string>? Os, string? Created, string? Changed)
{
    /// <summary>Fehlt in älteren Dateien, dann gilt <see cref="Jobs"/>.</summary>
    public bool? Workflows { get; init; }
}
