using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Mac;

/// <summary>
/// Das Bild eines Bildschirms. Die alte Funktion CGDisplayCreateImage geht auf jedem macOS, das sie noch mitbringt. Fehlt sie
/// oder liefert sie nichts, übernimmt ScreenCaptureKit (ab macOS 14).
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class MacCapture
{
    private const string Kit = "/System/Library/Frameworks/ScreenCaptureKit.framework/ScreenCaptureKit";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);
    private static bool _useKit;

    /// <returns>CGImage, das der Aufrufer freigibt; 0 = kein Bild.</returns>
    public static nint Take(MacDisplay display)
    {
        if (!_useKit)
        {
            try { if (MacNative.CGDisplayCreateImage(display.Id) is not 0 and var image) return image; }
            catch (EntryPointNotFoundException) { }
            if (FromKit(display) is 0 and var none) return none;
            _useKit = true;
        }
        return FromKit(display);
    }

    // Blöcke von Objective-C: ein Kopf mit Funktionszeiger, dahinter eigene Daten.
    [StructLayout(LayoutKind.Sequential)]
    private struct Block
    {
        public nint Class;
        public int Flags, Reserved;
        public delegate* unmanaged<Block*, nint, nint, void> Invoke;
        public Descriptor* Info;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor { public nuint Reserved, Size; }

    private static readonly SemaphoreSlim Answered = new(0);
    private static nint _answer;
    private static Block* _block;
    private static nint _content, _filter, _filtered;

    /// <summary>Beide Fragen an ScreenCaptureKit antworten mit einem Objekt und einem Fehler. Der Block lebt so lange wie das Programm.</summary>
    [UnmanagedCallersOnly]
    private static void OnAnswer(Block* block, nint result, nint error)
    {
        // Ein CGImage lässt sich genauso behalten wie ein Objekt.
        Interlocked.Exchange(ref _answer, result == 0 ? 0 : MacNative.Send(result, MacNative.Sel("retain")));
        Answered.Release();
    }

    private static nint Wait()
    {
        // Nach einer Zeitüberschreitung käme die Antwort zur falschen Frage: dann lieber den Helfer neu starten.
        if (!Answered.Wait(Limit)) throw new TimeoutException("macOS antwortet nicht auf die Bitte um ein Bild.");
        return Interlocked.Exchange(ref _answer, 0);
    }

    private static Block* Answer()
    {
        if (_block is not null) return _block;
        var info = (Descriptor*)NativeMemory.AllocZeroed((nuint)sizeof(Descriptor));
        info->Size = (nuint)sizeof(Block);
        var block = (Block*)NativeMemory.AllocZeroed((nuint)sizeof(Block));
        block->Class = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock");
        block->Flags = 1 << 28; // global: wird nie kopiert oder freigegeben
        block->Invoke = &OnAnswer;
        block->Info = info;
        return _block = block;
    }

    private static nint FromKit(MacDisplay display)
    {
        if (!NativeLibrary.TryLoad(Kit, out _) || MacNative.objc_getClass("SCScreenshotManager") is not (not 0 and var manager)) return 0;
        if (_filter == 0 || _filtered != (nint)display.Id)
        {
            Release(ref _content);
            Release(ref _filter);
            MacNative.Send(MacNative.objc_getClass("SCShareableContent"), MacNative.Sel("getShareableContentWithCompletionHandler:"), (nint)Answer());
            _content = Wait();
            if (_content == 0) return 0;
            var list = MacNative.Send(_content, MacNative.Sel("displays"));
            var count = MacNative.Send(list, MacNative.Sel("count"));
            nint found = 0;
            for (nint i = 0; i < count && found == 0; i++)
                if (MacNative.Send(list, MacNative.Sel("objectAtIndex:"), i) is var d && (uint)MacNative.Send(d, MacNative.Sel("displayID")) == display.Id) found = d;
            if (found == 0) return 0;
            var none = MacNative.Send(MacNative.objc_getClass("NSArray"), MacNative.Sel("array"));
            _filter = MacNative.Send(MacNative.Send(MacNative.objc_getClass("SCContentFilter"), MacNative.Sel("alloc")), MacNative.Sel("initWithDisplay:excludingWindows:"), found, none);
            _filtered = (nint)display.Id;
        }
        var setup = MacNative.Send(MacNative.Send(MacNative.objc_getClass("SCStreamConfiguration"), MacNative.Sel("new")), MacNative.Sel("autorelease"));
        MacNative.Send(setup, MacNative.Sel("setWidth:"), (nint)(display.Bounds.Width * display.Scale));
        MacNative.Send(setup, MacNative.Sel("setHeight:"), (nint)(display.Bounds.Height * display.Scale));
        MacNative.Send(setup, MacNative.Sel("setShowsCursor:"), 0);
        MacNative.Send(manager, MacNative.Sel("captureImageWithFilter:configuration:completionHandler:"), _filter, setup, (nint)Answer());
        var image = Wait();
        if (image == 0) Release(ref _filter); // vielleicht ein abgezogener Bildschirm, beim nächsten Mal neu fragen
        return image;
    }

    private static void Release(ref nint o)
    {
        if (o != 0) MacNative.Send(o, MacNative.Sel("release"));
        o = 0;
    }
}
