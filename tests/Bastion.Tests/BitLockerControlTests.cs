using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Regeln für das Steuern von BitLocker (ab 0.57.0) an nachgebauten Laufwerken.</summary>
public class BitLockerControlTests
{
    private const string Key = "111111-222222-333333-444444-555555-666666-777777-888888";

    private sealed class FakeVolume(string drive, uint kind) : IBitLockerVolume
    {
        public readonly List<string> Calls = [];
        public readonly Dictionary<string, ProtectorType> Protection_ = [];
        public uint On, Status, Test;
        public bool AutoUnlock, Stored, HideKey;
        public string? Fail;
        private int _next;

        public string Drive => drive;
        public string? Label => null;
        public uint Kind => kind;
        public uint Protection() => On;
        public (uint Status, int Percent) Conversion() => (Status, Status == 1 ? 100 : 0);
        public int? Method() => Status == 0 ? 0 : 6;
        public IReadOnlyList<string> Protectors(ProtectorType type) => Protection_.Where(p => type == ProtectorType.Any || p.Value == type).Select(p => p.Key).ToList();
        public string? RecoveryKey(string id) => HideKey ? null : Key;
        public string AddRecoveryKey() => Add(ProtectorType.RecoveryKey);
        public string AddTpm() => Add(ProtectorType.Tpm);
        public string AddExternalKey() => Add(ProtectorType.ExternalKey);
        public void DeleteProtector(string id) { Do("delete"); Protection_.Remove(id); }
        public bool AutoUnlockEnabled() => AutoUnlock;
        public void EnableAutoUnlock(string id) { Do("autounlock"); AutoUnlock = true; }
        public bool StoresUnlockKeys() => Stored;
        public void ClearUnlockKeys() { Do("clear"); Stored = false; }
        public void Encrypt(bool usedSpaceOnly) { Do(usedSpaceOnly ? "encrypt used" : "encrypt full"); Status = 2; }
        public void EncryptAfterHardwareTest(bool usedSpaceOnly) { Do("test"); Test = 2; }
        public void ResumeConversion() => Do("continue");
        public void Decrypt() { Do("decrypt"); Status = 3; On = 0; }
        public void Suspend(int restarts) { Do("suspend " + restarts); On = 0; }
        public void Resume() { Do("resume"); On = 1; }
        public int? RestartsLeft() => 2;
        public uint HardwareTest() => Test;

        public FakeVolume Encrypted(ProtectorType type = ProtectorType.Tpm) { Status = 1; On = 1; Add(ProtectorType.RecoveryKey); Add(type); Calls.Clear(); return this; }
        private string Add(ProtectorType type) { Do("add " + type); var id = $"{{abcdef00-0000-0000-0000-{++_next:000000000000}}}"; Protection_[id] = type; return id; }
        private void Do(string call) { if (Fail == call) throw new BitLockerException(0x80070057); Calls.Add(call); }
    }

    private static BitLockerControl Control(params FakeVolume[] volumes) => new(volumes, false, false, () => null);
    private static AgentActionResult Run(BitLockerControl c, string drive, string op, params (string Key, string Value)[] args)
        => c.Run(args.Append(("drive", drive)).Append(("op", op)).ToDictionary(a => a.Item1, a => a.Item2));
    private static BitLockerPreparedDto Prepare(BitLockerControl c, string drive)
    {
        var r = Run(c, drive, "prepare");
        Assert.True(r.Ok, r.Message);
        return JsonSerializer.Deserialize<BitLockerPreparedDto>(r.Output!, JsonSerializerOptions.Web)!;
    }

