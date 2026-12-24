using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Zugriff auf die lokalen Gruppen, getrennt von der Entscheidung, damit sich der Ablauf ohne Windows prüfen lässt.</summary>
internal interface IGroupStore
{
    bool DomainController { get; }
    IReadOnlyList<LocalGroupDto> Read();
    GroupMemberDto? Resolve(GroupEntry entry);
    /// <returns>null = erledigt, sonst warum nicht.</returns>
    string? Change(string group, string sid, bool add);
}

/// <summary>
/// Gleicht ab, wer in „Administratoren“ und „Benutzer“ stehen darf (ab 0.75.0). Alles läuft über Kennungen, denn die Gruppen heißen je nach
/// Sprache anders. Konten löscht der Agent dabei nie, er ändert nur die Mitgliedschaft.
/// </summary>
public sealed class LocalGroupActions(AdminAccountKeeper keeper, ILogger<LocalGroupActions> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!OperatingSystem.IsWindows()) return Reply(new(GroupStates.Unsupported, Message: "Lokale Gruppen verwaltet Bastion bisher nur unter Windows."));
        GroupOrder? order = null;
        var op = args.GetValueOrDefault("op");
        if (op is "check" or "apply")
        {
            try { order = JsonSerializer.Deserialize<GroupOrder>(args.GetValueOrDefault("order") ?? "", JsonSerializerOptions.Web); }
            catch (JsonException) { }
            if (order?.Wishes is null || order.Wishes.Any(w => w.Group is not (GroupPolicy.Admins or GroupPolicy.Users) || w.Allowed is null)) return new(false, "Ungültige Regel für lokale Gruppen.");
        }
        else if (op != "read") return new(false, "Unbekannte Aktion.");
        var store = new WindowsGroups();
        await _gate.WaitAsync();
        // Nicht mitten in einem Wechsel des Admin-Kontos, das legt der Agent vielleicht gerade erst an.
        await keeper.Gate.WaitAsync();
        try { return Reply(await Task.Run(() => Run(store, order, op == "apply", keeper.Load()?.Identity))); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { return Reply(new(GroupStates.Failed, Message: ex.Message)); }
        finally { keeper.Gate.Release(); _gate.Release(); }
    }

    internal GroupReply Run(IGroupStore store, GroupOrder? order, bool apply, string? managedSid)
    {
        if (store.DomainController) return new(GroupStates.DomainController);
        var groups = store.Read();
        if (order is null) return new(GroupStates.Ok, groups);
        List<GroupStep> done = [];
        IReadOnlyList<GroupStep> Plan(bool joins) => order.Wishes.SelectMany(w => groups.FirstOrDefault(g => g.Sid == w.Group) is { } g ? GroupPolicy.Plan(g, w.Allowed, order.Managed, managedSid, store.Resolve, joins) : []).ToList();
        if (apply)
        {
            // Erst aufnehmen, dann mit dem wirklichen Stand neu entscheiden: Schlägt das Aufnehmen fehl, darf der letzte Administrator nicht gehen.
            foreach (var (verdict, add) in new[] { (GroupVerdicts.Missing, true), (GroupVerdicts.Extra, false) })
            {
                foreach (var step in Plan(add).Where(s => s.Verdict == verdict))
                {
                    if (store.DomainController) return new(GroupStates.DomainController, groups, done);
                    var error = store.Change(step.Group, step.Sid, add);
                    done.Add(step with { Done = error is null, Error = error });
                    if (error is null) logger.LogInformation("Lokale Gruppe {Group}: {Member} {What}", step.Group, step.Name, add ? "aufgenommen" : "entfernt");
                    else logger.LogWarning("Lokale Gruppe {Group}: {Member} nicht {What}: {Error}", step.Group, step.Name, add ? "aufgenommen" : "entfernt", error);
                }
                groups = store.Read();
            }
        }
        // Was geändert wurde oder nicht ging, dazu der Stand danach.
        return new(GroupStates.Ok, groups, [.. done, .. Plan(!apply).Where(s => !done.Any(d => d.Error is not null && d.Group == s.Group && d.Sid == s.Sid))]);
    }

    private static AgentActionResult Reply(GroupReply reply) => new(true, "", JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));

    /// <summary>Über netapi32 statt PowerShell: Get-LocalGroupMember bricht ab, sobald ein Mitglied nicht mehr auflösbar ist.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class WindowsGroups : IGroupStore
    {
        public bool DomainController => LocalUserActions.IsDomainController();

        public IReadOnlyList<LocalGroupDto> Read() => new[] { GroupPolicy.Admins, GroupPolicy.Users }.Select(sid =>
        {
            var name = GroupName(sid);
            return new LocalGroupDto(sid, name, Members(name).Select(Describe).ToList());
        }).ToList();

        public GroupMemberDto? Resolve(GroupEntry entry)
        {
            if (entry.Sid is { Length: > 0 } text)
            {
                System.Security.Principal.SecurityIdentifier sid;
                try { sid = new(text); }
                catch (ArgumentException) { return null; }
                // Ein Entra-Konto, das sich hier noch nie angemeldet hat, kennt Windows nicht mit Namen. Aufnehmen lässt es sich trotzdem, wenn das Gerät in Entra ist.
                return Describe(sid) is { Name: not null } known ? known : IsEntra(text) && EntraJoined ? new(text, entry.Name, "user", GroupSources.Entra) : null;
            }
            var name = entry.IsLocal ? $@"{Environment.MachineName}\{entry.Short}" : entry.Name;
            try { return Describe((System.Security.Principal.SecurityIdentifier)new System.Security.Principal.NTAccount(name).Translate(typeof(System.Security.Principal.SecurityIdentifier))) is { Name: not null } found && (!entry.IsLocal || found.Source == GroupSources.Local) ? found : null; }
            catch (Exception ex) when (ex is System.Security.Principal.IdentityNotMappedException or SystemException) { return null; }
        }

        public string? Change(string group, string sid, bool add)
        {
            var bytes = Bytes(new(sid));
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var entry = pin.AddrOfPinnedObject();
                var name = GroupName(group);
                var code = add ? NetLocalGroupAddMembers(null, name, 0, ref entry, 1) : NetLocalGroupDelMembers(null, name, 0, ref entry, 1);
                // Schon Mitglied bzw. schon weg: Dann ist es ja so, wie es sein soll.
                return code is 0 || code == (add ? 1378 : 1377) ? null : new Win32Exception(code).Message;
            }
            finally { pin.Free(); }
        }

        private static bool IsEntra(string sid) => sid.StartsWith("S-1-12-1-", StringComparison.Ordinal);
        private bool? _joined;
        private bool EntraJoined => _joined ??= Members(GroupName(GroupPolicy.Admins)).Any(s => IsEntra(s.Value));

        private static string GroupName(string sid)
        {
            var full = new System.Security.Principal.SecurityIdentifier(sid).Translate(typeof(System.Security.Principal.NTAccount)).Value;
            return full[(full.IndexOf('\\') + 1)..];
        }

        private static List<System.Security.Principal.SecurityIdentifier> Members(string group)
        {
            var code = NetLocalGroupGetMembers(null, group, 0, out var buffer, -1, out var read, out _, IntPtr.Zero);
            try
            {
                if (code != 0) throw new Win32Exception(code);
                return Enumerable.Range(0, read).Select(i => new System.Security.Principal.SecurityIdentifier(Marshal.ReadIntPtr(buffer, i * IntPtr.Size))).ToList();
            }
            finally { if (buffer != IntPtr.Zero) _ = NetApiBufferFree(buffer); }
        }

        private static GroupMemberDto Describe(System.Security.Principal.SecurityIdentifier sid)
        {
            char[] name = new char[256], domain = new char[256];
            int names = name.Length, domains = domain.Length;
            string? full = null, account = null;
            var use = 0;
            if (LookupAccountSid(null, Bytes(sid), name, ref names, domain, ref domains, out use))
            {
                account = new string(name, 0, names);
                full = domains > 0 ? $@"{new string(domain, 0, domains)}\{account}" : account;
            }
            // 6 = gelöschtes Konto, 7 = ungültig, 8 = unbekannt.
            if (use is 6 or 7 or 8 || string.IsNullOrEmpty(account)) full = null;
            var local = full?.StartsWith(Environment.MachineName + @"\", StringComparison.OrdinalIgnoreCase) == true;
            var source = IsEntra(sid.Value) ? GroupSources.Entra : full is null ? GroupSources.Unknown : !sid.Value.StartsWith("S-1-5-21-", StringComparison.Ordinal) ? GroupSources.System : local ? GroupSources.Local : GroupSources.Domain;
            // 1 = Benutzer, 9 = Computer.
            var kind = use is 1 or 9 ? "user" : full is null ? "unknown" : "group";
            return new(sid.Value, full, kind, source, source != GroupSources.Local || kind != "user" || Enabled(account!));
        }

        private static bool Enabled(string account)
        {
            if (NetUserGetInfo(null, account, 23, out var buffer) != 0) return true;
            // USER_INFO_23: drei Zeiger, dann die Merkmale.
            try { return (Marshal.ReadInt32(buffer, 3 * IntPtr.Size) & 2) == 0; }
            finally { _ = NetApiBufferFree(buffer); }
        }

        private static byte[] Bytes(System.Security.Principal.SecurityIdentifier sid) { var b = new byte[sid.BinaryLength]; sid.GetBinaryForm(b, 0); return b; }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetLocalGroupGetMembers(string? server, string group, int level, out IntPtr buffer, int max, out int read, out int total, IntPtr resume);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetLocalGroupAddMembers(string? server, string group, int level, ref IntPtr entry, int count);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetLocalGroupDelMembers(string? server, string group, int level, ref IntPtr entry, int count);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr buffer);
        [DllImport("netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupAccountSid(string? system, byte[] sid, [Out] char[] name, ref int names, [Out] char[] domain, ref int domains, out int use);
    }
}
