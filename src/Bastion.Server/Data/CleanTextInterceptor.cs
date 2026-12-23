using System.Data.Common;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Bastion.Server.Data;

/// <summary>
/// Letzte Stelle vor der Datenbank (ab 0.70.0): Kein Text kommt mit Nullzeichen an, egal woher er stammt und ob ihn SaveChanges, ExecuteUpdate
/// oder eigenes SQL schreibt. PostgreSQL würde sonst den ganzen Vorgang ablehnen. Neue Tabellen sind damit von selbst geschützt, nur COPY geht vorbei.
/// </summary>
public sealed class CleanTextInterceptor : DbCommandInterceptor
{
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) { Clean(command); return result; }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) { Clean(command); return new(result); }
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) { Clean(command); return result; }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { Clean(command); return new(result); }

    internal static void Clean(DbCommand command)
    {
        foreach (DbParameter p in command.Parameters)
            switch (p.Value)
            {
                case string text when CleanText.Any(text) is var clean && !ReferenceEquals(clean, text): p.Value = clean; break;
                case string[] list when list.Any(t => t?.Contains('\0') == true): p.Value = list.Select(t => CleanText.Of(t)!).ToArray(); break;
                case List<string> list when list.Any(t => t?.Contains('\0') == true): p.Value = list.Select(t => CleanText.Of(t)!).ToList(); break;
            }
    }
}
