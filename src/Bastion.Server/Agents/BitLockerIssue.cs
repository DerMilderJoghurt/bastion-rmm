using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Grund, warum ein Gerät keine BitLocker-Laufwerke meldet (ab 0.70.2), für den Dialog und das Inventar.</summary>
/// <param name="Kind">Siehe <see cref="BitLockerIssueDto"/>.</param>
/// <param name="Text">Was Windows beim Auslesen gemeldet hat.</param>
public sealed record BitLockerIssue(string Kind, string? Text, DateTimeOffset At)
{
    public static string? Write(BitLockerIssueDto? issue, DateTimeOffset now)
        => issue?.Kind is BitLockerIssueDto.Feature or BitLockerIssueDto.Unavailable or BitLockerIssueDto.Error
            ? JsonSerializer.Serialize(new BitLockerIssue(issue.Kind, string.IsNullOrWhiteSpace(issue.Text) ? null : issue.Text.Length > 500 ? issue.Text[..500] : issue.Text, now), JsonSerializerOptions.Web) : null;

    public static BitLockerIssue? Read(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<BitLockerIssue>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    /// <summary>Kurz, für die Spalte „Schutz“.</summary>
    public string Label => Kind switch { BitLockerIssueDto.Feature => "Feature fehlt", BitLockerIssueDto.Unavailable => "Nicht verfügbar", _ => "Nicht lesbar" };

    public string Sentence => Kind switch
    {
        BitLockerIssueDto.Feature => "Auf diesem Server ist das Feature „BitLocker-Laufwerkverschlüsselung“ nicht installiert. Nach der Installation muss er neu starten.",
        BitLockerIssueDto.Unavailable => "Dieses Windows stellt BitLocker nicht bereit.",
        _ => "BitLocker konnte nicht ausgelesen werden." + (Text is null ? "" : $" Windows meldet: {Text.TrimEnd('.')}."),
    };
}
