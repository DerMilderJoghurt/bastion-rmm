using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Data;

public static class DatabaseMigrator
{
    /// <summary>Wendet ausstehende Migrationen an und wartet dabei, bis PostgreSQL erreichbar ist.</summary>
    public static async Task MigrateAsync(IServiceProvider services, ILogger logger)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                await db.Database.MigrateAsync();
                logger.LogInformation("Datenbank ist auf dem aktuellen Stand");
                return;
            }
            catch (Exception ex) when (attempt < 30 && ex is Npgsql.NpgsqlException or TimeoutException)
            {
                logger.LogWarning("Datenbank nicht erreichbar (Versuch {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }
}
