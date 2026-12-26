using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Software- und Dienste-Liste aus Inventar oder Live-Abfrage kürzen und als JSON speichern.</summary>
public static class SoftwareStore
{
    public const int MaxEntries = 5000;

    public static string Serialize(IEnumerable<SoftwareDto> list)
        => JsonSerializer.Serialize(list.Take(MaxEntries).Select(s => s with
        {
            Id = Clip(s.Id, 300)!, Name = Clip(s.Name, 200)!, Version = Clip(s.Version, 64), Publisher = Clip(s.Publisher, 200),
            Location = Clip(s.Location, 260), Source = Clip(s.Source, 16)!, Scope = Clip(s.Scope, 8)!, User = Clip(s.User, 64),
            FromSource = Clip(s.FromSource, 200), SourceVersion = Clip(s.SourceVersion, 80), File = Clip(s.File, 260), FileVersion = Clip(s.FileVersion, 64), Detail = Clip(s.Detail, 160),
        }).ToList(), JsonSerializerOptions.Web);

    /// <summary>Funde des Schwachstellen-Scans (ab 0.69.0), gekürzt.</summary>
    public static string Serialize(IEnumerable<FoundProgramDto> list)
        => JsonSerializer.Serialize(list.Where(f => f is { Name: not null, Version: not null, Path: not null }).Take(VulnScanDto.MaxFound).Select(f => f with
        {
            Kind = f.Kind == "setup" ? "setup" : "portable", Name = Clip(f.Name, 200)!, Version = Clip(f.Version, 64)!, Publisher = Clip(f.Publisher, 200), Path = Clip(f.Path, 400)!, Copies = Math.Max(0, f.Copies),
        }).ToList(), JsonSerializerOptions.Web);

    public static string Serialize(IEnumerable<ServiceDto> list)
        => JsonSerializer.Serialize(list.Take(MaxEntries).Select(s => s with
        {
            Name = Clip(s.Name, 256)!, DisplayName = Clip(s.DisplayName, 256)!, Status = Clip(s.Status, 16)!,
            StartType = Clip(s.StartType, 16)!, Description = Clip(s.Description, 400),
        }).ToList(), JsonSerializerOptions.Web);

    /// <summary>Rollen und Features aus dem Inventar (ab 0.29.0), gekürzt.</summary>
    public static string Serialize(IEnumerable<RoleDto> list)
        => JsonSerializer.Serialize(list.Take(1000).Select(r => r with
        {
            Name = Clip(r.Name, 128)!, DisplayName = Clip(RoleName(r), 200)!, Type = Clip(r.Type, 16)!, Parent = Clip(r.Parent, 128),
        }).ToList(), JsonSerializerOptions.Web);

    /// <summary>
    /// Windows Server 2025 nennt „WindowsAdminCenterSetup“ mit einem vergessenen Platzhalter aus der Übersetzung: lateinisch aussehender Text aus
    /// kyrillischen und griechischen Buchstaben. Beides zusammen kommt in echten Namen nicht vor, dann gilt der Systemname.
    /// </summary>
    internal static string RoleName(RoleDto r)
    {
        var text = r.DisplayName ?? "";
        if (!text.Any(c => c is >= '\u0400' and <= '\u052F') || !text.Any(c => c is >= '\u0370' and <= '\u03FF')) return text;
        return System.Text.RegularExpressions.Regex.Replace((r.Name ?? "").Replace('-', ' ').Replace('_', ' '), "(?<=[a-z0-9])(?=[A-Z])", " ");
    }

    public const int MaxUsers = 2000;

    /// <summary>Benutzer aus dem Inventar (ab 0.26.0), gekürzt.</summary>
    public static string Serialize(LocalUsersDto u)
        => JsonSerializer.Serialize(new LocalUsersDto(u.Mode == "ad" ? "ad" : "local", Clip(u.Domain, 128),
            (u.Users ?? []).Take(MaxUsers).Select(x => x with
            {
                Name = Clip(x.Name, 128)!, FullName = Clip(x.FullName, 128), Description = Clip(x.Description, 256), Container = Clip(x.Container, 256),
            }).ToList()), JsonSerializerOptions.Web);

    public static string Serialize(HardwareDto h)
    {
        static List<string> L(IReadOnlyList<string>? l, int n, int len) => (l ?? []).Take(n).Select(x => Clip(x, len)!).ToList();
        var f = h.Firmware;
        return JsonSerializer.Serialize(new HardwareDto(
            f is null ? null : f with
            {
                Cpu = Clip(f.Cpu, 128), Architecture = Clip(f.Architecture, 16), BiosVendor = Clip(f.BiosVendor, 64), BiosVersion = Clip(f.BiosVersion, 64),
                BiosDate = Clip(f.BiosDate, 16), BoardVendor = Clip(f.BoardVendor, 64), BoardModel = Clip(f.BoardModel, 64), BoardSerial = Clip(f.BoardSerial, 64),
            },
            h.Adapters?.Take(32).Select(n => n with
            {
                Name = Clip(n.Name, 128)!, Description = Clip(n.Description, 128), Type = Clip(n.Type, 16)!, Mac = Clip(n.Mac, 17),
                Addresses = L(n.Addresses, 8, 64), Gateways = L(n.Gateways, 4, 64), Dns = L(n.Dns, 6, 64),
            }).ToList(),
            h.Memory?.Take(64).Select(m => m with { Slot = Clip(m.Slot, 64)!, Type = Clip(m.Type, 16), Manufacturer = Clip(m.Manufacturer, 64), PartNumber = Clip(m.PartNumber, 64) }).ToList(),
            h.Monitors?.Take(16).Select(m => m with { Name = Clip(m.Name, 64)!, Manufacturer = Clip(m.Manufacturer, 64), Connection = Clip(m.Connection, 32), Serial = Clip(m.Serial, 64) }).ToList(),
            h.Gpus?.Take(8).Select(g => g with { Name = Clip(g.Name, 128)!, Driver = Clip(g.Driver, 64) }).ToList()), JsonSerializerOptions.Web);
    }

    private static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
