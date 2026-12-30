using System.Globalization;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.RustDesk;
using Bastion.Server.Tls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using static Bastion.Server.Upkeep.PdfWriter;

namespace Bastion.Server.Upkeep;

/// <summary>Was das Notfallblatt über diese Installation weiß. Kennwörter, Schlüssel und Tokens gehören nicht hierher, das Blatt wird ausgedruckt.</summary>
/// <param name="Configured">Die Adresse steht in BASTION_PUBLIC_URL. Sonst ist es die, unter der das Blatt geöffnet wurde.</param>
/// <param name="OwnCertificate">Im Ordner certs liegt ein eigenes Zertifikat.</param>
/// <param name="Image">null, wenn Bastion Docker nicht fragen kann.</param>
/// <param name="RustDeskHost">Eigener RustDesk-Server, der nicht in der Sicherung steckt.</param>
/// <param name="Stores">Speicherorte der Sicherungen, ohne Zugangsdaten.</param>
public sealed record EmergencyFacts(string Url, bool Configured, string Version, DateTimeOffset Now, bool Https, bool OwnCertificate, string SelfSignedNames, string Proxies, string TimeZone,
    string? Image, string SourceUrl, string? RustDeskHost, int Devices, int Customers, int Users, IReadOnlyList<StoredBackup> Backups,
    IReadOnlyList<(string Name, string Place)>? Stores = null);

/// <summary>Notfallblatt als PDF (ab 0.95.0): wie Bastion nach einem Totalausfall wiederkommt und wo liegt, was man dafür braucht.</summary>
public sealed class EmergencySheet(BastionDbContext db, BackupService backups, UpdateService updates, RustDeskService rustDesk, TlsOptions tls, ProxySettings proxies, IOptions<BastionOptions> options, LanguageStore languages, DemoMode demo, TimeProvider time)
{
    public const string FileName = "bastion-notfallblatt.pdf";
    private const int ShownBackups = 5;

    public async Task<EmergencyFacts> FactsAsync(HttpRequest request, CancellationToken ct)
    {
        var (url, fromRequest) = PublicServerUrl.Resolve(options, request);
        var now = time.GetUtcNow();
        var rule = rustDesk.Global;
        return new(url, !fromRequest, AppInfo.Version, now, tls.Enabled, tls.Enabled && File.Exists(tls.CertificatePath) && File.Exists(tls.KeyPath), tls.SelfSignedNames.Trim(), proxies.Fixed, Users.ServerTimeZone.Current,
            (demo.Enabled ? DemoUpkeep.Docker : await updates.ViewAsync(ct)).Image, options.Value.SourceUrl, rule is { Enabled: true, Official: false, Host.Length: > 0 } ? rule.Host : null,
            await db.Agents.CountAsync(ct), await db.Customers.CountAsync(ct), await db.Users.CountAsync(ct), demo.Enabled ? DemoUpkeep.Backups(now) : backups.List(),
            (await db.BackupStores.AsNoTracking().OrderBy(s => s.CreatedUtc).ToListAsync(ct)).ConvertAll(s => (s.Name, $"{StoreKinds.Label(s.Kind)}: {BackupCopies.SettingsOf(s).Text(s.Kind)}")));
    }

    /// <summary>In der Sprache der Anfrage. Hat sie Zeichen, die das PDF nicht kennt, auf Englisch: Im Notfall zählt, dass man es lesen kann.</summary>
    public byte[] Create(EmergencyFacts facts)
    {
        var sheet = new Sheet(facts);
        if (sheet.Pdf.Lossy && languages.Find("en") is { } english)
        {
            var before = Texts.Current;
            try { Texts.Current = new(english, DateStyle.For(null, english)); sheet = new(facts); }
            finally { Texts.Current = before; }
        }
        return sheet.File;
    }

