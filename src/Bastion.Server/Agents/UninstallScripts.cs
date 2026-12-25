namespace Bastion.Server.Agents;

/// <summary>
/// Skripte, die den Agent restlos entfernen (ab 0.68.8). Es sind dieselben wie in packaging/. Sie enthalten keine Zugangsdaten
/// und sind deshalb ohne Anmeldung abrufbar: /uninstall/windows.ps1, /uninstall/linux.sh, /uninstall/macos.sh und /uninstall/small.sh.
/// </summary>
public static class UninstallScripts
{
    public const string PathPrefix = "/uninstall/";
    public static readonly string[] Systems = ["windows", "macos", "linux", Customers.InstallTokens.Small];

    public static string Url(string serverUrl, string os) => $"{serverUrl}{PathPrefix}{os}.{InstallScripts.FileExtension(os)}";
    public static string FileName(string os) => "bastion-uninstall." + InstallScripts.FileExtension(os);

    /// <summary>Text ohne BOM, damit ihn PowerShell aus dem Netz ausführen kann.</summary>
    public static string Script(string os)
    {
        using var stream = typeof(UninstallScripts).Assembly.GetManifestResourceStream($"uninstall-{os}") ?? throw new InvalidOperationException($"Das Skript für {os} fehlt.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <param name="quiet">Ohne Rückfrage am Gerät.</param>
    public static string OneLiner(string os, string url, bool quiet)
    {
        if (os == Customers.InstallTokens.Small) return InstallCommands.Piped(url, quiet ? " -s -- --yes" : "");
        if (os != "windows") return $"curl -fsSL {InstallCommands.Sh(url)} | sudo sh{(quiet ? " -s -- --yes" : "")}";
        const string tls = "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072; ";
        return tls + (quiet ? $"& ([scriptblock]::Create((iwr -useb {InstallCommands.Ps(url)}).Content)) -Quiet" : $"iwr -useb {InstallCommands.Ps(url)} | iex");
    }

    public static IEndpointRouteBuilder MapUninstallScripts(this IEndpointRouteBuilder app)
    {
        app.MapGet(PathPrefix + "{file}", (string file, bool? download) =>
        {
            if (Systems.FirstOrDefault(s => file == $"{s}.{InstallScripts.FileExtension(s)}") is not { } os) return Results.NotFound();
            var script = Script(os);
            if (download != true) return Results.Text(script, "text/plain; charset=utf-8");
            // Mit BOM, damit Windows PowerShell 5.1 die Datei als UTF-8 liest.
            byte[] bom = os == "windows" ? System.Text.Encoding.UTF8.GetPreamble() : [];
            return Results.File([.. bom, .. System.Text.Encoding.UTF8.GetBytes(script)], "application/octet-stream", FileName(os));
        }).AllowAnonymous().RequireRateLimiting(RateLimits.Download);
        return app;
    }
}
