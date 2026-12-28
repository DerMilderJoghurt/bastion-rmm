using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>
/// Öffentliche Demo (ab 0.72.0), eingeschaltet mit <c>DEMO_MODE=true</c>. Kunden, Geräte und Verlauf sind erfunden (<see cref="DemoData"/>), Aufträge an Geräte
/// spielt der Server nach (<see cref="DemoDevice"/>), nach außen geht nichts. Bei jedem Start entsteht alles neu, das Zurücksetzen ist deshalb ein Neustart.
/// </summary>
public sealed class DemoMode(bool enabled)
{
    public const string UserName = "admin", Password = "Admin";
    /// <summary>Steht auf der Seite für den zweiten Faktor schon im Feld. Ein echter Code gilt nur einmal, hier melden sich aber viele mit demselben Konto an.</summary>
    public const string Code = "123456";
    /// <summary>Kennzeichnet eine Datenbank, die nur der Demo gehört.</summary>
    public const string Marker = "demo.database";
    public const string NoPasskey = "Passkeys gehen in der Demo nicht. Im echten Betrieb meldest du dich hier mit Fingerabdruck, Gesicht, PIN oder Sicherheitsschlüssel an.";
    public const string Refused = "In der Demo ist das ausgeschaltet.";
    /// <summary>Adresse, unter der alle Besucher erscheinen: Jeder sieht den Activity Feed, echte Adressen gehören da nicht hinein.</summary>
    public static readonly System.Net.IPAddress VisitorAddress = System.Net.IPAddress.Parse("203.0.113.10");

    public bool Enabled { get; } = enabled;

    /// <summary>Versteht true/false, on/off, yes/no und 1/0. Alles andere ist ein Tippfehler und soll auffallen.</summary>
    public static bool Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "false" or "off" or "no" or "0" => false,
        "true" or "on" or "yes" or "1" => true,
        _ => throw new InvalidOperationException($"DEMO_MODE kennt nur true oder false, eingetragen ist „{value}“."),
    };

    public bool AcceptsCode(string? code) => Enabled && string.Concat((code ?? "").Where(char.IsAsciiDigit)) == Code;

    public static DemoMode From(IConfiguration configuration) => new(Parse(configuration["Bastion:Demo"] ?? configuration["DEMO_MODE"]));

    /// <summary>
    /// Vor allem anderen: Eine Demo darf nie auf echten Daten starten, denn sie löscht die Datenbank. Umgekehrt darf eine Demo-Datenbank nie in den
    /// normalen Betrieb gelangen, ihr Kennwort kennt jeder.
    /// </summary>
    public async Task PrepareAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var marked = await db.Settings.AnyAsync(s => s.Key == Marker);
        var used = await db.Users.AnyAsync() || await db.Agents.AnyAsync() || await db.Customers.AnyAsync();
        if (Check(Enabled, marked, used) is { } problem) throw new InvalidOperationException(problem);
        if (!Enabled) return;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        // Erst kennzeichnen: Bricht der Start danach ab, gilt die halb gefüllte Datenbank weiter als Demo.
        if (!marked) db.Settings.Add(new SettingEntity { Key = Marker, Value = "true" });
        await db.SaveChangesAsync();
        await WipeAsync(db);
        _world = await DemoData.CreateAsync(scope.ServiceProvider, db);
        _milliseconds = watch.ElapsedMilliseconds;
    }

    private DemoData.World? _world;
    private long _milliseconds;

    /// <summary>Nach dem Laden der Einstellungen: Inventar, Schwachstellen, Netzwerkgeräte und Verlauf.</summary>
    public async Task FillAsync(IServiceProvider services, ILogger logger)
    {
        if (_world is not { } world) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        await DemoData.FillAsync(scope.ServiceProvider, db, world);
        await DemoUpkeep.CreateAsync(db, services.GetRequiredService<Upkeep.BackupPlans>(), DateTimeOffset.UtcNow);
        await services.GetRequiredService<Users.AccessGuard>().LoadAsync(db); // kennt die Sperrliste der Demo sonst nicht
        _world = null;
        logger.LogWarning("Demo-Modus: erfundene Daten in {Milliseconds} ms angelegt. Anmeldung mit {User} / {Password}, keine echten Agents, nichts geht nach außen", _milliseconds + watch.ElapsedMilliseconds, UserName, Password);
    }

    /// <returns>Warum der Server so nicht starten darf, null = alles in Ordnung.</returns>
    internal static string? Check(bool enabled, bool marked, bool used) => (enabled, marked, used) switch
    {
        (true, false, true) => "DEMO_MODE ist an, aber diese Datenbank enthält schon Daten. Der Demo-Modus löscht beim Start alles und braucht deshalb eine eigene, leere Datenbank. Es wurde nichts geändert.",
        (false, true, _) => "Diese Datenbank gehört zu einer Demo, ihr Kennwort ist öffentlich bekannt. Für den normalen Betrieb eine neue, leere Datenbank verwenden oder DEMO_MODE wieder auf true stellen.",
        _ => null,
    };

    private static async Task WipeAsync(BastionDbContext db)
    {
        var tables = db.Model.GetEntityTypes().Select(t => t.GetTableName()).OfType<string>().Distinct().Where(t => t != "settings").Select(t => $"\"{t}\"");
#pragma warning disable EF1002 // Nur Tabellennamen aus dem eigenen Modell.
        await db.Database.ExecuteSqlRawAsync($"TRUNCATE {string.Join(", ", tables)} RESTART IDENTITY CASCADE");
#pragma warning restore EF1002
        await db.Settings.Where(s => s.Key != Marker).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
    }
}
