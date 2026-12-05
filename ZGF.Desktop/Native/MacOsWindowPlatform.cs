using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static ZGF.Rendering.Metal.Objc;

namespace ZGF.Desktop;

[SupportedOSPlatform("macos")]
internal sealed unsafe class MacOsWindowPlatform : WindowPlatform
{
    // Fullscreen is macOS's own (toggleFullScreen:): the window gets a Space of its own on its screen, below a notch,
    // with the menu bar and Dock hidden, at the display's mode as it is. AppKit sets the style mask and the frame
    // before toggleFullScreen: returns, the animation following, so the window reads as fullscreen, or not, at once;
    // leaving puts back the frame it had, zoomed or not. The green button and the View menu enter and leave it too.
    public override bool HasOwnFullscreen => true;

    public override bool IsFullscreen(IntPtr nsWindow) =>
        nsWindow != IntPtr.Zero && (GetUnsigned(nsWindow, Sel("styleMask")) & NSWindowStyleMaskFullScreen) != 0;

    public override void EnterFullscreen(IntPtr nsWindow)
    {
        if (nsWindow == IntPtr.Zero || IsFullscreen(nsWindow)) return;
        // GLFW lets only a resizable window take a Space of its own; a fixed-size one is let for this.
        var behavior = GetUnsigned(nsWindow, Sel("collectionBehavior"));
        msg_Void_ULong(nsWindow, Sel("setCollectionBehavior:"),
            (behavior & ~NSWindowCollectionBehaviorFullScreenNone) | NSWindowCollectionBehaviorFullScreenPrimary);
        msg_Void_IntPtr(nsWindow, Sel("toggleFullScreen:"), IntPtr.Zero);
    }

    public override void LeaveFullscreen(IntPtr nsWindow)
    {
        if (!IsFullscreen(nsWindow)) return;
        msg_Void_IntPtr(nsWindow, Sel("toggleFullScreen:"), IntPtr.Zero);
    }

    // The windows whose pinches are watched, by NSWindow, and the content view classes taught to answer them. GLFW's
    // view doesn't implement magnifyWithEvent:, so AppKit would pass a pinch up the responder chain and drop it; the
    // method added to its class hands it to the window it is in. Both are touched only on the main thread.
    private static readonly Dictionary<IntPtr, Action<double>> Magnifying = new();
    private static readonly HashSet<IntPtr> MagnifyingClasses = new();

    // Outside-click capture and the non-client press watch are not implemented here: both need an
    // NSEvent monitor block trampoline. Menus rely on main-window-click and focus-change dismissal.

    // CGFloat for NSWindowLevel etc; on AppKit these are nullable ints exposed as NSInteger.
    private const long NSPopUpMenuWindowLevel = 101;

    // NSWindowCollectionBehavior flags (NSUInteger).
    private const ulong NSWindowCollectionBehaviorTransient = 1UL << 3;
    private const ulong NSWindowCollectionBehaviorIgnoresCycle = 1UL << 6;
    private const ulong NSWindowCollectionBehaviorCanJoinAllSpaces = 1UL << 0;
    private const ulong NSWindowCollectionBehaviorFullScreenPrimary = 1UL << 7;
    private const ulong NSWindowCollectionBehaviorFullScreenNone = 1UL << 9;

    private const long NSWindowAbove = 1;

    // NSWindowStyleMask flags (NSUInteger).
    private const ulong NSWindowStyleMaskResizable = 1UL << 3;
    private const ulong NSWindowStyleMaskFullScreen = 1UL << 14;

    // NSWindowButton values, for the title bar's close, minimize and zoom buttons.
    private static readonly IntPtr[] TitleBarButtons = [0, 1, 2];

    // The windows whose resizing SetInputEnabled turned off, to turn back on: only these, as a window
    // made fixed-size by its app has to stay so.
    private readonly HashSet<IntPtr> _resizingOff = new();

    public override void DecoratePopup(IntPtr nsWindow)
    {
        if (nsWindow == IntPtr.Zero) return;

        // The popup paints its own border and shadow. A window-server shadow would draw a second
        // outline around the window's bounds, the glass rim macOS gives shadowed windows.
        msg_Void_Bool(nsWindow, Sel("setHasShadow:"), false);
        SetLevel(nsWindow, NSPopUpMenuWindowLevel);
        msg_Void_Bool(nsWindow, Sel("setHidesOnDeactivate:"), false);
        msg_Void_ULong(nsWindow, Sel("setCollectionBehavior:"),
            NSWindowCollectionBehaviorTransient
            | NSWindowCollectionBehaviorIgnoresCycle
            | NSWindowCollectionBehaviorCanJoinAllSpaces);
    }

