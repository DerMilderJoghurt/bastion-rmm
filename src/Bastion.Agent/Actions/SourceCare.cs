using System.Collections.Concurrent;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Sorgt vor jedem Auftrag dafür, dass die Paketverwaltung einer weiteren Paketquelle da und aktuell ist (ab 0.96.1). Fehlt sie, richtet er sie ein.
/// Ist sie veraltet, aktualisiert er sie zuerst. Klappt das Aktualisieren nicht, läuft der Auftrag mit der vorhandenen Version weiter.
/// </summary>
/// <param name="failedLately">Ob ihre Aktualisierung in den letzten 24 Stunden gescheitert ist. Dann hält ein neuer Versuch nicht jeden Auftrag auf.</param>
/// <param name="upgrade">Aktualisiert ein Paket (Kennung mit der Paketverwaltung davor) und gibt den Fehlertext zurück oder null.</param>
/// <param name="done">Bekommt das Ergebnis der Aktualisierung: Kennung, Name, Fehlertext oder null.</param>
internal sealed class SourceCare(ILogger logger, Func<string, PackageSource?> find, Func<string, bool> failedLately, Func<string, OutputLog, Task<string?>> upgrade, Action<string, string, string?> done)
{
    /// <summary>So lange gilt die letzte Antwort, damit zwanzig Pakete hintereinander die Paketquelle nicht zwanzigmal fragen.</summary>
    internal static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _checked = new();

    /// <summary>Nur aufrufen, wenn sonst nichts installiert. Gibt zurück, warum der Auftrag nicht laufen kann, null = es kann losgehen.</summary>
    /// <param name="install">Fehlt die Paketverwaltung, wird sie eingerichtet. Zum Deinstallieren lohnt sich das nicht.</param>
    public async Task<string?> PrepareAsync(string manager, bool install, OutputLog output)
    {
        if (find(manager) is not { } source) return null;
        var name = source.Manifest.Name;
        source.Attach(output, output.Line);
        if (!source.IsInstalled)
        {
            if (!install) return null;
            output.Line($"[hinweis] {name} fehlt auf diesem Gerät und wird zuerst eingerichtet.");
            logger.LogInformation("{Source} fehlt und wird vor dem Auftrag eingerichtet", name);
            string? error;
            try { error = await source.SetupAsync(); }
            catch (Exception ex) { logger.LogWarning(ex, "{Source} nicht eingerichtet", name); error = ex.Message; }
            if (!source.IsInstalled)
            {
                logger.LogWarning("{Source} ließ sich nicht einrichten: {Message}", name, error);
                return $"{InstallCauses.NoSetup} {error}".TrimEnd();
            }
            // Eingerichtet ist sie, nur eine Quelle ließ sich nicht eintragen. Ob das Paket trotzdem zu haben ist, zeigt der Auftrag selbst.
            if (error is not null) { output.Line("[hinweis] " + error); logger.LogWarning("{Source} eingerichtet, aber: {Message}", name, error); }
            output.Line($"[hinweis] {name} {source.ToolVersion} ist eingerichtet.");
            logger.LogInformation("{Source} {Version} eingerichtet", name, source.ToolVersion);
            // Eingerichtet wird immer die neueste Version.
            _checked[manager] = DateTimeOffset.UtcNow;
            return null;
        }
        if (source.Manifest.SelfPackage is not { Length: > 0 } self || _checked.TryGetValue(manager, out var last) && DateTimeOffset.UtcNow - last < Fresh) return null;
        try { await UpdateAsync(source, $"{manager}:{self}", output); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{Source}: Prüfung vor dem Auftrag fehlgeschlagen", name);
            output.Line($"[hinweis] Ob {name} aktuell ist, ließ sich nicht prüfen: {ex.Message}");
        }
        _checked[manager] = DateTimeOffset.UtcNow;
        return null;
    }

    private async Task UpdateAsync(PackageSource source, string id, OutputLog output)
    {
        var (name, old) = (source.Manifest.Name, source.ToolVersion ?? "");
        var (newest, problem) = await source.NewestSelfAsync();
        if (newest is null)
        {
            output.Line($"[hinweis] Ob {name} aktuell ist, ließ sich nicht prüfen: {problem}");
            logger.LogInformation("{Source}: neueste Version unbekannt, {Message}", name, problem);
            return;
        }
        if (!LooseVersion.IsNewer(newest, old))
        {
            output.Line($"[hinweis] {name} {old} ist aktuell.");
            logger.LogInformation("{Source} {Version} ist aktuell", name, old);
            return;
        }
        if (failedLately(id))
        {
            output.Line($"[hinweis] {name} {old} ist veraltet. Die Aktualisierung auf {newest} ist vor Kurzem gescheitert, Bastion versucht sie morgen wieder.");
            logger.LogInformation("{Source} {Old} ist veraltet, die Aktualisierung auf {New} ist vor Kurzem gescheitert", name, old, newest);
            return;
        }
        output.Line($"[hinweis] {name} {old} ist veraltet und wird zuerst auf {newest} aktualisiert.");
        var error = await upgrade(id, output);
        done(id, name, error);
        if (error is not null)
        {
            output.Line($"[hinweis] {name} ließ sich nicht aktualisieren, es geht mit {old} weiter: {error}");
            logger.LogWarning("{Source} ließ sich vor dem Auftrag nicht aktualisieren: {Message}", name, error);
            return;
        }
        source.SelfUpdated(old);
        output.Line($"[hinweis] {name} ist jetzt aktuell ({source.ToolVersion}).");
        logger.LogInformation("{Source} vor dem Auftrag aktualisiert: {Old} → {New}", name, old, source.ToolVersion);
    }
}
