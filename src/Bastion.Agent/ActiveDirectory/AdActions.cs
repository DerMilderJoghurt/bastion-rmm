using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>Ändert das Verzeichnis auf einem Domänencontroller (ab 0.103.0). Alle Angaben werden hier noch einmal geprüft und gehen nie in den Text eines Skripts.</summary>
public static class AdActions
{
    private const int MaxData = 30_000, MaxPassword = 256;

    private static readonly JsonSerializerOptions Compact = new(CleanTextConverter.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly SemaphoreSlim One = new(1, 1);

    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!OperatingSystem.IsWindows() || !LocalUserActions.IsDomainController()) return new(false, "Dieses Gerät ist kein Domänencontroller.");
        if (Check(args, out var env) is { } wrong) return new(false, wrong);
        var op = env["op"];
        // Eine Änderung nach der anderen, sonst sehen sich zwei Prüfungen gegenseitig nicht.
        await One.WaitAsync();
        try
        {
            var r = await PowerShellRunner.RunAsync(AdChangeScripts.For(op)!, env, TimeSpan.FromMinutes(op is AdOps.Sync ? 5 : 4));
            var items = Items(r.Output);
            foreach (var i in items) VerboseLog.Step("Verzeichnis", $"{op} {i.Name}: {i.Error ?? "erledigt"}");
            if (items.Count == 0) return new(false, r.ExitCode != 0 || r.Error.Length > 0 ? AdReader.Explain(r.Error) : "Der Domänencontroller hat keine Antwort gegeben. Bitte neu laden und nachsehen, ob die Änderung da ist.");
            return Result(op, items);
        }
        finally { One.Release(); }
    }

    internal static List<AdChangedDto> Items(string output)
    {
        var items = new List<AdChangedDto>();
        foreach (var line in output.Split('\n'))
            if (line.TrimStart().StartsWith('{'))
                try { if (JsonSerializer.Deserialize<AdChangedDto>(line, CleanTextConverter.Web) is { } item) items.Add(item with { Error = Readable(item) }); } catch (JsonException) { }
        return items;
    }

    private static string? Readable(AdChangedDto item) => item.Error is { } e && e.StartsWith("ADMIN:", StringComparison.Ordinal)
        ? $"Das Objekt hat Macht über die ganze Domäne (über „{e[6..]}“). Dafür fehlt das Recht „Admin-Konten der Domäne ändern“." : string.IsNullOrEmpty(item.Error) ? null : item.Error;

    private static AgentActionResult Result(string op, List<AdChangedDto> items)
    {
        var (ok, output) = (items.Count(i => i.Error is null), JsonSerializer.Serialize(items, Compact));
        if (items.Count == 1) return items[0] is { Error: { } e } ? new(false, items[0].Name.Length > 0 ? $"{items[0].Name}: {e}" : e, output) : new(true, Done(op, items[0].Name), output);
        var first = items.FirstOrDefault(i => i.Error is not null);
        if (first is null) return new(true, $"{ok} Objekte: {Verb(op)}.", output);
        return new(ok > 0, $"{ok} von {items.Count} erledigt. {first.Name}: {first.Error}", output);
    }

    private static string Done(string op, string name) => op switch
    {
        AdOps.Sync => "Der Abgleich zwischen den Domänencontrollern ist angestoßen.",
        AdOps.Bin => "Der Papierkorb ist eingeschaltet.",
        AdOps.Roles => $"Dieser Server hat jetzt die Rolle „{AdRoles.Title(name)}“.",
        AdOps.RuleSave => $"Kennwortregel „{name}“ gespeichert.",
        AdOps.RuleDelete => $"Kennwortregel „{name}“ gelöscht.",
        _ => $"„{name}“: {Verb(op)}.",
    };

    private static string Verb(string op) => op switch
    {
        AdOps.Unlock => "entsperrt", AdOps.Password => "neues Kennwort gesetzt", AdOps.MustChange => "Kennwort muss bei der nächsten Anmeldung geändert werden", AdOps.Enable => "aktiviert", AdOps.Disable => "deaktiviert", AdOps.Create => "angelegt",
        AdOps.Rename => "umbenannt", AdOps.Move => "verschoben", AdOps.Join => "in die Gruppe aufgenommen", AdOps.Quit => "aus der Gruppe entfernt", AdOps.Leave => "ausgeschieden", AdOps.Delete => "gelöscht", AdOps.Restore => "wiederhergestellt", _ => "gespeichert",
    };

    /// <summary>Prüft alles, was vom Server kommt. Gibt zurück, was nicht stimmt, sonst null.</summary>
    internal static string? Check(IReadOnlyDictionary<string, string> args, out Dictionary<string, string> env)
    {
        env = [];
        var op = args.GetValueOrDefault("op") ?? "";
        if (!AdOps.Need.TryGetValue(op, out var need)) return "Diese Änderung kennt der Agent nicht. Ist er aktuell?";
        var admin = args.GetValueOrDefault("admin") == "1";
        if (need == AdOps.NeedAdmin && !admin) return "Dafür fehlt das Recht „Admin-Konten der Domäne ändern“.";
        var ids = (args.GetValueOrDefault("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        if (ids.Any(i => !Guid.TryParse(i, out _))) return "Unbekanntes Objekt.";
        if (ids.Count > AdOps.MaxIds) return $"Höchstens {AdOps.MaxIds} Objekte auf einmal.";
        var none = op is AdOps.Create or AdOps.RuleSave or AdOps.Roles or AdOps.Bin or AdOps.Sync;
        if (!none && ids.Count == 0) return "Es ist nichts ausgewählt.";
        if (op is AdOps.Edit or AdOps.Rename && ids.Count != 1) return "Das geht nur bei einem Objekt auf einmal.";

        AdChangeDto? data = null;
        if (args.GetValueOrDefault("data") is { Length: > 0 } json)
            try { data = JsonSerializer.Deserialize<AdChangeDto>(json, CleanTextConverter.Web); } catch (JsonException) { return "Die Angaben sind unlesbar."; }
        if (AdChangeCheck.Wrong(op, data ??= new()) is { } wrong) return wrong;
        if (data.Fields?.Keys.FirstOrDefault(AdDetails.Locked) is { } locked) return $"Das Attribut „{locked}“ lässt sich hier nicht ändern.";

        if (op == AdOps.Password || op == AdOps.Create && data.Kind == AdObjectKinds.User)
        {
            var password = args.GetValueOrDefault("password") ?? "";
            if (password.Length is 0 or > MaxPassword || password.Any(char.IsControl)) return "Das Kennwort ist leer, zu lang oder enthält Steuerzeichen.";
            env["password"] = password;
        }
        var clean = JsonSerializer.Serialize(data, Compact);
        if (clean.Length > MaxData) return "Das sind zu viele Angaben auf einmal.";
        env["op"] = op; env["ids"] = string.Join(',', ids); env["admin"] = admin ? "1" : "0"; env["data"] = clean;
        return null;
    }
}