    private sealed class Sheet
    {
        private const double Left = 48, Right = Width - 48, Bottom = Height - 52, Small = 8.5, Body = 9.5;
        private const int Ink = 0x1b2328, Muted = 0x5b686e, Accent = 0x0f766e, Rule = 0xc3ccd0, Panel = 0xf1f5f5, Warning = 0xb45309, WarningPanel = 0xfef3e2;

        public PdfWriter Pdf { get; } = new();
        public byte[] File { get; }
        private double _y;

        private static string S(string text) => Texts.Say(text);
        private static string At(DateTimeOffset t) => S(t.ToLocalTime().ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture));

        public Sheet(EmergencyFacts f)
        {
            Page();
            Pdf.Fill(0, 0, Width, 6, Accent);
            Pdf.Text(S("Notfallblatt für Bastion RMM"), Left, 58, Font.Bold, 21, Ink);
            _y = 66;
            Paragraph(S("So kommt Bastion nach einem Totalausfall auf einem neuen Server zurück. Drucke das Blatt aus und bewahre es dort auf, wo du ohne diesen Server drankommst."), Muted);
            _y += 4;
            Facts([(S("Adresse"), f.Url), (S("Version"), f.Version), (S("Erstellt am"), At(f.Now))]);

            Heading(S("Das brauchst du"));
            Paragraph(S("Trag ein, wo es liegt. Schreib hier keine Kennwörter auf."), Muted);
            Need(S("Letzte Sicherung"), S($"Datei mit der Endung {BackupFile.Extension} oder ein Speicherort, auf dem sie liegt. Sie enthält Geräte, Kunden, Benutzer und Einstellungen."));
            if (f.Stores is { Count: > 0 }) Need(S("Zugang zum Speicherort"), S("Adresse, Benutzer und Kennwort. Bastion holt die Sicherung dann selbst von dort."));
            Need(S("Kennwort der Sicherung"), S("Ohne das Kennwort lässt sie sich nicht öffnen, auch nicht von Bastion."));
            Need(S("Zugang zu Bastion"), S("Benutzer mit Vollzugriff aus der Zeit der Sicherung, dazu der zweite Faktor oder ein Wiederherstellungscode."));
            Need("docker-compose.yml, .env", S("Sie stecken nicht in der Sicherung. Fehlen sie, helfen Schritt 2 und die Angaben unter „Diese Installation“."));
            if (f.OwnCertificate) Need(S("Ordner certs"), S("Dein Zertifikat und sein Schlüssel. Sie stecken nicht in der Sicherung."));
            Need(S("Domain, DNS und Router"), S("Zugang, um die Adresse auf den neuen Server zu lenken."));
            if (f.RustDeskHost is { } host) Need(S("RustDesk-Server"), S($"{host} ist nicht in der Sicherung. Hebe seinen Ordner mit dem Schlüssel getrennt auf."));

            Heading(S("Bastion wiederherstellen"));
            var number = 0;
            void Step(string title, string text, params string[] commands) => this.Step(++number, title, text, commands);
            Step(S("Server vorbereiten"), S("Du brauchst einen Linux-Server mit Docker und Compose."));
            Step(S("Bastion holen"), S(f.OwnCertificate ? "Führe die Befehle aus und lege dann deine docker-compose.yml, deine .env und den Ordner certs in den neuen Ordner. Fehlt die .env, kopiere .env.example nach .env und trage die Angaben unter „Diese Installation“ ein."
                : "Führe die Befehle aus und lege dann deine docker-compose.yml und deine .env in den neuen Ordner. Fehlt die .env, kopiere .env.example nach .env und trage die Angaben unter „Diese Installation“ ein."), $"git clone {f.SourceUrl} bastion-rmm", "cd bastion-rmm");
            Step(S("BASTION_ADMIN_PASSWORD in der .env leeren"), S("Das ist wichtig. Sonst legt Bastion beim ersten Start einen neuen Administrator an, statt auf die Sicherung zu warten. Geräte, die sich dann schon melden, verlieren ihre Anmeldung."), "BASTION_ADMIN_PASSWORD=");
            Step(S("Bastion starten"), S($"Bastion muss mindestens die Version haben, aus der die Sicherung stammt. Zurzeit ist das {f.Version}. Mit einem selbst gebauten Image hängst du --build an."), "docker compose up -d");
            Step(S("Adresse auf den neuen Server lenken"), f.Proxies.Length > 0 || !f.Https ? S($"{f.Url} muss wie bisher zu Bastion führen, sonst finden die Geräte den Server nicht. Stelle auch den Reverse Proxy auf den neuen Server um.")
                : S($"{f.Url} muss wie bisher zu Bastion führen, sonst finden die Geräte den Server nicht."));
            Step(S("Code für die Einrichtung ablesen"), S("Er steht im Protokoll. Es gilt der letzte, denn er ändert sich mit jedem Start."), "docker compose logs server | grep /setup");
            Step(S("Sicherung einspielen"), S("Öffne die Adresse im Browser, gib den Code ein, klicke auf „Weiter“ und wähle „Sicherung einspielen“. Bastion nimmt eine Datei oder holt die Sicherung vom Speicherort, fragt nach ihrem Kennwort, prüft beides und startet neu."), $"{f.Url}/setup");
            Step(S("Anmelden und nachsehen"), S("Es gelten die Benutzer und Kennwörter aus der Sicherung. Die Geräte melden sich nach und nach von selbst. Geräte, die erst nach der Sicherung dazukamen, brauchen den Agent neu."));

            Heading(S("Diese Installation"));
            Paragraph(S("Diese Angaben gehören in die .env, wenn sie verloren ist. POSTGRES_PASSWORD darfst du neu wählen, denn die Datenbank fängt leer an."), Muted);
            _y += 2;
            var empty = S("leer");
            Row("BASTION_PUBLIC_URL", f.Configured ? f.Url : empty);
            Row("BASTION_TLS_MODE", f.Https ? "Auto" : "Off");
            if (f.Https && !f.OwnCertificate) Row("BASTION_HOSTNAME", f.SelfSignedNames.Length > 0 ? f.SelfSignedNames : empty);
            Row("BASTION_TRUSTED_PROXIES", f.Proxies.Length > 0 ? f.Proxies : empty);
            Row("TZ", f.TimeZone);
            if (f.Image is { } image) Row("BASTION_IMAGE", image);
            Row("BASTION_HTTPS_PORT", null);
            Row("BASTION_HTTP_PORT", null);
            Row(S("Bestand"), S($"Geräte: {f.Devices}, Kunden: {f.Customers}, Benutzer: {f.Users}"), mono: false);

            if (f.Stores is { Count: > 0 } stores)
            {
                Heading(S("Speicherorte der Sicherungen"));
                foreach (var (name, place) in stores) Row(name, place);
            }
            Heading(S("Sicherungen auf diesem Server"));
            var good = f.Backups.Where(b => b.Problem is null).Take(ShownBackups).ToList();
            if (good.Count == 0) Warn(S("Es gibt noch keine Sicherung. Ohne sie lässt sich nichts wiederherstellen. Erstelle eine unter Einstellungen, Wartung und lade sie herunter."));
            else
            {
                foreach (var b in good) Backup(At(b.CreatedUtc), $"Bastion {b.Version}", S(StorageReport.Text(b.Size)), S(BackupReasons.Label(b.Reason)));
                _y += 6;
                if (f.Stores is not { Count: > 0 }) Warn(S("Diese Dateien liegen auf dem Server und gehen bei einem Totalausfall mit verloren. Lade die neueste herunter und hebe sie an einem anderen Ort auf."));
            }

            Heading(S("Ausgesperrt, obwohl Bastion läuft"));
            Paragraph(S("Kennwort oder zweiter Faktor verloren: Trage in der .env unter BASTION_ADMIN_USER deinen Benutzer und unter BASTION_ADMIN_PASSWORD ein neues Kennwort ein, setze BASTION_ADMIN_RECOVER=true und starte neu. Danach stellst du BASTION_ADMIN_RECOVER auf false und leerst das Kennwort wieder."), Ink);
            Paragraph(S("Von den Regeln unter Einstellungen, Zugriff ausgesperrt: Setze BASTION_ACCESS_RULES=off, starte neu, berichtige die Regeln und setze es wieder auf on."), Ink);
            Paragraph(S("Nur noch Single Sign-on erlaubt und der Anbieter antwortet nicht: Setze BASTION_PASSWORD_LOGIN=on, starte neu und öffne die Anmeldung mit Kennwort unter Einstellungen, Single Sign-on. Danach leerst du die Variable wieder."), Ink);
            Code(["docker compose up -d"], Left);

            Heading(S("Notizen"), 3 * 24);
            Pdf.Text(S("Wiederherstellung zuletzt geprobt am:"), Left, _y + 14, Font.Regular, Body, Ink);
            Pdf.Line(Left + Pdf.Measure(S("Wiederherstellung zuletzt geprobt am:"), Font.Regular, Body) + 6, Right, _y + 15, Rule);
            Pdf.Line(Left, Right, _y + 39, Rule);
            Pdf.Line(Left, Right, _y + 63, Rule);

            for (var i = 0; i < Pdf.Pages; i++)
            {
                Pdf.GoTo(i);
                Pdf.Line(Left, Right, Height - 38, Rule);
                Pdf.Text(S("Enthält keine Kennwörter, Schlüssel oder Tokens."), Left, Height - 26, Font.Regular, 8, Muted);
                var page = S($"Seite {i + 1} von {Pdf.Pages}");
                Pdf.Text(page, Right - Pdf.Measure(page, Font.Regular, 8), Height - 26, Font.Regular, 8, Muted);
            }
            File = Pdf.Save(S("Notfallblatt für Bastion RMM"), Texts.Current.Language.Code, f.Now);
        }

