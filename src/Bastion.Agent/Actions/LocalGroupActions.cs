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
/// Liest alle lokalen Gruppen (ab 0.76.0, auch Linux und Mac) und gleicht unter Windows ab, wer in „Administratoren“ und „Benutzer“ stehen darf (ab 0.75.0). Alles läuft über Kennungen, denn die Gruppen heißen je nach
/// Sprache anders. Konten löscht der Agent dabei nie, er ändert nur die Mitgliedschaft.
/// </summary>
public sealed class LocalGroupActions(AdminAccountKeeper keeper, ILogger<LocalGroupActions> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        var member = args.GetValueOrDefault("op") == "member";
        if (member && (args.GetValueOrDefault("group") is not { Length: > 0 and <= 300 } || args.GetValueOrDefault("sid") is not { Length: > 0 and <= 300 } && args.GetValueOrDefault("name") is not { Length: > 0 and <= 300 }))
            return new(false, "Gruppe oder Konto fehlt.");
        if (!OperatingSystem.IsWindows())
        {
            if (member)
            {
                try
                {
                    var failed = await Task.Run(() => UnixGroups.Change(args["group"], args.GetValueOrDefault("sid") is { Length: > 5 } user ? user[5..] : args["name"], args.GetValueOrDefault("add") == "1"));
                    return failed is null ? Reply(new(GroupStates.Ok, await Task.Run(UnixGroups.Read))) : new(false, failed);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, ex.Message); }
            }
            if (args.GetValueOrDefault("op") != "read") return Reply(new(GroupStates.Unsupported, Message: "Festlegen lassen sich lokale Gruppen nur unter Windows."));
            try { return Reply(new(GroupStates.Ok, await Task.Run(UnixGroups.Read))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Reply(new(GroupStates.Failed, Message: ex.Message)); }
        }
        GroupOrder? order = null;
        var op = args.GetValueOrDefault("op");
        if (op is "check" or "apply")
        {
            try { order = JsonSerializer.Deserialize<GroupOrder>(args.GetValueOrDefault("order") ?? "", JsonSerializerOptions.Web); }
            catch (JsonException) { }
            if (order?.Wishes is null || order.Wishes.Any(w => w.Group is not (GroupPolicy.Admins or GroupPolicy.Users) || w.Allowed is null)) return new(false, "Ungültige Regel für lokale Gruppen.");
        }
        else if (op != "read" && !member) return new(false, "Unbekannte Aktion.");
        var store = new WindowsGroups();
        await _gate.WaitAsync();
        // Nicht mitten in einem Wechsel des Admin-Kontos, das legt der Agent vielleicht gerade erst an.
        await keeper.Gate.WaitAsync();
        try
        {
            if (!member) return Reply(await Task.Run(() => Run(store, order, op == "apply", keeper.Load()?.Identity)));
            var (error, reply) = await Task.Run(() => ChangeMember(store, args["group"], new(args.GetValueOrDefault("name") ?? "", args.GetValueOrDefault("sid") is { Length: > 0 } sid ? sid : null), args.GetValueOrDefault("add") == "1", keeper.Load()?.Identity));
            return error is null ? Reply(reply!) : new(false, error);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { return Reply(new(GroupStates.Failed, Message: ex.Message)); }
        finally { keeper.Gate.Release(); _gate.Release(); }
    }

    /// <summary>Ein einzelnes Mitglied aufnehmen oder entfernen (ab Agent 0.77.0), in jeder Gruppe und ohne Regel.</summary>
    internal (string? Error, GroupReply? Reply) ChangeMember(IGroupStore store, string sid, GroupEntry entry, bool add, string? managedSid)
    {
        if (store.DomainController) return ("Ein Domänencontroller hat keine lokalen Gruppen.", null);
        if (store.Read().FirstOrDefault(g => g.Sid == sid) is not { } group) return ("Diese Gruppe gibt es auf dem Gerät nicht mehr.", null);
        string target;
        if (add)
        {
            if (store.Resolve(entry) is not { } found) return ($"„{entry.Name}“ gibt es auf dem Gerät nicht.", null);
            if (sid == GroupPolicy.Admins && GroupPolicy.IsEveryone(found.Sid)) return ("In dieser Gruppe steckt jeder. Damit wären alle Benutzer Administrator.", null);
            target = found.Sid;
        }
        else
        {
            // Schon weg: dann ist es ja so, wie es sein soll.
            if (group.Members.FirstOrDefault(m => GroupPolicy.Matches(entry, m)) is not { } old) return (null, new(GroupStates.Ok, store.Read()));
            if (GroupPolicy.Stays(group, old, managedSid) is { } why) return (why, null);
            target = old.Sid;
        }
        if (store.Change(sid, target, add) is { } error) return (error, null);
        logger.LogInformation("Lokale Gruppe {Group}: {Member} {What}", group.Name, entry.Name.Length > 0 ? entry.Name : target, add ? "aufgenommen" : "entfernt");
        return (null, new(GroupStates.Ok, store.Read()));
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

        public IReadOnlyList<LocalGroupDto> Read()
        {
            Dictionary<string, GroupMemberDto> known = [];
            GroupMemberDto Once(System.Security.Principal.SecurityIdentifier sid) => known.TryGetValue(sid.Value, out var m) ? m : known[sid.Value] = Describe(sid);
            // Auf die beiden Gruppen mit Regel kommt es an, dort zählt jeder Fehler.
            var groups = new[] { GroupPolicy.Admins, GroupPolicy.Users }.Select(sid => (Sid: sid, Name: GroupName(sid))).Select(g => new LocalGroupDto(g.Sid, g.Name, Members(g.Name).Select(Once).ToList())).ToList();
            foreach (var (name, comment) in Names())
            {
                if (groups.FindIndex(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at) { groups[at] = groups[at] with { Comment = comment }; continue; }
                // Eine Gruppe, die sich nicht lesen lässt, darf die übrigen nicht verhindern.
                try { if (Sid(name) is { } sid) groups.Add(new(sid, name, Members(name).Select(Once).ToList(), comment)); }
                catch (Win32Exception) { }
            }
            return groups;
        }

        private static List<(string Name, string? Comment)> Names()
        {
            List<(string, string?)> list = [];
            var code = NetLocalGroupEnum(null, 1, out var buffer, -1, out var read, out _, IntPtr.Zero);
            try
            {
                if (code != 0) return list;
                for (var i = 0; i < read; i++)
                    if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 2 * i * IntPtr.Size)) is { Length: > 0 } name)
                        list.Add((name, Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, (2 * i + 1) * IntPtr.Size))?.Trim() is { Length: > 0 } text ? text : null));
                return list;
            }
            finally { if (buffer != IntPtr.Zero) _ = NetApiBufferFree(buffer); }
        }

        /// <summary>Mit dem Namen des Geräts davor, denn eine Domänengruppe kann genauso heißen. Eingebaute Gruppen findet Windows nur ohne ihn.</summary>
        private static string? Sid(string name)
        {
            foreach (var full in new[] { $@"{Environment.MachineName}\{name}", name })
            {
                try { return new System.Security.Principal.NTAccount(full).Translate(typeof(System.Security.Principal.SecurityIdentifier)).Value; }
                catch (Exception ex) when (ex is System.Security.Principal.IdentityNotMappedException or SystemException) { }
            }
            return null;
        }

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
        private static extern int NetLocalGroupEnum(string? server, int level, out IntPtr buffer, int max, out int read, out int total, IntPtr resume);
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

