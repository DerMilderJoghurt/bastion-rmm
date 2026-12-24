using System.Globalization;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Regeln für das Steuern von BitLocker (ab 0.55.0). Verschlüsselt wird nur mit einem Wiederherstellungsschlüssel, dessen Kennung der
/// Server zurückschickt: So liegt der Schlüssel sicher dort, bevor sich am Laufwerk etwas ändert.
/// </summary>
/// <param name="volumes">Alle Laufwerke, null = Windows hat kein BitLocker.</param>
/// <param name="home">Windows Home: offiziell ohne BitLocker. Ob es trotzdem geht, entscheidet Windows, nicht Bastion (ab 0.76.0).</param>
/// <param name="tpm">Was am TPM-Chip fehlt.</param>
internal sealed class BitLockerControl(IReadOnlyList<IBitLockerVolume>? volumes, bool server, bool home, Func<string?> tpm)
{
    private static readonly ProtectorType[] TpmTypes = [ProtectorType.Tpm, ProtectorType.TpmPin, ProtectorType.TpmStartupKey, ProtectorType.TpmPinStartupKey];

    private string MissingText => server
        ? "Auf diesem Server ist das Feature „BitLocker-Laufwerkverschlüsselung“ nicht installiert. Installiere es im Server-Manager oder in Bastion unter „Rollen und Features“ und starte den Server danach neu."
        : home ? "Windows Home stellt auf diesem Gerät kein BitLocker bereit. Dafür braucht es Windows Pro, Enterprise oder Education." : "Dieses Windows stellt BitLocker nicht bereit.";

    public BitLockerStatusDto Status()
        => volumes is null ? new(MissingText, [], home, server ? BitLockerIssueDto.Feature : BitLockerIssueDto.Unavailable)
            : new(null, volumes.OrderBy(v => v.Drive, StringComparer.OrdinalIgnoreCase).Select(Describe).ToList(), home);

    private BitLockerDriveDto Describe(IBitLockerVolume v)
    {
        var kind = v.Kind switch { 0 => "os", 1 => "data", _ => "removable" };
        string state;
        // Ein einzelnes Laufwerk, das keine Auskunft gibt, soll die anderen nicht verdecken.
        try { state = BitLockerCollector.StateOf(v); }
        catch (BitLockerException) { state = BitLockerStates.Locked; }
        if (state == BitLockerStates.Locked) return new(v.Drive, v.Label, kind, state, 0, null);
        var restarts = state == BitLockerStates.Suspended ? v.Kind == 0 ? v.RestartsLeft() : 0 : null;
        return new(v.Drive, v.Label, kind, state, v.Conversion().Percent, BitLockerCollector.MethodName(v.Method()), restarts, v.Kind == 1 && v.AutoUnlockEnabled(),
            CanStart(state) ? EncryptIssue(v) : null, CanDecrypt(state) ? DecryptIssue(v) : null, v.Kind == 0 && state != BitLockerStates.Off && v.StoresUnlockKeys(),
            state == BitLockerStates.Off && v.Kind == 0 && v.HardwareTest() == 1 ? "Der letzte Hardwaretest ist fehlgeschlagen, das Laufwerk wurde nicht verschlüsselt." : null);
    }

    public AgentActionResult Run(IReadOnlyDictionary<string, string> args)
    {
        if (volumes is null) return new(false, MissingText);
        var volume = volumes.FirstOrDefault(v => string.Equals(v.Drive, Arg(args, "drive"), StringComparison.OrdinalIgnoreCase));
        if (volume is null) return new(false, "Dieses Laufwerk gibt es nicht mehr.");
        if (volume.Kind is not (0 or 1)) return new(false, "Wechseldatenträger lassen sich hier nicht steuern.");
        try
        {
            var state = BitLockerCollector.StateOf(volume);
            if (state == BitLockerStates.Locked) return new(false, $"Laufwerk {volume.Drive} ist gesperrt.");
            return Arg(args, "op") switch
            {
                "prepare" => Prepare(volume, state),
                "encrypt" => Encrypt(volume, state, Arg(args, "keyId"), Arg(args, "full") == "1", Arg(args, "test") == "1"),
                "cancel" => Cancel(volume, state, Arg(args, "keyId")),
                "suspend" => Suspend(volume, state, Arg(args, "restarts")),
                "resume" => Resume(volume, state),
                "decrypt" => Decrypt(volume, state, Arg(args, "clear") == "1"),
                _ => new(false, "Diesen Auftrag kennt der Agent nicht."),
            };
        }
        catch (BitLockerException ex)
        {
            return new(false, Arg(args, "op") is not ("prepare" or "encrypt") ? ex.Message : $"Windows hat die Verschlüsselung abgelehnt: {ex.Message}"
                + (home ? " Auf diesem Gerät läuft Windows Home. Dort hilft oft die „Geräteverschlüsselung“ in den Windows-Einstellungen, sonst braucht das Gerät Windows Pro." : ""));
        }
    }