    [Fact]
    public void Encrypt_NeedsTheStoredKeyFirst()
    {
        var c = new FakeVolume("C:", 0);
        var control = Control(c);
        Assert.False(Run(control, "C:", "encrypt").Ok);
        Assert.False(Run(control, "C:", "encrypt", ("keyId", "ABC")).Ok);
        Assert.Empty(c.Calls);

        var prepared = Prepare(control, "C:");
        Assert.True(prepared.Created);
        Assert.Equal((Key, "ABCDEF00-0000-0000-0000-000000000001"), (prepared.Key.Key, prepared.Key.Id));
        Assert.Equal(["add RecoveryKey"], c.Calls);
        // Ein zweiter Anlauf legt keinen weiteren Schlüssel an.
        Assert.False(Prepare(control, "C:").Created);

        var r = Run(control, "C:", "encrypt", ("keyId", prepared.Key.Id));
        Assert.True(r.Ok, r.Message);
        Assert.Equal(["add RecoveryKey", "add Tpm", "encrypt used"], c.Calls);
        Assert.False(Run(control, "C:", "prepare").Ok);
        // Ab jetzt lässt sich der Schlüssel nicht mehr zurücknehmen.
        Assert.False(Run(control, "C:", "cancel", ("keyId", prepared.Key.Id)).Ok);
    }

    [Fact]
    public void Encrypt_FailureLeavesTheDriveUntouched()
    {
        var c = new FakeVolume("C:", 0) { Fail = "encrypt used" };
        var control = Control(c);
        var id = Prepare(control, "C:").Key.Id;
        Assert.False(Run(control, "C:", "encrypt", ("keyId", id)).Ok);
        Assert.Equal(ProtectorType.RecoveryKey, Assert.Single(c.Protection_).Value);
        Assert.True(Run(control, "C:", "cancel", ("keyId", id)).Ok);
        Assert.Empty(c.Protection_);

        // Gibt Windows den neuen Schlüssel nicht heraus, bleibt auch keiner stehen.
        var hidden = new FakeVolume("C:", 0) { HideKey = true };
        Assert.False(Run(Control(hidden), "C:", "prepare").Ok);
        Assert.Empty(hidden.Protection_);
    }

    [Fact]
    public void Encrypt_OptionsReachWindows()
    {
        var full = new FakeVolume("C:", 0);
        Run(Control(full), "C:", "encrypt", ("keyId", Prepare(Control(full), "C:").Key.Id), ("full", "1"));
        Assert.Equal("encrypt full", full.Calls[^1]);

        var test = new FakeVolume("C:", 0);
        Run(Control(test), "C:", "encrypt", ("keyId", Prepare(Control(test), "C:").Key.Id), ("test", "1"));
        Assert.Equal("test", test.Calls[^1]);
        Assert.Equal(BitLockerStates.TestPending, Control(test).Status().Drives[0].State);
    }

    [Fact]
    public void DataDrive_NeedsProtectedSystemAndUnlocksItself()
    {
        FakeVolume c = new("C:", 0), d = new("D:", 1);
        var control = Control(c, d);
        Assert.Contains("Zuerst muss C:", Run(control, "D:", "prepare").Message);
        Assert.Contains("Zuerst muss C:", control.Status().Drives[1].EncryptIssue);
        Assert.Empty(d.Calls);

        c.Encrypted();
        var id = Prepare(control, "D:").Key.Id;
        Assert.True(Run(control, "D:", "encrypt", ("keyId", id)).Ok);
        Assert.Equal(["add RecoveryKey", "add ExternalKey", "autounlock", "encrypt used"], d.Calls);
    }

    [Fact]
    public void PreEncryptedDrive_IsOnlyActivated()
    {
        var c = new FakeVolume("C:", 0) { Status = 1 };
        var control = Control(c);
        Assert.Equal(BitLockerStates.Waiting, control.Status().Drives[0].State);
        var id = Prepare(control, "C:").Key.Id;
        // Nur mit Wiederherstellungsschlüssel darf der Schutz nicht angehen, sonst fragt Windows bei jedem Start danach.
        Assert.Equal(BitLockerStates.Waiting, control.Status().Drives[0].State);
        Assert.False(Run(control, "C:", "resume").Ok);
        Assert.True(Run(control, "C:", "encrypt", ("keyId", id)).Ok);
        Assert.Equal(["add RecoveryKey", "add Tpm", "resume"], c.Calls);
    }

