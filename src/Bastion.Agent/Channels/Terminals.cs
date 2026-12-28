using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Bastion.Agent.Channels;

/// <summary>Ein Prozess mit Terminal (Pseudo-Konsole): Ein- und Ausgabe als VT-Bytestrom, Größe änderbar.</summary>
public interface ITerminalProcess : IDisposable
{
    Stream Input { get; }
    Stream Output { get; }
    int ProcessId { get; }
    /// <summary>False, wenn sich die Größe auf diesem System nicht ändern lässt.</summary>
    bool Resize(int columns, int rows);
    Task<int> WaitForExitAsync(CancellationToken ct);
    void Kill();
}

public static class TerminalFactory
{
    /// <param name="userSession">Windows: Sitzungs-ID, in der das Terminal als angemeldeter Benutzer läuft; null = als Dienstkonto (SYSTEM).</param>
    public static ITerminalProcess Start(string file, IReadOnlyList<string> args, string workingDirectory, int columns, int rows, uint? userSession = null, bool elevated = false)
    {
        if (OperatingSystem.IsWindows())
            return new ConPtyProcess(file, args, workingDirectory, columns, rows, userSession, elevated);
        return ScriptPtyProcess.Start(file, args, workingDirectory, columns, rows);
    }

    /// <summary>Kommandozeile nach den Windows-Regeln für Anführungszeichen.</summary>
    public static string QuoteWindows(IEnumerable<string> parts) => string.Join(' ', parts.Select(p =>
    {
        if (p.Length > 0 && p.IndexOfAny([' ', '\t', '"']) < 0) return p;
        var sb = new System.Text.StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in p)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') { sb.Append('\\', backslashes * 2 + 1).Append('"'); backslashes = 0; continue; }
            sb.Append('\\', backslashes).Append(c);
            backslashes = 0;
        }
        return sb.Append('\\', backslashes * 2).Append('"').ToString();
    }));
}

/// <summary>Windows-Pseudo-Konsole (ConPTY, ab Windows 10 1809 / Server 2019).</summary>
[SupportedOSPlatform("windows")]
public sealed class ConPtyProcess : ITerminalProcess
{
    private readonly IntPtr _console;
    private readonly Process _process;
    private readonly FileStream _input;
    private readonly FileStream _output;
    private bool _disposed;

