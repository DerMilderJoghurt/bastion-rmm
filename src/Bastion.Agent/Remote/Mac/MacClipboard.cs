using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Mac;

/// <summary>Text-Zwischenablage vom Mac.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacClipboard : IClipboardAccess
{
    private const string Kind = "public.utf8-plain-text";

    private static nint Board() => MacNative.Send(MacNative.objc_getClass("NSPasteboard"), MacNative.Sel("generalPasteboard"));

    private static T Pooled<T>(Func<T> f)
    {
        var pool = MacNative.objc_autoreleasePoolPush();
        try { return f(); } finally { MacNative.objc_autoreleasePoolPop(pool); }
    }

    public long Sequence => Pooled(() => (long)MacNative.Send(Board(), MacNative.Sel("changeCount")));

    public string? GetText() => Pooled(() => MacNative.Text(MacNative.Send(Board(), MacNative.Sel("stringForType:"), MacNative.NSString(Kind))));

    public void SetText(string text) => Pooled(() =>
    {
        MacNative.Send(Board(), MacNative.Sel("clearContents"));
        return MacNative.Send(Board(), MacNative.Sel("setString:forType:"), MacNative.NSString(text.Replace("\r\n", "\n").Replace("\0", "")), MacNative.NSString(Kind));
    });
}