    [Fact]
    public void MissingRequirements_AreExplained()
    {
        var server = new BitLockerControl(null, true, false, () => null).Status();
        Assert.Contains("Server-Manager", server.Issue);
        Assert.Equal(BitLockerIssueDto.Feature, server.Reason);
        var client = new BitLockerControl(null, false, false, () => null).Status();
        Assert.DoesNotContain("Server-Manager", client.Issue);
        Assert.Equal(BitLockerIssueDto.Unavailable, client.Reason);
        var c = new FakeVolume("C:", 0);
        Assert.Equal("kein TPM", new BitLockerControl([c], false, false, () => "kein TPM").Status().Drives[0].EncryptIssue);
        Assert.False(Run(Control(new FakeVolume("E:", 2)), "E:", "prepare").Ok);
        Assert.False(Run(Control(new FakeVolume("D:", 1) { On = 2 }), "D:", "decrypt").Ok);
        Assert.Empty(c.Calls);
        // Windows Home versucht es auch. Klappt es nicht, steht dabei, woran es vermutlich liegt.
        Assert.True(Run(new BitLockerControl([c], false, true, () => null), "C:", "prepare").Ok);
        var home = Run(new BitLockerControl([new FakeVolume("C:", 0) { Fail = "add RecoveryKey" }], false, true, () => null), "C:", "prepare");
        Assert.False(home.Ok);
        Assert.Contains("Home", home.Message);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("15", true)]
    [InlineData("16", false)]
    [InlineData("-1", false)]
    [InlineData("", false)]
    public void Suspend_ChecksRestarts(string restarts, bool ok)
    {
        var c = new FakeVolume("C:", 0).Encrypted();
        var control = Control(c);
        Assert.Equal(ok, Run(control, "C:", "suspend", ("restarts", restarts)).Ok);
        Assert.Equal(ok ? ["suspend " + restarts] : [], c.Calls);
        Assert.Equal(ok ? BitLockerStates.Suspended : BitLockerStates.On, control.Status().Drives[0].State);
        Assert.Equal(ok, Run(control, "C:", "resume").Ok);
        Assert.Equal(BitLockerStates.On, control.Status().Drives[0].State);
    }

    [Fact]
    public void Suspend_RestartCountOnlyOnSystemDrive()
    {
        var control = Control(new FakeVolume("D:", 1).Encrypted(ProtectorType.ExternalKey));
        Assert.False(Run(control, "D:", "suspend", ("restarts", "1")).Ok);
        Assert.True(Run(control, "D:", "suspend", ("restarts", "0")).Ok);
    }

    [Fact]
    public void Decrypt_SystemDriveWaitsForDependentDrives()
    {
        FakeVolume c = new FakeVolume("C:", 0) { Stored = true }.Encrypted(), d = new FakeVolume("D:", 1) { AutoUnlock = true }.Encrypted(ProtectorType.ExternalKey);
        var control = Control(c, d);
        Assert.Contains("D:", Run(control, "C:", "decrypt", ("clear", "1")).Message);
        Assert.Empty(c.Calls);
        Assert.True(Run(control, "D:", "decrypt").Ok);

        // D: ist fertig, C: bewahrt aber noch einen übrigen Schlüssel auf: nur mit eigener Bestätigung.
        d.AutoUnlock = false;
        Assert.True(control.Status().Drives[0].StoredUnlockKeys);
        Assert.False(Run(control, "C:", "decrypt").Ok);
        Assert.Empty(c.Calls);
        Assert.True(Run(control, "C:", "decrypt", ("clear", "1")).Ok);
        Assert.Equal(["clear", "decrypt"], c.Calls);
        Assert.False(Run(control, "C:", "decrypt").Ok);
    }

    [Fact]
    public void Status_NeverContainsAKey()
        => Assert.DoesNotContain("111111", JsonSerializer.Serialize(Control(new FakeVolume("C:", 0).Encrypted()).Status()));

