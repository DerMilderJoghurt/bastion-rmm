using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.Assignments;
using Bastion.Shared.Contracts;

namespace Bastion.Server.LocalGroups;

/// <summary>Wer in den lokalen Gruppen stehen darf (ab 0.70.1). Nach dem Update ist überall aus.</summary>
public sealed partial record GroupRule : IScopedRule<GroupRule>
{
    public const string Off = "off", Report = "report", Align = "align";
    public const int MaxName = 256;

    public string Mode { get; init; } = Off;
    /// <summary>Ob „Administratoren“ bzw. „Benutzer“ überhaupt geprüft wird. Eine leere Liste hieße sonst, dass niemand hineindarf.</summary>
    public bool Admins { get; init; } = true;
    public bool Users { get; init; }
    public IReadOnlyList<GroupEntry> AdminList { get; init; } = [];
    public IReadOnlyList<GroupEntry> UserList { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public bool Enabled => Mode != Off && (Admins || Users);
    [System.Text.Json.Serialization.JsonIgnore] public bool Aligns => Enabled && Mode == Align;
    [System.Text.Json.Serialization.JsonIgnore] public string ModeText => !Enabled ? "Aus" : Mode == Align ? "Automatisch angleichen" : "Nur melden";

    public GroupRule Clean() => this with { Mode = Mode is Report or Align ? Mode : Off, AdminList = Clean(AdminList), UserList = Clean(UserList) };

    private static List<GroupEntry> Clean(IReadOnlyList<GroupEntry>? list)
        => (list ?? []).Select(Read).OfType<GroupEntry>().DistinctBy(e => e.Sid ?? (e.IsLocal ? e.Short : e.Name).ToUpperInvariant()).Take(GroupPolicy.MaxEntries).ToList();

    [GeneratedRegex(@"^S-1-\d{1,3}(-\d{1,10}){1,14}$")] private static partial Regex SidText();

    /// <returns>null = das ist kein Konto.</returns>
    public static GroupEntry? Read(GroupEntry? entry)
    {
        var name = (entry?.Name ?? "").Trim();
        var sid = string.IsNullOrWhiteSpace(entry?.Sid) ? null : entry.Sid.Trim();
        if (sid is null && SidText().IsMatch(name)) sid = name;
        if (name.Length is 0 or > MaxName || name.Any(char.IsControl) || name.IndexOfAny(['"', '/', '[', ']', ':', ';', '|', '=', '+', '*', '?', '<', '>']) >= 0 || sid is not null && !SidText().IsMatch(sid)) return null;
        var parts = name.Split('\\');
        if (parts.Length > 2 || parts.Any(string.IsNullOrWhiteSpace)) return null;
        return sid is null && new GroupEntry(name) is { IsLocal: true } local ? new($@".\{local.Short}") : new(name, sid);
    }

    public IReadOnlyList<GroupWish> Wishes() => [.. Admins ? [new GroupWish(GroupPolicy.Admins, AdminList)] : Array.Empty<GroupWish>(), .. Users ? [new GroupWish(GroupPolicy.Users, UserList)] : Array.Empty<GroupWish>()];

    // Listen vergleicht ein record nur nach der Referenz.
    public bool Equals(GroupRule? other) => other is not null && GroupRules.ToJson(this) == GroupRules.ToJson(other);
    public override int GetHashCode() => GroupRules.ToJson(this).GetHashCode(StringComparison.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore] public string Key => Enabled ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(GroupRules.ToJson(this))))[..32] : "";

    public string Describe()
    {
        static string List(string group, bool on, IReadOnlyList<GroupEntry> list) => !on ? "" : $"{group}: {(list.Count == 0 ? "niemand zusätzlich" : string.Join(", ", list.Take(15).Select(e => e.Name)) + (list.Count > 15 ? $" und {list.Count - 15} weitere" : ""))}";
        return Enabled ? string.Join("; ", new[] { ModeText, List("Administratoren", Admins, AdminList), List("Benutzer", Users, UserList) }.Where(t => t.Length > 0)) : "aus";
    }
}

public sealed class GroupRules() : ScopedRules<GroupRule>("groups");
