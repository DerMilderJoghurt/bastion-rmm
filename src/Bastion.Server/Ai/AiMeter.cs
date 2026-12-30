using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Ai;

/// <summary>Zählt Fragen, Tokens und Kosten je Benutzer und Tag (ab 0.113.0) und hält an, wenn eine Grenze erreicht ist. Preise rät Bastion nie, sie stehen beim Anbieter in den Einstellungen.</summary>
public sealed class AiMeter(IServiceScopeFactory scopes, AiStore store, TimeProvider time)
{
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.Local).DateTime);

    /// <summary>Kosten in Euro, oder null, wenn für das Modell kein Preis eingetragen ist.</summary>
    internal static decimal? Cost(AiPrice? price, long input, long cached, long output)
        => price is null ? null : ((input - cached) * price.In + cached * (price.Cached ?? price.In) + output * price.Out) / 1_000_000m;

    public async Task CountAsync(Guid user, AiProviderEntity provider, string model, int questions, long input, long cached, long output)
    {
        cached = Math.Clamp(cached, 0, input);
        var cost = Cost(AiStore.Read(provider).Prices.GetValueOrDefault(model), input, cached, output);
        var (euro, unpriced, day) = (cost ?? 0m, cost is null ? input + output : 0L, Today);
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Database.ExecuteSqlAsync($"""
            INSERT INTO ai_usage (user_id, day, provider, model, questions, input, cached, output, cost, unpriced) VALUES ({user}, {day}, {provider.Name}, {model}, {questions}, {input}, {cached}, {output}, {euro}, {unpriced})
            ON CONFLICT (user_id, day, provider, model) DO UPDATE SET questions = ai_usage.questions + excluded.questions, input = ai_usage.input + excluded.input, cached = ai_usage.cached + excluded.cached,
                output = ai_usage.output + excluded.output, cost = ai_usage.cost + excluded.cost, unpriced = ai_usage.unpriced + excluded.unpriced
            """, CancellationToken.None);
    }

    /// <summary>Warum der Benutzer gerade nichts mehr fragen darf, oder null.</summary>
    /// <param name="asking">Eine neue Frage. Mitten in einer Antwort zählt die Grenze für Fragen nicht mehr.</param>
    public async Task<string?> ProblemAsync(Guid user, bool asking, CancellationToken ct)
    {
        var (rules, today) = (store.Current, Today);
        if (rules is { Daily: 0, MonthlyUser: 0, MonthlyAll: 0 }) return null;
        await using var scope = scopes.CreateAsyncScope();
        var usage = scope.ServiceProvider.GetRequiredService<BastionDbContext>().AiUsage.AsNoTracking();
        if (asking && rules.Daily > 0 && await usage.Where(u => u.UserId == user && u.Day == today).SumAsync(u => u.Questions, ct) >= rules.Daily) return $"Mehr als {rules.Daily} Fragen am Tag sind nicht erlaubt.";
        var month = new DateOnly(today.Year, today.Month, 1);
        if (rules.MonthlyUser > 0 && await usage.Where(u => u.UserId == user && u.Day >= month).SumAsync(u => u.Cost, ct) >= rules.MonthlyUser) return $"Deine Grenze von {rules.MonthlyUser:0.##} € in diesem Monat ist erreicht. Ändern kann sie ein Administrator.";
        if (rules.MonthlyAll > 0 && await usage.Where(u => u.Day >= month).SumAsync(u => u.Cost, ct) >= rules.MonthlyAll) return $"Die Grenze von {rules.MonthlyAll:0.##} € für alle zusammen ist in diesem Monat erreicht. Ändern kann sie ein Administrator.";
        return null;
    }
}
