using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Agit.Services;

internal static class MacWindowChrome
{
    private const nint NSWindowTitleHidden = 1;
    private const nint NSWindowToolbarStyleUnified = 3;
    private const nint NSTitlebarSeparatorStyleNone = 1;

    public static void ApplyUnifiedToolbar(Window window)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            var nsWindow = ResolveNSWindow(window);
            if (nsWindow == IntPtr.Zero)
            {
                return;
            }

            // Avoid re-creating toolbar if already attached.
            var existingToolbar = objc_msgSend(nsWindow, sel_registerName("toolbar"));
            if (existingToolbar == IntPtr.Zero)
            {
                var nsStringClass = objc_getClass("NSString");
                var identifier = objc_msgSend_String(
                    nsStringClass,
                    sel_registerName("stringWithUTF8String:"),
                    "AgitUnifiedTitlebarToolbar");

                var nsToolbarClass = objc_getClass("NSToolbar");
                var toolbar = objc_msgSend(nsToolbarClass, sel_registerName("alloc"));
                toolbar = objc_msgSend_IntPtr(toolbar, sel_registerName("initWithIdentifier:"), identifier);

                if (toolbar != IntPtr.Zero)
                {
                    objc_msgSend_Bool(toolbar, sel_registerName("setShowsBaselineSeparator:"), false);
                    objc_msgSend_IntPtr(nsWindow, sel_registerName("setToolbar:"), toolbar);
                    objc_msgSend(toolbar, sel_registerName("release"));
                }
            }

            objc_msgSend_NInt(nsWindow, sel_registerName("setToolbarStyle:"), NSWindowToolbarStyleUnified);
            objc_msgSend_NInt(nsWindow, sel_registerName("setTitlebarSeparatorStyle:"), NSTitlebarSeparatorStyleNone);
            objc_msgSend_NInt(nsWindow, sel_registerName("setTitleVisibility:"), NSWindowTitleHidden);
            objc_msgSend_Bool(nsWindow, sel_registerName("setTitlebarAppearsTransparent:"), true);
        }
        catch
        {
            // Fall back silently if AppKit runtime call is unavailable.
        }
    }

    private static IntPtr ResolveNSWindow(Window window)
    {
        var platformHandle = window.TryGetPlatformHandle();
        if (platformHandle is null)
        {
            return IntPtr.Zero;
        }

        if (platformHandle is IMacOSTopLevelPlatformHandle macHandle && macHandle.NSWindow != IntPtr.Zero)
        {
            return macHandle.NSWindow;
        }

        if (platformHandle.Handle == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        if (string.Equals(platformHandle.HandleDescriptor, "NSWindow", StringComparison.Ordinal))
        {
            return platformHandle.Handle;
        }

        if (string.Equals(platformHandle.HandleDescriptor, "NSView", StringComparison.Ordinal))
        {
            return objc_msgSend(platformHandle.Handle, sel_registerName("window"));
        }

        return IntPtr.Zero;
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass")]
    private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend_IntPtr(IntPtr receiver, IntPtr selector, IntPtr arg1);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend_String(
        IntPtr receiver,
        IntPtr selector,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string arg1);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_NInt(IntPtr receiver, IntPtr selector, nint arg1);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_Bool(
        IntPtr receiver,
        IntPtr selector,
        [MarshalAs(UnmanagedType.I1)] bool arg1);
}
