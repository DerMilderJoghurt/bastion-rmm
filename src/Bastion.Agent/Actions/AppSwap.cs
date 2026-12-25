using System.Runtime.Versioning;

namespace Bastion.Agent.Actions;

/// <summary>
/// Ersetzt eine App am Mac im Ganzen: Die alte wird beiseitegelegt und kommt zurück, wenn die neue nicht ankommt.
/// Seit macOS 13 dürfen fremde Programme eine App nicht mehr ändern, auch nicht als root („App-Verwaltung“). Deshalb fasst der Agent nichts im
/// Inneren der App an, auch nicht den Besitzer. Verbietet macOS schon das Beiseitelegen, ist noch nichts geändert.
/// </summary>
internal static class AppSwap
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Auf demselben Laufwerk wie /Applications, damit das Beiseitelegen ein einziger Schritt ist. Nicht daneben, sonst fände das Inventar die App doppelt.</summary>
    private static string Holding => Path.Combine(AgentPaths.DefaultDataDirectory(), "app-swap");

    /// <param name="install">Legt die neue App an derselben Stelle ab. Gibt die Fehlermeldung zurück oder null.</param>
    public static Task<string?> RunAsync(string bundle, Func<Task<string?>> install, Action<string>? log = null) => RunAsync(bundle, Holding, install, log);

    internal static async Task<string?> RunAsync(string bundle, string holding, Func<Task<string?>> install, Action<string>? log)
    {
        await Gate.WaitAsync();
        try
        {
            if (!Directory.Exists(bundle)) return await install();
            var folder = Path.Combine(holding, Guid.NewGuid().ToString("N"));
            var old = Path.Combine(folder, Path.GetFileName(bundle));
            try
            {
                CreatePrivate(folder);
                Directory.Move(bundle, old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Remove(folder);
                return ex is UnauthorizedAccessException ? Denied(Path.GetFileNameWithoutExtension(bundle)) : "Die App lässt sich nicht ersetzen: " + ex.Message;
            }
            string? error = null;
            var done = false;
            try
            {
                error = await install();
                if (error is null && !Directory.Exists(bundle)) error = "Die neue App ist nicht angekommen.";
                done = error is null;
            }
            finally
            {
                if (done) Remove(folder);
                else if (Restore(old, bundle) is { } problem)
                {
                    log?.Invoke($"[hinweis] Die bisherige App liegt noch in {old}: {problem}");
                }
                else log?.Invoke("Die bisherige App ist wieder an ihrem Platz.");
            }
            return error;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Wurde der Agent mittendrin beendet, liegt eine App noch beiseite. Fehlt sie an ihrem Platz, kommt sie zurück, sonst ist die alte überflüssig.</summary>
    public static void Recover() => Recover(Holding, "/Applications");

    internal static void Recover(string holding, string applications)
    {
        if (!Directory.Exists(holding) || !Gate.Wait(0)) return;
        try
        {
            foreach (var folder in Directory.GetDirectories(holding))
            {
                var old = Directory.GetDirectories(folder, "*.app").FirstOrDefault();
                if (old is null || Directory.Exists(Path.Combine(applications, Path.GetFileName(old)))) Remove(folder);
                else Restore(old, Path.Combine(applications, Path.GetFileName(old)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // beim nächsten Mal
        finally { Gate.Release(); }
    }

    /// <summary>Was macOS nicht erlaubt, kann nur jemand am Mac freigeben.</summary>
    internal static string Denied(string name)
        => $"macOS verbietet dem Agent, {name} zu ersetzen. Es wurde nichts geändert. {Allow}";

    private static string Allow => $"Bitte am Mac unter Systemeinstellungen, Datenschutz & Sicherheit, Festplattenvollzugriff das Programm {Program} hinzufügen und einschalten, dann noch einmal versuchen.";

    private static string Program => Environment.ProcessPath ?? "bastion-agent";

    /// <summary>Homebrew scheitert am selben Schutz und nennt dann das Terminal, das es hier nicht gibt. null = daran lag es nicht.</summary>
    internal static string? Explain(string output)
        => output.Contains("App Management permissions", StringComparison.Ordinal) || output.Split('\n').Any(l => l.Contains(".app", StringComparison.Ordinal) && l.TrimEnd().EndsWith("Operation not permitted", StringComparison.Ordinal))
            ? "macOS verbietet dem Agent, diese App zu ändern. " + Allow : null;

    private static string? Restore(string old, string bundle)
    {
        try
        {
            // Eine halb angekommene neue App muss erst aus dem Weg.
            if (Directory.Exists(bundle)) Directory.Move(bundle, Path.Combine(Path.GetDirectoryName(old)!, "unfertig"));
            Directory.Move(old, bundle);
            Remove(Path.GetDirectoryName(old)!);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    private static void Remove(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Recover versucht es wieder
    }

    private static void CreatePrivate(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Create(folder);

        [UnsupportedOSPlatform("windows")]
        static void Create(string path) => Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