    public override void WatchMagnify(IntPtr nsWindow, Action<double> onMagnify)
    {
        if (nsWindow == IntPtr.Zero) return;

        var view = msg_IntPtr(nsWindow, Sel("contentView"));
        if (view == IntPtr.Zero) return;

        var viewClass = object_getClass(view);
        if (MagnifyingClasses.Add(viewClass))
        {
            delegate* unmanaged<IntPtr, IntPtr, IntPtr, void> handler = &MagnifyWithEvent;
            class_addMethod(viewClass, Sel("magnifyWithEvent:"), (IntPtr)handler, "v@:@");
        }

        Magnifying[nsWindow] = onMagnify;
    }

    public override void UnwatchMagnify(IntPtr nsWindow) => Magnifying.Remove(nsWindow);

    // -[NSView magnifyWithEvent:] on GLFW's content view: the pinch goes to the window the view is in, if watched.
    [UnmanagedCallersOnly]
    private static void MagnifyWithEvent(IntPtr self, IntPtr cmd, IntPtr nsEvent)
    {
        var nsWindow = msg_IntPtr(self, Sel("window"));
        if (!Magnifying.TryGetValue(nsWindow, out var onMagnify)) return;

        onMagnify(msg_Double(nsEvent, Sel("magnification")));
    }

    // AppKit has no EnableWindow. This turns off what the window itself lets the user do: moving,
    // resizing and its title bar buttons. Its content goes on getting clicks, which the app has to
    // ignore, and a click still makes it key.
    public override void SetInputEnabled(IntPtr nsWindow, bool enabled)
    {
        if (nsWindow == IntPtr.Zero) return;

        msg_Void_Bool(nsWindow, Sel("setMovable:"), enabled);
        SetResizable(nsWindow, enabled);
        foreach (var button in TitleBarButtons)
        {
            // A window with no such button answers nil, and a message to nil does nothing.
            var view = msg_IntPtr(nsWindow, Sel("standardWindowButton:"), button);
            msg_Void_Bool(view, Sel("setEnabled:"), enabled);
        }
    }

    private void SetResizable(IntPtr nsWindow, bool resizable)
    {
        var mask = GetUnsigned(nsWindow, Sel("styleMask"));
        if (resizable)
        {
            if (_resizingOff.Remove(nsWindow))
                msg_Void_ULong(nsWindow, Sel("setStyleMask:"), mask | NSWindowStyleMaskResizable);
            return;
        }

        var canTurnOff = (mask & NSWindowStyleMaskResizable) != 0 && (mask & NSWindowStyleMaskFullScreen) == 0;
        if (!canTurnOff) return;
        _resizingOff.Add(nsWindow);
        msg_Void_ULong(nsWindow, Sel("setStyleMask:"), mask & ~NSWindowStyleMaskResizable);
    }

    // Keeps the window above its owner, as an owned window on Windows is, and also moves it along
    // with its owner, which SetInputEnabled keeps the user from dragging meanwhile. AppKit shows a
    // hidden window the moment it is added, so call this once the window has something to show.
    // Hiding or closing the window detaches it again.
    public override void SetOwner(IntPtr nsWindow, IntPtr owner)
    {
        if (nsWindow == IntPtr.Zero || owner == IntPtr.Zero) return;
        AddChildWindow(owner, Sel("addChildWindow:ordered:"), nsWindow, NSWindowAbove);
    }

    public override void SetTitleBarTheme(IntPtr nsWindow, bool dark)
    {
        if (nsWindow == IntPtr.Zero) return;

        // [window setAppearance:[NSAppearance appearanceNamed:@"NSAppearanceName(Dark)Aqua"]]
        var name = NSString(dark ? "NSAppearanceNameDarkAqua" : "NSAppearanceNameAqua");
        var appearance = msg_IntPtr(Class("NSAppearance"), Sel("appearanceNamed:"), name);
        msg_Void_IntPtr(nsWindow, Sel("setAppearance:"), appearance);
    }

    // Builds an autoreleased NSString from a managed string via
    // +[NSString stringWithUTF8String:].
    private static IntPtr NSString(string value)
    {
        var utf8 = Marshal.StringToHGlobalAnsi(value);
        try
        {
            return msg_IntPtr(Class("NSString"), Sel("stringWithUTF8String:"), utf8);
        }
        finally
        {
            Marshal.FreeHGlobal(utf8);
        }
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SetLevel(IntPtr receiver, IntPtr selector, long level);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern ulong GetUnsigned(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void AddChildWindow(IntPtr receiver, IntPtr selector, IntPtr child, long order);

    private static void SetLevel(IntPtr nsWindow, long level)
    {
        SetLevel(nsWindow, Sel("setLevel:"), level);
    }
}
