using System.Reflection;
using System.Text.RegularExpressions;
using Bastion.Server.Api;
using Bastion.Server.Data.Migrations;
using Bastion.Server.Remote;
using Bastion.Server.ServerRoles.Services;
using Bastion.Server.ServerRoles;
using Bastion.Shared.Contracts;
using Bastion.Server.Users;

namespace Bastion.Tests;

/// <summary>Die feinere Aufteilung der Rechte (0.107.0): Nach dem Update darf jeder genau dasselbe wie vorher, und jede Aktion prüft ein Recht, das es gibt.</summary>
public partial class FinerPermissionTests
{
    private static readonly string Server = Path.Combine(Root(), "src", "Bastion.Server");
    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    /// <summary>Recht von früher, das zu einem heutigen gehört. „any:“ steht für alle daraus.</summary>
    private static string OldOf(string? right) => right is null ? "" : right.StartsWith(Permissions.Any.Prefix, StringComparison.Ordinal) ? right[Permissions.Any.Prefix.Length..] : Permissions.Find(right)?.Old ?? $"unbekannt: {right}";

    [Fact]
    public void Every_right_from_before_lives_on()
    {
        Assert.Equal(157, PermissionHistory.Count);
        Assert.All(PermissionHistory.Keys, k => Assert.Contains(Permissions.All, p => p.Old == k));
        Assert.All(Permissions.All.Where(p => p.Old.Length > 0), p => Assert.NotNull(PermissionHistory.Label(p.Old)));
        Assert.Equal(Permissions.All.Count, Permissions.All.Select(p => p.Name).Distinct().Count());
        // Spalte in der Datenbank.
        Assert.All(Permissions.All, p => Assert.True(p.Key.Length <= 64, p.Key));
    }

    /// <summary>Kein neues Recht schließt mehr ein als das alte, aus dem es entstand. Sonst käme mit dem Update etwas dazu.</summary>
    [Fact]
    public void An_old_name_grants_what_it_did_and_nothing_more()
        // Heißt ein Recht heute noch genauso, zählt nur es selbst: Die gespeicherten von früher stellt die Umstellung um.
        => Assert.All(PermissionHistory.Keys, k =>
        {
            Assert.Empty(Permissions.Expand(k).Except(PermissionHistory.Rights(k)));
            if (!Permissions.IsKnown(k)) Assert.Equal(PermissionHistory.Rights(k).Order(), Permissions.Expand(k).Order());
        });

    /// <summary>Ein Recht, nach dem sich fragen lässt: eins aus der Liste oder „irgendeins aus“ einem früheren.</summary>
    internal static bool Asks(string right) => Permissions.IsKnown(right) || right.StartsWith(Permissions.Any.Prefix, StringComparison.Ordinal) && PermissionHistory.Keys.Contains(right[Permissions.Any.Prefix.Length..]);

    [Fact]
    public void Rights_only_become_more_limited_never_less()
        => Assert.All(Permissions.All.Where(p => p.Old.Length > 0 && PermissionHistory.Global(p.Old)), p => Assert.True(p.Global, p.Key));

    /// <summary>Keine Stufe schaltet Gefährliches mit ein, auch nicht auf dem Umweg über ein eingeschlossenes Recht.</summary>
    [Fact]
    public void Harmless_rights_never_bring_a_dangerous_one()
        => Assert.All(Permissions.All.Where(p => !p.Danger), p => Assert.DoesNotContain(Permissions.Expand(p.Key), k => Permissions.Find(k)!.Danger));

    [Fact]
    public void A_right_never_needs_a_higher_level()
        => Assert.All(Permissions.All, p => Assert.All(p.Implies, i => Assert.True(Permissions.Find(i)!.Level <= p.Level, $"{p.Key} → {i}")));

    [Fact]
    public void The_migration_follows_the_list()
    {
        var map = (ValueTuple<string, string, string>[])typeof(FinerPermissions).GetField("Map", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Assert.Equal(PermissionHistory.Keys.Order(), map.Select(m => m.Item1).Order());
        // Fällt später ein Recht weg oder heißt anders, braucht es eine eigene Migration. Diese hier bleibt, wie sie ist.
        Assert.All(map.SelectMany(m => m.Item3.Split(' ')), k => Assert.Equal(k.EndsWith('!'), Permissions.Find(k.TrimEnd('!'))!.Global));
        Assert.Equal(Permissions.All.Where(p => p.Old.Length > 0).Select(p => (p.Old, p.Key)).Order(), map.SelectMany(m => m.Item3.Split(' ').Select(k => (m.Item1, k.TrimEnd('!')))).Order());
    }

    /// <summary>Alle Funktionen der API aus der 0.106.0 mit dem Recht, das sie damals verlangten: Das heutige ist ein Teil davon.</summary>
    [Fact]
    public void Every_api_function_still_asks_for_a_part_of_its_former_right()
    {
        var before = File.ReadAllLines(Path.Combine(Root(), "tests", "Bastion.Tests", "Data", "rechte-0.106.0.txt")).Select(l => l.Split('|')).ToDictionary(l => l[0], l => l[1]);
        var now = Operations.All.Where(o => before.ContainsKey(o.Id)).ToList();
        Assert.True(now.Count > 1000);
        // Bei diesen vier nannte die Beschreibung bis zur 0.106.0 ein anderes Recht als das, das die Funktion selbst schon immer verlangt.
        string[] corrected = ["bitlocker_drives", "site_outages", "acknowledge_logins", "delete_login"];
        Assert.Empty(now.Where(o => OldOf(o.Permission) != before[o.Id] && !corrected.Contains(o.Id)).Select(o => $"{o.Id}: {before[o.Id]} → {o.Permission}"));
        Assert.All(Operations.All, o => Assert.True(string.IsNullOrEmpty(o.Permission) || Permissions.IsKnown(o.Permission) || o.Permission.StartsWith(Permissions.Any.Prefix, StringComparison.Ordinal), $"{o.Id}: {o.Permission}"));
    }

    [Fact]
    public void Every_action_on_a_server_service_has_a_right()
    {
        foreach (var service in ServerServices.All)
        {
            Assert.NotNull(Permissions.Find(ServiceRights.View(service.Key)));
            Assert.All(service.Ops, op => Assert.NotNull(Permissions.Find(ServiceRights.For(service, op))));
        }
    }

    [Fact]
    public void Names_for_any_part_of_a_right_exist()
        => Assert.All(typeof(Permissions.Any).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!), k => Assert.NotNull(PermissionHistory.Label(OldOf(k))));

