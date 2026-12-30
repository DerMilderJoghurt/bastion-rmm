using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Bastion.Server.About;

/// <summary>Etwas von anderen, das in Bastion steckt.</summary>
/// <param name="Group">Für die Auswahl über der Tabelle.</param>
/// <param name="Version">Aus den Dateien, aus denen Bastion gebaut wurde. Leer, wenn es keine feste gibt.</param>
public sealed record Component(string Name, string Version, string Group, string Area, string Use, string License, string Url);

/// <summary>
/// Liste für „Über …“ → „Komponenten“ (ab 0.98.0). Namen, Zweck und Lizenz stehen hier, die Versionen kommen aus den Projektdateien, die der Bau als Ressource einbettet:
/// Wer ein Paket anhebt, muss hier nichts ändern. Kommt eins dazu, meldet ein Test, dass seine Lizenz hier und in THIRD-PARTY-NOTICES.md fehlt.
/// </summary>
public static partial class Components
{
    public const string Server = "server", Agent = "agent", Web = "web", Connect = "connect", Tools = "tools", Data = "data";
    public static readonly (string Key, string Label)[] Groups = [(Server, "Server"), (Agent, "Agent"), (Web, "Weboberfläche"), (Connect, "Bastion Connect"), (Tools, "Programme"), (Data, "Daten")];

    /// <summary>Eingebettete Dateien, in denen Versionen stehen: Kürzel der Quelle → Ressource.</summary>
    internal static readonly string[] Projects = ["server", "shared", "winagent", "hardware"], Modules = ["goagent", "goconnect"], Libraries = ["leaflet", "novnc", "swagger-ui", "xterm"];

    private const string Mit = "MIT", Apache = "Apache-2.0", Bsd2 = "BSD-2-Clause", Bsd3 = "BSD-3-Clause", Windows = "Agent für Windows", Unix = "Agent für Linux und Mac", Terms = "Bedingungen des Anbieters";
    /// <summary>Stellen, deren Version erst der laufende Server kennt.</summary>
    private const string Runtime = "run:dotnet", Database = "run:postgres";

    /// <param name="From">„Quelle:Paket“. Die erste liefert die Version, die übrigen gehören dazu.</param>
    internal sealed record Entry(string Name, string Group, string Area, string Use, string License, string Url, params string[] From);

