using System.Globalization;
using System.Net.Mail;
using System.Text;

namespace Bastion.Server.Notifications;

/// <param name="To">Was ein Empfänger in diesem Kanal ist.</param>
public sealed record NotifyChannel(string Key, string Name, string To);

/// <summary>Wege, über die Bastion Nachrichten schickt (ab 0.112.0).</summary>
public static class NotifyChannels
{
    public const string Mail = "mail", Graph = "graph", Telegram = "telegram", Apprise = "apprise", Webhook = "webhook";

    public static readonly IReadOnlyList<NotifyChannel> All =
    [
        new(Mail, "E-Mail", "E-Mail-Adressen, mehrere mit Komma"), new(Graph, "Microsoft 365", "E-Mail-Adressen, mehrere mit Komma"), new(Telegram, "Telegram", "Chat-IDs, mehrere mit Komma"),
        new(Apprise, "Apprise", "Tags, mehrere mit Komma"), new(Webhook, "Webhook", "Adresse mit https://"),
    ];

    public static string NameOf(string key) => All.FirstOrDefault(c => c.Key == key)?.Name ?? key;
    public static bool IsMail(string channel) => channel is Mail or Graph;
    public static List<string> Split(string to) => [.. to.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];
    /// <summary>Schema, Name und Port. Nur dorthin geht ein hinterlegtes Geheimnis.</summary>
    public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Authority}" : "";
    /// <summary>Empfänger für den Verlauf. Bei Slack und Discord ist die ganze Adresse das Geheimnis, deshalb nur der Server.</summary>
    public static string Shown(string channel, string recipient) => channel == Webhook && HostOf(recipient) is { Length: > 0 } host ? host : recipient;

    /// <summary>In Telegram ist jeder Chat eine eigene Nachricht, sonst bekämen beim erneuten Versuch manche sie doppelt.</summary>
    public static IReadOnlyList<string> Targets(string channel, string to) => channel == Telegram && Split(to) is { Count: > 0 } chats ? chats : [IsMail(channel) || channel == Apprise ? string.Join(", ", Split(to)) : to.Trim()];

    /// <param name="need">Ohne Empfänger geht es nicht.</param>
    /// <returns>Warum die Empfänger so nicht gehen.</returns>
    public static string? Problem(string channel, string to, bool need)
    {
        var list = channel == Webhook ? to.Trim() is { Length: > 0 } one ? [one] : [] : Split(to);
        if (list.Count == 0) return need ? "Bitte Empfänger eintragen." : null;
        return channel switch
        {
            Mail or Graph => list.All(a => MailAddress.TryCreate(a, out var known) && known.Address == a) ? null : "Bitte gültige E-Mail-Adressen eintragen, mehrere mit Komma getrennt.",
            Telegram => list.All(c => long.TryParse(c, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) || c.StartsWith('@') && c.Length > 1) ? null : "Eine Chat-ID ist eine Zahl wie -1001234567890 oder ein Name wie @kanal.",
            Apprise => list.All(t => t.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ')) ? null : "Tags bestehen aus Buchstaben, Ziffern, Bindestrich und Unterstrich.",
            Webhook => Uri.TryCreate(list[0], UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? null : "Bitte eine Adresse mit https:// oder http:// eintragen.",
            _ => "Diesen Kanal gibt es nicht.",
        };
    }

    /// <summary>Was die Anmeldung bei Microsoft verhindert, in einfachen Worten.</summary>
    /// <param name="text">Die Meldung beginnt mit einer Nummer wie „AADSTS7000215“.</param>
    public static string SignInProblem(string text) => text.Split(':', 2)[0].Trim() switch
    {
        "AADSTS7000215" => "Der geheime Clientschlüssel stimmt nicht. Trag den Wert ein, nicht die Geheimnis-ID.",
        "AADSTS7000222" => "Der geheime Clientschlüssel ist abgelaufen. Leg in Entra ID einen neuen an und trag ihn hier ein.",
        "AADSTS700016" => "Die Anwendungs-ID gibt es in diesem Verzeichnis nicht.",
        "AADSTS90002" or "AADSTS900023" => "Die Verzeichnis-ID stimmt nicht.",
        "AADSTS700027" => "Microsoft kennt das Zertifikat dieser App nicht. Direkt nach dem Verbinden dauert das ein paar Minuten. Bleibt es dabei, verbinde Microsoft 365 neu.",
        "AADSTS7000112" => "Die App ist in Entra ID ausgeschaltet.",
        { Length: > 6 and < 20 } code when code.StartsWith("AADSTS", StringComparison.Ordinal) && code.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0 => $"Microsoft lehnt die Anmeldung ab ({code}).",
        _ => "Microsoft lehnt die Anmeldung ab.",
    };

    /// <summary>Fertige E-Mail als Text. Graph nimmt eigene Kopfzeilen wie „In-Reply-To“ nur so an.</summary>
    public static string Mime(string from, string name, IEnumerable<string> to, string subject, string body, string id, string? reply, DateTimeOffset at)
    {
        static string Coded(string text)
        {
            // Ein Wort im Kopf darf höchstens 75 Zeichen lang sein.
            List<string> words = [];
            var part = new StringBuilder();
            foreach (var rune in text.EnumerateRunes())
            {
                if (Encoding.UTF8.GetByteCount(part.ToString()) + rune.Utf8SequenceLength > 45) { words.Add(part.ToString()); part.Clear(); }
                part.Append(rune.ToString());
            }
            words.Add(part.ToString());
            return string.Join("\r\n ", words.Select(w => $"=?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(w))}?="));
        }
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"From: {(name.Length > 0 ? Coded(name) + " " : "")}<{new MailAddress(from).Address}>\r\n").Append(CultureInfo.InvariantCulture, $"To: {string.Join(",\r\n ", to.Select(t => $"<{new MailAddress(t).Address}>"))}\r\n")
            .Append(CultureInfo.InvariantCulture, $"Subject: {Coded(subject)}\r\n").Append(CultureInfo.InvariantCulture, $"Date: {at.UtcDateTime:ddd, dd MMM yyyy HH:mm:ss} +0000\r\n").Append(CultureInfo.InvariantCulture, $"Message-ID: {id}\r\n");
        if (reply is not null) text.Append(CultureInfo.InvariantCulture, $"In-Reply-To: {reply}\r\nReferences: {reply}\r\n");
        return text.Append("MIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n")
            .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(body.ReplaceLineEndings("\r\n")), Base64FormattingOptions.InsertLineBreaks)).Append("\r\n").ToString();
    }
}
