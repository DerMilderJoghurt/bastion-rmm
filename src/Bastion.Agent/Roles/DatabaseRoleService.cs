using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Roles;

/// <summary>
/// PostgreSQL, MySQL und MariaDB unter Windows. Anders als unter Linux lassen sie das Systemkonto nicht ohne Kennwort hinein, deshalb gibt es hier nur Dienst,
/// Version, Datenordner und freien Platz.
/// </summary>
internal sealed partial class DatabaseRoleService(ServerService service, params string[] programs) : IRoleService
{
    public ServerService Service => service;
    public bool Here() => OperatingSystem.IsWindows() && ServicePrograms.Find(programs).Count > 0;

    public Task<ServiceStateDto> ReadAsync()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Gibt es nur auf Windows-Geräten.");
        // Die übrigen Tabellen fehlen mit Absicht, dann zeigt Bastion auch keine leeren Unterreiter dafür.
        return Task.FromResult(new ServiceStateDto([], new() { ["instances"] = [.. ServicePrograms.Find(programs).Select(Row)] }));
    }

    public async Task<RoleResult> RunAsync(RoleOrder order)
    {
        if (!OperatingSystem.IsWindows() || order.Op.Key != "instance.restart") throw new InvalidOperationException("Das geht unter Windows noch nicht.");
        if (ServicePrograms.Find(programs).All(p => p.Name != order.Ids[0])) throw new InvalidOperationException("Diesen Dienst gibt es hier nicht mehr.");
        var result = await ServiceActions.ControlAsync(new Dictionary<string, string> { ["name"] = order.Ids[0], ["op"] = "restart" }, order.By);
        return result.Ok ? new("Neu gestartet.") : throw new InvalidOperationException(result.Message);
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<string, object?> Row(ServiceProgram p)
    {
        var folder = DataFolder(p.Command, file => { try { return File.ReadAllText(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } });
        long? free = null;
        if (folder is { Length: > 2 } && folder[1] == ':') try { free = new DriveInfo(folder[..1]).AvailableFreeSpace; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return Row(p, ServicePrograms.Runs(p.Name), folder, free);
    }

    internal static Dictionary<string, object?> Row(ServiceProgram p, bool run, string? folder, long? free)
    {
        var (name, version, until) = Product(p);
        return new()
        {
            ["id"] = p.Name, ["title"] = p.Display, ["product"] = $"{name} {version}".Trim(), ["state"] = run ? "Läuft" : "Gestoppt", ["tone"] = run ? "ok" : "bad", ["run"] = run ? 1L : 0L, ["accessText"] = "Nur Dienst und Version", ["access"] = "none",
            ["can"] = 0L, ["reload"] = 0L, ["restart"] = 1L, ["source"] = $"Windows-Dienst {p.Name}", ["path"] = folder, ["free"] = free, ["support"] = until is null ? null : new DateTimeOffset(until.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds(),
            ["note"] = $"Unter Windows lässt {name} das Systemkonto nicht ohne Kennwort hinein. Datenbanken, Sitzungen und Einstellungen zeigt Bastion deshalb nur unter Linux.",
        };
    }

    // Dieselben Angaben wie im Agent für Linux (postgres.go und mysql.go).
    private static readonly Dictionary<string, string> Until = new()
    {
        ["PostgreSQL 10"] = "2022-11-10", ["PostgreSQL 11"] = "2023-11-09", ["PostgreSQL 12"] = "2024-11-21", ["PostgreSQL 13"] = "2025-11-13", ["PostgreSQL 14"] = "2026-11-12", ["PostgreSQL 15"] = "2027-11-11", ["PostgreSQL 16"] = "2028-11-09", ["PostgreSQL 17"] = "2029-11-08", ["PostgreSQL 18"] = "2030-11-14", ["PostgreSQL 19"] = "2031-11-19",
        ["MariaDB 10.5"] = "2025-06-24", ["MariaDB 10.6"] = "2026-07-06", ["MariaDB 10.11"] = "2028-02-16", ["MariaDB 11.4"] = "2029-05-29", ["MariaDB 11.8"] = "2028-06-04", ["MariaDB 12.3"] = "2029-06-12", ["MySQL 5.7"] = "2023-10-31", ["MySQL 8.0"] = "2026-04-30", ["MySQL 8.4"] = "2032-04-30", ["MySQL 9.7"] = "2034-04-30",
    };

    internal static (string Name, string Version, DateOnly? Until) Product(ServiceProgram p)
    {
        var program = Path.GetFileName(p.Program.Replace('\\', '/')).ToLowerInvariant();
        var name = program.StartsWith("pg_", StringComparison.Ordinal) || program.StartsWith("postgres", StringComparison.Ordinal) ? "PostgreSQL" : program.StartsWith("maria", StringComparison.Ordinal) || (p.Program + p.Display + p.Version).Contains("mariadb", StringComparison.OrdinalIgnoreCase) ? "MariaDB" : "MySQL";
        var version = VersionText.Match(p.Version).Value;
        var parts = version.Split('.');
        var branch = name == "PostgreSQL" ? parts[0] : string.Join('.', parts.Take(2));
        return (name, version, Until.TryGetValue($"{name} {branch}", out var day) ? DateOnly.Parse(day, CultureInfo.InvariantCulture) : null);
    }

    /// <summary>Datenordner aus dem Aufruf oder aus der Datei, die dort als Einstellungen genannt ist.</summary>
    internal static string? DataFolder(string command, Func<string, string?> read)
    {
        if ((ServicePrograms.Option(command, "-D") ?? ServicePrograms.Option(command, "--datadir")) is { } folder) return folder.Replace('/', '\\').TrimEnd('\\');
        return ServicePrograms.Option(command, "--defaults-file") is { } file && read(file) is { } text && DataLine.Match(text) is { Success: true } m ? m.Groups[1].Value.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\') : null;
    }

    [GeneratedRegex(@"\d+(\.\d+)*")]
    private static partial Regex VersionText { get; }
    [GeneratedRegex(@"^\s*datadir\s*=\s*(.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex DataLine { get; }
}