    internal static readonly Entry[] Entries =
    [
        new(".NET, ASP.NET Core", Server, "Server", "Laufzeit, Webserver und Verbindung zu den Agents", Mit, "https://github.com/dotnet/aspnetcore", Runtime),
        new("Entity Framework Core", Server, "Server", "Zugriff auf die Datenbank", Mit, "https://github.com/dotnet/efcore", "server:Microsoft.EntityFrameworkCore.Design", "server:Microsoft.AspNetCore.DataProtection.EntityFrameworkCore", "server:Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore"),
        new("Npgsql", Server, "Server", "Treiber für PostgreSQL", "PostgreSQL", "https://www.npgsql.org", "server:Npgsql.EntityFrameworkCore.PostgreSQL"),
        new("EFCore.NamingConventions", Server, "Server", "Namen der Tabellen und Spalten", Apache, "https://github.com/efcore/EFCore.NamingConventions", "server:EFCore.NamingConventions"),
        new("BouncyCastle.Cryptography", Server, "Server und Agent für Windows", "Verschlüsselung und Signaturen", Mit, "https://www.bouncycastle.org", "shared:BouncyCastle.Cryptography"),
        new("Microsoft.IdentityModel", Server, "Server", "Anmeldung über OpenID Connect prüfen", Mit, "https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet", "server:Microsoft.IdentityModel.Protocols.OpenIdConnect"),
        new("Certes", Server, "Server", "Zertifikat von Let's Encrypt holen", Mit, "https://github.com/fszlin/certes", "server:Certes"),
        new("DnsClient.NET", Server, "Server", "DNS-Einträge für Let's Encrypt prüfen", Apache, "https://github.com/MichaCo/DnsClient.NET", "server:DnsClient"),
        new("ITfoxtec.Identity.Saml2", Server, "Server", "Anmeldung über SAML", Bsd3, "https://github.com/ITfoxtec/ITfoxtec.Identity.Saml2", "server:ITfoxtec.Identity.Saml2"),
        new("Novell.Directory.Ldap.NETStandard", Server, "Server", "Anmeldung über LDAP und Active Directory", Mit, "https://github.com/dsbenghe/Novell.Directory.Ldap.NETStandard", "server:Novell.Directory.Ldap.NETStandard"),
        new("Anthropic", Server, "Server", "Claude im KI-Chat", Apache, "https://github.com/anthropics/anthropic-sdk-csharp", "server:Anthropic"),
        new("MailKit und MimeKit", Server, "Server", "Postfach für Workflows lesen", Mit, "https://github.com/jstedfast/MailKit", "server:MailKit"),
        new("QRCoder", Server, "Server", "QR-Code beim Einrichten der Authenticator-App", Mit, "https://github.com/Shane32/QRCoder", "server:QRCoder"),
        new("MaxMind.Db", Server, "Server", "Orte und Anbieter zu IP-Adressen nachschlagen", Apache, "https://github.com/maxmind/MaxMind-DB-Reader-dotnet", "server:MaxMind.Db"),
        new("SMBLibrary", Server, "Server", "Eigene Pakete auf einer Windows-Freigabe oder einem NAS ablegen", "LGPL-3.0", "https://github.com/TalAloni/SMBLibrary", "server:SMBLibrary"),
        new("FluentFTP", Server, "Server", "Eigene Pakete über FTPS ablegen", Mit, "https://github.com/robinrodricks/FluentFTP", "server:FluentFTP"),
        new("SSH.NET", Server, "Server", "Eigene Pakete über SFTP ablegen", Mit, "https://github.com/sshnet/SSH.NET", "server:SSH.NET"),
        new("System.Security.Cryptography.Pkcs", Server, "Server", "Aussteller von Installationsdateien lesen", Mit, "https://github.com/dotnet/runtime", "server:System.Security.Cryptography.Pkcs"),

        new("SignalR Client", Agent, Windows, "Verbindung zum Server", Mit, "https://github.com/dotnet/aspnetcore", "winagent:Microsoft.AspNetCore.SignalR.Client"),
        new("Microsoft.Extensions", Agent, Windows, "Dienst, Protokoll und Downloads", Mit, "https://github.com/dotnet/runtime", "winagent:Microsoft.Extensions.Hosting", "winagent:Microsoft.Extensions.Hosting.Systemd", "winagent:Microsoft.Extensions.Hosting.WindowsServices", "winagent:Microsoft.Extensions.Http"),
        new("Lextm.SharpSnmpLib", Agent, Windows, "Abfragen per SNMP", Mit, "https://github.com/lextudio/sharpsnmplib", "winagent:Lextm.SharpSnmpLib", "hardware:Lextm.SharpSnmpLib"),
        new("SQLite", Server, "Server", "Paketliste von WinGet lesen", Mit + ", SQLite gemeinfrei", "https://www.sqlite.org", "server:Microsoft.Data.Sqlite"),
        new("SSH.NET", Agent, Windows, "SSH zu Netzwerkgeräten", Mit, "https://github.com/sshnet/SSH.NET", "winagent:SSH.NET"),
        new("SkiaSharp und Skia", Agent, Windows, "Bilder für die Fernwartung", Mit + ", " + Bsd3, "https://github.com/mono/SkiaSharp", "winagent:SkiaSharp", "winagent:SkiaSharp.NativeAssets.Win32", "winagent:SkiaSharp.NativeAssets.Linux.NoDependencies", "winagent:SkiaSharp.NativeAssets.macOS"),
        new("System.Management", Agent, Windows, "Inventar über WMI", Mit, "https://github.com/dotnet/runtime", "winagent:System.Management"),
        new("Tmds.DBus.Protocol", Agent, Unix, "Bildschirm unter Linux", Mit, "https://github.com/tmds/Tmds.DBus", "winagent:Tmds.DBus.Protocol"),
        new("coder/websocket", Agent, Unix, "Verbindung zum Server", "ISC", "https://github.com/coder/websocket", "goagent:github.com/coder/websocket"),
        new("creack/pty", Agent, Unix, "Terminal für die Shell", Mit, "https://github.com/creack/pty", "goagent:github.com/creack/pty"),
        new("gosnmp", Agent, Unix, "Abfragen per SNMP", Bsd2, "https://github.com/gosnmp/gosnmp", "goagent:github.com/gosnmp/gosnmp"),
        new("pkg/sftp", Agent, Unix, "Dateien über SSH", Bsd2, "https://github.com/pkg/sftp", "goagent:github.com/pkg/sftp"),
        new("kr/fs", Agent, Unix, "Ordner durchlaufen", Bsd3, "https://github.com/kr/fs", "goagent:github.com/kr/fs"),
        new("andybalholm/brotli", Agent, Unix, "Daten packen und entpacken", Mit, "https://github.com/andybalholm/brotli", "goagent:github.com/andybalholm/brotli"),
        new("ebitengine/purego", Agent, Unix, "Funktionen von macOS aufrufen", Apache, "https://github.com/ebitengine/purego", "goagent:github.com/ebitengine/purego"),
        new("golang.org/x/crypto", Agent, Unix, "SSH und Verschlüsselung", Bsd3, "https://pkg.go.dev/golang.org/x/crypto", "goagent:golang.org/x/crypto"),
        new("golang.org/x/sys", Agent, Unix, "Funktionen des Betriebssystems aufrufen", Bsd3, "https://pkg.go.dev/golang.org/x/sys", "goagent:golang.org/x/sys"),
        new("Zertifizierungsstellen von Mozilla", Agent, Unix, "Zertifikate prüfen, wenn das Gerät keine eigene Liste hat", Bsd3 + ", MPL-2.0", "https://pkg.go.dev/golang.org/x/crypto/x509roots/fallback", "goagent:golang.org/x/crypto/x509roots/fallback"),

        new("noVNC", Web, "Weboberfläche", "Konsole von virtuellen Maschinen", "MPL-2.0", "https://novnc.com", "novnc:noVNC"),
        new("pako", Web, "Weboberfläche", "Bilddaten in noVNC entpacken", Mit + ", Zlib", "https://github.com/nodeca/pako"),
        new("xterm.js", Web, "Weboberfläche", "Terminal im Browser", Mit, "https://xtermjs.org", "xterm:xterm.js"),
        new("Leaflet", Web, "Weboberfläche", "Weltkarte", Bsd2, "https://leafletjs.com", "leaflet:Leaflet"),
        new("Swagger UI", Web, "Weboberfläche", "Beschreibung der API", Apache, "https://swagger.io/tools/swagger-ui/", "swagger-ui:swagger-ui-dist"),

        new("WireGuard", Connect, "Bastion Connect", "VPN zum Netz des Geräts", Mit, "https://www.wireguard.com", "goconnect:golang.zx2c4.com/wireguard"),
        new("WireGuard für Windows", Connect, "Bastion Connect", "VPN unter Windows einrichten", Mit, "https://git.zx2c4.com/wireguard-windows/about/", "goconnect:golang.zx2c4.com/wireguard/windows", "goconnect:golang.zx2c4.com/wintun"),
        new("gVisor", Connect, "Bastion Connect", "Netzwerk innerhalb des VPN", Apache, "https://gvisor.dev", "goconnect:gvisor.dev/gvisor"),
        new("google/btree", Connect, "Bastion Connect", "Sortierte Listen in gVisor", Apache, "https://github.com/google/btree", "goconnect:github.com/google/btree"),
        new("Microsoft/go-winio", Connect, "Bastion Connect", "Verbindungen innerhalb von Windows", Mit, "https://github.com/microsoft/go-winio", "goconnect:github.com/Microsoft/go-winio"),
        new("coder/websocket", Connect, "Bastion Connect", "Verbindung zum Server", "ISC", "https://github.com/coder/websocket", "goconnect:github.com/coder/websocket"),
        new("ebitengine/purego", Connect, "Bastion Connect", "Funktionen von macOS aufrufen", Apache, "https://github.com/ebitengine/purego", "goconnect:github.com/ebitengine/purego"),
        new("godbus/dbus", Connect, "Bastion Connect", "Mit dem Desktop unter Linux sprechen", Bsd2, "https://github.com/godbus/dbus", "goconnect:github.com/godbus/dbus/v5"),
        new("jezek/xgb", Connect, "Bastion Connect", "Fenster unter Linux", Bsd3, "https://github.com/jezek/xgb", "goconnect:github.com/jezek/xgb"),
        new("golang.org/x/net", Connect, "Bastion Connect", "Netzwerkprotokolle", Bsd3, "https://pkg.go.dev/golang.org/x/net", "goconnect:golang.org/x/net"),
        new("golang.org/x/image", Connect, "Bastion Connect", "Schrift und Bilder zeichnen", Bsd3, "https://pkg.go.dev/golang.org/x/image", "goconnect:golang.org/x/image"),
        new("golang.org/x/sys", Connect, "Bastion Connect", "Funktionen des Betriebssystems aufrufen", Bsd3, "https://pkg.go.dev/golang.org/x/sys", "goconnect:golang.org/x/sys", "goconnect:golang.org/x/exp", "goconnect:golang.org/x/text", "goconnect:golang.org/x/time"),
        new("Inter", Connect, "Bastion Connect", "Schrift in den Fenstern", "OFL-1.1", "https://rsms.me/inter/"),

        new("PostgreSQL", Tools, "Programme", "Datenbank von Bastion", "PostgreSQL", "https://www.postgresql.org", Database),
        new("PowerShell 7", Tools, "Programme", "Shell auf Windows-Geräten", Mit, "https://github.com/PowerShell/PowerShell", "docker:PWSH_VERSION"),
        new("ffmpeg", Tools, "Programme", "Video für die Fernwartung", "LGPL", "https://ffmpeg.org", "docker:FFMPEG_VERSION"),
        new("Wintun", Tools, "Programme", "Netzwerktreiber für das VPN unter Windows", "Prebuilt Binaries License", "https://www.wintun.net", "docker:WINTUN_VERSION"),
        new("RustDesk", Tools, "Programme", "Zweite Fernwartung, nur wenn eingeschaltet", "AGPL-3.0", "https://github.com/rustdesk/rustdesk"),
        new("Sysinternals", Tools, "Programme", "Werkzeuge im Hintergrundmodus, das Gerät lädt sie beim Hersteller", Terms, "https://learn.microsoft.com/sysinternals/"),
        new("NirSoft", Tools, "Programme", "Werkzeuge im Hintergrundmodus, das Gerät lädt sie beim Hersteller", Terms, "https://www.nirsoft.net"),

        new("Natural Earth", Data, "Daten", "Umrisse der Weltkarte", "gemeinfrei", "https://www.naturalearthdata.com"),
        new("oui-data", Data, "Daten", "Hersteller zu MAC-Adressen", Bsd2, "https://github.com/silverwind/oui-data"),
        new("DB-IP Lite", Data, "Daten", "Orte und Internetanbieter zu IP-Adressen", "CC BY 4.0", "https://db-ip.com"),
        new("GeoNames", Data, "Daten", "Postleitzahlen", "CC BY 4.0", "https://www.geonames.org"),
        new("OpenStreetMap", Data, "Daten", "Straßenkarte, nur wenn eingeschaltet", "ODbL", "https://www.openstreetmap.org/copyright"),
        new("National Vulnerability Database", Data, "Daten", "Schwachstellen. Bastion wird von der NVD weder unterstützt noch zertifiziert.", Terms, "https://nvd.nist.gov"),
        new("CVE List", Data, "Daten", "Schwachstellen", Terms, "https://github.com/CVEProject/cvelistV5"),
        new("Known Exploited Vulnerabilities", Data, "Daten", "Schwachstellen, die Angreifer schon ausnutzen", "CC0", "https://github.com/cisagov/kev-data"),
        new("EPSS", Data, "Daten", "Wie wahrscheinlich eine Schwachstelle ausgenutzt wird", Terms, "https://www.first.org/epss/"),
        new("EUVD", Data, "Daten", "Schwachstellen-Datenbank der EU", Terms, "https://euvd.enisa.europa.eu"),
        new("Security Update Guide", Data, "Daten", "Schwachstellen in Windows und Office", Terms, "https://msrc.microsoft.com/update-guide"),
        new("Debian Security Tracker", Data, "Daten", "Schwachstellen in Debian", Terms, "https://security-tracker.debian.org"),
        new("Ubuntu OVAL", Data, "Daten", "Schwachstellen in Ubuntu", Terms, "https://security-metadata.canonical.com/oval/"),
        new("Alpine secdb", Data, "Daten", "Schwachstellen in Alpine Linux", Terms, "https://secdb.alpinelinux.org"),
        new("FreeBSD VuXML", Data, "Daten", "Schwachstellen in FreeBSD und OPNsense", Terms, "https://vuxml.freebsd.org"),
        new("OSV", Data, "Daten", "Schwachstellen in Red Hat, AlmaLinux, Rocky Linux und openSUSE", Terms, "https://osv.dev"),
    ];

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Found = new(ReadVersions);
    /// <summary>„Quelle:Paket“ → Version, so wie sie beim Bau in den Dateien stand.</summary>
    internal static IReadOnlyDictionary<string, string> Versions => Found.Value;