        private void Page() { Pdf.AddPage(); _y = 40; }
        private void Room(double height) { if (_y + height > Bottom) Page(); }

        private void Lines(IEnumerable<string> lines, double x, double size, int color, Font font = Font.Regular)
        {
            foreach (var line in lines) { _y += size * 1.35; Pdf.Text(line, x, _y - size * .25, font, size, color); }
        }

        /// <param name="follows">So viel muss danach noch auf die Seite passen, damit die Überschrift nicht allein unten steht.</param>
        private void Heading(string text, double follows = 70)
        {
            Room(32 + follows);
            _y += 32;
            Pdf.Text(text, Left, _y - 9, Font.Bold, 13, Accent);
            Pdf.Line(Left, Right, _y - 3, Accent, .8);
            _y += 3;
        }

        private void Paragraph(string text, int color)
        {
            var lines = Pdf.Wrap(text, Font.Regular, Body, Right - Left);
            Room(lines.Count * Body * 1.35 + 5);
            Lines(lines, Left, Body, color);
            _y += 5;
        }

        private void Facts((string Name, string Value)[] facts)
        {
            var width = (Right - Left) / facts.Length;
            Pdf.Fill(Left, _y, Right - Left, 40, Panel);
            for (var i = 0; i < facts.Length; i++)
            {
                var x = Left + 10 + i * width;
                Pdf.Text(facts[i].Name, x, _y + 15, Font.Regular, 8, Muted);
                // Eine lange Adresse wird kleiner statt abgeschnitten.
                var size = Math.Min(Body + .5, (width - 16) / Pdf.Measure(facts[i].Value, Font.Bold, 1));
                Pdf.Text(facts[i].Value, x, _y + 30, Font.Bold, size, Ink);
            }
            _y += 40;
        }