/// <summary>Lokale Gruppen unter Linux und Mac (ab 0.76.0), ab 0.77.0 lassen sich Mitglieder ändern.</summary>
internal static class UnixGroups
{
    public static IReadOnlyList<LocalGroupDto> Read() => OperatingSystem.IsMacOS()
        ? Mac(Platform.HardwareCollector.Run("dscacheutil", "-q", "group") ?? throw new IOException("Die Gruppen lassen sich nicht lesen."), Platform.HardwareCollector.Run("dscacheutil", "-q", "user") ?? "")
        : Linux(File.ReadAllText("/etc/group"), File.ReadAllText("/etc/passwd"));

    /// <returns>null = erledigt, sonst warum nicht.</returns>
    public static string? Change(string id, string user, bool add)
    {
        var mac = OperatingSystem.IsMacOS();
        if (Read().FirstOrDefault(g => g.Sid == id) is not { } group) return "Diese Gruppe gibt es auf dem Gerät nicht mehr.";
        var member = group.Members.Any(m => m.Name == user);
        if (member == add) return null;
        // Nur bekannte Konten: So kommt auch kein Name mit Sonderzeichen in den Befehl.
        if (add && !Users(mac).Contains(user)) return $"„{user}“ gibt es auf dem Gerät nicht.";
        if (!add && mac && group.Name == "admin" && !group.Members.Any(m => m.Name != user && m.Name != "root")) return "Sonst gäbe es auf diesem Mac keinen nutzbaren Administrator mehr.";
        if (!add && !mac && MainGroup(File.ReadAllText("/etc/passwd"), user) == id) return $"Das ist die Hauptgruppe von „{user}“. Daraus lässt sich das Konto nicht entfernen.";
        var (file, args) = mac ? ("/usr/sbin/dseditgroup", new[] { "-o", "edit", add ? "-a" : "-d", user, "-t", "user", group.Name }) : ("gpasswd", [add ? "-a" : "-d", user, group.Name]);
        var (code, output) = LocalUserActions.Run(file, args, null);
        return code == 0 ? null : $"{Path.GetFileName(file)} meldet Fehler {code}: {output.Trim()}";
    }

