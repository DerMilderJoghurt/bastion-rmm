using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace Bastion.Agent.Remote.Background;

/// <summary>Prüft, ob Windows die Signatur einer Datei anerkennt und sie von Microsoft stammt.</summary>
[SupportedOSPlatform("windows")]
internal static class MicrosoftSignature
{
    private static readonly Guid Verify = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo { public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallback, SipClient;
        public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData, UrlReference;
        public uint ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll")] private static extern int WinVerifyTrust(IntPtr window, in Guid action, ref TrustData data);

    /// <summary>Null, wenn alles stimmt, sonst der Grund.</summary>
    public static string? Problem(string path)
    {
        var file = new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = path };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try
        {
            Marshal.StructureToPtr(file, pointer, false);
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, UnionChoice = 1, File = pointer, StateAction = 1,
                ProviderFlags = 0x1000, // nur bereits bekannte Sperrlisten, sonst wartet ein Gerät ohne Internet lange
            };
            var result = WinVerifyTrust(new IntPtr(-1), Verify, ref data);
            data.StateAction = 2;
            WinVerifyTrust(new IntPtr(-1), Verify, ref data);
            if (result != 0) return $"Die Signatur ist ungültig oder fehlt (0x{result:X8}).";
        }
        finally
        {
            Marshal.DestroyStructure<FileInfo>(pointer);
            Marshal.FreeHGlobal(pointer);
        }
#pragma warning disable SYSLIB0057 // liest nur den Unterzeichner, die Prüfung ist oben schon erfolgt
        using var signer = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
        return IsMicrosoft(signer.Subject) ? null : $"Die Datei ist nicht von Microsoft unterschrieben, sondern von {signer.Subject}.";
    }

    internal static bool IsMicrosoft(string subject)
        => System.Text.RegularExpressions.Regex.IsMatch(subject, "(^|, )O=\"?Microsoft Corporation\"?(,|$)");
}
