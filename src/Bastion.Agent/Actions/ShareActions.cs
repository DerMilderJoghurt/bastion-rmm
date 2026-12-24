using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Freigaben anlegen, ändern und entfernen (ab 0.79.0). Unter Windows steht die Freigabe selbst auf „Jeder: Vollzugriff“, und die eigentlichen Rechte
/// stehen am Ordner (NTFS). Vorher sichert der Agent die bisherigen Rechte. Unter Linux ändert er nur Freigaben von Samba, die Rechte stehen dort in der smb.conf.
/// Der Ordner und die Dateien darin bleiben beim Entfernen einer Freigabe immer liegen.
/// </summary>
public static class ShareActions
{
    private const string Kind = "shares";
    /// <summary>Rights = Rechte eines Ordners, sonst eine gelöschte Freigabe.</summary>
    internal sealed record Saved(string What, string? Name, string Path, string? Description, string? FolderSddl, string? ShareSddl, string? Section = null);

    public static AgentActionResult Run(string op, string data, string by)
    {
        var platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        switch (op)
        {
            case "inspect":
                var ask = JsonSerializer.Deserialize<ShareDetailAsk>(data, JsonSerializerOptions.Web) ?? new(null, null);
                return Reply(OperatingSystem.IsWindows() ? WindowsShareEditor.Inspect(ask.Name, ask.Path) : OperatingSystem.IsMacOS() ? MacShareEditor.Inspect(ask.Name, ask.Path) : SambaEditor.Inspect(ask.Name, ask.Path));
            case "backups":
                return Reply(Backups.List<Saved>(Kind).Select(b => new ShareBackupDto(b.Id, b.Data.What, b.Data.Name, b.Data.Path, b.Utc, b.By)).ToList());
            case "save":
                var order = JsonSerializer.Deserialize<ShareOrder>(data, JsonSerializerOptions.Web);
                if (order is null) return new(false, "Unvollständiger Auftrag.");
                if (Error(platform, order) is { } wrong) return new(false, wrong);
                if (Folder(order) is { } problem) return new(false, problem);
                if (OperatingSystem.IsWindows()) return WindowsShareEditor.Save(order, saved => Backups.Save(Kind, by, saved));
                return OperatingSystem.IsMacOS() ? MacShareEditor.Save(order) : SambaEditor.Save(order, saved => Backups.Save(Kind, by, saved));
            case "delete":
                var gone = JsonSerializer.Deserialize<ShareDetailAsk>(data, JsonSerializerOptions.Web);
                if (gone?.Name is not { Length: > 0 } name) return new(false, "Der Name fehlt.");
                if (ShareRules.BuiltIn(platform, name)) return new(false, $"„{name}“ legt das System selbst an, sie lässt sich nicht entfernen.");
                if (OperatingSystem.IsWindows()) return WindowsShareEditor.Delete(name, gone.Path, saved => Backups.Save(Kind, by, saved));
                return OperatingSystem.IsMacOS() ? MacShareEditor.Delete(name) : SambaEditor.Delete(name, gone.Path, saved => Backups.Save(Kind, by, saved));
            case "restore":
                var id = JsonSerializer.Deserialize<Dictionary<string, string>>(data)?.GetValueOrDefault("id") ?? "";
                if (Backups.Find<Saved>(Kind, id) is not { } backup) return new(false, "Diese Sicherung gibt es nicht mehr.");
                var result = OperatingSystem.IsWindows() ? WindowsShareEditor.Restore(backup.Data, saved => Backups.Save(Kind, by, saved)) : SambaEditor.Restore(backup.Data);
                if (result.Ok) Backups.Remove(Kind, id);
                return result;
            default:
                return new(false, "Unbekannte Aktion.");
        }
    }

    internal sealed record ShareDetailAsk(string? Name, string? Path);
    private static AgentActionResult Reply<T>(T value) => new(true, "", JsonSerializer.Serialize(value, CleanTextConverter.Web));

    internal static string? Error(string platform, ShareOrder o)
    {
        if (o.Old is { } old && ShareRules.BuiltIn(platform, old)) return $"„{old}“ legt das System selbst an, sie lässt sich nicht ändern.";
        if (ShareRules.NameError(platform, o.Name) is { } bad) return bad;
        if ((o.Description ?? "").Length > ShareRules.MaxDescription || (o.Description ?? "").Any(char.IsControl)) return "Die Beschreibung ist zu lang oder enthält Steuerzeichen.";
        if (o.Path is not { Length: > 0 and < 1000 } || o.Path.Any(char.IsControl) || !Path.IsPathFullyQualified(o.Path) || o.Path.StartsWith(@"\\", StringComparison.Ordinal) || o.Path.StartsWith("//", StringComparison.Ordinal)) return "Bitte einen Ordner auf dem Gerät selbst angeben.";
        if (o.Rights is { Count: > ShareRules.MaxRights }) return $"Mehr als {ShareRules.MaxRights} Einträge gehen nicht.";
        if (o.Rights?.Any(r => r.Rights is not ("read" or "change" or "full" or "special") || r.Id is not { Length: > 0 and < 300 } && r.Name is not { Length: > 0 and < 300 } || (r.Id + r.Name).Any(char.IsControl)) == true) return "Ein Eintrag bei den Rechten ist unvollständig.";
        return null;
    }

