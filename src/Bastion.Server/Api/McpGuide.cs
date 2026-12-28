using System.Text.Encodings.Web;
using System.Text.Json;

namespace Bastion.Server.Api;

/// <summary>
/// So verbindet man KI-Programme mit dem MCP-Server (ab 0.94.0), je Programm ein Eintrag für die Einstellungsseite.
/// Die Menüs und Dateien gehören den Herstellern und ändern sich, zuletzt nachgesehen im Dezember 2026.
/// </summary>
public static class McpGuide
{
    /// <param name="Code">Zum Kopieren, mit einem Platzhalter statt des Keys. Den echten zeigt Bastion nur beim Anlegen.</param>
    public sealed record Entry(string Name, string Text, string? Code = null);
    public sealed record Group(string Title, IReadOnlyList<Entry> Entries);

    /// <summary>Was die API kann und der MCP-Server nicht. Was schon der API fehlt, steht in <see cref="ApiLeftOut.Closed"/> und gilt hier genauso.</summary>
    public static readonly IReadOnlyList<LeftOut> Closed =
    [
        new("API-Keys anlegen und ändern", "Mit einem eigenen Key könnte der Assistent sich selbst mehr erlauben. Auflisten, widerrufen und löschen geht."),
        new("Sich selbst Änderungen ohne Plan erlauben", "Ab Werk braucht jede Änderung einen Plan, der einmal und höchstens 30 Minuten gilt. Änderungen ohne Plan erlaubst nur du, hier in Bastion, je API-Key und je verbundenem Programm. Dann führt der Assistent alles sofort und ohne Rückfrage aus, was seine Rolle darf."),
        new("Alle Dateien herunterladen", "Textdateien und Bilder kommen an, lange Texte gekürzt. PDF, ZIP und Ähnliches gibt es nur über die REST-API."),
        new("Eigene Pakete hochladen", "Installationsdateien wählt ein Mensch aus. Hochladen geht in Bastion und über die REST-API. Vorhandene Pakete ändern, testen und löschen geht."),
        new("Große Dateien hochladen", "Höchstens 10 MB je Datei."),
        new("Von selbst Bescheid geben", "Bastion antwortet nur, wenn der Assistent fragt. Für neue Alarme gibt es die Benachrichtigungen."),
    ];

    private const string Key = "<API-Key>", Bearer = "Bearer " + Key;
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Json(object value) => JsonSerializer.Serialize(value, Pretty);
    private static string Servers(object server) => Json(new { mcpServers = new { bastion = server } });
    private static string Command(string program, string address, string more = "") => $"{program} mcp add --transport http {more}bastion {address} --header \"Authorization: {Bearer}\"";

