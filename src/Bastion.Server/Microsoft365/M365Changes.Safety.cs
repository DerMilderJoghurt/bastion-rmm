using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Patching.IndexModel.Raw;

namespace Bastion.Server.Microsoft365;

/// <summary>Was bei einem übernommenen Konto geschehen soll.</summary>
/// <param name="Password">Neues Kennwort, null = bleibt.</param>
/// <param name="Rules">Kennungen der Regeln im Posteingang, die ausgehen.</param>
/// <param name="Forward">Weiterleitung am Postfach beenden.</param>
public sealed record M365Hacked(bool Block, bool SignOut, string? Password, bool Must, bool Mfa, IReadOnlyList<string> Rules, bool Forward);

/// <summary>Konto gehackt, Regeln im Posteingang, Löschen, Nachverfolgung von E-Mails und BitLocker-Schlüssel aus Entra.</summary>
public sealed partial class M365Changes
{
    // ---- Konto gehackt ----

    /// <summary>Was ein Angreifer an einem Konto hinterlassen haben kann, gerade frisch von Microsoft. Was sich nicht lesen lässt, ist null.</summary>
    public async Task<object> InspectAsync(BastionDbContext db, M365TenantEntity t, string user, CancellationToken ct)
    {
        var p = await PersonAsync(t, user, ct);
        var domains = (await AreaAsync<M365Domains>(db, t.Id, M365Areas.Domains, ct)).Domains.Select(d => d.Name.ToLowerInvariant()).ToHashSet();
        M365User me = new(p.Id, p.Name, p.Upn, null, p.Enabled, p.Guest, p.Synced, null, null, null, null, []);
        var rules = TryAsync(async () =>
        {
            var all = await client.AllAsync(t, $"/v1.0/users/{p.Id}/mailFolders/inbox/messageRules", r => r.Clone(), ct);
            var folders = all.Any(r => r.TryGetProperty("actions", out var a) && Str(a, "moveToFolder").Length > 0) ? await FoldersAsync(t, p.Id, ct) : [];
            return all.Select(r => (Rule: r, Judged: M365RuleJudge.Judge(r, me, folders.GetValueOrDefault(Str(r, "displayName")), domains))).ToList();
        });
        var box = TryAsync(async () => new Mailbox(await BoxAsync(t, p.Id, ct)));
        var signIns = TryAsync(() => reader.SignInsAsync(t, p.Id, 7, 50, ct));
        var methods = TryAsync(() => client.AllAsync(t, $"/v1.0/users/{p.Id}/authentication/methods", Method, ct));
        var apps = TryAsync(async () =>
        {
            var grants = await client.AllAsync(t, $"/v1.0/users/{p.Id}/oauth2PermissionGrants", g => (App: Str(g, "clientId"), Scope: Str(g, "scope")), ct);
            List<object> list = [];
            foreach (var g in grants.GroupBy(g => g.App).Take(30))
            {
                var name = await TryAsync(async () => Str(await client.GetAsync(t, $"/v1.0/servicePrincipals/{Uri.EscapeDataString(g.Key)}?$select=displayName", ct), "displayName")) ?? "";
                list.Add(new { name = new Raw(name.Length > 0 ? name : g.Key), rights = g.SelectMany(x => x.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct().Order(StringComparer.Ordinal).Select(x => new Raw(x)) });
            }
            return list;
        });
        var (found, mailbox) = (await rules, await box);
        var forward = mailbox?.Data is { } data ? M365Reader.Forward(data) : null;
        return new
        {
            id = p.Id, name = new Raw(p.Name), upn = new Raw(p.Upn), enabled = p.Enabled, synced = p.Synced, admin = p.Roles.Count > 0, roles = p.Roles.Select(r => new Raw(r)),
            rules = found?.Where(r => r.Judged is not null).Select(r => Say(r.Judged!)), harmless = found?.Count(r => r.Judged is null),
            forward = forward is { Length: > 0 } to ? new { to = new Raw(to), external = M365Reader.External(to, domains) } : null,
            signIns = (await signIns)?.Select(s => Say(s)), methods = await methods, apps = await apps,
        };

        static object Method(JsonElement m)
        {
            var type = Str(m, "@odata.type").Replace("#microsoft.graph.", "", StringComparison.Ordinal).Replace("AuthenticationMethod", "", StringComparison.Ordinal);
            // Von der Nummer reicht das Ende, um sie wiederzuerkennen.
            var note = Str(m, "phoneNumber") is { Length: > 3 } phone ? "… " + phone[^3..] : Str(m, "displayName") is { Length: > 0 } name ? name : Str(m, "model");
            return new { type = new Raw(type), note = new Raw(note), at = m.TryGetProperty("createdDateTime", out var c) && c.ValueKind == JsonValueKind.String && c.TryGetDateTimeOffset(out var at) ? at : (DateTimeOffset?)null, kept = !Resettable.ContainsKey(Str(m, "@odata.type")) };
        }
    }
    private sealed record Mailbox(JsonElement? Data);

    /// <summary>So geht eine Regel an die Seite: Was vom Kunden kommt, bleibt unübersetzt.</summary>
    internal static object Say(M365Rule r) => new { id = new Raw(r.Id), title = new Raw(r.Title), enabled = r.Enabled, weight = r.Weight, does = r.Does.Select(x => new Raw(x)), why = r.Why.Select(x => new Raw(x)), to = r.To.Select(x => new Raw(x)), folder = r.Folder is null ? null : new Raw(r.Folder) };
    internal static object Say(M365SignIn s) => new { id = s.Id, at = s.At, ok = s.Ok, name = new Raw(s.Name), upn = new Raw(s.Upn), error = s.Error is null ? null : new Raw(s.Error), app = s.App is null ? null : new Raw(s.App), ip = s.Ip is null ? null : new Raw(s.Ip), city = s.City is null ? null : new Raw(s.City), country = s.Country is null ? null : new Raw(s.Country) };

    /// <summary>Regel → Ordner, in den sie verschiebt. Graph nennt nur eine Kennung, Exchange den Namen.</summary>
    private async Task<Dictionary<string, string>> FoldersAsync(M365TenantEntity t, string id, CancellationToken ct)
        => (await TryAsync(() => reader.RuleFoldersAsync(t, id, ct))) ?? [];

    public async Task<M365RunEntity> HackedAsync(BastionDbContext db, M365TenantEntity t, Guid user, M365Hacked want, M365AdStep? block, M365AdStep? password, Actor by, CancellationToken ct)
    {
        var person = (await NamesAsync(db, t, [user], ct))[0];
        var id = person.Id;
        Effects effects = new();
        List<Step> steps = [];
        if (want.Block) steps.Add(new("Anmeldung sperren", async stop =>
        {
            var p = await TouchableAsync(t, id, false, stop);
            await EnableAsync(t, id, false, effects, stop);
            return p.Synced && block is null ? AdBlock : null;
        }));
        if (block is not null) steps.Add(new("Im Active Directory sperren", stop => DirectoryAsync(block, by, "", stop)));
        if (want.Password is { } text) steps.Add(new(password is null ? "Kennwort ändern" : "Kennwort im Active Directory ändern", stop => NewPasswordAsync(t, id, text, want.Must, password, by, stop)));
        if (want.Mfa) steps.Add(new("Mehrfaktor zurücksetzen", stop => ResetMfaAsync(t, id, effects, stop)));
        foreach (var rule in want.Rules.Distinct()) steps.Add(RuleStep(t, id, rule, false, effects));
        if (want.Forward) steps.Add(new("Weiterleitung beenden", async stop => { await SendOnAsync(t, id, person.Name, person.Upn, null, false, effects, stop); return null; }));
        // Zuletzt: Erst das neue Kennwort macht das Abmelden endgültig.
        if (want.SignOut) steps.Add(new("Überall abmelden", async stop => { await client.ChangeAsync(t, HttpMethod.Post, $"/v1.0/users/{id}/revokeSignInSessions", NoBody, stop); return "Bis es in jeder App wirkt, kann es eine Stunde dauern."; }));
        if (steps.Count == 0) throw new MicrosoftSetupException("Wähle, was passieren soll.");
        return await RunAsync(db, new(t, "user.hacked", person.Name, steps, effects, M365Areas.Users, M365Areas.Security, M365Areas.Mailboxes, M365Areas.Rules), by, ct);
    }

    // ---- Regeln im Posteingang ----

    private Step RuleStep(M365TenantEntity t, string user, string rule, bool delete, Effects effects) => new(delete ? "Regel löschen" : "Regel ausschalten", async stop =>
    {
        var path = $"/v1.0/users/{user}/mailFolders/inbox/messageRules/{Uri.EscapeDataString(rule)}";
        try
        {
            if (delete) await client.ChangeAsync(t, HttpMethod.Delete, path, null, stop);
            else await client.ChangeAsync(t, HttpMethod.Patch, path, new { isEnabled = false }, stop);
        }
        catch (M365Exception e) when (e.Status == HttpStatusCode.NotFound) { throw new SkippedException("Diese Regel gibt es nicht mehr."); }
        effects.Rules.Enqueue(d =>
        {
            if (delete) d.Rules.RemoveAll(r => r.User == user && r.Id == rule);
            else Change(d.Rules, r => r.User == user && r.Id == rule, r => r with { Enabled = false });
        });
        return null;
    });

    /// <param name="rules">Benutzer und Regel, wie sie im Bereich stehen. Eine Regel kennt nur ihr Postfach.</param>
    public async Task<M365RunEntity> RulesAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<(string User, string Rule)> rules, bool delete, Actor by, CancellationToken ct)
    {
        if (rules.Count == 0) throw new MicrosoftSetupException("Wähle zuerst eine Regel.");
        if (rules.Count > MostUsers) throw new MicrosoftSetupException($"Mehr als {MostUsers} Regeln auf einmal gehen nicht.");
        var known = (await AreaAsync<M365Rules>(db, t.Id, M365Areas.Rules, ct)).Rules.Where(r => rules.Contains((r.User, r.Id))).DistinctBy(r => (r.User, r.Id)).ToList();
        if (known.Count == 0) throw new MicrosoftSetupException("Diese Regel kennt Bastion nicht. Lies zuerst neu.");
        Effects effects = new();
        List<Step> steps = [.. known.Select(r => RuleStep(t, r.User, r.Id, delete, effects) with { Text = $"{r.Name}: Regel „{(r.Title.Length > 0 ? Cut(r.Title, 80) : "–")}“ {(delete ? "löschen" : "ausschalten")}" })];
        return await RunAsync(db, new(t, delete ? "mail.rule.delete" : "mail.rule.off", Subject(known.Select(r => r.Name).Distinct()), steps, effects, M365Areas.Rules, M365Areas.Mailboxes), by, ct);
    }

