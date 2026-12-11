using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;

namespace WireguardManager.App;

/// <summary>
/// Native macOS NSStatusBar tray icon via Objective-C runtime P/Invoke.
/// Avalonia 11.2.5's Avalonia.Native AvnTrayIcon does not expose a click callback on macOS
/// (and AvaloniaNativeMenuExporter throws ArgumentException when TrayIcon.Menu is replaced).
/// This wrapper delivers:
///   - Left-click: fires Clicked directly (opens/closes the Genie mini window)
///   - Right-click: pops up a lightweight native NSMenu on demand without swallowing left-clicks
///   - Exact screen anchor coordinates of the NSStatusItem for the Genie funnel animation
/// </summary>
internal sealed class MacOsStatusItem : IDisposable
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";
    private const string AppKitLib = "/System/Library/Frameworks/AppKit.framework/AppKit";

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint { public double X; public double Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGSize { public double Width; public double Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect { public CGPoint Origin; public CGSize Size; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ObjCActionDelegate(IntPtr self, IntPtr cmd, IntPtr sender);

    [DllImport(ObjCLib)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjCLib)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjCLib)] private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, UIntPtr extraBytes);
    [DllImport(ObjCLib)] private static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(ObjCLib)] private static extern bool class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, string types);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend_IntPtr(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend_IntPtr_Double(IntPtr receiver, IntPtr selector, double arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend_IntPtr_IntPtr(IntPtr receiver, IntPtr selector, IntPtr arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend_IntPtr_IntPtr_UIntPtr(IntPtr receiver, IntPtr selector, IntPtr arg1, UIntPtr arg2);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend_IntPtr_IntPtr_IntPtr_IntPtr(IntPtr receiver, IntPtr selector, IntPtr arg1, IntPtr arg2, IntPtr arg3);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend_IntPtr_UIntPtr(IntPtr receiver, IntPtr selector, UIntPtr arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend_Void_IntPtr(IntPtr receiver, IntPtr selector, IntPtr arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend_Void_CGSize(IntPtr receiver, IntPtr selector, CGSize arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend_Void_ULong(IntPtr receiver, IntPtr selector, ulong arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend_Void_Long(IntPtr receiver, IntPtr selector, long arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend_Void_Bool(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool arg1);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend_Void(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern ulong MsgSend_ULong(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern double MsgSend_Double(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern CGRect MsgSend_CGRect(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend_stret")]
    private static extern void MsgSend_CGRect_Stret(out CGRect result, IntPtr receiver, IntPtr selector);

    // Keep static references so GC never collects native callback delegates
    private static readonly object TargetClassLock = new();
    private static IntPtr _targetClass;
    private static ObjCActionDelegate? _trayClickDelegate;
    private static ObjCActionDelegate? _menuItemDelegate;
    private static MacOsStatusItem? _activeInstance;

    private IntPtr _statusItem;
    private IntPtr _targetInstance;
    private IntPtr _idleImage;
    private IntPtr _activeImage;
    private bool _disposed;

    private readonly Action _onLeftClick;
    private readonly Func<IReadOnlyList<MenuEntry>> _buildContextMenu;
    private readonly Dictionary<long, Action> _menuHandlers = new();

    internal sealed record MenuEntry(string Title, Action? OnClick, bool IsSeparator = false, bool IsEnabled = true, bool IsChecked = false);

    private MacOsStatusItem(
        byte[]? idlePng,
        byte[]? activePng,
        string tooltip,
        Action onLeftClick,
        Func<IReadOnlyList<MenuEntry>> buildContextMenu)
    {
        _onLeftClick = onLeftClick;
        _buildContextMenu = buildContextMenu;

        EnsureTargetClass();
        _activeInstance = this;

        var statusBarCls = objc_getClass("NSStatusBar");
        var statusBar = MsgSend_IntPtr(statusBarCls, sel_registerName("systemStatusBar"));
        // NSVariableStatusItemLength = -1.0
        _statusItem = MsgSend_IntPtr_Double(statusBar, sel_registerName("statusItemWithLength:"), -1.0);
        if (_statusItem == IntPtr.Zero)
            throw new InvalidOperationException("NSStatusBar.statusItemWithLength returned nil.");
        MsgSend_IntPtr(_statusItem, sel_registerName("retain"));

        _idleImage = CreateNsImage(idlePng);
        _activeImage = CreateNsImage(activePng);

        var button = GetButton();
        if (button != IntPtr.Zero)
        {
            if (_idleImage != IntPtr.Zero)
                MsgSend_Void_IntPtr(button, sel_registerName("setImage:"), _idleImage);

            SetToolTip(tooltip);

            _targetInstance = MsgSend_IntPtr(MsgSend_IntPtr(_targetClass, sel_registerName("alloc")), sel_registerName("init"));
            MsgSend_Void_IntPtr(button, sel_registerName("setTarget:"), _targetInstance);
            MsgSend_Void_IntPtr(button, sel_registerName("setAction:"), sel_registerName("onWgmTrayClick:"));
            // NSEventMaskLeftMouseUp (1<<2) | NSEventMaskRightMouseUp (1<<4)
            MsgSend_Void_ULong(button, sel_registerName("sendActionOn:"), (1UL << 2) | (1UL << 4));
        }
    }

    public static MacOsStatusItem? TryCreate(
        byte[]? idlePng,
        byte[]? activePng,
        string tooltip,
        Action onLeftClick,
        Func<IReadOnlyList<MenuEntry>> buildContextMenu)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return null;
        try
        {
            return new MacOsStatusItem(idlePng, activePng, tooltip, onLeftClick, buildContextMenu);
        }
        catch (Exception ex)
        {
            Program.WriteCrashLog("MacOsStatusItem.TryCreate", ex);
            return null;
        }
    }

    private static void EnsureTargetClass()
    {
        lock (TargetClassLock)
        {
            if (_targetClass != IntPtr.Zero)
                return;

            var existing = objc_getClass("WgmMacStatusTarget");
            if (existing != IntPtr.Zero)
            {
                _targetClass = existing;
                return;
            }

            var nsObject = objc_getClass("NSObject");
            var cls = objc_allocateClassPair(nsObject, "WgmMacStatusTarget", UIntPtr.Zero);

            _trayClickDelegate = OnNativeTrayClick;
            _menuItemDelegate = OnNativeMenuItemClick;

            class_addMethod(cls, sel_registerName("onWgmTrayClick:"),
                Marshal.GetFunctionPointerForDelegate(_trayClickDelegate), "v@:@");
            class_addMethod(cls, sel_registerName("onWgmMenuItem:"),
                Marshal.GetFunctionPointerForDelegate(_menuItemDelegate), "v@:@");

            objc_registerClassPair(cls);
            _targetClass = cls;
        }
    }

    private static void OnNativeTrayClick(IntPtr self, IntPtr cmd, IntPtr sender)
    {
        var inst = _activeInstance;
        if (inst is null || inst._disposed) return;

        try
        {
            bool isRightClick = false;
            var nsAppCls = objc_getClass("NSApplication");
            var app = MsgSend_IntPtr(nsAppCls, sel_registerName("sharedApplication"));
            if (app != IntPtr.Zero)
            {
                var ev = MsgSend_IntPtr(app, sel_registerName("currentEvent"));
                if (ev != IntPtr.Zero)
                {
                    ulong evType = MsgSend_ULong(ev, sel_registerName("type"));
                    ulong modFlags = MsgSend_ULong(ev, sel_registerName("modifierFlags"));
                    // NSEventTypeRightMouseDown=3, NSEventTypeRightMouseUp=4, NSEventModifierFlagControl=1<<18
                    isRightClick = evType is 3 or 4 || (modFlags & (1UL << 18)) != 0;
                }
            }

            if (isRightClick)
                Dispatcher.UIThread.Post(inst.ShowContextMenu);
            else
                Dispatcher.UIThread.Post(inst._onLeftClick);
        }
        catch (Exception ex)
        {
            Program.WriteCrashLog("MacOsStatusItem.OnNativeTrayClick", ex);
        }
    }

    private static void OnNativeMenuItemClick(IntPtr self, IntPtr cmd, IntPtr sender)
    {
        var inst = _activeInstance;
        if (inst is null || inst._disposed || sender == IntPtr.Zero) return;

        try
        {
            long tag = (long)MsgSend_ULong(sender, sel_registerName("tag"));
            if (inst._menuHandlers.TryGetValue(tag, out var handler))
                Dispatcher.UIThread.Post(handler);
        }
        catch (Exception ex)
        {
            Program.WriteCrashLog("MacOsStatusItem.OnNativeMenuItemClick", ex);
        }
    }

    private void ShowContextMenu()
    {
        if (_disposed || _statusItem == IntPtr.Zero) return;
        try
        {
            _menuHandlers.Clear();
            var entries = _buildContextMenu();

            var menuCls = objc_getClass("NSMenu");
            var itemCls = objc_getClass("NSMenuItem");
            var menu = MsgSend_IntPtr(MsgSend_IntPtr(menuCls, sel_registerName("alloc")), sel_registerName("init"));
            MsgSend_Void_Bool(menu, sel_registerName("setAutoenablesItems:"), false);

            long nextTag = 1;
            var emptyStr = CreateNsString("");
            var actionSel = sel_registerName("onWgmMenuItem:");

            foreach (var e in entries)
            {
                IntPtr mi;
                if (e.IsSeparator)
                {
                    mi = MsgSend_IntPtr(itemCls, sel_registerName("separatorItem"));
                }
                else
                {
                    var titleNs = CreateNsString(e.Title);
                    mi = MsgSend_IntPtr_IntPtr_IntPtr_IntPtr(
                        MsgSend_IntPtr(itemCls, sel_registerName("alloc")),
                        sel_registerName("initWithTitle:action:keyEquivalent:"),
                        titleNs,
                        e.OnClick is not null ? actionSel : IntPtr.Zero,
                        emptyStr);

                    MsgSend_Void_Bool(mi, sel_registerName("setEnabled:"), e.IsEnabled);
                    if (e.IsChecked)
                        MsgSend_Void_Long(mi, sel_registerName("setState:"), 1);

                    if (e.OnClick is not null)
                    {
                        long tag = nextTag++;
                        _menuHandlers[tag] = e.OnClick;
                        MsgSend_Void_Long(mi, sel_registerName("setTag:"), tag);
                        MsgSend_Void_IntPtr(mi, sel_registerName("setTarget:"), _targetInstance);
                    }
                }

                MsgSend_Void_IntPtr(menu, sel_registerName("addItem:"), mi);
                if (!e.IsSeparator)
                    MsgSend_Void(mi, sel_registerName("release"));
            }

            // Temporarily pop up the context menu without permanently setting statusItem.menu
            MsgSend_Void_IntPtr(_statusItem, sel_registerName("popUpStatusItemMenu:"), menu);
            MsgSend_Void(menu, sel_registerName("release"));
        }
        catch (Exception ex)
        {
            Program.WriteCrashLog("MacOsStatusItem.ShowContextMenu", ex);
        }
    }

    public void SetActive(bool active, string tooltip)
    {
        if (_disposed || _statusItem == IntPtr.Zero) return;
        try
        {
            var button = GetButton();
            if (button == IntPtr.Zero) return;
            var img = active ? (_activeImage != IntPtr.Zero ? _activeImage : _idleImage) : _idleImage;
            if (img != IntPtr.Zero)
                MsgSend_Void_IntPtr(button, sel_registerName("setImage:"), img);
            SetToolTip(tooltip);
        }
        catch (Exception ex)
        {
            Program.WriteCrashLog("MacOsStatusItem.SetActive", ex);
        }
    }

    public PixelPoint? TryGetAnchorPixelPoint(double fallbackScaling)
    {
        if (_disposed || _statusItem == IntPtr.Zero) return null;
        try
        {
            var button = GetButton();
            if (button == IntPtr.Zero) return null;
            var btnWin = MsgSend_IntPtr(button, sel_registerName("window"));
            if (btnWin == IntPtr.Zero) return null;

            var btnFrame = GetCGRect(btnWin, sel_registerName("frame"));
            if (btnFrame.Size.Width <= 0 || btnFrame.Origin.X <= 1.0) return null;

            // Primary screen (index 0) defines global AppKit -> top-left CG coordinate conversion
            var screenCls = objc_getClass("NSScreen");
            var screens = MsgSend_IntPtr(screenCls, sel_registerName("screens"));
            if (screens == IntPtr.Zero) return null;
            ulong count = MsgSend_ULong(screens, sel_registerName("count"));
            if (count == 0) return null;

            var primaryScreen = MsgSend_IntPtr_UIntPtr(screens, sel_registerName("objectAtIndex:"), UIntPtr.Zero);
            var primaryFrame = GetCGRect(primaryScreen, sel_registerName("frame"));
            double scale = MsgSend_Double(primaryScreen, sel_registerName("backingScaleFactor"));
            if (scale <= 0.1) scale = fallbackScaling;

            double centerX = (btnFrame.Origin.X + btnFrame.Size.Width * 0.5) * scale;
            double bottomY = (primaryFrame.Size.Height - btnFrame.Origin.Y) * scale;
            return new PixelPoint((int)Math.Round(centerX), (int)Math.Round(bottomY));
        }
        catch
        {
            return null;
        }
    }

    public static void ActivateApplication()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return;
        try
        {
            var nsAppCls = objc_getClass("NSApplication");
            var app = MsgSend_IntPtr(nsAppCls, sel_registerName("sharedApplication"));
            if (app != IntPtr.Zero)
                MsgSend_Void_Bool(app, sel_registerName("activateIgnoringOtherApps:"), true);
        }
        catch { }
    }

    private IntPtr GetButton()
        => _statusItem != IntPtr.Zero ? MsgSend_IntPtr(_statusItem, sel_registerName("button")) : IntPtr.Zero;

    private void SetToolTip(string tooltip)
    {
        var button = GetButton();
        if (button == IntPtr.Zero) return;
        var nsStr = CreateNsString(tooltip);
        MsgSend_Void_IntPtr(button, sel_registerName("setToolTip:"), nsStr);
    }

    private static IntPtr CreateNsString(string text)
    {
        var nsStringCls = objc_getClass("NSString");
        var utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            return MsgSend_IntPtr_IntPtr(nsStringCls, sel_registerName("stringWithUTF8String:"), utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    private static IntPtr CreateNsImage(byte[]? pngBytes)
    {
        if (pngBytes is null || pngBytes.Length == 0) return IntPtr.Zero;
        var handle = GCHandle.Alloc(pngBytes, GCHandleType.Pinned);
        try
        {
            var dataCls = objc_getClass("NSData");
            var data = MsgSend_IntPtr_IntPtr_UIntPtr(
                dataCls,
                sel_registerName("dataWithBytes:length:"),
                handle.AddrOfPinnedObject(),
                (UIntPtr)pngBytes.Length);
            if (data == IntPtr.Zero) return IntPtr.Zero;

            var imgCls = objc_getClass("NSImage");
            var img = MsgSend_IntPtr_IntPtr(
                MsgSend_IntPtr(imgCls, sel_registerName("alloc")),
                sel_registerName("initWithData:"),
                data);
            if (img != IntPtr.Zero)
                MsgSend_Void_CGSize(img, sel_registerName("setSize:"), new CGSize { Width = 18, Height = 18 });
            return img;
        }
        finally
        {
            handle.Free();
        }
    }

    private static CGRect GetCGRect(IntPtr obj, IntPtr sel)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            MsgSend_CGRect_Stret(out var rect, obj, sel);
            return rect;
        }
        return MsgSend_CGRect(obj, sel);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(_activeInstance, this))
            _activeInstance = null;

        try
        {
            if (_statusItem != IntPtr.Zero)
            {
                var statusBar = MsgSend_IntPtr(objc_getClass("NSStatusBar"), sel_registerName("systemStatusBar"));
                MsgSend_Void_IntPtr(statusBar, sel_registerName("removeStatusItem:"), _statusItem);
                MsgSend_Void(_statusItem, sel_registerName("release"));
                _statusItem = IntPtr.Zero;
            }
            if (_idleImage != IntPtr.Zero) { MsgSend_Void(_idleImage, sel_registerName("release")); _idleImage = IntPtr.Zero; }
            if (_activeImage != IntPtr.Zero) { MsgSend_Void(_activeImage, sel_registerName("release")); _activeImage = IntPtr.Zero; }
            if (_targetInstance != IntPtr.Zero) { MsgSend_Void(_targetInstance, sel_registerName("release")); _targetInstance = IntPtr.Zero; }
        }
        catch
        {
            // Ignore cleanup errors during shutdown
        }
    }
}