    public static IReadOnlyList<Group> For(string address)
    {
        var headers = new { Authorization = Bearer };
        // Ein Leerzeichen im Argument geht unter Windows zum Teil verloren, deshalb steckt der Header in einer Variablen.
        var bridge = Servers(new { command = "npx", args = new[] { "-y", "mcp-remote", address, "--header", "Authorization:${AUTH}" }, env = new { AUTH = Bearer } });
        return
        [
            new("Claude",
            [
                new("Claude Code", "Einmal im Terminal ausführen. Ohne den Teil ab „--header“ geht es auch ohne API-Key: In Claude Code „/mcp“ eingeben und über Bastion anmelden.", Command("claude", address)),
                new("Claude Desktop", "In die Datei claude_desktop_config.json eintragen. Auf dem PC muss Node.js installiert sein.", bridge),
                new("Claude im Browser", "Einen benutzerdefinierten Konnektor mit der Adresse oben hinzufügen und auf „Verbinden“ klicken. Bastion öffnet sich, dort wählst du die Rolle und erlaubst den Zugriff. Mit einem API-Key geht es auch, dann als Anmeldemethode „API-Schlüssel“ wählen. Bastion muss dafür aus dem Internet erreichbar sein."),
            ]),
            new("Andere KI-Assistenten",
            [
                new("ChatGPT am PC und Codex", "In die Datei .codex/config.toml im Benutzerordner eintragen und das Programm neu starten. Die ChatGPT-App, Codex im Terminal und die Erweiterung für den Editor nutzen dieselbe Datei.",
                    $"[mcp_servers.bastion]\nurl = \"{address}\"\nhttp_headers = {{ Authorization = \"{Bearer}\" }}"),
                new("ChatGPT im Browser", "Auf chatgpt.com/plugins das Plus und „Add custom MCP server“ wählen, die Adresse oben eintragen und als Anmeldung „OAuth“ nehmen. Bastion öffnet sich, dort wählst du die Rolle und erlaubst den Zugriff. Fehlt der Punkt, hat OpenAI ihn für dein Konto noch nicht freigeschaltet. Bastion muss dafür aus dem Internet erreichbar sein."),
                new("Gemini im Browser", "In den Einstellungen unter „Connected Apps“ bei „Custom apps“ die Adresse oben eintragen. Bastion öffnet sich, dort wählst du die Rolle und erlaubst den Zugriff. Google bietet das laut eigener Hilfe bisher nur in den USA, auf Englisch und mit privatem Konto an. Sonst nimm Gemini CLI."),
                new("Gemini CLI", "Einmal im Terminal ausführen.", Command("gemini", address, "--scope user ")),
                new("Mistral", "Unter „Connectors“ auf „Add Connector“ und „Custom MCP Connector“ gehen, die Adresse oben eintragen und verbinden. Fragt Mistral nach der Anmeldung, „HTTP Bearer Token“ wählen und den API-Key eintragen. Bastion muss dafür aus dem Internet erreichbar sein."),
                new("Perplexity", "Unter „Plugins“ auf „Add custom → Add MCP connector“ gehen, „Remote“ wählen, die Adresse oben eintragen und als Anmeldung „API Key“ nehmen. Bastion muss dafür aus dem Internet erreichbar sein."),
                new("Microsoft Copilot Studio", "Beim Agent unter „Tools“ ein neues Tool vom Typ „Model Context Protocol“ anlegen, als Anmeldung „API key“ und „Header“ wählen und als Namen „Authorization“ eintragen. Als Schlüssel kommt der API-Key hinein."),
                new("Grok Build", "Einmal im Terminal ausführen.", Command("grok", address)),
            ]),
            new("Editoren",
            [
                new("VS Code mit GitHub Copilot", "In die Datei .vscode/mcp.json eintragen. VS Code fragt beim ersten Start nach dem API-Key und merkt ihn sich.",
                    Json(new { inputs = new[] { new { type = "promptString", id = "bastion-key", description = "Bastion API-Key", password = true } }, servers = new { bastion = new { type = "http", url = address, headers = new { Authorization = "Bearer ${input:bastion-key}" } } } })),
                new("Cursor", "In die Datei .cursor/mcp.json im Benutzerordner eintragen.", Servers(new { url = address, headers })),
            ]),
            new("Eigene und lokale KI",
            [
                new("LM Studio", "Rechts unter „Program“ auf „Install → Edit mcp.json“ gehen und eintragen.", Servers(new { url = address, headers })),
                new("Open WebUI", "In den Admin-Einstellungen unter „Integrations“ einen Server hinzufügen, als Typ „MCP (Streamable HTTP)“, als „Auth“ „Bearer“ wählen und den API-Key eintragen. Das geht ab Version 0.6.31."),
                new("n8n", "Im Knoten „MCP Client Tool“ die Adresse eintragen, „HTTP Streamable“ und „Bearer Auth“ wählen."),
            ]),
            new("Jedes andere Programm",
            [
                new("Mit Adresse und Header", "Das Programm muss MCP über „Streamable HTTP“ können und einen eigenen Header mitschicken. Viele nehmen diese Datei. Kann es OAuth, genügt die Adresse, die des Programms muss dann unter „Wer sich verbinden darf“ stehen.", Servers(new { type = "http", url = address, headers })),
                new("Nur mit lokalen Befehlen", "Kennt das Programm nur Server, die es selbst startet, übersetzt „mcp-remote“. Auf dem PC muss Node.js installiert sein.", bridge),
            ]),
        ];
    }
}