    /// <param name="postgres">Version der verbundenen Datenbank.</param>
    public static IReadOnlyList<Component> All(string postgres) =>
        [.. Entries.Select(e => new Component(e.Name, e.From.FirstOrDefault() switch { null => "", Runtime => Environment.Version.ToString(), Database => postgres, var from => Plain(Versions.GetValueOrDefault(from, "")) }, e.Group, e.Area, e.Use, e.License, e.Url))];

    /// <summary>Go nennt Stände ohne eigene Nummer „v0.0.0-20261024220952-b3bc704ef0ee“. Davon hilft einem Menschen nur das Datum.</summary>
    internal static string Plain(string version)
        => Untagged().Match(version) is { Success: true } m && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? $"Stand {day:dd.MM.yyyy}" : version.TrimStart('v');

    private static Dictionary<string, string> ReadVersions()
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in Projects)
            foreach (var package in XDocument.Parse(Resource(name)).Descendants("PackageReference")) all[$"{name}:{package.Attribute("Include")?.Value}"] = package.Attribute("Version")?.Value ?? "";
        foreach (var name in Modules) foreach (Match m in Module().Matches(Resource(name))) all[$"{name}:{m.Groups[1].Value}"] = m.Groups[2].Value;
        foreach (var name in Libraries) if (Library().Match(Resource(name)) is { Success: true } m) all[$"{name}:{m.Groups[1].Value}"] = m.Groups[2].Value;
        foreach (Match m in Argument().Matches(Resource("docker"))) all[$"docker:{m.Groups[1].Value}"] = m.Groups[2].Value;
        return all;
    }

    private static string Resource(string name)
    {
        using var stream = typeof(Components).Assembly.GetManifestResourceStream("component/" + name) ?? throw new InvalidOperationException($"Die Ressource component/{name} fehlt.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"^v\d+\.\d+\.\d+-(?:0\.)?(\d{8})\d{6}-[0-9a-f]{12}$")] private static partial Regex Untagged();
    [GeneratedRegex(@"^(?:require)?\s*([a-zA-Z0-9.\-]+\.[a-z]+/\S+) (v\S+)", RegexOptions.Multiline)] private static partial Regex Module();
    [GeneratedRegex(@"\A\uFEFF?(\S+) (\d+(?:\.\d+)+)")] private static partial Regex Library();
    [GeneratedRegex(@"^ARG ([A-Z]+_VERSION)=(\S+)", RegexOptions.Multiline)] private static partial Regex Argument();
}