    private static bool CanStart(string state)
        => state is BitLockerStates.Off or BitLockerStates.TestPending or BitLockerStates.Waiting or BitLockerStates.EncryptPaused;

    private static bool CanDecrypt(string state)
        => state is BitLockerStates.On or BitLockerStates.Suspended or BitLockerStates.Waiting or BitLockerStates.Encrypting or BitLockerStates.EncryptPaused or BitLockerStates.DecryptPaused;

    private string? EncryptIssue(IBitLockerVolume v)
    {
        if (v.Kind is not (0 or 1)) return "Wechseldatenträger lassen sich hier nicht verschlüsseln.";
        if (v.Kind == 0) return HasTpm(v) ? null : tpm();
        var system = volumes!.FirstOrDefault(x => x.Kind == 0);
        if (system is null) return "Windows meldet kein Systemlaufwerk für BitLocker.";
        return BitLockerCollector.StateOf(system) == BitLockerStates.On ? null
            : $"Zuerst muss {system.Drive} vollständig verschlüsselt und geschützt sein. Sonst kann Windows {v.Drive} nach dem Start nicht automatisch entsperren.";
    }

    private string? DecryptIssue(IBitLockerVolume v)
    {
        if (v.Kind != 0) return null;
        var bound = volumes!.Where(x => x.Kind != 0 && x.Conversion().Status != 0 && x.AutoUnlockEnabled()).Select(x => x.Drive).Order().ToList();
        return bound.Count == 0 ? null
            : $"Von {v.Drive} hängt noch das automatische Entsperren von {string.Join(", ", bound)} ab. Entschlüssele zuerst {(bound.Count == 1 ? "dieses Laufwerk" : "diese Laufwerke")} und warte, bis das fertig ist.";
    }

    private static bool HasTpm(IBitLockerVolume v) => TpmTypes.Any(t => v.Protectors(t).Count > 0);

    private AgentActionResult Prepare(IBitLockerVolume v, string state)
    {
        if (!CanStart(state)) return new(false, StartRefused(v, state));
        if (EncryptIssue(v) is { } issue) return new(false, issue);
        if (BitLockerCollector.Keys(v).FirstOrDefault() is { } existing) return Prepared(existing, false);
        var id = v.AddRecoveryKey();
        if (v.RecoveryKey(id) is { } key && RecoveryKeyDto.IsValid(BitLockerCollector.KeyId(id), key)) return Prepared(new RecoveryKeyDto(BitLockerCollector.KeyId(id), key), true);
        v.DeleteProtector(id);
        return new(false, "Windows hat den neuen Wiederherstellungsschlüssel nicht herausgegeben. Am Laufwerk wurde nichts geändert.");
    }

    private static AgentActionResult Prepared(RecoveryKeyDto key, bool created)
        => new(true, "Wiederherstellungsschlüssel bereit.", JsonSerializer.Serialize(new BitLockerPreparedDto(key, created), JsonSerializerOptions.Web));