    // ---- Löschen ----

    /// <summary>Löscht Gäste und schon gesperrte Konten. Microsoft bewahrt sie noch 30 Tage auf.</summary>
    public Task<M365RunEntity> DeleteAsync(BastionDbContext db, M365TenantEntity t, IReadOnlyCollection<Guid> users, Actor by, CancellationToken ct) => EachAsync(db, t, "user.delete", users, by, async (id, _, effects, stop) =>
    {
        var p = await TouchableAsync(t, id, true, stop);
        if (M365Target.Emergency(t).Contains(id, StringComparer.OrdinalIgnoreCase)) throw new RefusedException("Dieses Konto ist als Notfall-Admin markiert.");
        if (!p.Guest)
        {
            if (p.Enabled) throw new RefusedException("Dieses Konto ist noch aktiv. Sperre es zuerst.");
            if (await BoxAsync(t, id, stop) is not null) throw new RefusedException("Dieses Konto hat noch ein Postfach. Mit dem Konto ginge es verloren.");
        }
        await client.ChangeAsync(t, HttpMethod.Delete, $"/v1.0/users/{id}", null, stop);
        effects.Users.Enqueue(d => { d.Users.RemoveAll(u => u.Id == id); d.Admins.RemoveAll(a => a.Id == id); });
        effects.Security.Enqueue(d => d.Mfa?.RemoveAll(m => m.Id == id));
        return "Im Entra Admin Center lässt es sich 30 Tage lang wiederherstellen.";
    }, ct, M365Areas.Users, M365Areas.Licenses);

