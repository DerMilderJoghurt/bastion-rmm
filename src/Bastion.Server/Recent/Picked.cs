using System.Linq.Expressions;

namespace Bastion.Server.Recent;

/// <summary>
/// Filter mit drei Zuständen (ab 0.76.0): eingeschlossene und ausgeschlossene Werte. In Adressen, Vorlagen und Formularen steht ein ausgeschlossener
/// Wert mit „!“ davor, mehrere Werte kommen einzeln oder durch Zeilenumbruch getrennt (dieselbe Schreibweise wie in wwwroot/js/filter.js).
/// </summary>
public sealed record Picked(string[] In, string[] Out)
{
    public static readonly Picked None = new([], []);

    public bool Any => In.Length + Out.Length > 0;

    public static Picked Parse(IEnumerable<string?>? values)
    {
        if (values is null) return None;
        List<string> plus = [], minus = [];
        // Ein Nullzeichen lehnt PostgreSQL ab, und kein Name in Bastion enthält eins.
        foreach (var v in values.Where(v => v is not null && !v.Contains('\0')).SelectMany(v => v!.Split('\n', StringSplitOptions.RemoveEmptyEntries)))
            if (v[0] == '!') minus.Add(Plain(v[1..])); else plus.Add(Plain(v));
        return plus.Count + minus.Count == 0 ? None : new([.. plus.Distinct()], [.. minus.Distinct()]);
    }

    public static Picked Parse(string? value) => Parse(string.IsNullOrEmpty(value) ? null : [value]);

    /// <summary>Ein Wert, der selbst mit „!“ beginnt, kommt mit „=“ davor.</summary>
    private static string Plain(string v) => v.StartsWith("=!", StringComparison.Ordinal) || v.StartsWith("==", StringComparison.Ordinal) ? v[1..] : v;

    /// <summary>Passt, was mindestens einen eingeschlossenen und keinen ausgeschlossenen Wert hat.</summary>
    public bool Fits(params string[] values) => (In.Length == 0 || values.Any(v => In.Contains(v, StringComparer.OrdinalIgnoreCase))) && !values.Any(v => Out.Contains(v, StringComparer.OrdinalIgnoreCase));

    public Picked Select(Func<string, string> change) => new([.. In.Select(change)], [.. Out.Select(change)]);
}

public static class PickedQuery
{
    /// <summary>match(werte) trifft Einträge mit einem dieser Werte. Für die ausgeschlossenen gilt das Gegenteil davon.</summary>
    public static IQueryable<T> Where<T>(this IQueryable<T> query, Picked picked, Func<string[], Expression<Func<T, bool>>> match)
    {
        if (picked.In.Length > 0) query = query.Where(match(picked.In));
        if (picked.Out.Length > 0)
        {
            var hit = match(picked.Out);
            query = query.Where(Expression.Lambda<Func<T, bool>>(Expression.Not(hit.Body), hit.Parameters));
        }
        return query;
    }

    public static IQueryable<T> Where<T>(this IQueryable<T> query, IReadOnlyCollection<string> picked, Func<string[], Expression<Func<T, bool>>> match) => picked.Count == 0 ? query : query.Where(Picked.Parse(picked), match);

    /// <summary>Eins von beiden.</summary>
    public static Expression<Func<T, bool>> Or<T>(Expression<Func<T, bool>> a, Expression<Func<T, bool>> b)
        => Expression.Lambda<Func<T, bool>>(Expression.OrElse(a.Body, new Swap(b.Parameters[0], a.Parameters[0]).Visit(b.Body)), a.Parameters);

    private sealed class Swap(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    public static Guid[] Ids(this string[] values) => [.. values.Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>()];
}