    private AgentActionResult Encrypt(IBitLockerVolume v, string state, string keyId, bool full, bool test)
    {
        if (!CanStart(state)) return new(false, StartRefused(v, state));
        if (keyId.Length == 0 || BitLockerCollector.Keys(v).All(k => k.Id != keyId))
            return new(false, "Der gesicherte Wiederherstellungsschlüssel gehört nicht mehr zum Laufwerk. Es wurde nichts geändert.");
        if (EncryptIssue(v) is { } issue) return new(false, issue);

        string? added = null;
        try
        {
            if (v.Kind == 0) { if (!HasTpm(v)) added = v.AddTpm(); }
            else if (!v.AutoUnlockEnabled()) { added = v.AddExternalKey(); v.EnableAutoUnlock(added); }

            if (state == BitLockerStates.Waiting)
            {
                v.Resume();
                return new(true, $"Der Schutz von {v.Drive} ist an.");
            }
            if (state == BitLockerStates.EncryptPaused) v.ResumeConversion();
            else if (test && v.Kind == 0)
            {
                v.EncryptAfterHardwareTest(!full);
                return new(true, $"{v.Drive} wird nach dem nächsten Neustart verschlüsselt, wenn der Hardwaretest gelingt.");
            }
            else v.Encrypt(!full);
            return new(true, $"{v.Drive} wird verschlüsselt.");
        }
        catch when (added is not null)
        {
            try { v.DeleteProtector(added); } catch (Exception) { /* der ursprüngliche Fehler zählt */ }
            throw;
        }
    }

    private static AgentActionResult Cancel(IBitLockerVolume v, string state, string keyId)
    {
        if (state is not (BitLockerStates.Off or BitLockerStates.Waiting)) return new(false, "Das Laufwerk braucht den Schlüssel schon, er bleibt.");
        foreach (var id in v.Protectors(ProtectorType.RecoveryKey).Where(id => BitLockerCollector.KeyId(id) == keyId)) v.DeleteProtector(id);
        return new(true, "Schlüssel zurückgenommen.");
    }

    private static AgentActionResult Suspend(IBitLockerVolume v, string state, string text)
    {
        if (state != BitLockerStates.On) return new(false, $"Der Schutz von {v.Drive} ist nicht an.");
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var restarts) || restarts > 15) return new(false, "Möglich sind 0 bis 15 Neustarts.");
        if (v.Kind != 0 && restarts != 0) return new(false, "Nach einer Zahl von Neustarts setzt Windows nur das Systemlaufwerk fort.");
        v.Suspend(restarts);
        return new(true, $"Der Schutz von {v.Drive} ist angehalten, " + restarts switch { 0 => "bis ihn jemand fortsetzt.", 1 => "bis zum nächsten Neustart.", _ => $"für {restarts} Neustarts." });
    }

    private static AgentActionResult Resume(IBitLockerVolume v, string state)
    {
        if (state != BitLockerStates.Suspended) return new(false, $"Der Schutz von {v.Drive} ist nicht angehalten.");
        v.Resume();
        return new(true, $"Der Schutz von {v.Drive} ist wieder an.");
    }

    private AgentActionResult Decrypt(IBitLockerVolume v, string state, bool clear)
    {
        if (!CanDecrypt(state)) return new(false, state == BitLockerStates.Decrypting ? $"{v.Drive} wird schon entschlüsselt." : $"{v.Drive} ist nicht verschlüsselt.");
        if (DecryptIssue(v) is { } issue) return new(false, issue);
        if (v.Kind == 0 && v.StoresUnlockKeys())
        {
            if (!clear) return new(false, $"Auf {v.Drive} liegen noch Entsperrschlüssel von Laufwerken, die gerade nicht angeschlossen sind. Bestätige zuerst, dass sie gelöscht werden dürfen.");
            v.ClearUnlockKeys();
        }
        if (state == BitLockerStates.DecryptPaused) v.ResumeConversion();
        else v.Decrypt();
        return new(true, $"{v.Drive} wird entschlüsselt.");
    }

    private static string StartRefused(IBitLockerVolume v, string state) => state switch
    {
        BitLockerStates.Encrypting => $"{v.Drive} wird schon verschlüsselt.",
        BitLockerStates.Decrypting or BitLockerStates.DecryptPaused => $"{v.Drive} wird gerade entschlüsselt. Warte, bis das fertig ist.",
        BitLockerStates.Suspended => $"{v.Drive} ist schon verschlüsselt, der Schutz ist nur angehalten.",
        _ => $"{v.Drive} ist schon verschlüsselt.",
    };

    private static string Arg(IReadOnlyDictionary<string, string> args, string key) => args.TryGetValue(key, out var v) ? v ?? "" : "";
}
