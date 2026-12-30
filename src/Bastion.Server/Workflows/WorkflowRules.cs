using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Api;
using Bastion.Server.Assignments;
using Bastion.Server.Blocks;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Microsoft.AspNetCore.DataProtection;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Workflows;

/// <summary>Verschlüsselt, was in Schritten und Läufen geheim ist.</summary>
public sealed class WorkflowVault(IDataProtectionProvider protection)
{
    public const string Mark = "enc:", Stars = "***";
    private readonly IDataProtector _protector = protection.CreateProtector("Bastion.Workflows.v1");
    public static bool Sealed(string value) => value.StartsWith(Mark, StringComparison.Ordinal);
    public string Seal(string plain) => plain.Length == 0 ? "" : Mark + _protector.Protect(plain);
    /// <summary>null = nicht mehr lesbar.</summary>
    public string? Open(string value)
    {
        if (!Sealed(value)) return value;
        try { return _protector.Unprotect(value[Mark.Length..]); }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>Prüft und bereinigt Workflows aus Browser, API und Dateien und sagt, welche Rechte sie brauchen.</summary>
public static class WorkflowRules
{
    public const int MaxTriggers = 20, MaxSteps = 100, MaxDepth = 5, MaxText = 4000, MaxName = 120, MaxVariables = 50, MaxQuestions = 20, MaxDevices = 5000, MaxPause = 60 * 24 * 365, MaxTogether = 60 * 24 * 7;

    /// <summary>Diese Funktionen bietet „Andere Funktion“ nicht an: Sie ändern Zugänge, geben Geheimes heraus oder starten wieder Workflows.</summary>
    private static readonly string[] Barred = ["/users", "/roles", "/api-keys", "/mcp", "/workflows", "/community", "/settings", "/maintenance", "/library", "/account", "/ai-commands", "/passwords", "/admin-passwords", "/install-tokens", "/me", "/agents", "/server", "/extensions", "/package-sources", "/sensors", "/activity", "/community", "/connect"];
    public static bool Offers(Operation op) => !op.Reads && !op.Mcp && !op.RawBody && !op.Download && op.Target is not FormsTarget && !Barred.Any(b => op.Path.StartsWith(b, StringComparison.OrdinalIgnoreCase)) && !op.Path.Contains("password", StringComparison.OrdinalIgnoreCase) && !op.Path.Contains("token", StringComparison.OrdinalIgnoreCase);
    public static Operation? OperationOf(string? id) => Operations.Rest.FirstOrDefault(o => o.Id == id) is { } op && Offers(op) ? op : null;

    /// <summary>Wirft <see cref="ArgumentException"/> mit einer Meldung für die Oberfläche.</summary>
    /// <param name="before">Bisheriger Stand: Verdeckte Geheimnisse (***) bleiben, wie sie waren.</param>
    /// <param name="confirm">Er soll laufen: Alles Nötige muss ausgefüllt und störende Schritte müssen bestätigt sein. Ein ausgeschalteter darf unfertig bleiben.</param>
    public static WorkflowDefinition Clean(WorkflowDefinition d, bool block, WorkflowDefinition? before, WorkflowVault vault, IReadOnlyDictionary<Guid, string> fields, bool confirm)
    {
        if (d.Triggers.Count > MaxTriggers) throw new ArgumentException($"Mehr als {MaxTriggers} Auslöser gehen nicht.");
        var known = (before?.Steps ?? []).GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var total = 0;
        HashSet<string> ids = [];
        string Id(string id) { id = id is { Length: > 0 and <= 40 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && ids.Add(id) ? id : Guid.NewGuid().ToString("N")[..12]; ids.Add(id); return id; }

        Dictionary<string, string> With(WorkflowKind kind, Dictionary<string, string>? given, WorkflowStep? old)
        {
            Dictionary<string, string> result = [];
            foreach (var f in kind.Fields)
            {
                var value = given?.GetValueOrDefault(f.Key)?.Replace("\0", "") ?? "";
                if (value.Length > (f.Type == "values" && kind.Ready is not null ? BlockCatalog.MaxValue * 4 : f.Type is "values" or "area" ? MaxText * 2 : MaxText)) throw new ArgumentException($"„{kind.Label}“: „{f.Label}“ ist zu lang.");
                if (f.Type is not ("area" or "values" or "secret")) value = value.Trim();
                if (!Shown(f, result)) continue;
                if (f.Type == "secret")
                {
                    if (value == WorkflowVault.Stars) value = old?.With.GetValueOrDefault(f.Key) ?? "";
                    else if (WorkflowVault.Sealed(value)) value = old?.With.GetValueOrDefault(f.Key) == value ? value : "";
                    else value = vault.Seal(value);
                }
                if (value.Length == 0 && f.Usual.Length > 0 && f.Type is "choice" or "switch" or "number" && value.Length == 0) value = f.Usual;
                if (f.Type == "choice" && f.Choices!.All(c => c.Value != value)) throw new ArgumentException($"„{kind.Label}“: Bei „{f.Label}“ gibt es „{value}“ nicht.");
                if (f.Type == "switch") value = value is "true" or "1" or "on" ? "true" : "false";
                if (f.Type == "number" && !(int.TryParse(value, out var n) && n is >= 0 and <= 1_000_000)) throw new ArgumentException($"„{kind.Label}“: „{f.Label}“ muss eine Zahl sein.");
                if (confirm && f.Required && value.Length == 0) throw new ArgumentException($"„{kind.Label}“: „{f.Label}“ fehlt.");
                if (f.Type == "schedule" && (confirm || value.Length > 0) && (WorkflowSchedule.Parse(value) is not { } plan ? "Der Zeitplan fehlt." : plan.Problem) is { } wrong) throw new ArgumentException(wrong);
                if (f.Type == "values" && value.Length > 0) try { if (JsonNode.Parse(value) is not JsonObject) throw new JsonException(); } catch (JsonException) { throw new ArgumentException("Die Eingaben des Skripts lassen sich nicht lesen."); }
                if (value.Length > 0) result[f.Key] = value;
            }
            return result;
        }

        List<WorkflowStep> Steps(List<WorkflowStep>? list, int depth)
        {
            if (list is null) return [];
            if (depth > MaxDepth && list.Count > 0) throw new ArgumentException($"Schritte lassen sich höchstens {MaxDepth} Ebenen tief verschachteln.");
            List<WorkflowStep> result = [];
            foreach (var s in list)
            {
                if (++total > MaxSteps) throw new ArgumentException($"Mehr als {MaxSteps} Schritte gehen nicht. Teile den Workflow auf und starte den zweiten mit einem Schritt.");
                var kind = WorkflowCatalog.StepOf(s.Kind) ?? throw new ArgumentException($"Den Schritt „{s.Kind}“ gibt es nicht.");
                var with = With(kind, s.With, known.GetValueOrDefault(s.Id));
                if (s.Kind == WorkflowCatalog.Web && with.GetValueOrDefault("url") is { } url && (confirm || Uri.TryCreate(url, UriKind.Absolute, out _))) Address(url);
                if (s.Kind == WorkflowCatalog.Any && with.ContainsKey("operation")) Free(with);
                if (s.Kind is WorkflowCatalog.Each && (depth > 0 || block)) throw new ArgumentException("„Für jedes Gerät“ geht nur auf der obersten Ebene eines Workflows.");
                if (confirm && Disturbs(kind, with) && !s.Confirmed) throw new ArgumentException($"Bestätige beim Schritt „{kind.Label}“, dass er Geräte stören oder etwas löschen darf.");
                var branch = s.Kind == WorkflowCatalog.Branch;
                result.Add(new()
                {
                    Id = Id(s.Id), Kind = s.Kind, With = with, Confirmed = s.Confirmed && Disturbs(kind, with), If = branch && with["by"] == "device" || s.Kind == WorkflowCatalog.Each ? AssignmentFilter.Sanitize(s.If, fields, holds: false) : null,
                    Then = branch || s.Kind == WorkflowCatalog.Each ? Steps(s.Then, depth + 1) : null, Else = branch ? Steps(s.Else, depth + 1) : null,
                    OnError = s.OnError is WorkflowStep.Stop or WorkflowStep.Continue or WorkflowStep.Other ? s.OnError : "", Failed = s.OnError == WorkflowStep.Other ? Steps(s.Failed, depth + 1) : null,
                    Retries = Math.Clamp(s.Retries, 0, 10), RetryMinutes = Math.Clamp(s.RetryMinutes, 1, 1440), When = s.When is WorkflowStep.Window or WorkflowStep.Strict ? s.When : WorkflowStep.Now, Save = Key(s.Save),
                });
            }
            return result;
        }

        string Key(string? name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "";
            return name.Length <= 40 && char.IsLetter(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_') ? name : throw new ArgumentException($"„{name}“ geht nicht als Name: Buchstaben, Ziffern und _ sind erlaubt, vorn steht ein Buchstabe.");
        }

        var clean = new WorkflowDefinition
        {
            Triggers = block ? [] : [.. d.Triggers.Select(t => WorkflowCatalog.TriggerOf(t.Kind) is { } kind ? new WorkflowTrigger { Id = Id(t.Id), Kind = t.Kind, With = With(kind, t.With, null) } : throw new ArgumentException($"Den Auslöser „{t.Kind}“ gibt es nicht."))],
            If = block ? null : AssignmentFilter.Sanitize(d.If, fields, holds: false), Then = Steps(d.Then, 0), Else = block ? [] : Steps(d.Else, 0),
            MaxDevices = Math.Clamp(d.MaxDevices, 1, MaxDevices), PauseMinutes = Math.Clamp(d.PauseMinutes, 0, MaxPause), Together = block ? 0 : Math.Clamp(d.Together, 0, MaxTogether), OnError = d.OnError == WorkflowStep.Continue ? WorkflowStep.Continue : WorkflowStep.Stop, ReportErrors = d.ReportErrors,
            Variables = [.. d.Variables.Take(MaxVariables).Where(v => v.Name.Trim().Length > 0).Select(v => new WorkflowVariable { Name = Key(v.Name), Value = WorkflowText.Clip(v.Value, MaxText), Customers = v.Customers.Where(c => c.Value.Length > 0).ToDictionary(c => c.Key, c => WorkflowText.Clip(c.Value, MaxText)) })],
            Questions = block ? [] : [.. d.Questions.Take(MaxQuestions).Select(q => new WorkflowQuestion
            {
                Key = Key(q.Key) is { Length: > 0 } key ? key : throw new ArgumentException("Jede Eingabe im Formular braucht einen Namen."), Label = WorkflowText.Clip(q.Label.Trim(), MaxName) is { Length: > 0 } label ? label : q.Key,
                Type = WorkflowQuestion.Types.Contains(q.Type) ? q.Type : WorkflowQuestion.Text, Choices = q.Type == WorkflowQuestion.Choice ? [.. q.Choices.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().Take(100)] : [],
                Usual = q.Type == WorkflowQuestion.Password ? "" : WorkflowText.Clip(q.Usual, 500), Required = q.Required,
            })],
        };
        if (confirm && !block && (clean.Triggers.Count == 0 || clean.Then.Count + clean.Else.Count == 0)) throw new ArgumentException(clean.Triggers.Count == 0 ? "Es fehlt ein Auslöser." : "Es fehlt ein Schritt.");
        if (clean.Together > 0 && clean.Triggers.Exists(t => t.Kind == WorkflowCatalog.Schedule)) throw new ArgumentException("Zusammen gehen nur Ereignisse, kein Zeitplan.");
        if (clean.Together > 0 && clean.Triggers.Count(t => !WorkflowCatalog.Direct.Contains(t.Kind)) < 2) clean.Together = 0;
        foreach (var t in clean.Triggers.Where(t => t.Kind == WorkflowCatalog.Mail)) if (WorkflowMail.Problem(t.With.GetValueOrDefault("from")) is { } wrong) throw new ArgumentException(wrong);
        if (clean.Variables.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new ArgumentException($"Die Variable „{twice.Key}“ gibt es zweimal.");
        if (clean.Questions.GroupBy(q => q.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same) throw new ArgumentException($"Die Eingabe „{same.Key}“ gibt es zweimal.");
        if (clean.Questions.Find(q => q is { Type: WorkflowQuestion.Choice, Choices.Count: 0 }) is { } none) throw new ArgumentException($"Die Eingabe „{none.Label}“ braucht eine Auswahl.");
        if (clean.Triggers.Any(t => t.Kind == WorkflowCatalog.Button) && clean.Questions.Find(q => q.Type == WorkflowQuestion.Password) is { } secret) throw new ArgumentException($"Der Knopf im Agent-Fenster fragt keine Kennwörter ab, entferne „{secret.Label}“.");
        return clean;
    }

    /// <summary>Gilt das Feld bei den bisherigen Angaben überhaupt?</summary>
    public static bool Shown(WorkflowField f, IReadOnlyDictionary<string, string> with)
    {
        if (f.If.Length == 0 || f.If.Split('=') is not [var key, var values]) return true;
        return values.Split(',').Contains(with.GetValueOrDefault(key) ?? "");
    }

    public static bool Disturbs(WorkflowKind kind, IReadOnlyDictionary<string, string> with) => kind.Key switch
    {
        "power" => with.GetValueOrDefault("op") != "wake", "service" => with.GetValueOrDefault("op") != "start",
        WorkflowCatalog.Any => OperationOf(with.GetValueOrDefault("operation"))?.Danger == true,
        // Nur nachsehen ändert nichts.
        _ when kind.Ready is not null => kind.Disturbs && ScriptIndex.Parse(with.GetValueOrDefault("values")).GetValueOrDefault(BlockModes.Input)?.Value != BlockModes.Check,
        _ => kind.Disturbs,
    };

    private static void Address(string url)
    {
        // Platzhalter dürfen im Weg stehen, aber nie bestimmen, wohin der Aufruf geht.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0) throw new ArgumentException("Die Webadresse muss mit https:// oder http:// beginnen.");
        var start = url.IndexOf("//", StringComparison.Ordinal) + 2;
        var end = url.IndexOfAny(['/', '?', '#'], start);
        if (url[start..(end < 0 ? url.Length : end)].Contains('{')) throw new ArgumentException("Im Namen des Servers darf kein Platzhalter stehen.");
    }

    private static void Free(Dictionary<string, string> with)
    {
        if (OperationOf(with["operation"]) is null) throw new ArgumentException($"Die Funktion „{with["operation"]}“ gibt es nicht oder nicht für Workflows.");
        if (with.GetValueOrDefault("args") is not { Length: > 0 } args) return;
        try { if (JsonNode.Parse(args) is JsonObject) return; }
        catch (JsonException) { }
        throw new ArgumentException("Die Angaben der Funktion sind kein gültiges JSON-Objekt.");
    }

    /// <summary>Alle Rechte, die die Schritte brauchen, mit dem Schritt dazu. Bausteine und aufgerufene Workflows zählen mit.</summary>
    public static List<(string Right, WorkflowStep? Step)> Rights(WorkflowDefinition d, Func<string, WorkflowDefinition?> others)
    {
        List<(string, WorkflowStep?)> list = [];
        HashSet<string> seen = [];
        void Walk(WorkflowDefinition x, WorkflowStep? from)
        {
            foreach (var s in x.Steps)
            {
                list.AddRange(RightsOf(s).Select(r => (r, (WorkflowStep?)(from ?? s))));
                if ((s.Kind == WorkflowCatalog.Block ? s.With.GetValueOrDefault("block") : s.Kind == WorkflowCatalog.Start ? s.With.GetValueOrDefault("workflow") : null) is { Length: > 0 } id && seen.Add(id) && others(id) is { } inner) Walk(inner, from ?? s);
            }
        }
        list.AddRange(d.Triggers.SelectMany(t => WorkflowCatalog.TriggerOf(t.Kind)?.Rights ?? []).Select(r => (r, (WorkflowStep?)null)));
        Walk(d, null);
        list.AddRange(Conditions(d).Select(n => ConditionGuard.RightOf(n.Field)).OfType<string>().Select(r => (r, (WorkflowStep?)null)));
        return [.. list.DistinctBy(x => x.Item1)];
    }

    /// <summary>Alle Bedingungen, auch die in Verzweigungen.</summary>
    public static IEnumerable<FilterNode> Conditions(WorkflowDefinition d) => d.Steps.Select(s => s.If).Prepend(d.If).OfType<FilterNode>().SelectMany(f => f.Descendants()).Where(n => !n.IsGroup);

    private static IEnumerable<string> RightsOf(WorkflowStep s)
    {
        string W(string key) => s.With.GetValueOrDefault(key) ?? "";
        var more = s.Kind switch
        {
            "power" => [W("op") switch { "shutdown" => P.DevicesPowerShutdown, "wake" => P.DevicesPowerWake, _ => P.DevicesPowerRestart }],
            "service" => [W("op") switch { "start" => P.ServicesControlStart, "stop" => P.ServicesControlStop, _ => P.ServicesControlRestart }],
            "updates" => W("what") == "system" ? [P.UpdatesInstallNow, P.UpdatesView] : [P.VulnerabilitiesView, P.SoftwareInstallUpgrade],
            "scan" => [W("what") switch { "vuln" => P.VulnerabilitiesManageScan, "updates" => P.UpdatesViewScan, "checks" => P.ChecksEditRun, _ => P.DevicesInventoryFull }],
            "alarm" => W("op") == "close" ? [P.JobsRunConfirm] : [],
            WorkflowCatalog.Remove => W("uninstall") == "false" ? [] : [P.AgentsUninstall],
            "netRestart" => W("backup") == "false" ? [P.DevicesPowerRestart, P.RoutersControlRestart, P.MikroTikManageRestart] : [P.DevicesPowerRestart, P.RoutersControlRestart, P.MikroTikManageRestart, P.ConfigBackupCreate],
            WorkflowCatalog.Any => OperationOf(W("operation"))?.Permission is { } right ? [right] : [],
            _ => (IEnumerable<string>)[],
        };
        return (WorkflowCatalog.StepOf(s.Kind)?.Rights ?? []).Concat(more);
    }

    /// <summary>Das erste Recht, das jemandem fehlt.</summary>
    public static string? Lacks(EffectiveAccess access, IEnumerable<(string Right, WorkflowStep? Step)> rights, Guid? customer, bool any)
        => rights.Select(r => r.Right).FirstOrDefault(r => !(any ? access.HasAny(r) : WorkflowsOnly(r) ? access.HasGlobal(r) : access.Has(r, customer)));

    private static bool WorkflowsOnly(string right) => P.Find(right)?.Global == true;

    /// <summary>Alles, worauf ein Workflow verweist und was es hier nicht gibt, zum Beispiel nach einem Import.</summary>
    public static List<string> Missing(WorkflowDefinition d, WorkflowWords words)
    {
        List<string> list = [];
        void Look(WorkflowKind? kind, Dictionary<string, string> with)
        {
            foreach (var f in kind?.Fields ?? [])
                if (f.Type is "job" or "script" or "field" or "site" or "role" or "user" or "workflow" or "block" or "assignment" or "controller" && with.GetValueOrDefault(f.Key) is { Length: > 0 } id && !words.Knows(id)) list.Add($"{kind!.Label}: „{f.Label}“ gibt es hier nicht (mehr).");
        }
        foreach (var t in d.Triggers) Look(WorkflowCatalog.TriggerOf(t.Kind), t.With);
        foreach (var s in d.Steps) Look(WorkflowCatalog.StepOf(s.Kind), s.With);
        if (Conditions(d).Any(n => n.Field == MoreConditions.Script && !words.Knows(n.Value ?? ""))) list.Add("In einer Bedingung fehlt das Skript, oder es gibt es nicht mehr.");
        return [.. list.Distinct()];
    }

    /// <summary>Workflows, die einander widersprechen: Der eine setzt, was der andere entfernt oder anders setzt.</summary>
    public static List<(WorkflowEntity Other, string Text)> Conflicts(WorkflowEntity me, WorkflowDefinition mine, IEnumerable<(WorkflowEntity Entity, WorkflowDefinition Definition)> all, WorkflowWords words)
    {
        List<(WorkflowEntity, string)> list = [];
        static string W(WorkflowStep s, string key) => s.With.GetValueOrDefault(key) ?? "";
        foreach (var (other, theirs) in all.Where(o => o.Entity.Id != me.Id && o.Entity is { Enabled: true, Kind: WorkflowEntity.Whole }))
            foreach (var a in mine.Steps)
                foreach (var b in theirs.Steps.Where(b => b.Kind == a.Kind))
                {
                    var text = a.Kind switch
                    {
                        "tag" when W(a, "tag").Equals(W(b, "tag"), StringComparison.OrdinalIgnoreCase) && W(a, "op") != W(b, "op") => W(b, "op") == "remove" ? $"„{other.Name}“ entfernt den Tag „{W(a, "tag")}“, den dieser Workflow setzt" : $"„{other.Name}“ setzt den Tag „{W(a, "tag")}“, den dieser Workflow entfernt",
                        "field" when W(a, "field") == W(b, "field") && W(a, "value") != W(b, "value") => $"„{other.Name}“ schreibt in „{words.Name(W(a, "field"))}“ einen anderen Wert",
                        "move" when W(a, "site") != W(b, "site") => $"„{other.Name}“ verschiebt Geräte an einen anderen Standort",
                        "service" when W(a, "name").Equals(W(b, "name"), StringComparison.OrdinalIgnoreCase) && (W(a, "op") == "stop") != (W(b, "op") == "stop") => W(b, "op") == "stop" ? $"„{other.Name}“ beendet den Dienst „{W(a, "name")}“, den dieser Workflow startet" : $"„{other.Name}“ startet den Dienst „{W(a, "name")}“, den dieser Workflow beendet",
                        "assignment" when W(a, "rule") == W(b, "rule") && W(a, "op") != W(b, "op") => $"„{other.Name}“ ändert die Zuweisung „{words.Name(W(a, "rule"))}“ genau anders herum",
                        _ => null,
                    };
                    if (text is not null) list.Add((other, text));
                }
        return [.. list.DistinctBy(x => x.Item2)];
    }

    /// <summary>Für Browser, API und Export: Geheimes nur als Sterne.</summary>
    public static WorkflowDefinition Masked(WorkflowDefinition d)
    {
        var copy = WorkflowDefinition.Parse(d.Json());
        foreach (var s in copy.Steps)
            foreach (var f in WorkflowCatalog.StepOf(s.Kind)?.Fields.Where(f => f.Type == "secret") ?? [])
                if (s.With.GetValueOrDefault(f.Key) is { Length: > 0 }) s.With[f.Key] = WorkflowVault.Stars;
        return copy;
    }
}
