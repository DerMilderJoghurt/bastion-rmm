using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Bastion.Server.Notifications;

/// <summary>Ein Schritt der Fehlersuche. Ok = null heißt: so weit kam es nicht.</summary>
public sealed record MailStep(string Name, bool? Ok, string Text = "");

/// <summary>Geht nach einer gescheiterten Testmail die Schritte zum Mailserver einzeln durch und sagt, woran es liegt (ab 0.113.0).</summary>
public static class MailCheck
{
    private static readonly string[] Names = ["Verbindung", "Verschlüsselung", "Anmeldung", "Absender", "Empfänger"];

    /// <summary>Verbindet sich, meldet sich an und nennt Absender und Empfänger. Eine Mail schickt das nicht.</summary>
    public static async Task<List<MailStep>> SmtpAsync(string host, int port, bool tls, string user, string password, string from, IReadOnlyList<string> to, CancellationToken ct)
    {
        List<MailStep> steps = [];
        List<MailStep> Stop(string text) { steps.Add(new(Names[steps.Count], false, text)); while (steps.Count < Names.Length) steps.Add(new(Names[steps.Count], null)); return steps; }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        using var client = new TcpClient();
        try
        {
            using (var quick = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
            {
                quick.CancelAfter(TimeSpan.FromSeconds(8));
                await client.ConnectAsync(host, port, quick.Token);
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Stop(e is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } ? "Den Namen des Servers gibt es nicht. Prüfe die Schreibweise."
                : e is SocketException { SocketErrorCode: SocketError.ConnectionRefused } ? $"Der Server nimmt auf Port {port} nichts an. Üblich ist 587." : $"Der Server antwortet auf Port {port} nicht. Prüfe Name und Port, und ob eine Firewall den Weg nach draußen sperrt.");
        }
        Stream stream = client.GetStream();
        try
        {
            async Task<(int Code, string Text)> Read()
            {
                var text = new StringBuilder();
                while (true)
                {
                    var line = await LineAsync(stream, limit.Token);
                    if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), out var code)) throw new IOException();
                    text.Append(line.Length > 4 ? line[4..] : "").Append(' ');
                    if (line.Length < 4 || line[3] != '-' || text.Length > 8000) return (code, text.ToString().Trim());
                }
            }
            async Task<(int Code, string Text)> Say(string command) { await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\r\n"), limit.Token); return await Read(); }
            var hello = await Read();
            if (hello.Code != 220) return Stop($"Der Server weist die Verbindung ab: {Clean(hello.Text)}");
            var able = await Say("EHLO bastion");
            steps.Add(new(Names[0], true));
            if (tls)
            {
                if (!able.Text.Contains("STARTTLS", StringComparison.OrdinalIgnoreCase)) return Stop("Der Server bietet kein STARTTLS an. Nimm Port 587, oder schalte die Verschlüsselung aus, wenn der Server im eigenen Netz steht.");
                if ((await Say("STARTTLS")).Code != 220) return Stop("Der Server lehnt STARTTLS ab.");
                var secure = new SslStream(stream);
                stream = secure;
                try { await secure.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, limit.Token); }
                catch (AuthenticationException) { return Stop("Das Zertifikat des Servers ist nicht gültig. Es ist abgelaufen, selbst ausgestellt oder gilt für einen anderen Namen."); }
                able = await Say("EHLO bastion");
                steps.Add(new(Names[1], true));
            }
            else steps.Add(new(Names[1], true, "Ausgeschaltet, das Kennwort geht offen über das Netz."));
            if (user.Length > 0)
            {
                if (!able.Text.Contains("AUTH", StringComparison.OrdinalIgnoreCase)) return Stop(tls ? "Der Server bietet hier keine Anmeldung an. Prüfe den Port, oder lass Benutzername und Kennwort leer." : "Der Server bietet ohne Verschlüsselung keine Anmeldung an. Schalte STARTTLS ein.");
                await Say("AUTH LOGIN");
                await Say(Convert.ToBase64String(Encoding.UTF8.GetBytes(user)));
                var login = await Say(Convert.ToBase64String(Encoding.UTF8.GetBytes(password)));
                if (login.Code != 235)
                    return Stop(login.Text.Contains("SmtpClientAuthentication is disabled", StringComparison.OrdinalIgnoreCase) || login.Text.Contains("5.7.139", StringComparison.Ordinal)
                        ? "Microsoft 365 hat die Anmeldung per SMTP ausgeschaltet. Nimm den Kanal „Microsoft 365“, der kommt ohne sie aus."
                        : login.Text.Contains("application-specific", StringComparison.OrdinalIgnoreCase) || login.Text.Contains("5.7.9", StringComparison.Ordinal) ? "Dieses Postfach verlangt ein App-Kennwort. Leg es beim Anbieter an und trag es hier ein."
                        : login.Code == 535 ? $"Benutzername oder Kennwort stimmt nicht. Bei Google, GMX, Web.de und anderen braucht es oft ein eigenes App-Kennwort oder eine Freigabe für SMTP. Antwort: {Clean(login.Text)}" : $"Der Server lehnt die Anmeldung ab ({login.Code}): {Clean(login.Text)}");
                steps.Add(new(Names[2], true));
            }
            else steps.Add(new(Names[2], true, "Ohne Anmeldung."));
            var sender = await Say($"MAIL FROM:<{from}>");
            if (sender.Code != 250) return Stop(sender.Code == 530 ? "Der Server verlangt eine Anmeldung. Trag Benutzername und Kennwort ein." : $"Von „{from}“ nimmt der Server nichts an. Meist muss der Absender zum angemeldeten Postfach gehören. Antwort: {Clean(sender.Text)}");
            steps.Add(new(Names[3], true));
            foreach (var one in to)
            {
                var receiver = await Say($"RCPT TO:<{one}>");
                if (receiver.Code is not (250 or 251)) return Stop(receiver.Text.Contains("relay", StringComparison.OrdinalIgnoreCase) || receiver.Code is 530 or 550 && user.Length == 0
                    ? $"Der Server leitet an „{one}“ nichts weiter. Ohne Anmeldung nimmt er meist nur Post für eigene Adressen an." : $"An „{one}“ nimmt der Server nichts an: {Clean(receiver.Text)}");
            }
            steps.Add(new(Names[4], true));
            try { await Say("RSET"); await Say("QUIT"); } catch (IOException) { }
            return steps;
        }
        catch (Exception e) when (e is IOException or SocketException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return steps.Count >= Names.Length ? steps : Stop(steps.Count == 0 ? $"Auf Port {port} meldet sich kein Mailserver so, wie Bastion es braucht. Port 465 verschlüsselt sofort, das geht nicht. Nimm 587." : "Der Server hat die Verbindung mittendrin beendet.");
        }
        finally { await stream.DisposeAsync(); }
    }

    private static async Task<string> LineAsync(Stream stream, CancellationToken ct)
    {
        var (line, one) = (new List<byte>(), new byte[1]);
        while (line.Count < 4096)
        {
            if (await stream.ReadAsync(one, ct) == 0) throw new IOException();
            if (one[0] == '\n') break;
            if (one[0] != '\r') line.Add(one[0]);
        }
        return Encoding.UTF8.GetString([.. line]);
    }

    /// <summary>Antwort eines fremden Servers: eine kurze Zeile ohne Steuerzeichen.</summary>
    private static string Clean(string text) { var t = new string([.. text.Where(c => !char.IsControl(c))]).Trim(); return t.Length > 200 ? t[..200] + " …" : t; }

    /// <summary>Was Microsoft beim Senden ablehnt, und was dagegen hilft.</summary>
    /// <returns>Schritt, an dem es scheiterte, und der Grund.</returns>
    public static (string Step, string Text) Graph(int status, string code, string from) => (status, code) switch
    {
        (404, _) or (_, "ErrorInvalidUser" or "Request_ResourceNotFound" or "ResourceNotFound") => ("Postfach", $"Das Postfach „{from}“ gibt es in Microsoft 365 nicht. Prüfe die Adresse. Es darf ein freigegebenes Postfach sein, eine Verteilerliste geht nicht."),
        (_, "MailboxNotEnabledForRESTAPI" or "MailboxNotSupportedForRESTAPI") => ("Postfach", $"„{from}“ hat kein Postfach in Exchange Online. Gib dem Benutzer eine Lizenz mit Exchange, oder nimm ein freigegebenes Postfach."),
        (_, "ErrorSendAsDenied") => ("Postfach", $"Die App darf nicht als „{from}“ senden."),
        (_, "ErrorInvalidRecipients") => ("Senden", "Microsoft nimmt die Adresse des Empfängers nicht an."),
        (_, "ErrorMessageSubmissionBlocked") => ("Senden", "Microsoft hat das Senden aus diesem Postfach gesperrt, meist nach zu vielen Mails. Im Microsoft Defender lässt es sich unter „Eingeschränkte Entitäten“ freigeben."),
        (401 or 403, _) => ("Recht", "Der App fehlt die Anwendungsberechtigung „Mail.Send“ mit Zustimmung eines Administrators, oder sie darf dieses Postfach nicht benutzen. Nach dem Erteilen dauert es ein paar Minuten."),
        (429, _) => ("Senden", "Microsoft nimmt gerade nichts mehr an. Versuche es später noch einmal."),
        _ => ("Senden", $"Microsoft antwortet mit Fehler {status}."),
    };
}