        /// <summary>Links, was man braucht, rechts eine Zeile zum Eintragen.</summary>
        private void Need(string name, string text)
        {
            const double gap = 330;
            var names = Pdf.Wrap(name, Font.Bold, Body, gap - 30);
            var lines = Pdf.Wrap(text, Font.Regular, Small, gap - 30);
            var height = names.Count * Body * 1.35 + lines.Count * Small * 1.35 + 9;
            Room(height);
            var top = _y;
            Pdf.Text(S("Liegt hier:"), Left + gap - 10, top + 16, Font.Regular, 8, Muted);
            Pdf.Line(Left + gap - 10, Right, top + height - 5, Ink, .5);
            _y += 3;
            Lines(names, Left, Body, Ink, Font.Bold);
            Lines(lines, Left, Small, Muted);
            _y = top + height;
        }

        private void Step(int number, string title, string text, string[] commands)
        {
            const double x = Left + 26;
            var lines = Pdf.Wrap(text, Font.Regular, Body, Right - x);
            Room(Body * 1.35 * (1 + lines.Count) + (commands.Length > 0 ? commands.Length * 12 + 14 : 0) + 9);
            Pdf.Fill(Left, _y + 2, 17, 17, Accent);
            var n = number.ToString(CultureInfo.InvariantCulture);
            Pdf.Text(n, Left + 8.5 - Pdf.Measure(n, Font.Bold, 10) / 2, _y + 14, Font.Bold, 10, 0xffffff);
            _y += 1;
            Lines([title], x, 10.5, Ink, Font.Bold);
            Lines(lines, x, Body, Ink);
            if (commands.Length > 0) Code(commands, x);
            _y += 7;
        }

