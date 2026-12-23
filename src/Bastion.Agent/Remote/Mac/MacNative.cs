using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Mac;

[StructLayout(LayoutKind.Sequential)] internal record struct CGPoint(double X, double Y);
[StructLayout(LayoutKind.Sequential)] internal record struct CGRect(double X, double Y, double Width, double Height);

/// <summary>Die nötigen Funktionen von macOS. Alles, was eine Funktion mit „Copy“ oder „Create“ im Namen liefert, muss wieder freigegeben werden.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class MacNative
{
    private const string Frameworks = "/System/Library/Frameworks/";
    private const string Graphics = Frameworks + "CoreGraphics.framework/CoreGraphics", Foundation = Frameworks + "CoreFoundation.framework/CoreFoundation";
    private const string Services = Frameworks + "ApplicationServices.framework/ApplicationServices", Carbon = Frameworks + "Carbon.framework/Carbon";
    private const string System = "/usr/lib/libSystem.B.dylib", Objc = "/usr/lib/libobjc.A.dylib";

    // ---- Bildschirme ----
    [LibraryImport(Graphics)] public static partial int CGGetActiveDisplayList(uint max, uint* displays, out uint count);
    [LibraryImport(Graphics)] public static partial CGRect CGDisplayBounds(uint display);
    [LibraryImport(Graphics)] public static partial uint CGMainDisplayID();
    [LibraryImport(Graphics)] public static partial nint CGDisplayCopyDisplayMode(uint display);
    [LibraryImport(Graphics)] public static partial nuint CGDisplayModeGetPixelWidth(nint mode);
    [LibraryImport(Graphics)] public static partial void CGDisplayModeRelease(nint mode);
    [LibraryImport(Graphics)] public static partial nint CGDisplayCreateImage(uint display);
    [LibraryImport(Graphics)] public static partial void CGImageRelease(nint image);
    [LibraryImport(Graphics)] public static partial nint CGColorSpaceCreateDeviceRGB();
    [LibraryImport(Graphics)] public static partial void CGColorSpaceRelease(nint space);
    [LibraryImport(Graphics)] public static partial nint CGBitmapContextCreate(void* data, nuint width, nuint height, nuint bits, nuint stride, nint space, uint info);
    [LibraryImport(Graphics)] public static partial void CGContextRelease(nint context);
    [LibraryImport(Graphics)] public static partial void CGContextDrawImage(nint context, CGRect target, nint image);
    [LibraryImport(Graphics)] public static partial void CGContextFlush(nint context);
    [LibraryImport(Graphics)] public static partial nint CGSessionCopyCurrentDictionary();

    // ---- Freigaben ----
    [LibraryImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] public static partial bool CGPreflightScreenCaptureAccess();
    [LibraryImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] public static partial bool CGRequestScreenCaptureAccess();
    [LibraryImport(Services)] [return: MarshalAs(UnmanagedType.I1)] public static partial bool AXIsProcessTrusted();
    [LibraryImport(Services)] [return: MarshalAs(UnmanagedType.I1)] public static partial bool AXIsProcessTrustedWithOptions(nint options);

    // ---- Eingaben ----
    [LibraryImport(Graphics)] public static partial nint CGEventSourceCreate(int state);
    [LibraryImport(Graphics)] public static partial nint CGEventCreate(nint source);
    [LibraryImport(Graphics)] public static partial CGPoint CGEventGetLocation(nint e);
    [LibraryImport(Graphics)] public static partial nint CGEventCreateMouseEvent(nint source, uint type, CGPoint at, uint button);
    [LibraryImport(Graphics)] public static partial nint CGEventCreateKeyboardEvent(nint source, ushort key, [MarshalAs(UnmanagedType.I1)] bool down);
    [LibraryImport(Graphics)] public static partial nint CGEventCreateScrollWheelEvent2(nint source, uint unit, uint count, int wheel1, int wheel2, int wheel3);
    [LibraryImport(Graphics)] public static partial void CGEventKeyboardSetUnicodeString(nint e, nuint length, char* text);
    [LibraryImport(Graphics)] public static partial void CGEventSetIntegerValueField(nint e, uint field, long value);
    [LibraryImport(Graphics)] public static partial ulong CGEventGetFlags(nint e);
    [LibraryImport(Graphics)] public static partial void CGEventSetFlags(nint e, ulong flags);
    [LibraryImport(Graphics)] public static partial void CGEventPost(uint tap, nint e);
    [LibraryImport(Carbon)] public static partial byte LMGetKbdType();
    [LibraryImport(Carbon)] public static partial uint KBGetLayoutType(short type);

    // ---- Grundlagen ----
    [LibraryImport(Foundation)] public static partial void CFRelease(nint value);
    [LibraryImport(Foundation, StringMarshalling = StringMarshalling.Utf8)] public static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    [LibraryImport(Foundation)] public static partial nint CFDictionaryGetValue(nint dictionary, nint key);
    [LibraryImport(Foundation)] public static partial byte CFBooleanGetValue(nint value);
    [LibraryImport(Foundation)] public static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallbacks, nint valueCallbacks);

    [LibraryImport(System)] public static partial uint getuid();
    [LibraryImport(System)] public static partial int kill(int pid, int signal);
    [LibraryImport(System, StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] public static partial int chown(string path, uint user, uint group);
    [LibraryImport(System)] public static partial int proc_pidpath(int pid, byte* buffer, uint size);

    // ---- Objective-C ----
    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)] public static partial nint objc_getClass(string name);
    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)] public static partial nint sel_registerName(string name);
    [LibraryImport(Objc)] public static partial nint objc_autoreleasePoolPush();
    [LibraryImport(Objc)] public static partial void objc_autoreleasePoolPop(nint pool);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] public static partial nint Send(nint target, nint selector);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] public static partial nint Send(nint target, nint selector, nint a);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] public static partial nint Send(nint target, nint selector, nint a, nint b);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] public static partial nint Send(nint target, nint selector, nint a, nint b, nint c);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] public static partial CGPoint SendPoint(nint target, nint selector);

    public static nint Sel(string name) => sel_registerName(name);

    public static nint CFString(string text) => CFStringCreateWithCString(0, text, 0x08000100 /* UTF-8 */);

    /// <summary>NSString, solange der umgebende Autorelease-Pool besteht.</summary>
    public static nint NSString(string text)
    {
        var s = CFString(text);
        return s == 0 ? 0 : Send(s, Sel("autorelease"));
    }

    public static string? Text(nint s) => s == 0 ? null : Marshal.PtrToStringUTF8(Send(s, Sel("UTF8String")));

    /// <summary>Sitzt der Benutzer dieses Programms gerade am Bildschirm? Beim schnellen Benutzerwechsel tut er das nicht.</summary>
    public static bool OnConsole()
    {
        var session = CGSessionCopyCurrentDictionary();
        if (session == 0) return false;
        var key = CFString("kCGSSessionOnConsoleKey");
        try { return CFDictionaryGetValue(session, key) is not 0 and var value && CFBooleanGetValue(value) != 0; }
        finally { CFRelease(key); CFRelease(session); }
    }

    /// <summary>Fragt nach der Freigabe für Maus und Tastatur. Das trägt das Programm in die Liste ein (ab 27.3 unter die zuletzt angefragten) und zeigt den Hinweis von macOS.</summary>
    public static void AskForInput()
    {
        if (!NativeLibrary.TryLoad(Services, out var services) || !NativeLibrary.TryLoad(Foundation, out var foundation)) return;
        var key = *(nint*)NativeLibrary.GetExport(services, "kAXTrustedCheckOptionPrompt");
        var yes = *(nint*)NativeLibrary.GetExport(foundation, "kCFBooleanTrue");
        var options = CFDictionaryCreate(0, &key, &yes, 1, NativeLibrary.GetExport(foundation, "kCFTypeDictionaryKeyCallBacks"), NativeLibrary.GetExport(foundation, "kCFTypeDictionaryValueCallBacks"));
        AXIsProcessTrustedWithOptions(options);
        CFRelease(options);
    }

    public static string PathOf(int pid)
    {
        var buffer = stackalloc byte[4096];
        var length = proc_pidpath(pid, buffer, 4096);
        return length <= 0 ? "" : global::System.Text.Encoding.UTF8.GetString(buffer, length);
    }
}