    private static string? Folder(ShareOrder o)
    {
        if (Directory.Exists(o.Path)) return null;
        if (File.Exists(o.Path)) return "Das ist eine Datei, kein Ordner.";
        if (!o.Create) return "Diesen Ordner gibt es auf dem Gerät nicht.";
        try { Directory.CreateDirectory(o.Path); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Der Ordner ließ sich nicht anlegen: {ex.Message}"; }
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsShareEditor
{
    private const string System = "S-1-5-18", Admins = "S-1-5-32-544", Everyone = "S-1-1-0";
    /// <summary>Jeder, Authentifizierte Benutzer, Benutzer, Interaktiv, Netzwerk, Domänen-Benutzer.</summary>
    internal static bool IsBroad(string sid) => sid is Everyone or "S-1-5-11" or "S-1-5-32-545" or "S-1-5-4" or "S-1-5-2" or "S-1-5-32-546" || sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && (sid.EndsWith("-513", StringComparison.Ordinal) || sid.EndsWith("-515", StringComparison.Ordinal));

    public static ShareDetailDto Inspect(string? name, string? path)
    {
        Info? info = null;
        if (!string.IsNullOrEmpty(name))
        {
            info = Read(name) ?? throw new InvalidOperationException($"Die Freigabe „{name}“ gibt es nicht mehr.");
            path ??= info.Path;
        }
        var locked = name is null ? null : ShareRules.BuiltIn("windows", name) || info!.Special ? "Diese Freigabe legt Windows selbst an. Sie lässt sich nicht ändern." : info.Type != 0 ? "Das ist kein freigegebener Ordner." : null;
        var folder = string.IsNullOrEmpty(path) ? null : new DirectoryInfo(path);
        var exists = folder?.Exists == true;
        var (risk, mayRights) = string.IsNullOrEmpty(path) ? (null, true) : ShareRules.Check("windows", path, Path.GetPathRoot(Environment.SystemDirectory));
        var rights = new List<RightDto>();
        var inherit = true;
        string? noRights = mayRights ? null : "Bei diesem Ordner ändert Bastion keine Rechte, das könnte Windows beschädigen.";
        if (exists)
        {
            try
            {
                var security = folder!.GetAccessControl(AccessControlSections.Access);
                inherit = !security.AreAccessRulesProtected;
                rights = Rights(security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or NotSupportedException) { noRights = $"Die Rechte des Ordners lassen sich nicht lesen: {ex.Message}"; }
            if (noRights is null && new DriveInfo(Path.GetPathRoot(folder!.FullName)!) is { IsReady: true, DriveFormat: not ("NTFS" or "ReFS") and var format }) noRights = $"Das Laufwerk ist mit {format} formatiert, dort gibt es keine Rechte für einzelne Benutzer.";
        }
        var share = info?.Sddl is { } sddl ? ShareRights(sddl) : null;
        return new(info?.Name ?? name, path, info?.Remark, info?.Name.EndsWith('$') ?? false, exists, locked, risk, noRights, share,
            share is null ? info is null : share.Any(r => r is { Id: Everyone, Rights: "full", Deny: false }) && !share.Any(r => r.Deny), inherit, rights, Accounts());
    }

    private static List<RightDto> Rights(IEnumerable<FileSystemAccessRule> rules)
        => rules.Where(r => r.IdentityReference is SecurityIdentifier).GroupBy(r => (Sid: r.IdentityReference.Value, r.IsInherited, Deny: r.AccessControlType == AccessControlType.Deny))
            .Select(g =>
            {
                var (text, group) = Name(new(g.Key.Sid));
                return new RightDto(g.Key.Sid, text, group ? "group" : "user", g.Key.Deny ? "special" : Level(g.ToList()), g.Key.IsInherited, IsBroad(g.Key.Sid), g.Key.Sid is System or Admins, g.Key.Deny);
            }).ToList();

    /// <summary>read, change oder full nur, wenn es für den Ordner und alles darunter gilt. Alles andere bleibt „special“.</summary>
    internal static string Level(IReadOnlyList<FileSystemAccessRule> rules)
    {
        // Windows trennt eine Regel mit allgemeinen Rechten gern in zwei: eine für den Ordner, eine für alles darunter.
        const InheritanceFlags All = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var here = rules.Where(r => (r.PropagationFlags & PropagationFlags.InheritOnly) == 0).Aggregate((FileSystemRights)0, (a, r) => a | Plain(r.FileSystemRights));
        var below = rules.Where(r => r.InheritanceFlags == All && (r.PropagationFlags & PropagationFlags.NoPropagateInherit) == 0).Aggregate((FileSystemRights)0, (a, r) => a | Plain(r.FileSystemRights));
        if (here != below) return "special";
        return (here & ~FileSystemRights.Synchronize) switch
        {
            FileSystemRights.FullControl & ~FileSystemRights.Synchronize => "full",
            FileSystemRights.Modify => "change",
            FileSystemRights.ReadAndExecute or FileSystemRights.Read => "read",
            _ => "special",
        };
    }

    /// <summary>GENERIC_ALL und Verwandte stehen in alten Regeln noch unübersetzt.</summary>
    private static FileSystemRights Plain(FileSystemRights r)
    {
        var bits = unchecked((uint)(int)r);
        if ((bits & 0x10000000) != 0) return FileSystemRights.FullControl;
        var result = (FileSystemRights)(int)(bits & 0x0FFFFFFF);
        if ((bits & 0x80000000) != 0) result |= FileSystemRights.Read;
        if ((bits & 0x40000000) != 0) result |= FileSystemRights.Write;
        if ((bits & 0x20000000) != 0) result |= FileSystemRights.ExecuteFile;
        return result | FileSystemRights.Synchronize;
    }

    private static List<RightDto> ShareRights(string sddl)
        => new RawSecurityDescriptor(sddl).DiscretionaryAcl is { } acl ? acl.OfType<CommonAce>().Select(a =>
        {
            var (text, group) = Name(a.SecurityIdentifier);
            var rights = (a.AccessMask & 0x1F01FF) == 0x1F01FF || (a.AccessMask & 0x10000000) != 0 ? "full" : (a.AccessMask & 0x1301BF) == 0x1301BF ? "change" : (a.AccessMask & 0x1200A9) == 0x1200A9 ? "read" : "special";
            return new RightDto(a.SecurityIdentifier.Value, text, group ? "group" : "user", rights, Everyone: IsBroad(a.SecurityIdentifier.Value), Deny: a.AceQualifier == AceQualifier.AccessDenied);
        }).ToList() : [];

    private static (string Name, bool Group) Name(SecurityIdentifier sid)
    {
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        uint nameLength = 256, domainLength = 256;
        char[] name = new char[nameLength], domain = new char[domainLength];
        if (!LookupAccountSid(null, bytes, name, ref nameLength, domain, ref domainLength, out var use)) return (sid.Value, false);
        var (n, d) = (new string(name, 0, (int)nameLength), new string(domain, 0, (int)domainLength));
        // Vordefinierte Konten heißen einfach „Jeder“ oder „Benutzer“, nicht „VORDEFINIERT\Benutzer“.
        return (d.Length == 0 || sid.Value.StartsWith("S-1-5-32-", StringComparison.Ordinal) || !sid.Value.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.Value.StartsWith("S-1-12-1-", StringComparison.Ordinal) ? n : $@"{d}\{n}", use is 2 or 4 or 5);
    }

    private static List<RightDto> Accounts()
    {
        var list = new List<RightDto>();
        void Add(string sid) { var (name, group) = Name(new(sid)); if (name != sid) list.Add(new(sid, name, group ? "group" : "user", "read", Everyone: IsBroad(sid), Fixed: sid is System or Admins)); }
        foreach (var sid in new[] { Everyone, "S-1-5-11" }) Add(sid);
        try
        {
            using var searcher = new global::System.Management.ManagementObjectSearcher(@"\\.\root\CIMV2", "SELECT SID FROM Win32_Account WHERE LocalAccount = TRUE AND (SIDType = 1 OR SIDType = 4)");
            using var found = searcher.Get();
            foreach (var o in found) using (o) if (o.Text("SID") is { } sid && sid.StartsWith("S-1-5-", StringComparison.Ordinal) && list.Count < 500 && list.All(l => l.Id != sid) && sid is not (System or Admins)) Add(sid);
        }
        catch (Exception ex) when (ex is global::System.Management.ManagementException or COMException) { }
        return [.. list.OrderBy(a => a.Everyone ? 0 : 1).ThenBy(a => a.Kind).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static SecurityIdentifier Sid(RightDto right)
    {
        if (right.Id is { Length: > 0 } id)
            try { return new(id); } catch (ArgumentException) { throw new InvalidOperationException($"„{right.Name}“ hat eine ungültige Kennung."); }
        var name = right.Name.StartsWith(@".\", StringComparison.Ordinal) ? $@"{Environment.MachineName}\{right.Name[2..]}" : right.Name;
        try { return (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier)); }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { throw new InvalidOperationException($"„{right.Name}“ kennt das Gerät nicht. Bei einem Konto der Domäne muss sie erreichbar sein."); }
    }

    public static AgentActionResult Save(ShareOrder o, Action<ShareActions.Saved> backup)
    {
        var name = o.Hidden && !o.Name.EndsWith('$') ? o.Name + "$" : !o.Hidden ? o.Name.TrimEnd('$') : o.Name;
        if (ShareRules.NameError("windows", name) is { } bad) return new(false, bad);
        var old = o.Old is null ? null : Read(o.Old);
        if (o.Old is not null && old is null) return new(false, $"Die Freigabe „{o.Old}“ gibt es nicht mehr.");
        if (old is { Special: true } or { Type: not 0 }) return new(false, "Diese Freigabe legt Windows selbst an. Sie lässt sich nicht ändern.");
        if (old is not null && !Same(old.Path, o.Path)) return new(false, $"Die Freigabe zeigt inzwischen auf „{old.Path}“. Bitte neu ansehen.");
        if (!string.Equals(o.Old, name, StringComparison.OrdinalIgnoreCase) && Read(name) is not null) return new(false, $"Eine Freigabe mit dem Namen „{name}“ gibt es schon.");

        // Erst die Rechte: Eine neue Freigabe soll nie auch nur kurz mit zu weiten Rechten offen stehen.
        var changed = o.Rights is not null && SetRights(o, backup);
        var everyone = o.Open ? "D:(A;;FA;;;WD)" : old?.Sddl;
        if (old is null || !old.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            Add(name, o.Path, o.Description, everyone);
            // Windows kann eine Freigabe nicht umbenennen: neue anlegen, dann die alte entfernen.
            if (old is not null && NetShareDel(null, old.Name, 0) is not 0 and var code) return new(false, $"Die neue Freigabe „{name}“ ist da, die alte „{old.Name}“ ließ sich aber nicht entfernen: {new Win32Exception(code).Message}");
        }
        else
        {
            if (!old.Name.Equals(name, StringComparison.Ordinal) || (old.Remark ?? "") != (o.Description ?? "")) SetRemark(name, o.Description ?? "");
            if (o.Open && old.Sddl is not null) SetSecurity(name, everyone!);
        }
        return new(true, $"Freigabe „{name}“ {(old is null ? "angelegt" : "geändert")}{(changed ? ", die Rechte am Ordner sind gesetzt" : "")}.");
    }

    private static bool Same(string? a, string? b) => string.Equals(a?.Replace('/', '\\').TrimEnd('\\'), b?.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <returns>false = die Rechte waren schon so.</returns>
    private static bool SetRights(ShareOrder o, Action<ShareActions.Saved> backup)
    {
        if (!ShareRules.Check("windows", o.Path, Path.GetPathRoot(Environment.SystemDirectory)).Rights) throw new InvalidOperationException("Bei diesem Ordner ändert Bastion keine Rechte, das könnte Windows beschädigen.");
        var folder = new DirectoryInfo(o.Path);
        var security = folder.GetAccessControl(AccessControlSections.Access);
        var before = security.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        // Erst alle Namen auflösen, dann ändern: Ein unbekanntes Konto soll nichts Halbes hinterlassen.
        var wanted = o.Rights!.Where(r => !r.Inherited).Select(r => (Sid: Sid(r), r.Rights)).Where(r => r.Sid.Value is not (System or Admins)).DistinctBy(r => r.Sid.Value).ToList();
        var explicitRules = security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        security.SetAccessRuleProtection(!o.Inherit, preserveInheritance: false);
        foreach (var rule in explicitRules)
        {
            var keep = wanted.Any(w => w.Rights == "special" && w.Sid == rule.IdentityReference) || o.Inherit && rule.IdentityReference.Value is System or Admins;
            if (!keep) security.RemoveAccessRuleSpecific(rule);
        }
        void Allow(SecurityIdentifier sid, FileSystemRights rights) => security.AddAccessRule(new(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        // Ohne diese beiden kommt niemand mehr an den Ordner, auch die Datensicherung nicht.
        foreach (var sid in new[] { System, Admins }) Allow(new(sid), FileSystemRights.FullControl);
        foreach (var (sid, rights) in wanted.Where(w => w.Rights != "special"))
            Allow(sid, rights switch { "full" => FileSystemRights.FullControl, "change" => FileSystemRights.Modify, _ => FileSystemRights.ReadAndExecute });
        if (security.GetSecurityDescriptorSddlForm(AccessControlSections.Access) == before) return false;
        backup(new("rights", o.Name, folder.FullName, null, before, null));
        folder.SetAccessControl(security);
        return true;
    }

    public static AgentActionResult Delete(string name, string? path, Action<ShareActions.Saved> backup)
    {
        if (Read(name) is not { } info) return new(true, $"Die Freigabe „{name}“ war schon weg.");
        if (info.Special || info.Type != 0) return new(false, "Diese Freigabe legt Windows selbst an. Sie lässt sich nicht entfernen.");
        if (path is { Length: > 0 } && !Same(info.Path, path)) return new(false, $"Die Freigabe zeigt inzwischen auf „{info.Path}“. Bitte neu ansehen.");
        backup(new("share", info.Name, info.Path ?? "", info.Remark, null, info.Sddl));
        Check(NetShareDel(null, info.Name, 0));
        return new(true, $"Freigabe „{info.Name}“ entfernt. Der Ordner „{info.Path}“ und alle Dateien darin sind noch da.");
    }

    public static AgentActionResult Restore(ShareActions.Saved s, Action<ShareActions.Saved> backup)
    {
        if (!Directory.Exists(s.Path)) return new(false, $"Den Ordner „{s.Path}“ gibt es nicht mehr.");
        if (s.What == "share")
        {
            if (Read(s.Name!) is not null) return new(false, $"Eine Freigabe mit dem Namen „{s.Name}“ gibt es inzwischen wieder.");
            Add(s.Name!, s.Path, s.Description, s.ShareSddl);
            return new(true, $"Freigabe „{s.Name}“ ist wieder da.");
        }
        var folder = new DirectoryInfo(s.Path);
        var security = folder.GetAccessControl(AccessControlSections.Access);
        backup(new("rights", s.Name, folder.FullName, null, security.GetSecurityDescriptorSddlForm(AccessControlSections.Access), null));
        var old = new DirectorySecurity();
        old.SetSecurityDescriptorSddlForm(s.FolderSddl!, AccessControlSections.Access);
        folder.SetAccessControl(old);
        return new(true, $"Die Rechte von „{s.Path}“ sind wieder wie vorher.");
    }

    // ---- Serverdienst ----
    private sealed record Info(string Name, string? Path, string? Remark, uint Type, bool Special, string? Sddl);

    private static Info? Read(string name)
    {
        var code = NetShareGetInfo(null, name, 502, out var buffer);
        // 2310 = gibt es nicht
        if (code == 2310) return null;
        if (code == 2114) throw new InvalidOperationException("Der Dienst „Server“ läuft nicht. Ohne ihn gibt es keine Freigaben.");
        Check(code);
        try
        {
            var i = Marshal.PtrToStructure<Share502>(buffer);
            string? sddl = null;
            if (i.Security != IntPtr.Zero)
            {
                var bytes = new byte[GetSecurityDescriptorLength(i.Security)];
                Marshal.Copy(i.Security, bytes, 0, bytes.Length);
                sddl = new RawSecurityDescriptor(bytes, 0).GetSddlForm(AccessControlSections.Access);
            }
            return new(i.Name, CleanText.Of(i.Path), CleanText.Of(i.Remark) is { Length: > 0 } remark ? remark : null, i.Type & 0xFF, (i.Type & 0x80000000) != 0, sddl);
        }
        finally { _ = NetApiBufferFree(buffer); }
    }

    private static void Add(string name, string path, string? remark, string? sddl)
        => WithSecurity(sddl, security =>
        {
            var info = new Share502 { Name = name, Remark = remark ?? "", Path = path, MaxUses = uint.MaxValue, Security = security };
            Check(NetShareAdd(null, 502, ref info, out _));
            return 0;
        });

    private static void SetRemark(string name, string remark)
    {
        var text = new Share1004 { Remark = remark };
        Check(NetShareSetInfo(null, name, 1004, ref text, out _));
    }

    private static void SetSecurity(string name, string sddl)
        => WithSecurity(sddl, security => { var info = new Share1501 { Security = security }; Check(NetShareSetInfo(null, name, 1501, ref info, out _)); return 0; });

    private static void WithSecurity(string? sddl, Func<IntPtr, int> use)
    {
        if (sddl is null) { use(IntPtr.Zero); return; }
        var raw = new RawSecurityDescriptor(sddl);
        var bytes = new byte[raw.BinaryLength];
        raw.GetBinaryForm(bytes, 0);
        var memory = Marshal.AllocHGlobal(bytes.Length);
        try { Marshal.Copy(bytes, 0, memory, bytes.Length); use(memory); }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private static void Check(int code) { if (code != 0) throw new InvalidOperationException(code switch { 2118 => "Eine Freigabe mit diesem Namen gibt es schon.", 2114 => "Der Dienst „Server“ läuft nicht. Ohne ihn gibt es keine Freigaben.", 2116 => "Dieser Ordner lässt sich nicht freigeben.", _ => new Win32Exception(code).Message }); }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Share502 { public string Name; public uint Type; public string Remark; public uint Permissions, MaxUses, CurrentUses; public string? Path; public string? Password; public uint Reserved; public IntPtr Security; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Share1004 { public string Remark; }
    [StructLayout(LayoutKind.Sequential)] private struct Share1501 { public uint Reserved; public IntPtr Security; }
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareGetInfo(string? server, string name, int level, out IntPtr buffer);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareAdd(string? server, int level, ref Share502 info, out uint wrong);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareSetInfo(string? server, string name, int level, ref Share1004 info, out uint wrong);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareSetInfo(string? server, string name, int level, ref Share1501 info, out uint wrong);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareDel(string? server, string name, uint reserved);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);
    [DllImport("advapi32.dll")] private static extern uint GetSecurityDescriptorLength(IntPtr security);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupAccountSid(string? system, byte[] sid, [Out] char[] name, ref uint nameLength, [Out] char[] domain, ref uint domainLength, out int use);
}

/// <summary>Freigaben von Samba in der smb.conf. Alles, was Bastion nicht kennt, auch Kommentare, bleibt unverändert stehen.</summary>
internal static class SambaEditor
{
    internal static string Config { get; set; } = "/etc/samba/smb.conf";
    private static readonly string[] Known = ["path", "comment", "browseable", "browsable", "read only", "writeable", "writable", "write ok", "valid users", "read list", "write list", "guest ok", "public"];

    private static string? Missing() => File.Exists(Config) ? null : "Auf diesem Gerät ist Samba nicht installiert. Bastion installiert es nicht von selbst.";

    public static ShareDetailDto Inspect(string? name, string? path)
    {
        if (Missing() is { } missing) throw new InvalidOperationException(missing);
        var text = File.ReadAllText(Config);
        Dictionary<string, string>? section = null;
        if (!string.IsNullOrEmpty(name))
        {
            section = Section(text, name) ?? throw new InvalidOperationException($"Die Freigabe „{name}“ steht nicht in der {Path.GetFileName(Config)}. NFS-Freigaben und Freigaben aus anderen Dateien zeigt Bastion nur an.");
            path ??= section.GetValueOrDefault("path");
        }
        var (risk, _) = string.IsNullOrEmpty(path) ? (null, true) : ShareRules.Check("linux", path);
        var guest = Yes(section, "guest ok", Yes(section, "public", false));
        return new(name, path, section?.GetValueOrDefault("comment"), section is not null && !Yes(section, "browseable", Yes(section, "browsable", true)), !string.IsNullOrEmpty(path) && Directory.Exists(path),
            name is not null && ShareRules.BuiltIn("linux", name) ? "Diese Freigabe legt Samba selbst an. Sie lässt sich nicht ändern." : null, risk, null, null, false, false, section is null ? [] : Rights(section), Accounts(),
            "Die Rechte gelten für den Zugriff über das Netzwerk. Zusätzlich müssen die Benutzer den Ordner auf dem Gerät selbst lesen oder beschreiben dürfen, und jeder braucht ein Samba-Kennwort (smbpasswd)."
            + (guest ? " Diese Freigabe ist zurzeit auch ohne Anmeldung offen. Beim Speichern mit Rechten gilt das nicht mehr." : ""));
    }

    private static bool Yes(Dictionary<string, string>? s, string key, bool standard) => s?.GetValueOrDefault(key)?.Trim().ToLowerInvariant() switch { "yes" or "true" or "1" => true, "no" or "false" or "0" => false, _ => standard };

    internal static List<RightDto> Rights(Dictionary<string, string> s)
    {
        var writable = !Yes(s, "read only", !Yes(s, "writeable", Yes(s, "writable", Yes(s, "write ok", false))));
        List<string> Names(string key) => Split(s.GetValueOrDefault(key) ?? "");
        var (read, write, valid) = (Names("read list"), Names("write list"), Names("valid users"));
        var list = new List<RightDto>();
        foreach (var n in valid.Concat(write).Concat(read).Distinct(StringComparer.Ordinal))
            list.Add(Entry(n, write.Contains(n) || writable && !read.Contains(n) ? "change" : "read"));
        if (valid.Count == 0) list.Insert(0, new("*", Yes(s, "guest ok", Yes(s, "public", false)) ? "Alle, auch ohne Anmeldung" : "Alle Samba-Benutzer", "group", writable ? "change" : "read", Everyone: true));
        return list;
    }

    internal static List<string> Split(string value)
    {
        var list = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(value, """[@+&]*"[^"]+"|[^\s,;]+""")) list.Add(m.Value.Replace("\"", ""));
        return list;
    }

    private static RightDto Entry(string name, string rights) => new(name, name.TrimStart('@', '+', '&'), name[0] is '@' or '+' or '&' ? "group" : "user", rights);

    private static List<RightDto> Accounts()
    {
        var list = new List<RightDto> { new("*", "Alle Samba-Benutzer", "group", "read", Everyone: true) };
        foreach (var p in Lines("/etc/group").Where(p => p.Length >= 3 && int.TryParse(p[2], out var gid) && (gid is >= 1000 and < 65000 || p[0] == "users"))) list.Add(Entry("@" + p[0], "read"));
        foreach (var p in Lines("/etc/passwd").Where(p => p.Length >= 7 && int.TryParse(p[2], out var uid) && uid is >= 1000 and < 65000)) list.Add(Entry(p[0], "read"));
        return list;
        static IEnumerable<string[]> Lines(string file) => File.Exists(file) ? File.ReadAllLines(file).Select(l => l.Split(':')) : [];
    }

    /// <summary>Schlüssel klein und ohne doppelte Leerzeichen, null = den Abschnitt gibt es nicht.</summary>
    internal static Dictionary<string, string>? Section(string text, string name)
    {
        var (from, to, lines) = Find(text, name);
        if (from < 0) return null;
        var result = new Dictionary<string, string>();
        for (var i = from + 1; i < to; i++) if (Key(lines[i]) is { } k) result[k.Key] = k.Value;
        return result;
    }

    private static (string Key, string Value)? Key(string line)
    {
        var l = line.Trim();
        if (l.Length == 0 || l[0] is '#' or ';' || l.IndexOf('=') < 1) return null;
        var at = l.IndexOf('=');
        return (string.Join(' ', l[..at].ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), l[(at + 1)..].Trim());
    }

    private static (int From, int To, List<string> Lines) Find(string text, string name)
    {
        var lines = text.Split('\n').ToList();
        static string? Head(string l) => l.Trim() is { Length: > 2 } t && t[0] == '[' && t[^1] == ']' ? t[1..^1].Trim() : null;
        var from = lines.FindIndex(l => string.Equals(Head(l), name, StringComparison.OrdinalIgnoreCase));
        if (from < 0) return (-1, -1, lines);
        var to = lines.FindIndex(from + 1, l => Head(l) is not null);
        if (to < 0) to = lines.Count;
        // Leerzeilen und Kommentare direkt vor dem nächsten Abschnitt gehören zu diesem.
        while (to > from + 1 && lines[to - 1].Trim() is var t && (t.Length == 0 || t[0] is '#' or ';')) to--;
        return (from, to, lines);
    }

    /// <summary>Neuer Text der Datei. Nur die Zeilen, um die es geht, ändern sich.</summary>
    internal static string Change(string text, ShareOrder o)
    {
        var values = new List<(string Key, string Value)> { ("path", o.Path), ("comment", o.Description ?? ""), ("browseable", o.Hidden ? "no" : "yes") };
        if (o.Rights is { } rights)
        {
            var all = rights.FirstOrDefault(r => r.Id == "*");
            string Names(Func<RightDto, bool> which) => string.Join(", ", rights.Where(r => r.Id != "*").Where(which).Select(r => r.Id.Length > 0 ? r.Id : r.Name).Select(n => n.Any(char.IsWhiteSpace) ? n[0] == '@' ? $"@\"{n[1..]}\"" : $"\"{n}\"" : n));
            // Mit „Alle“ gibt es keine Liste der erlaubten Benutzer, sonst wären alle anderen ausgesperrt.
            values.AddRange([("guest ok", "no"), ("read only", all is { Rights: "change" or "full" } ? "no" : "yes"), ("valid users", all is null ? Names(_ => true) : ""), ("read list", all is null || all.Rights == "read" ? "" : Names(r => r.Rights == "read")), ("write list", Names(r => r.Rights != "read"))]);
        }
        var (from, to, lines) = Find(text, o.Old ?? o.Name);
        if (from < 0)
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            lines.Add("");
            lines.Add($"[{o.Name}]");
            lines.AddRange(values.Where(v => v.Value.Length > 0).Select(v => $"   {v.Key} = {v.Value}"));
            lines.Add("");
            return string.Join('\n', lines);
        }
        var body = lines.GetRange(from + 1, to - from - 1);
        var drop = Known.Where(k => k is "browsable" or "writeable" or "writable" or "write ok" or "public").ToHashSet();
        if (o.Rights is null) drop = ["browsable"];
        var seen = new HashSet<string>();
        var result = new List<string>();
        foreach (var line in body)
        {
            if (Key(line) is not { } k) { result.Add(line); continue; }
            if (drop.Contains(k.Key)) continue;
            if (values.FindIndex(v => v.Key == k.Key) is >= 0 and var at) { if (seen.Add(k.Key) && values[at].Value.Length > 0) result.Add($"{line[..(line.Length - line.TrimStart().Length)]}{values[at].Key} = {values[at].Value}"); }
            else result.Add(line);
        }
        result.AddRange(values.Where(v => !seen.Contains(v.Key) && v.Value.Length > 0).Select(v => $"   {v.Key} = {v.Value}"));
        lines.RemoveRange(from, to - from);
        lines.InsertRange(from, [$"[{o.Name}]", .. result]);
        return string.Join('\n', lines);
    }

    internal static (string Text, string Section) Without(string text, string name)
    {
        var (from, to, lines) = Find(text, name);
        if (from < 0) return (text, "");
        var section = string.Join('\n', lines.GetRange(from, to - from));
        lines.RemoveRange(from, to - from);
        return (string.Join('\n', lines), section);
    }

    public static AgentActionResult Save(ShareOrder o, Action<ShareActions.Saved> backup)
    {
        if (Missing() is { } missing) return new(false, missing);
        var text = File.ReadAllText(Config);
        if (o.Old is not null)
        {
            if (Section(text, o.Old) is not { } now) return new(false, $"Die Freigabe „{o.Old}“ gibt es nicht mehr.");
            if (now.GetValueOrDefault("path")?.TrimEnd('/') != o.Path.TrimEnd('/')) return new(false, $"Die Freigabe zeigt inzwischen auf „{now.GetValueOrDefault("path")}“. Bitte neu ansehen.");
        }
        if (!string.Equals(o.Old, o.Name, StringComparison.OrdinalIgnoreCase) && Section(text, o.Name) is not null) return new(false, $"Eine Freigabe mit dem Namen „{o.Name}“ gibt es schon.");
        if (Unknown(o.Rights) is { } unknown) return new(false, $"„{unknown}“ gibt es auf dem Gerät nicht.");
        if (o.Rights is { Count: 0 }) return new(false, "Mindestens ein Benutzer oder eine Gruppe muss Zugriff haben.");
        if (o.Old is not null) backup(new("section", o.Old, o.Path, null, null, null, Without(text, o.Old).Section));
        Write(Change(text, o));
        return new(true, $"Freigabe „{o.Name}“ {(o.Old is null ? "angelegt" : "geändert")}.");
    }

    private static string? Unknown(IReadOnlyList<RightDto>? rights)
    {
        if (rights is null) return null;
        var known = Accounts().Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var r in rights)
        {
            var id = r.Id.Length > 0 ? r.Id : r.Name;
            if (known.Contains(id) || id.Contains('\\')) continue;
            // Konten aus einer Domäne stehen in keiner Datei, das System kennt sie trotzdem.
            if (SystemTool.Run("/usr/bin/getent", id[0] == '@' ? "group" : "passwd", id.TrimStart('@')).Length == 0) return id.TrimStart('@');
        }
        return null;
    }

    public static AgentActionResult Delete(string name, string? path, Action<ShareActions.Saved> backup)
    {
        if (Missing() is { } missing) return new(false, missing);
        var text = File.ReadAllText(Config);
        if (Section(text, name) is not { } now) return new(false, $"Die Freigabe „{name}“ steht nicht in der {Path.GetFileName(Config)}. NFS-Freigaben und Freigaben aus anderen Dateien zeigt Bastion nur an.");
        if (path is { Length: > 0 } && now.GetValueOrDefault("path")?.TrimEnd('/') != path.TrimEnd('/')) return new(false, $"Die Freigabe zeigt inzwischen auf „{now.GetValueOrDefault("path")}“. Bitte neu ansehen.");
        var (rest, section) = Without(text, name);
        backup(new("section", name, now.GetValueOrDefault("path") ?? "", null, null, null, section));
        Write(rest);
        return new(true, $"Freigabe „{name}“ entfernt. Der Ordner und alle Dateien darin sind noch da.");
    }

    public static AgentActionResult Restore(ShareActions.Saved s)
    {
        if (Missing() is { } missing) return new(false, missing);
        if (s.Section is null) return new(false, "Die Sicherung ist unvollständig.");
        var (rest, _) = Without(File.ReadAllText(Config), s.Name!);
        Write(rest.TrimEnd() + "\n\n" + s.Section.Trim('\n') + "\n");
        return new(true, $"Freigabe „{s.Name}“ ist wieder wie vorher.");
    }

    /// <summary>Samba prüft die neue Datei, bevor sie die alte ersetzt. Bestehende Verbindungen bleiben offen.</summary>
    private static void Write(string text)
    {
        var draft = Config + ".bastion";
        File.WriteAllText(draft, text);
        try
        {
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(draft, File.GetUnixFileMode(Config));
            if (File.Exists("/usr/bin/testparm") && LocalUserActions.Run("/usr/bin/testparm", ["-s", draft], null) is { Code: not 0 } r)
                throw new InvalidOperationException("Samba lehnt die neue Einstellung ab: " + (r.Output.Split('\n').FirstOrDefault(l => l.Contains("rror", StringComparison.Ordinal)) ?? r.Output.Trim()));
            File.Move(draft, Config, overwrite: true);
        }
        finally { File.Delete(draft); }
        if (File.Exists("/usr/bin/smbcontrol")) LocalUserActions.Run("/usr/bin/smbcontrol", ["all", "reload-config"], null);
    }
}

/// <summary>Auf dem Mac nur Name und Ordner. Wer zugreifen darf, regelt macOS über die Rechte am Ordner.</summary>
internal static class MacShareEditor
{
    private const string Tool = "/usr/sbin/sharing";

    public static ShareDetailDto Inspect(string? name, string? path)
    {
        if (name is not null) path ??= (MacSystem.Shares().FirstOrDefault(s => s.Name == name) ?? throw new InvalidOperationException($"Die Freigabe „{name}“ gibt es nicht mehr.")).Path;
        return new(name, path, null, false, path is not null && Directory.Exists(path), null, path is null ? null : ShareRules.Check("macos", path).Risk,
            "Auf dem Mac legt Bastion nur die Freigabe an. Wer zugreifen darf, bestimmen die Rechte des Ordners im Finder unter „Freigabe & Zugriffsrechte“.", null, false, false, [], [],
            "Damit andere zugreifen können, muss in den Systemeinstellungen die Dateifreigabe eingeschaltet sein.");
    }

    public static AgentActionResult Save(ShareOrder o)
    {
        var shares = MacSystem.Shares();
        if (o.Old is not null && shares.FirstOrDefault(s => s.Name == o.Old) is var old && old?.Path?.TrimEnd('/') != o.Path.TrimEnd('/')) return new(false, old is null ? $"Die Freigabe „{o.Old}“ gibt es nicht mehr." : "Die Freigabe zeigt inzwischen auf einen anderen Ordner. Bitte neu ansehen.");
        if (o.Old != o.Name && shares.Any(s => s.Name == o.Name)) return new(false, $"Eine Freigabe mit dem Namen „{o.Name}“ gibt es schon.");
        // 001 = nur SMB
        var (code, output) = o.Old is null ? LocalUserActions.Run(Tool, ["-a", o.Path, "-n", o.Name, "-S", o.Name, "-s", "001"], null) : LocalUserActions.Run(Tool, ["-e", o.Old, "-n", o.Name, "-S", o.Name], null);
        return code == 0 ? new(true, $"Freigabe „{o.Name}“ {(o.Old is null ? "angelegt" : "geändert")}.") : new(false, $"macOS meldet: {output.Trim()}");
    }

    public static AgentActionResult Delete(string name)
    {
        var (code, output) = LocalUserActions.Run(Tool, ["-r", name], null);
        return code == 0 ? new(true, $"Freigabe „{name}“ entfernt. Der Ordner und alle Dateien darin sind noch da.") : new(false, $"macOS meldet: {output.Trim()}");
    }
}
