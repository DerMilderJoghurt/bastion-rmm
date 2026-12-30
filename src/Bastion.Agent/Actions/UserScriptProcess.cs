using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Bastion.Agent.Channels;

namespace Bastion.Agent.Actions;

/// <summary>
/// Skript mit den Rechten des angemeldeten Benutzers (ab 0.106.0), ohne sichtbares Fenster. Die Ausgabe kommt über eigene Leitungen, damit eine Konsole sie nicht umbricht. Der neue Prozess
/// erbt vom Dienst genau diese drei Enden und sonst nichts.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class UserScriptProcess : IDisposable
{
    public Process Process { get; }
    public StreamReader Output { get; }
    public StreamReader Errors { get; }

    private UserScriptProcess(Process process, Stream output, Stream errors)
        => (Process, Output, Errors) = (process, new(output, ConsoleText.Encoding), new(errors, ConsoleText.Encoding));

    /// <param name="file">Nur bei der Eingabeaufforderung: Diese Datei muss der Benutzer lesen dürfen.</param>
    public static UserScriptProcess Start(ProcessStartInfo command, uint session, string? file)
    {
        if (!WTSQueryUserToken(session, out var token)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Der angemeldete Benutzer ist nicht erreichbar.");
        var (environment, own, list, handles) = (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        var listed = false;
        AnonymousPipeServerStream? input = null, output = null, errors = null;
        try
        {
            if (file is not null) Allow(file, token);
            input = new(PipeDirection.Out, HandleInheritability.Inheritable);
            output = new(PipeDirection.In, HandleInheritability.Inheritable);
            errors = new(PipeDirection.In, HandleInheritability.Inheritable);
            if (!CreateEnvironmentBlock(out environment, token, false)) throw new Win32Exception();
            own = Marshal.StringToHGlobalUni(Block(Read(environment), Added(command)));

            var ends = new[] { input.ClientSafePipeHandle.DangerousGetHandle(), output.ClientSafePipeHandle.DangerousGetHandle(), errors.ClientSafePipeHandle.DangerousGetHandle() };
            handles = Marshal.AllocHGlobal(IntPtr.Size * ends.Length);
            Marshal.Copy(ends, 0, handles, ends.Length);
            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!(listed = InitializeProcThreadAttributeList(list, 1, 0, ref size)) || !UpdateProcThreadAttribute(list, 0, HandleList, handles, IntPtr.Size * ends.Length, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();

            var startup = new StartupInfoEx { Attributes = list };
            (startup.Info.Size, startup.Info.Desktop, startup.Info.Flags) = (Marshal.SizeOf<StartupInfoEx>(), @"winsta0\default", UseStdHandles);
            (startup.Info.Input, startup.Info.Output, startup.Info.Error) = (ends[0], ends[1], ends[2]);
            if (!CreateProcessAsUser(token, command.FileName, new StringBuilder(TerminalFactory.QuoteWindows([command.FileName, .. command.ArgumentList])), IntPtr.Zero, IntPtr.Zero, true,
                    ExtendedStartup | UnicodeEnvironment | NoWindow, own, Environment.SystemDirectory, ref startup, out var info)) throw new Win32Exception();
            CloseHandle(info.Thread);
            // Solange der Griff offen ist, gehört die Nummer sicher noch zu diesem Prozess.
            Process process;
            try { process = Process.GetProcessById(info.ProcessId); _ = process.SafeHandle; }
            finally { CloseHandle(info.Process); }
            var result = new UserScriptProcess(process, output, errors);
            (output, errors) = (Closed(output), Closed(errors));
            return result;
        }
        finally
        {
            input?.Dispose();
            output?.Dispose();
            errors?.Dispose();
            if (listed) DeleteProcThreadAttributeList(list);
            foreach (var memory in new[] { list, handles, own }) if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory);
            if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
            CloseHandle(token);
        }
        // Das Ende des Benutzers hier schließen, sonst käme nach dem Skript nie ein Dateiende.
        static AnonymousPipeServerStream? Closed(AnonymousPipeServerStream pipe) { pipe.DisposeLocalCopyOfClientHandle(); return null; }
    }

    /// <summary>Was der Auftrag selbst mitbringt. Alles andere stammt aus der Umgebung des Dienstes und geht den Benutzer nichts an.</summary>
    private static Dictionary<string, string> Added(ProcessStartInfo command)
        => command.Environment.Where(e => e.Value is not null && Environment.GetEnvironmentVariable(e.Key) != e.Value).ToDictionary(e => e.Key, e => e.Value!, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> Read(IntPtr block)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var at = block; Marshal.PtrToStringUni(at) is { Length: > 0 } line; at += (line.Length + 1) * 2)
            // Einträge wie „=C:=C:\“ beginnen mit einem Gleichheitszeichen.
            if (line.IndexOf('=', 1) is > 0 and var cut) result[line[..cut]] = line[(cut + 1)..];
        return result;
    }

    internal static string Block(IReadOnlyDictionary<string, string> usual, IReadOnlyDictionary<string, string> added)
        => string.Concat(usual.Where(u => !added.Keys.Contains(u.Key, StringComparer.OrdinalIgnoreCase)).Concat(added).OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.Key}={e.Value.Replace("\0", "")}\0")) + "\0";

    private static void Allow(string file, IntPtr token)
    {
        using var user = new WindowsIdentity(token);
        if (user.User is not { } sid) return;
        var (info, rule) = (new FileInfo(file), new FileSystemAccessRule(sid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        var rights = info.GetAccessControl();
        rights.AddAccessRule(rule);
        info.SetAccessControl(rights);
    }

    public void Dispose()
    {
        Output.Dispose();
        Errors.Dispose();
        Process.Dispose();
    }

    private const uint ExtendedStartup = 0x00080000, UnicodeEnvironment = 0x00000400, NoWindow = 0x08000000;
    private const int UseStdHandles = 0x100;
    private static readonly IntPtr HandleList = 0x00020002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size; public string? Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, More; public IntPtr Extra, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(IntPtr environment);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessAsUserW")]
    private static extern bool CreateProcessAsUser(IntPtr token, string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? directory,
        ref StartupInfoEx startup, out ProcessInformation info);
}
