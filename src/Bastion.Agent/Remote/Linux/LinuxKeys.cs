namespace Bastion.Agent.Remote.Linux;

/// <summary>Tastennummern des Linux-Kernels. X11 zählt dieselben Tasten um 8 versetzt.</summary>
internal static class LinuxKeys
{
    public const int LeftShift = 42, RightAlt = 100, Enter = 28, Tab = 15;

    /// <summary>Tasten mit erweitertem Scancode haben im Kernel eigene Nummern, alle übrigen bis 0x58 dieselbe.</summary>
    private static readonly Dictionary<int, int> Extended = new()
    {
        [0x1C] = 96, [0x1D] = 97, [0x35] = 98, [0x37] = 99, [0x38] = RightAlt, [0x47] = 102, [0x48] = 103, [0x49] = 104, [0x4B] = 105, [0x4D] = 106,
        [0x4F] = 107, [0x50] = 108, [0x51] = 109, [0x52] = 110, [0x53] = 111, [0x5B] = 125, [0x5C] = 126, [0x5D] = 127,
        [0x20] = 113, [0x2E] = 114, [0x30] = 115, [0x22] = 164, [0x24] = 166, [0x10] = 165, [0x19] = 163,
    };

    /// <summary>KeyboardEvent.code aus dem Browser als Tastennummer, 0 = unbekannt.</summary>
    public static int Of(string code)
    {
        if (!KeyCodes.TryGet(code, out var scan)) return 0;
        if (scan.Extended) return Extended.GetValueOrDefault(scan.Code);
        return scan.Code switch { <= 0x58 => scan.Code, 0x73 => 89, 0x7D => 124, _ => 0 };
    }
}