        private void Code(string[] commands, double x)
        {
            var lines = commands.SelectMany(c => Pdf.Wrap(c, Font.Mono, 9, Right - x - 16)).ToList();
            Room(lines.Count * 12 + 12);
            _y += 4;
            Pdf.Fill(x, _y, Right - x, lines.Count * 12 + 8, Panel);
            foreach (var line in lines) { _y += 12; Pdf.Text(line, x + 8, _y + 1, Font.Mono, 9, Ink); }
            _y += 8;
        }

        /// <param name="value">null = kennt Bastion nicht, dort ist Platz zum Eintragen.</param>
        private void Row(string name, string? value, bool mono = true)
        {
            const double x = Left + 175;
            var font = mono ? Font.Mono : Font.Regular;
            var lines = value is null ? [""] : Pdf.Wrap(value, font, 9, Right - x);
            Room(lines.Count * 12 + 5);
            Pdf.Text(name, Left, _y + 11, font, 9, Muted);
            if (value is null) Pdf.Line(x, Right, _y + 13, Ink, .5);
            foreach (var line in lines) { _y += 12; Pdf.Text(line, x, _y - 1, font, 9, Ink); }
            _y += 5;
        }

        private void Backup(string at, string version, string size, string reason)
        {
            Room(17);
            Pdf.Text(at, Left, _y + 11, Font.Bold, 9, Ink);
            Pdf.Text(version, Left + 175, _y + 11, Font.Regular, 9, Ink);
            Pdf.Text(size, Left + 285, _y + 11, Font.Regular, 9, Ink);
            Pdf.Text(reason, Left + 360, _y + 11, Font.Regular, 9, Muted);
            Pdf.Line(Left, Right, _y + 16, Rule);
            _y += 17;
        }

        private void Warn(string text)
        {
            var lines = Pdf.Wrap(text, Font.Regular, Body, Right - Left - 24);
            var height = lines.Count * Body * 1.35 + 12;
            Room(height + 4);
            Pdf.Fill(Left, _y, Right - Left, height, WarningPanel);
            Pdf.Fill(Left, _y, 3, height, Warning);
            _y += 5;
            Lines(lines, Left + 14, Body, Ink);
            _y += 7;
        }
    }
}