    public ConPtyProcess(string file, IReadOnlyList<string> args, string workingDirectory, int columns, int rows, uint? userSession = null, bool elevated = false)
    {
        var token = IntPtr.Zero;
        var environment = IntPtr.Zero;
        if (userSession is { } sessionId)
        {
            // Token des angemeldeten Benutzers holen (geht nur als SYSTEM-Dienst); Umgebung und Profilordner dazu.
            if (!WTSQueryUserToken(sessionId, out token))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"In Sitzung {sessionId} ist kein Benutzer angemeldet.");
            if (elevated && Linked(token) is { } admin) { CloseHandle(token); token = admin; }
            if (!CreateEnvironmentBlock(out environment, token, false)) environment = IntPtr.Zero;
            var size = 260;
            var profile = new System.Text.StringBuilder(size);
            if (GetUserProfileDirectory(token, profile, ref size) && Directory.Exists(profile.ToString())) workingDirectory = profile.ToString();
        }
        try
        {
            (_console, _process, _input, _output) = Create(file, args, workingDirectory, columns, rows, token, environment);
        }
        finally
        {
            if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    /// <summary>Hat der Benutzer dieser Sitzung Administratorrechte, mit denen sich etwas starten lässt (ab 0.96.0)?</summary>
    internal static bool CanElevate(uint session)
    {
        if (!WTSQueryUserToken(session, out var token)) return false;
        try
        {
            if (Elevation(token) == ElevationFull) return true;
            if (Linked(token) is not { } admin) return false;
            CloseHandle(admin);
            return true;
        }
        finally { CloseHandle(token); }
    }

    /// <summary>Profilordner des Benutzers in dieser Sitzung.</summary>
    internal static string? ProfileOf(uint session)
    {
        if (!WTSQueryUserToken(session, out var token)) return null;
        try
        {
            var size = 260;
            var profile = new System.Text.StringBuilder(size);
            return GetUserProfileDirectory(token, profile, ref size) && Directory.Exists(profile.ToString()) ? profile.ToString() : null;
        }
        finally { CloseHandle(token); }
    }

    // TOKEN_ELEVATION_TYPE: 1 = ohne Benutzerkontensteuerung, 2 = schon mit erhöhten Rechten, 3 = Administrator mit eingeschränkten Rechten.
    private const int ElevationFull = 2, ElevationLimited = 3, TokenElevationType = 18, TokenLinkedToken = 19;
    private static int Elevation(IntPtr token) => GetTokenInformation(token, TokenElevationType, out var type, IntPtr.Size, out _) ? unchecked((int)type.ToInt64()) : 0;

    /// <summary>Das zweite Token eines Administrators, das Windows sonst erst nach der Rückfrage herausgibt. Der Dienst bekommt es ohne.</summary>
    private static IntPtr? Linked(IntPtr token) => Elevation(token) == ElevationLimited && GetTokenInformation(token, TokenLinkedToken, out var linked, IntPtr.Size, out _) && linked != IntPtr.Zero ? linked : null;

    private static (IntPtr, Process, FileStream, FileStream) Create(string file, IReadOnlyList<string> args, string workingDirectory,
        int columns, int rows, IntPtr token, IntPtr environment)
    {
        IntPtr console;
        Process process;
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0) || !CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0))
            throw new Win32Exception();
        var hr = CreatePseudoConsole(new Coord((short)columns, (short)rows), inRead, outWrite, 0, out console);
        if (hr != 0) throw new Win32Exception(hr, "Pseudo-Konsole ließ sich nicht anlegen (Windows 10 1809 oder neuer nötig).");

        var attrSize = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
        var attrList = Marshal.AllocHGlobal(attrSize);
        try
        {
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref attrSize)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();
            var startup = new STARTUPINFOEX { lpAttributeList = attrList };
            startup.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            var commandLine = TerminalFactory.QuoteWindows([file, .. args]);
            PROCESS_INFORMATION info;
            if (token == IntPtr.Zero)
            {
                if (!CreateProcess(null, commandLine, IntPtr.Zero, IntPtr.Zero, false, EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                        IntPtr.Zero, workingDirectory, ref startup, out info))
                    throw new Win32Exception();
            }
            else
            {
                startup.StartupInfo.lpDesktop = @"winsta0\default";
                if (!CreateProcessAsUser(token, null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                        EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT, environment, workingDirectory, ref startup, out info))
                    throw new Win32Exception();
            }
            CloseHandle(info.hThread);
            process = Process.GetProcessById(info.dwProcessId);
            CloseHandle(info.hProcess);
        }
        finally
        {
            DeleteProcThreadAttributeList(attrList);
            Marshal.FreeHGlobal(attrList);
            // Die Enden, die jetzt der Pseudo-Konsole gehören, hier schließen.
            inRead.Dispose();
            outWrite.Dispose();
        }
        return (console, process, new FileStream(inWrite, FileAccess.Write, 1), new FileStream(outRead, FileAccess.Read, 1));
    }

    public Stream Input => _input;
    public Stream Output => _output;
    public int ProcessId => _process.Id;

    public bool Resize(int columns, int rows)
        => ResizePseudoConsole(_console, new Coord((short)Math.Clamp(columns, 10, 500), (short)Math.Clamp(rows, 5, 300))) == 0;

    public async Task<int> WaitForExitAsync(CancellationToken ct)
    {
        await _process.WaitForExitAsync(ct);
        return _process.ExitCode;
    }

    public void Kill() { try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (Exception) { } }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Kill();
        // Erst die Konsole schließen, dann die Pipes: so endet auch ein hängender Lesevorgang.
        ClosePseudoConsole(_console);
        _input.Dispose();
        _output.Dispose();
        _process.Dispose();
    }

    private const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000, CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Coord(short X, short Y);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);
    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32.dll")] private static extern int ResizePseudoConsole(IntPtr console, Coord size);
    [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessW")]
    private static extern bool CreateProcess(string? application, string commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory, ref STARTUPINFOEX startupInfo, out PROCESS_INFORMATION info);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessAsUserW")]
    private static extern bool CreateProcessAsUser(IntPtr token, string? application, string commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory,
        ref STARTUPINFOEX startupInfo, out PROCESS_INFORMATION info);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int what, out IntPtr value, int length, out int needed);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(IntPtr environment);
    [DllImport("userenv.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetUserProfileDirectoryW")]
    private static extern bool GetUserProfileDirectory(IntPtr token, System.Text.StringBuilder path, ref int size);
}

/// <summary>
/// Linux/macOS: Terminal über das Werkzeug <c>script</c>, das eine Pseudo-Konsole anlegt. Die Größe wird beim Start
/// per <c>stty</c> gesetzt; spätere Größenänderungen gibt es hier nicht.
/// </summary>
public sealed class ScriptPtyProcess(Process process) : ITerminalProcess
{
    public static ITerminalProcess Start(string file, IReadOnlyList<string> args, string workingDirectory, int columns, int rows)
    {
        var script = new[] { "/usr/bin/script", "/bin/script" }.FirstOrDefault(File.Exists)
                     ?? throw new InvalidOperationException("Für das Terminal fehlt das Programm „script“ (Paket util-linux bzw. bsdutils).");
        var inner = $"stty cols {columns} rows {rows} 2>/dev/null; exec {string.Join(' ', new[] { file }.Concat(args).Select(Quote))}";
        var psi = new ProcessStartInfo(script)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = workingDirectory,
        };
        if (OperatingSystem.IsMacOS())
        {
            foreach (var a in new[] { "-q", "/dev/null", "/bin/sh", "-c", inner }) psi.ArgumentList.Add(a);
        }
        else
        {
            foreach (var a in new[] { "-q", "-f", "-e", "-c", inner, "/dev/null" }) psi.ArgumentList.Add(a);
        }
        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["COLUMNS"] = columns.ToString();
        psi.Environment["LINES"] = rows.ToString();
        var p = Bastion.Agent.Actions.VerboseLog.Start(psi) ?? throw new InvalidOperationException("Terminal ließ sich nicht starten.");
        _ = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
        return new ScriptPtyProcess(p);
    }

    private static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    public Stream Input => process.StandardInput.BaseStream;
    public Stream Output => process.StandardOutput.BaseStream;
    public int ProcessId => process.Id;
    public bool Resize(int columns, int rows) => false;

    public async Task<int> WaitForExitAsync(CancellationToken ct)
    {
        await process.WaitForExitAsync(ct);
        return process.ExitCode;
    }

    public void Kill() { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { } }
    public void Dispose() { Kill(); process.Dispose(); }
}
