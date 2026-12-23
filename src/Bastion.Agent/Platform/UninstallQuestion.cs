using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Agent.Channels;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Platform;

/// <summary>
/// „Bastion RMM Agent deinstallieren?“ (ab 0.65.0), gefragt im Fenster von Bastion Connect. Fehlt das Programm auf dem Gerät oder ist es
/// älter, fragt Windows selbst.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class UninstallQuestion
{
    /// <summary>Ab dieser Version kennt Bastion Connect die Frage.</summary>
    internal static readonly Version ProgramVersion = new(1, 7, 0);
    private const int Yes = 10, No = 11;
    private const string Title = "Bastion RMM Agent deinstallieren?",
        Text = "Überwachung, Fernwartung und Updates über Bastion gehen auf diesem Gerät danach nicht mehr.";

    public static bool Ask()
    {
        FreeConsole(); // sonst steht hinter der Frage ein leeres Konsolenfenster
        if (OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), ProgramVersion) && AgentToolPaths.Find("connect", OwnComputer.ProgramFile) is { } tool)
        {
            try
            {
                using var p = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(tool, "confirm-uninstall") { UseShellExecute = false })!;
                p.WaitForExit();
                if (p.ExitCode is Yes or No) return p.ExitCode == Yes;
            }
            catch (Win32Exception) { } // dann fragt Windows
        }
        const uint yesNo = 0x4, question = 0x20, defaultNo = 0x100, foreground = 0x10000, topmost = 0x40000;
        const int yes = 6;
        return MessageBox(IntPtr.Zero, Text, Title, yesNo | question | defaultNo | foreground | topmost) == yes;
    }

    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")] private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
