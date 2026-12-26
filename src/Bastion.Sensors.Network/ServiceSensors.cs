using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Bastion.Sensors.Network;

/// <summary>Antwortet ein Dienst? Weboberfläche, SSH oder ein beliebiger Port.</summary>
public sealed class ServiceSensor : ISensor
{
    private const int MostText = 1 << 20;

    public async Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct)
    {
        var (host, kind) = (input.Text("address"), input.Text("kind") is { Length: > 0 } k ? k : "tcp");
        var port = (int)input.Number("port", kind switch { "http" => 80, "https" => 443, "ssh" => 22, _ => 0 });
        if (port == 0) return new("Bitte einen Port angeben.", new Dictionary<string, double>(), SensorStatus.Unknown);
        var place = Net.Place(host, port);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter((int)input.Number("timeout", 5000));
        var clock = Stopwatch.StartNew();
        try { return kind is "http" or "https" ? await WebAsync(input, kind, place, clock, limit.Token) : await PortAsync(input, kind, host, port, place, clock, limit.Token); }
        catch (Exception ex) when (ex is SocketException or HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { return Net.Bad($"{place} antwortet nicht: {Net.Problem(ex)}"); }
    }

    private static async Task<SensorReading> PortAsync(SensorInput input, string kind, string host, int port, string place, Stopwatch clock, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, ct);
        if ((kind == "ssh" ? "SSH-" : input.Text("expect")) is { Length: > 0 } expect)
        {
            var text = new StringBuilder();
            var buffer = new byte[4096];
            try
            {
                while (!text.ToString().Contains(expect, StringComparison.Ordinal))
                    if (text.Length >= buffer.Length || await client.GetStream().ReadAsync(buffer, ct) is not (> 0 and var n)) return Without(kind, place); else text.Append(Encoding.UTF8.GetString(buffer, 0, n));
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { return Without(kind, place); }
        }
        var took = Math.Round(clock.Elapsed.TotalMilliseconds, 2);
        return new($"{place} erreichbar, {Net.N(took)} ms", new Dictionary<string, double> { ["time"] = took });
    }
    private static SensorReading Without(string kind, string place) => Net.Bad(kind == "ssh" ? $"{place} ist offen, dort antwortet aber kein SSH" : $"{place} antwortet ohne den erwarteten Text");

    private static async Task<SensorReading> WebAsync(SensorInput input, string kind, string place, Stopwatch clock, CancellationToken ct)
    {
        if (!Uri.TryCreate($"{kind}://{place}/{input.Text("path").TrimStart('/')}", UriKind.Absolute, out var target)) return new("Der Pfad ist ungültig.", new Dictionary<string, double>(), SensorStatus.Unknown);
        // Geräte im eigenen Netz haben fast nie ein gültiges Zertifikat. Dafür gibt es einen eigenen Sensor.
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } });
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.TryAddWithoutValidation("User-Agent", "Bastion");
        using var answer = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var body = "";
        if (input.Text("expect") is { Length: > 0 })
        {
            await using var stream = await answer.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[MostText];
            body = Encoding.UTF8.GetString(buffer, 0, await stream.ReadAtLeastAsync(buffer, MostText, false, ct));
        }
        var took = Math.Round(clock.Elapsed.TotalMilliseconds, 2);
        return Judge(place, (int)answer.StatusCode, body, (int)input.Number("status", 0), input.Text("expect"), took);
    }

    internal static SensorReading Judge(string place, int status, string body, int wanted, string expect, double took)
    {
        var values = new Dictionary<string, double> { ["time"] = took, ["status"] = status };
        // Eine Seite, die eine Anmeldung verlangt, ist da.
        if (wanted > 0 ? status != wanted : status >= 400 && status is not (401 or 403)) return Net.Bad($"{place} antwortet mit Status {status}", values);
        return expect.Length > 0 && !body.Contains(expect, StringComparison.Ordinal) ? Net.Bad($"{place} antwortet ohne den erwarteten Text", values) : new($"{place} antwortet mit Status {status}, {Net.N(took)} ms", values);
    }
}

/// <summary>Wie lange das Zertifikat eines Dienstes noch gilt.</summary>
public sealed class CertificateSensor : ISensor
{
    public async Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct)
    {
        var (host, port, kind) = (input.Text("address"), (int)input.Number("port", 443), input.Text("kind") is { Length: > 0 } k ? k : "tls");
        var (name, place) = (input.Text("name") is { Length: > 0 } n ? n : host, Net.Place(host, port));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var client = new TcpClient();
        try { await client.ConnectAsync(host, port, limit.Token); }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return Net.Bad($"{place} antwortet nicht: {Net.Problem(ex)}"); }
        X509Certificate2? found = null;
        var errors = SslPolicyErrors.None;
        try
        {
            if (kind != "tls" && !await UpgradeAsync(client.GetStream(), kind, limit.Token)) return Net.Bad($"{place} bietet keine Verschlüsselung an");
            await using var tls = new SslStream(client.GetStream(), true, (_, certificate, _, e) => { (found, errors) = (certificate is null ? null : new X509Certificate2(certificate), e); return true; });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = name }, limit.Token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { if (found is null) return Net.Bad($"{place} bietet keine Verschlüsselung an"); }
        if (found is null) return Net.Bad($"{place} zeigt kein Zertifikat");
        using (found) return Judge(found.NotBefore.ToUniversalTime(), found.NotAfter.ToUniversalTime(), input.On("trusted") ? errors : SslPolicyErrors.None, name, DateTime.UtcNow);
    }

    internal static SensorReading Judge(DateTime from, DateTime to, SslPolicyErrors errors, string name, DateTime now)
    {
        var days = Math.Floor((to - now).TotalDays);
        var values = new Dictionary<string, double> { ["days"] = days };
        static string Day(DateTime t) => t.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        if (now > to) return Net.Bad($"Das Zertifikat ist am {Day(to)} abgelaufen", values);
        if (now < from) return Net.Bad($"Das Zertifikat gilt erst ab {Day(from)}", values);
        if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return Net.Bad($"Das Zertifikat gilt nicht für {name}", values);
        if (errors != SslPolicyErrors.None) return Net.Bad("Dem Aussteller des Zertifikats vertraut dieses Gerät nicht", values);
        return new($"Gültig bis {Day(to)}, noch {days} Tage", values);
    }

    /// <summary>Schaltet eine offene Mailverbindung auf Verschlüsselung um.</summary>
    private static async Task<bool> UpgradeAsync(NetworkStream stream, string kind, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 512, true);
        async Task<string> Answer()
        {
            // Mehrzeilige Antworten haben nach der Zahl einen Strich, die letzte Zeile nicht.
            while (await reader.ReadLineAsync(ct) is { } line) if (kind != "smtp" || line.Length < 4 || line[3] != '-') return line;
            return "";
        }
        Task Say(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"), ct).AsTask();
        if (kind == "smtp")
        {
            if (!(await Answer()).StartsWith("220", StringComparison.Ordinal)) return false;
            await Say("EHLO bastion");
            if (!(await Answer()).StartsWith("250", StringComparison.Ordinal)) return false;
            await Say("STARTTLS");
            return (await Answer()).StartsWith("220", StringComparison.Ordinal);
        }
        await Answer();
        await Say("a1 STARTTLS");
        return (await Answer()).StartsWith("a1 OK", StringComparison.OrdinalIgnoreCase);
    }
}
