using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bastion.Server.Errors;

/// <summary>Ein Fehler, wie er gerade passiert ist. Zugangsdaten sind schon unkenntlich.</summary>
/// <param name="Group">Woran gleiche Fehler außer an den übrigen Angaben zu erkennen sind, etwa die Meldung ohne eingesetzte Werte.</param>
public sealed record ErrorFact(string Source, int Status, string Method, string Address, string Exception, string Code, string Message, ErrorWho Who, string Detail, DateTimeOffset AtUtc, string Group = "")
{
    /// <summary>Eigene Kürzel in <see cref="Code"/>.</summary>
    public const string OldForm = "form", DatabaseGone = "database";
    private const int MaxDetail = 12_000;

    /// <summary>Gleiche Fehler stehen in einer Zeile. Wer betroffen war, zählt nicht dazu: Sonst füllt ein Fehler auf hundert Geräten das ganze Protokoll.</summary>
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', Source, Status, Method, Address, Exception, Code, Group))));

    /// <param name="lines">Zusätzliche Angaben, die vor der Ausnahme stehen.</param>
    public static ErrorFact Of(string source, int status, string method, string address, Exception? ex, string code, string message, ErrorWho who, DateTimeOffset at, string group = "", params string?[] lines)
    {
        var real = Real(ex);
        if (code.Length == 0) code = CodeOf(real);
        // Ist die Datenbank weg, scheitert jede Aufgabe im Hintergrund. Das ist trotzdem nur ein Fehler.
        if (source == ErrorSources.Task && code == DatabaseGone) (address, group, message) = ("Datenbank", "", "");
        var detail = string.Join('\n', lines.Where(l => !string.IsNullOrEmpty(l)).Append(ex?.ToString()).Where(l => !string.IsNullOrEmpty(l)));
        return new(source, status, ErrorSecrets.Clip(method, 16), ErrorSecrets.Clip(ErrorSecrets.Mask(address), 300), ErrorSecrets.Clip(real is null ? "" : NameOf(real), 120), ErrorSecrets.Clip(code, 40), ErrorSecrets.Clip(ErrorSecrets.Mask(message), 500),
            who with { Name = ErrorSecrets.Clip(who.Name, 120) }, ErrorSecrets.Clip(ErrorSecrets.Mask(detail), MaxDetail), at, group);
    }

    /// <summary>Ein gewolltes Ende ist kein Fehler: Der Benutzer hat den Tab geschlossen, oder Bastion fährt herunter.</summary>
    public static bool IsStop(Exception? ex) => ex is OperationCanceledException && ex.InnerException is not TimeoutException;

    /// <summary>Die Ausnahme, die etwas aussagt: Hüllen fallen weg, bei der Datenbank zählt deren eigene Meldung.</summary>
    internal static Exception? Real(Exception? ex)
    {
        while (ex is AggregateException or TargetInvocationException && ex.InnerException is { } inner) ex = inner;
        if (ex is DbUpdateConcurrencyException) return ex;
        for (var e = ex; e is not null; e = e.InnerException) if (e is NpgsqlException) return e;
        return ex;
    }

    private static string NameOf(Exception ex)
    {
        var name = ex.GetType().Name;
        return name.IndexOf('`') is > 0 and var cut ? name[..cut] : name;
    }

    private static string CodeOf(Exception? ex) => ex switch
    {
        AntiforgeryValidationException => OldForm,
        // 08: Verbindung, 53300: zu viele Verbindungen, 57P: Datenbank fährt herunter oder hoch.
        PostgresException p => p.SqlState.StartsWith("08", StringComparison.Ordinal) || p.SqlState.StartsWith("57P", StringComparison.Ordinal) || p.SqlState == "53300" ? DatabaseGone : p.SqlState,
        NpgsqlException { InnerException: SocketException or IOException } => DatabaseGone,
        _ => "",
    };
}