    [Fact]
    public void Collector_ReportsState()
    {
        var v = BitLockerCollector.Read(new FakeVolume("C:", 0).Encrypted());
        Assert.Equal((BitLockerStates.On, true, 1), (v.State, v.Protected, v.Keys.Count));
        var locked = BitLockerCollector.Read(new FakeVolume("D:", 1) { On = 2, Status = 1 });
        Assert.Equal((BitLockerStates.Locked, null), (locked.State, locked.Protected));
    }

    // ---- Server ----
    private const string Id = "ABCDEF00-0000-0000-0000-000000000001";
    private static readonly RecoveryKeyDto Recovery = new(Id, Key);

    /// <summary>Spielt den Ablauf auf dem Server durch und schreibt mit, was in welcher Reihenfolge passiert.</summary>
    private static async Task<(BitLockerControlOutcome Outcome, string Steps)> Start(bool created = true, bool confirmed = true, bool storeFails = false, bool encrypt = true, bool cancel = true, string? output = null)
    {
        var steps = new List<string>();
        var outcome = await Bastion.Server.Agents.BitLockerControl.EncryptAsync((op, args) =>
        {
            steps.Add(op);
            return Task.FromResult(op switch
            {
                "prepare" => new AgentActionResult(true, "", output ?? JsonSerializer.Serialize(new BitLockerPreparedDto(Recovery, created), JsonSerializerOptions.Web)),
                "encrypt" => new AgentActionResult(encrypt && args.Contains(("keyId", Id)), "start"),
                _ => new AgentActionResult(cancel, ""),
            });
        }, key =>
        {
            steps.Add("store");
            Assert.Equal(Recovery, key);
            return storeFails ? throw new InvalidOperationException("Datenbank weg") : Task.FromResult((true, confirmed));
        }, _ => { steps.Add("forget"); return Task.CompletedTask; }, false, false, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        return (new(outcome.Result.Ok, outcome.Result.Message, outcome.Result.Output), string.Join(" ", steps));
    }

    private sealed record BitLockerControlOutcome(bool Ok, string Message, string? Output);

    [Fact]
    public async Task Server_EncryptsOnlyAfterTheKeyIsConfirmed()
    {
        var (ok, steps) = await Start();
        Assert.Equal((true, null, "prepare store encrypt"), (ok.Ok, ok.Output, steps));

        Assert.Equal("prepare store cancel forget", (await Start(confirmed: false)).Steps);
        // Unklar, ob gespeichert wurde: Dann wird auch nichts gelöscht.
        var (failed, failedSteps) = await Start(storeFails: true);
        Assert.Equal((false, "prepare store cancel"), (failed.Ok, failedSteps));
        Assert.Contains("nichts verschlüsselt", failed.Message);

        var (broken, brokenSteps) = await Start(output: "{}");
        Assert.Equal((false, "prepare"), (broken.Ok, brokenSteps));
    }

    [Fact]
    public async Task Server_KeepsTheKeyWhenTheDriveMightNeedIt()
    {
        Assert.Equal("prepare store encrypt cancel forget", (await Start(encrypt: false)).Steps);
        // Das Gerät gibt ihn nicht zurück, etwa weil die Verschlüsselung trotz Zeitüberschreitung läuft.
        Assert.Equal("prepare store encrypt cancel", (await Start(encrypt: false, cancel: false)).Steps);
        // Ein Schlüssel, den es schon vorher gab, bleibt immer.
        Assert.Equal("prepare store encrypt", (await Start(encrypt: false, created: false)).Steps);
    }

    [Theory]
    [InlineData(false, BitLockerStates.Suspended, "Angehalten")]
    [InlineData(false, BitLockerStates.Encrypting, "Wird verschlüsselt")]
    [InlineData(false, BitLockerStates.DecryptPaused, "Wird entschlüsselt")]
    [InlineData(true, BitLockerStates.On, "Geschützt")]
    [InlineData(true, null, "Geschützt")]
    [InlineData(null, BitLockerStates.Locked, "Unbekannt")]
    public void Infrastructure_NamesTheState(bool? on, string? state, string expected)
        => Assert.Equal(expected, Bastion.Server.Infrastructure.InfraDevices.Protection(on, state));
}