    private static HashSet<string> Users(bool mac) => mac
        ? [.. Blocks(Platform.HardwareCollector.Run("dscacheutil", "-q", "user") ?? "").Select(b => b.GetValueOrDefault("name") ?? "")]
        : [.. Lines(File.ReadAllText("/etc/passwd")).Select(l => l.Split(':')[0])];
    internal static string? MainGroup(string passwd, string user) => Lines(passwd).Select(l => l.Split(':')).FirstOrDefault(p => p.Length >= 4 && p[0] == user) is { } p ? "gid:" + p[3] : null;

    /// <summary>„name:x:27:anna,bert“. Wer die Gruppe als Hauptgruppe hat, steht nur in der passwd.</summary>
    internal static IReadOnlyList<LocalGroupDto> Linux(string group, string passwd)
    {
        var main = Lines(passwd).Select(l => l.Split(':')).Where(p => p.Length >= 4).ToLookup(p => p[3], p => p[0]);
        return Lines(group).Select(l => l.Split(':')).Where(p => p.Length >= 4 && p[0].Length > 0 && p[2].Length > 0)
            .Select(p => Group(p[0], p[2], main[p[2]].Concat(p[3].Split(',')), null)).ToList();
    }

    /// <summary>Blöcke aus „name: …“, „gid: …“ und „users: a b“, durch Leerzeilen getrennt.</summary>
    internal static IReadOnlyList<LocalGroupDto> Mac(string groups, string users)
    {
        var main = Blocks(users).Where(b => b.ContainsKey("gid") && b.ContainsKey("name")).ToLookup(b => b["gid"], b => b["name"]);
        return Blocks(groups).Where(b => b.ContainsKey("gid") && b.ContainsKey("name")).DistinctBy(b => (b["name"], b["gid"]))
            .Select(b => Group(b["name"], b["gid"], main[b["gid"]].Concat((b.GetValueOrDefault("users") ?? "").Split(' ')), null)).ToList();
    }

    private static LocalGroupDto Group(string name, string gid, IEnumerable<string> members, string? comment)
        => new("gid:" + gid, name, members.Select(m => m.Trim()).Where(m => m.Length > 0).Distinct().Select(m => new GroupMemberDto("user:" + m, m, "user", GroupSources.Local)).ToList(), comment);

    private static IEnumerable<string> Lines(string text) => text.Split('\n').Select(l => l.TrimEnd('\r').Replace("\0", "")).Where(l => l.Length > 0 && l[0] is not ('#' or '+' or '-'));

    private static IEnumerable<Dictionary<string, string>> Blocks(string text)
    {
        Dictionary<string, string> block = [];
        foreach (var line in text.Replace("\0", "").Split('\n').Select(l => l.Trim()).Append(""))
        {
            if (line.Length == 0) { if (block.Count > 0) yield return block; block = []; continue; }
            var at = line.IndexOf(':');
            if (at > 0) block[line[..at]] = line[(at + 1)..].Trim();
        }
    }
}