    // ---- Mail nicht angekommen? ----

    public const int TraceDays = 90, TraceSpan = 10, MostTraces = 1000;
    private const string TraceBase = "/v1.0/admin/exchange/tracing/messageTraces";

    /// <summary>Wohin E-Mails gingen und was aus ihnen wurde. Bastion speichert davon nichts, und den Betreff lässt es weg.</summary>
    public async Task<object> TraceAsync(M365TenantEntity t, string? sender, string? recipient, DateTimeOffset? from, DateTimeOffset? until, CancellationToken ct)
    {
        (sender, recipient) = (sender?.Trim(), recipient?.Trim());
        if (string.IsNullOrEmpty(sender) && string.IsNullOrEmpty(recipient)) throw new MicrosoftSetupException("Gib den Absender oder den Empfänger an.");
        if (sender is { Length: > 0 }) Address(sender);
        if (recipient is { Length: > 0 }) Address(recipient);
        var now = time.GetUtcNow();
        var end = until is { } u && u < now ? u : now;
        var start = from ?? end.AddDays(-2);
        if (start >= end) throw new MicrosoftSetupException("Das Ende muss nach dem Anfang liegen.");
        if (start < now.AddDays(-TraceDays)) throw new MicrosoftSetupException($"Microsoft bewahrt das nur {TraceDays} Tage auf.");
        if (end - start > TimeSpan.FromDays(TraceSpan)) throw new MicrosoftSetupException($"Mehr als {TraceSpan} Tage auf einmal gibt Microsoft nicht heraus.");
        List<string> filter = [$"receivedDateTime ge {At(start)}", $"receivedDateTime le {At(end)}"];
        if (sender is { Length: > 0 }) filter.Add($"senderAddress eq '{Quote(sender)}'");
        if (recipient is { Length: > 0 }) filter.Add($"recipientAddress eq '{Quote(recipient)}'");
        var rows = await TracedAsync(() => client.AllAsync(t, $"{TraceBase}?$filter={Uri.EscapeDataString(string.Join(" and ", filter))}", m => new
        {
            id = Str(m, "id"), sender = new Raw(Str(m, "senderAddress")), recipient = new Raw(Str(m, "recipientAddress")), at = m.TryGetProperty("receivedDateTime", out var x) && x.ValueKind == JsonValueKind.String && x.TryGetDateTimeOffset(out var got) ? got : (DateTimeOffset?)null,
            state = new Raw(Str(m, "status")), size = m.TryGetProperty("size", out var n) && n.TryGetInt64(out var bytes) ? bytes : (long?)null, fromIp = new Raw(Str(m, "fromIP")), toIp = new Raw(Str(m, "toIP")),
        }, ct, most: MostTraces));
        return new { ok = true, rows = rows.OrderByDescending(r => r.at), more = rows.Count >= MostTraces, from = start, until = end };
        static string At(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Der Weg einer E-Mail zu einem Empfänger, Schritt für Schritt.</summary>
    public async Task<object> TraceStepsAsync(M365TenantEntity t, Guid message, string recipient, CancellationToken ct)
    {
        Address(recipient.Trim());
        var steps = await TracedAsync(() => client.AllAsync(t, $"{TraceBase}/{message}/getDetailsByRecipient(recipientAddress='{Uri.EscapeDataString(Quote(recipient.Trim()))}')", d =>
            (At: d.TryGetProperty("dateTime", out var x) && x.ValueKind == JsonValueKind.String && x.TryGetDateTimeOffset(out var got) ? got : (DateTimeOffset?)null, Event: Str(d, "event"), Action: Str(d, "action"), Text: Str(d, "description")), ct, most: 200));
        var reason = steps.OrderByDescending(s => s.At).Select(s => M365MailReasons.Of(s.Text)).FirstOrDefault(r => r is not null);
        return new { ok = true, reason = reason?.Text, code = reason is null ? null : new Raw(reason.Code), steps = steps.OrderBy(s => s.At).Select(s => new { at = s.At, what = new Raw(s.Event), action = new Raw(s.Action), text = new Raw(Cut(s.Text, 600)) }) };
    }

    private static string Quote(string text) => text.Replace("'", "''", StringComparison.Ordinal);

    private static async Task<T> TracedAsync<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        // Das Gegenstück dieser Schnittstelle legt Bastion beim Verbinden an. Bis Exchange es kennt, dauert es Stunden.
        catch (M365Exception e) when (Has(e, "Service principal-less", "principal-less")) { throw new MicrosoftSetupException("Microsoft richtet die Nachverfolgung hier noch ein. Nach dem Verbinden dauert das ein paar Stunden. Klappt es morgen noch nicht, verbinde dieses Microsoft 365 neu."); }
        catch (M365Exception e) when (e.Forbidden) { throw new MicrosoftSetupException("Der Anwendung fehlt noch das Recht für die Nachverfolgung. Es kommt dazu, wenn du dieses Microsoft 365 neu verbindest."); }
    }

    // ---- BitLocker ----

    public sealed record RecoveryKey(string Id, DateTimeOffset? At, string Volume);

    /// <summary>Welche Schlüssel Entra zu einem Gerät hat, ohne die Schlüssel selbst.</summary>
    public async Task<List<RecoveryKey>> RecoveryKeysAsync(M365TenantEntity t, Guid device, CancellationToken ct)
        => [.. (await client.AllAsync(t, $"/v1.0/informationProtection/bitlocker/recoveryKeys?$filter=deviceId eq '{device}'", k => new RecoveryKey(Str(k, "id"), k.TryGetProperty("createdDateTime", out var x) && x.ValueKind == JsonValueKind.String && x.TryGetDateTimeOffset(out var at) ? at : null, Str(k, "volumeType")), ct, most: 200)).OrderByDescending(k => k.At)];

    /// <summary>Holt einen Schlüssel. Auch Microsoft schreibt jeden Abruf mit.</summary>
    public async Task<string?> RecoveryKeyAsync(M365TenantEntity t, Guid key, CancellationToken ct) => Str(await client.GetAsync(t, $"/v1.0/informationProtection/bitlocker/recoveryKeys/{key}?$select=key", ct), "key") is { Length: > 0 } secret ? secret : null;
}

/// <summary>Warum eine E-Mail nicht ankam: der Code des anderen Servers in einfachen Worten.</summary>
public static partial class M365MailReasons
{
    public sealed record Reason(string Code, string Text);
    [GeneratedRegex(@"(?<![\d.])[245]\.\d{1,3}\.\d{1,4}(?![\d.]*\d)")] private static partial Regex Code();

