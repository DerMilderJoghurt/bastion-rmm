using Bastion.Server.Data;
using Bastion.Server.Errors;

namespace Bastion.Server.Demo;

/// <summary>Beispiele für „Über …“ → „Fehler-Protokoll“ (ab 0.98.0). Echte Fehler der Demo selbst stehen dort nicht, siehe <see cref="ErrorLog"/>.</summary>
internal static class DemoErrors
{
    public static async Task CreateAsync(BastionDbContext db, DemoData.World w)
    {
        void Add(double hoursAgo, double daysOld, long count, ErrorFact fact, params ErrorWho[] others) => db.ServerErrors.Add(new()
        {
            Id = DemoData.Id("error:" + fact.Fingerprint), Fingerprint = fact.Fingerprint, Source = fact.Source, Status = fact.Status, Method = fact.Method, Address = fact.Address, Exception = fact.Exception, Code = fact.Code,
            Message = fact.Message, Detail = fact.Detail, WhoJson = ErrorWho.Json(ErrorWho.Merge([fact.Who], others)), Count = count, FirstUtc = w.Now.AddHours(-hoursAgo).AddDays(-daysOld), LastUtc = w.Now.AddHours(-hoursAgo), Version = AppInfo.Version,
        });
        ErrorFact Fact(string source, int status, string method, string address, string exception, string code, string message, ErrorWho who, string detail) => new(source, status, method, address, exception, code, message, who, detail, w.Now);
        ErrorWho Device(string name) => new(ErrorWho.Device, name, w.Machine(name).Id);
        ErrorWho admin = new(ErrorWho.User, "Demo-Admin"), tina = new(ErrorWho.User, "Tina Muster");
        const string Request = ErrorSources.Request;

        Add(.4, 3, 96, Fact(ErrorSources.Agent, 500, "", "ReportInventory", "PostgresException", "22001", "", Device("DO-WEB-01"), $"""
            Microsoft.EntityFrameworkCore.DbUpdateException: An error occurred while saving the entity changes.
             ---> Npgsql.PostgresException (0x80004005): 22001: value too long for type character varying(200)
               at Npgsql.Internal.NpgsqlConnector.ReadMessageLong(Boolean async, DataRowLoadingMode dataRowLoadingMode)
               at Microsoft.EntityFrameworkCore.DbContext.SaveChangesAsync(CancellationToken cancellationToken)
               at Bastion.Server.Agents.AgentHub.ReportInventory(InventoryDto inventory)
            X-Bastion-Agent-Secret: {ErrorSecrets.Hidden}
            """), Device("DO-DB-01"), Device("DO-PC-01"));
        Add(.7, 0, 12, Fact(Request, 429, "POST", "/login", "", "", "", new(ErrorWho.Ip, "203.0.113.24"), "POST /login"));
        Add(1.1, 2, 4, Fact(Request, 504, "GET", "/api/devices/…/sessions", "TimeoutException", "", "", admin, "GET /api/devices/…/sessions\nSystem.TimeoutException: The operation has timed out."));
        Add(1.4, 0, 2, Fact(Request, 403, "POST", "/devices/…/install", "", "", "Recht „Software: Software suchen und installieren“", tina, "POST /devices/…/install\nGrund: Recht „Software: Software suchen und installieren“"));
        Add(2, 0, 1, Fact(Request, 400, "POST", "/settings/monitoring", "AntiforgeryValidationException", ErrorFact.OldForm, "", admin, "POST /settings/monitoring\nMicrosoft.AspNetCore.Antiforgery.AntiforgeryValidationException: The antiforgery token could not be decrypted."));
        Add(3.7, 4, 7, Fact(ErrorSources.Task, 0, "", "VulnFeeds", "HttpRequestException", "", "CVE-Liste laden", ErrorWho.Bastion, "System.Net.Http.HttpRequestException: Name or service not known (feeds.example:443)\n   at System.Net.Http.HttpConnectionPool.ConnectToTcpHostAsync(String host, Int32 port, HttpRequestMessage initialRequest, Boolean async, CancellationToken cancellationToken)"));
        Add(5.2, 0, 1, Fact(Request, 413, "POST", "/settings/branding", "BadHttpRequestException", "", "", admin, "POST /settings/branding\nMicrosoft.AspNetCore.Http.BadHttpRequestException: Request body too large."));
        Add(7.8, 6, 18, Fact(Request, 400, "POST", "/api/v1/customers", "", "", "Die Angabe „name“ fehlt.", new(ErrorWho.Key, "Büro"), "POST /api/v1/customers\nGrund: Die Angabe „name“ fehlt."));
        Add(9.5, 0, 5, Fact(Request, 503, "GET", "/cockpit", "NpgsqlException", ErrorFact.DatabaseGone, "", tina, "GET /cockpit\nNpgsql.NpgsqlException (0x80004005): Failed to connect to postgres:5432"), admin);
        Add(12.6, 0, 1, Fact(Request, 409, "POST", "/customers/…", "DbUpdateConcurrencyException", "", "", admin, "POST /customers/…\nMicrosoft.EntityFrameworkCore.DbUpdateConcurrencyException: The database operation was expected to affect 1 row(s), but actually affected 0 row(s)."));
        await db.SaveChangesAsync();
    }
}
