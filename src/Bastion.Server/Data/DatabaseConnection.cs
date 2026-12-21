using Npgsql;

namespace Bastion.Server.Data;

public static class DatabaseConnection
{
    /// <summary>
    /// Baut den Connection-String. Das Passwort kommt bevorzugt separat aus Database:Password
    /// (in Docker: Database__Password), damit Sonderzeichen wie ; = ' oder Leerzeichen
    /// den Connection-String nicht zerlegen.
    /// </summary>
    public static string Build(IConfiguration configuration)
    {
        var baseString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default fehlt.");

        var csb = new NpgsqlConnectionStringBuilder(baseString)
        {
            // Kein Kerberos/GSSAPI: spart den Versuch, libgssapi_krb5 zu laden (fehlt im Container).
            GssEncryptionMode = GssEncryptionMode.Disable,
        };

        var password = configuration["Database:Password"];
        if (!string.IsNullOrEmpty(password))
            csb.Password = password;

        return csb.ConnectionString;
    }
}