    /// <returns>null = nichts erkannt.</returns>
    public static Reason? Of(string? text)
    {
        if (string.IsNullOrEmpty(text) || Code().Matches(text).Select(m => m.Value).FirstOrDefault(c => c[0] is '4' or '5') is not { } code) return null;
        return new(code, code switch
        {
            "5.1.1" or "5.1.10" or "5.1.0" => "Diese Adresse gibt es beim Empfänger nicht. Oft ist es ein Tippfehler oder ein gelöschtes Postfach.",
            "5.1.8" or "5.7.501" or "5.7.502" or "5.7.503" => "Microsoft lässt den Absender nichts mehr senden, meist weil über sein Konto Spam ging. Prüfe, ob das Konto gehackt ist, und gib es im Defender-Portal unter „Eingeschränkte Entitäten“ wieder frei.",
            "5.1.90" => "Der Absender hat an diesem Tag schon an zu viele Empfänger gesendet. Morgen geht es wieder.",
            "5.2.1" => "Das Postfach des Empfängers nimmt gerade keine E-Mails an.",
            "5.2.2" or "5.2.3" or "4.2.2" => code == "5.2.3" ? "Die E-Mail ist zu groß für den Empfänger." : "Das Postfach des Empfängers ist voll.",
            "5.3.4" => "Die E-Mail ist zu groß für den Empfänger.",
            "5.4.1" => "Der Server des Empfängers kennt diese Adresse oder Domain nicht.",
            "5.4.4" or "5.4.310" or "5.4.312" => "Die Domain des Empfängers gibt es nicht, oder ihr fehlt im DNS der Eintrag für E-Mails.",
            "5.4.6" or "5.4.14" => "Die E-Mail läuft im Kreis. Meist leiten sich zwei Postfächer gegenseitig weiter.",
            "4.4.7" or "5.4.300" or "4.4.316" or "5.4.316" or "4.4.312" => "Der Server des Empfängers hat zu lange nicht geantwortet.",
            "5.7.1" or "5.7.0" => "Der Empfänger oder sein Server nimmt von diesem Absender nichts an.",
            "5.7.57" => "Ein Programm oder Scanner wollte ohne Anmeldung senden.",
            "5.7.60" => "Der Absender darf nicht im Namen dieser Adresse senden.",
            "5.7.124" or "5.7.133" or "5.7.134" or "5.7.136" => "Dieser Empfänger nimmt nur E-Mails von innerhalb der Firma an. Das stellst du bei der Gruppe oder am Postfach in Exchange um.",
            "5.7.23" or "5.7.26" or "5.7.25" or "5.7.509" or "5.7.515" => "Der Server des Empfängers glaubt nicht, dass die E-Mail echt ist. Prüfe SPF, DKIM und DMARC im Reiter „Domains“.",
            "5.7.520" => "Microsoft blockiert die Weiterleitung nach außen. Erlauben lässt sie sich im Defender-Portal unter „Ausgehender Spam“.",
            "5.7.606" or "5.7.511" or "5.7.512" or "5.7.708" or "5.7.750" => "Der sendende Server steht auf einer Sperrliste von Microsoft.",
            _ when code[0] == '4' => "Der andere Server hat die E-Mail vorerst nicht angenommen. Microsoft versucht es noch einen Tag lang.",
            _ when code.StartsWith("5.7.", StringComparison.Ordinal) => "Eine Sicherheitsregel hat die E-Mail abgelehnt.",
            _ => "Der andere Server hat die E-Mail abgelehnt.",
        });
    }
}
