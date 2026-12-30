using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Library;

/// <summary>Jobs mit einem Skript aus der Bibliothek.</summary>
public static class ScriptJobs
{
    /// <summary>Kennwörter stehen in keiner Antwort, auch nicht verschlüsselt.</summary>
    public static JobOptions Mask(JobOptions o) => o.Values is null ? o : o with { Values = ScriptIndex.Mask(null, o.Values) };

    /// <summary>Prüft Skript und Werte eines Jobs und trägt Name und Betriebssysteme ein.</summary>
    /// <param name="before">Bisherige Angaben: Ein Kennwort, das nur als *** zurückkommt, bleibt so, wie es war.</param>
    /// <param name="strict">false = nur für die Vorschau.</param>
    public static string? FillJob(this ScriptIndex index, JobEntity job, string? before, bool strict)
    {
        var o = JobRules.Options(job);
        if (o.Runs is null) return strict ? job.Kind == JobKinds.Block ? "Bitte wählen, was passieren soll." : "Bitte ein Skript wählen." : null;
        var script = index.Find(o.Runs);
        if (ScriptIndex.Unusable(script, check: false) is { } unusable) return strict ? unusable : null;
        var old = before is null ? null : JobRules.Options(new JobEntity { OptionsJson = before });
        var (values, problem) = index.Clean(script!, o.Values, old?.Runs == o.Runs ? old?.Values : null);
        if (problem is not null && strict) return problem;
        job.OptionsJson = JobRules.ToJson(o with { Values = values.Count == 0 ? null : values, ScriptName = script!.Name, ScriptOs = script.Definition!.Platforms });
        return null;
    }
}
