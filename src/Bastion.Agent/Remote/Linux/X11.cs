using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Linux;

/// <summary>Aufrufe von Xlib und den Erweiterungen XShm, XTest, XFixes und XRandR. Alle liegen auf jedem Gerät mit X11-Desktop.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class X11
{
    private const string X = "libX11.so.6", Ext = "libXext.so.6", Tst = "libXtst.so.6", Fixes = "libXfixes.so.3", Randr = "libXrandr.so.2", C = "libc";

    [LibraryImport(C, StringMarshalling = StringMarshalling.Utf8)] public static partial int setenv(string name, string value, int overwrite);
    [LibraryImport(C)] public static partial void _exit(int code);
    [LibraryImport(C, SetLastError = true)] public static partial int shmget(int key, nint size, int flags);
    [LibraryImport(C, SetLastError = true)] public static partial nint shmat(int id, nint address, int flags);
    [LibraryImport(C)] public static partial int shmdt(nint address);
    [LibraryImport(C)] public static partial int shmctl(int id, int command, byte* buffer);
    public const int IPC_RMID = 0, IPC_SET = 1, IPC_STAT = 2, IPC_CREAT = 0x200;

    [LibraryImport(X)] public static partial int XInitThreads();
    [LibraryImport(X, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XOpenDisplay(string? name);
    [LibraryImport(X)] public static partial int XCloseDisplay(nint display);
    [LibraryImport(X)] public static partial int XDefaultScreen(nint display);
    [LibraryImport(X)] public static partial nuint XDefaultRootWindow(nint display);
    [LibraryImport(X)] public static partial nint XDefaultVisual(nint display, int screen);
    [LibraryImport(X)] public static partial int XDefaultDepth(nint display, int screen);
    [LibraryImport(X)] public static partial int XGetGeometry(nint display, nuint drawable, out nuint root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);
    [LibraryImport(X)] public static partial XImage* XGetImage(nint display, nuint drawable, int x, int y, uint width, uint height, nuint planes, int format);
    [LibraryImport(X)] public static partial int XDestroyImage(XImage* image);
    [LibraryImport(X)] public static partial int XFlush(nint display);
    [LibraryImport(X)] public static partial int XSync(nint display, int discard);
    [LibraryImport(X)] public static partial int XFree(nint data);
    [LibraryImport(X)] public static partial int XPending(nint display);
    [LibraryImport(X)] public static partial int XNextEvent(nint display, XEvent* e);
    [LibraryImport(X)] public static partial int XConnectionNumber(nint display);
    [LibraryImport(X)] public static partial nint XSetErrorHandler(delegate* unmanaged<nint, nint, int> handler);
    [LibraryImport(X)] public static partial nint XSetIOErrorHandler(delegate* unmanaged<nint, int> handler);

    // Tastatur
    [LibraryImport(X)] public static partial int XDisplayKeycodes(nint display, out int min, out int max);
    [LibraryImport(X)] public static partial nuint* XGetKeyboardMapping(nint display, byte first, int count, out int perKeycode);
    [LibraryImport(X)] public static partial int XChangeKeyboardMapping(nint display, int first, int perKeycode, nuint* keysyms, int count);
    [LibraryImport(X)] public static partial int XkbGetState(nint display, uint device, XkbState* state);
    [StructLayout(LayoutKind.Sequential)] public struct XkbState { public byte Group, LockedGroup; public ushort BaseGroup, LatchedGroup; public fixed byte Rest[32]; }

    // Zwischenablage
    [LibraryImport(X)] public static partial nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint border, nuint borderColor, nuint background);
    [LibraryImport(X, StringMarshalling = StringMarshalling.Utf8)] public static partial nuint XInternAtom(nint display, string name, int onlyIfExists);
    [LibraryImport(X)] public static partial int XSetSelectionOwner(nint display, nuint selection, nuint owner, nuint time);
    [LibraryImport(X)] public static partial nuint XGetSelectionOwner(nint display, nuint selection);
    [LibraryImport(X)] public static partial int XConvertSelection(nint display, nuint selection, nuint target, nuint property, nuint requestor, nuint time);
    [LibraryImport(X)] public static partial int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, byte* data, int count);
    [LibraryImport(X)] public static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint type,
        out nuint actualType, out int actualFormat, out nuint items, out nuint after, out byte* data);
    [LibraryImport(X)] public static partial int XSendEvent(nint display, nuint window, int propagate, nint mask, XEvent* e);
    [LibraryImport(X)] public static partial int XSelectInput(nint display, nuint window, nint mask);

    [LibraryImport(Ext)] public static partial int XShmQueryExtension(nint display);
    [LibraryImport(Ext)] public static partial XImage* XShmCreateImage(nint display, nint visual, uint depth, int format, nint data, XShmSegmentInfo* info, uint width, uint height);
    [LibraryImport(Ext)] public static partial int XShmAttach(nint display, XShmSegmentInfo* info);
    [LibraryImport(Ext)] public static partial int XShmDetach(nint display, XShmSegmentInfo* info);
    [LibraryImport(Ext)] public static partial int XShmGetImage(nint display, nuint drawable, XImage* image, int x, int y, nuint planes);

    [LibraryImport(Tst)] public static partial int XTestQueryExtension(nint display, out int eventBase, out int errorBase, out int major, out int minor);
    [LibraryImport(Tst)] public static partial int XTestFakeKeyEvent(nint display, uint keycode, int press, nuint delay);
    [LibraryImport(Tst)] public static partial int XTestFakeButtonEvent(nint display, uint button, int press, nuint delay);
    [LibraryImport(Tst)] public static partial int XTestFakeMotionEvent(nint display, int screen, int x, int y, nuint delay);

    [LibraryImport(Fixes)] public static partial int XFixesQueryExtension(nint display, out int eventBase, out int errorBase);
    [LibraryImport(Fixes)] public static partial XFixesCursorImage* XFixesGetCursorImage(nint display);
    [LibraryImport(Fixes)] public static partial void XFixesSelectSelectionInput(nint display, nuint window, nuint selection, nuint mask);

    [LibraryImport(Randr)] public static partial XRRMonitorInfo* XRRGetMonitors(nint display, nuint window, int active, out int count);
    [LibraryImport(Randr)] public static partial void XRRFreeMonitors(XRRMonitorInfo* monitors);
    [LibraryImport(X)] public static partial nint XGetAtomName(nint display, nuint atom);

    public const int ZPixmap = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct XImage
    {
        public int Width, Height, XOffset, Format;
        public byte* Data;
        public int ByteOrder, BitmapUnit, BitmapBitOrder, BitmapPad, Depth, BytesPerLine, BitsPerPixel;
        public nuint RedMask, GreenMask, BlueMask;
    }

    [StructLayout(LayoutKind.Sequential)] public struct XShmSegmentInfo { public nuint Segment; public int Id; public nint Address; public int ReadOnly; }

    [StructLayout(LayoutKind.Sequential)]
    public struct XFixesCursorImage { public short X, Y; public ushort Width, Height, XHot, YHot; public nuint Serial; public nuint* Pixels; public nuint Atom; public nint Name; }

    [StructLayout(LayoutKind.Sequential)]
    public struct XRRMonitorInfo { public nuint Name; public int Primary, Automatic, Outputs, X, Y, Width, Height, WidthMm, HeightMm; public nuint* OutputList; }

    /// <summary>XEvent ist eine Union mit 24 long.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    public struct XEvent
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(0)] public XSelectionRequest Request;
        [FieldOffset(0)] public XSelectionNotify Notify;
        [FieldOffset(0)] public XProperty Property;
        [FieldOffset(0)] public XFixesSelection Owner;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XSelectionRequest { public int Type; public nuint Serial; public int SendEvent; public nint Display; public nuint Owner, Requestor, Selection, Target, Property, Time; }
    [StructLayout(LayoutKind.Sequential)]
    public struct XSelectionNotify { public int Type; public nuint Serial; public int SendEvent; public nint Display; public nuint Requestor, Selection, Target, Property, Time; }
    [StructLayout(LayoutKind.Sequential)]
    public struct XProperty { public int Type; public nuint Serial; public int SendEvent; public nint Display; public nuint Window, Atom, Time; public int State; }
    [StructLayout(LayoutKind.Sequential)]
    public struct XFixesSelection { public int Type; public nuint Serial; public int SendEvent; public nint Display; public nuint Window; public int Subtype; public nuint Owner, Selection; }

    /// <summary>So endet der Helfer, wenn der X-Server weg ist (abgemeldet, Benutzerwechsel). Der Dienst startet ihn dann neu.</summary>
    public const int ServerGone = ChildProcessLauncher.RestartCode;

    /// <summary>Fehler einzelner Aufrufe dürfen den Helfer nicht beenden, das macht Xlib sonst von sich aus.</summary>
    public static void InstallHandlers()
    {
        XInitThreads();
        XSetErrorHandler(&OnError);
        XSetIOErrorHandler(&OnIoError);
    }

    /// <summary>Den Helfer für einen Neustart auf dem jetzt sichtbaren Bildschirm beenden.</summary>
    public static void Leave() => _exit(ServerGone);

    private static int _errors;
    /// <summary>Zahl der bisher gemeldeten Fehler, um nach einem XSync zu sehen, ob ein Aufruf gescheitert ist.</summary>
    public static int Errors => Volatile.Read(ref _errors);

    [UnmanagedCallersOnly] private static int OnError(nint display, nint error) { Interlocked.Increment(ref _errors); return 0; }
    [UnmanagedCallersOnly] private static int OnIoError(nint display) { _exit(ServerGone); return 0; }
}