    [Fact]
    public void Queued_actions_from_before_the_update_still_know_their_right()
    {
        Assert.Equal(Permissions.Any.DevicesPower, Permissions.Current("devices.power"));
        Assert.Equal(Permissions.DevicesPowerRestart, Permissions.Current(Permissions.DevicesPowerRestart));
        Assert.Equal("gibt.es.nicht", Permissions.Current("gibt.es.nicht"));
        Assert.True(new EffectiveAccess([(Permissions.DevicesPowerRestart, null)]).Has(Permissions.Current("devices.power"), null));
    }

    /// <summary>Oberfläche: Jeder Name in data-need und bastionMay ist ein Recht, sonst fehlte ein Knopf für immer.</summary>
    [Fact]
    public void Pages_and_scripts_only_name_rights_that_exist()
    {
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Server, "wwwroot", "js"), "*.js").Concat(Directory.EnumerateFiles(Path.Combine(Server, "Pages"), "*.cshtml", SearchOption.AllDirectories)))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in MayCall().Matches(text)) bad.AddRange(Quoted().Matches(m.Groups[1].Value).Select(q => q.Groups[1].Value).Where(k => !Known(k)).Select(k => $"{Path.GetFileName(file)}: {k}"));
            foreach (Match m in Need().Matches(text)) bad.AddRange(m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(k => !Known(k)).Select(k => $"{Path.GetFileName(file)}: {k}"));
        }
        Assert.Empty(bad);
        static bool Known(string k) => Permissions.IsKnown(k) ;
    }

    /// <summary>Jedes Recht wird irgendwo geprüft. Ein Haken, der nichts bewirkt, wäre schlimmer als keiner.</summary>
    [Fact]
    public void Every_right_is_checked_somewhere()
    {
        var names = typeof(Permissions).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).ToDictionary(f => (string)f.GetRawConstantValue()!, f => f.Name);
        var text = string.Join('\n', new[] { "*.cs", "*.cshtml", "*.js" }.SelectMany(p => Directory.EnumerateFiles(Server, p, SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains("Migrations") && Path.GetFileName(f) is not ("Permissions.cs" or "PermissionCatalog.cs" or "PermissionHistory.cs"))
            .Select(File.ReadAllText));
        var used = Constant().Matches(text).Select(m => m.Value).ToHashSet();
        var services = ServerServices.All.SelectMany(s => s.Ops.Select(o => ServiceRights.For(s, o)).Append(ServiceRights.View(s.Key)).Append(ServiceRights.For(s, s.Ops[0] with { Key = "service.start", Query = false }))).ToHashSet();
        Assert.Empty(Permissions.All.Where(p => !services.Contains(p.Key) && !used.Contains(names[p.Key]) && !text.Contains($"'{p.Key}'", StringComparison.Ordinal)).Select(p => $"{p.Key} ({p.Name})"));
    }

    /// <summary>Wer Benutzer anlegen darf, aber keine Rollen verwalten, vergibt höchstens Rollen, deren Rechte er selbst hat.</summary>
    [Fact]
    public void Nobody_covers_a_role_that_may_more()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var mine = new EffectiveAccess([(Permissions.UsersManageEdit, null), (Permissions.DevicesView, null), (Permissions.DevicesPowerRestart, a)]);
        Assert.True(mine.Covers(new([(Permissions.DevicesView, b), (Permissions.DevicesPowerRestart, a)])));
        Assert.False(mine.Covers(new([(Permissions.DevicesPowerRestart, null)])));
        Assert.False(mine.Covers(new([(Permissions.DevicesPowerRestart, b)])));
        Assert.False(mine.Covers(new([(Permissions.DevicesPowerShutdown, a)])));
        Assert.False(mine.Covers(new([(Permissions.FullAccess, null)])));
    }

    [GeneratedRegex(@"bastionMay\(((?:[^()]|\([^()]*\))*)\)")] private static partial Regex MayCall();
    [GeneratedRegex(@"'([a-z]+(?::[a-z]+)?(?:\.[a-z]+)+)'")] private static partial Regex Quoted();
    [GeneratedRegex("data-need=\"([a-z.: ]+)\"")] private static partial Regex Need();
    [GeneratedRegex(@"(?<=\b(?:P|Permissions)\.)[A-Z]\w+")] private static partial Regex Constant();
}
