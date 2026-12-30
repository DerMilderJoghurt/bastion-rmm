using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Einstellungen zu Workflows (ab 0.113.0): das Postfach für den Auslöser „E-Mail kommt an“ und Freigaben über Telegram. Beides ist ab Werk aus.</summary>
public sealed record WorkflowInbox
{
    public const string Imap = "imap", Graph = "graph", Tls = "tls", StartTls = "starttls";

    public bool Mail { get; init; }
    /// <summary>imap oder graph (Microsoft 365 mit der Anmeldung aus den Benachrichtigungen).</summary>
    public string Way { get; init; } = Imap;
    public string Host { get; init; } = "";
    public int Port { get; init; } = 993;
    /// <summary>Unverschlüsselt gibt es nicht.</summary>
    public string Security { get; init; } = Tls;
    public string User { get; init; } = "";
    /// <summary>Verschlüsselt.</summary>
    public string Password { get; init; } = "";
    /// <summary>Postfach bei Microsoft 365.</summary>
    public string Box { get; init; } = "";
    /// <summary>Ordner, leer = Posteingang.</summary>
    public string Folder { get; init; } = "";
    /// <summary>Nur E-Mails, bei denen der eigene Mailserver den Absender bestätigt hat (DMARC).</summary>
    public bool Proven { get; init; } = true;

    public bool Telegram { get; init; }

    public string? Problem()
    {
        if (!Mail) return null;
        if (Way == Graph) return System.Net.Mail.MailAddress.TryCreate(Box, out _) ? null : "Bitte die Adresse des Postfachs eintragen.";
        if (Host.Length == 0 || Uri.CheckHostName(Host) == UriHostNameType.Unknown || Port is < 1 or > 65535) return "Bitte Server und Port prüfen.";
        return User.Length == 0 || Password.Length == 0 ? "Bitte Benutzer und Kennwort eintragen." : null;
    }

    [JsonIgnore] public string Summary => string.Join(", ", new[] { Mail ? "E-Mail" : null, Telegram ? "Telegram" : null }.OfType<string>()) is { Length: > 0 } on ? on : "aus";
}

public sealed class WorkflowInboxStore(IDataProtectionProvider protection)
{
    private const string Key = "workflows.inbox";
    private volatile WorkflowInbox _current = new();
    public WorkflowInbox Current => _current;
    private IDataProtector Protector => protection.CreateProtector("Bastion.WorkflowInbox.v1");

    public string Seal(string plain) => plain.Length == 0 ? "" : Protector.Protect(plain);
    public string Open(string stored)
    {
        try { return stored.Length == 0 ? "" : Protector.Unprotect(stored); }
        catch (CryptographicException) { throw new InvalidOperationException("Das gespeicherte Kennwort ist nicht mehr lesbar, bitte neu eingeben."); }
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } json) _current = JsonSerializer.Deserialize<WorkflowInbox>(json) ?? new(); }
        catch (JsonException) { }
    }

    public async Task SaveAsync(BastionDbContext db, WorkflowInbox next, CancellationToken ct)
    {
        await WriteAsync(db, Key, JsonSerializer.Serialize(next), ct);
        _current = next;
    }

    internal static async Task WriteAsync(BastionDbContext db, string key, string value, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new() { Key = key });
        row.Value = value;
        await db.SaveChangesAsync(ct);
    }
}
