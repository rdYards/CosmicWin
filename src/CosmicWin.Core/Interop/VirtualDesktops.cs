using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CosmicWin.Core.Interop;

/// <summary>
/// What CosmicWin knows about Windows' own virtual desktops (Task View). Windows owns
/// them: it creates, switches and removes them, and CosmicWin only asks where things are.
///
/// Questions about a window go through the documented <c>IVirtualDesktopManager</c> shell
/// interface. Windows has no documented way to list desktops or name the current one, so
/// those two answers are read from the per-user registry values Explorer keeps for itself
/// (read-only). Everything here answers "don't know" instead of throwing, and callers treat
/// that as "one desktop".
/// </summary>
public static class VirtualDesktops
{
    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    private static readonly Guid ClsidVirtualDesktopManager = new("aa509086-5ca9-4c25-8f95-589d3c07b48a");
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";

    private static IVirtualDesktopManager? _manager;
    private static bool _triedToCreate;

    private static IVirtualDesktopManager? Manager
    {
        get
        {
            if (_triedToCreate) return _manager;
            _triedToCreate = true;
            try
            {
                var type = Type.GetTypeFromCLSID(ClsidVirtualDesktopManager, throwOnError: false);
                _manager = type == null ? null : Activator.CreateInstance(type) as IVirtualDesktopManager;
            }
            catch (Exception ex)
            {
                Logger.Instance.Warn($"Virtual desktops are not available ({ex.GetType().Name}: {ex.Message}); treating the session as one desktop");
            }
            return _manager;
        }
    }

    /// <summary>The desktop a top-level window is on, or null if Windows does not say.</summary>
    public static Guid? DesktopOf(IntPtr hwnd)
    {
        try
        {
            var manager = Manager;
            if (manager == null || hwnd == IntPtr.Zero) return null;
            return manager.GetWindowDesktopId(hwnd, out var id) == 0 && id != Guid.Empty ? id : null;
        }
        catch (Exception ex)
        {
            Logger.Instance.LogOnce(Logger.Level.DEBUG, "vd-desktopof|" + ex.GetType().Name,
                $"GetWindowDesktopId failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Whether a top-level window is on the desktop in view, or null if Windows does not say.</summary>
    public static bool? IsOnCurrent(IntPtr hwnd)
    {
        try
        {
            var manager = Manager;
            if (manager == null || hwnd == IntPtr.Zero) return null;
            return manager.IsWindowOnCurrentVirtualDesktop(hwnd, out bool onCurrent) == 0 ? onCurrent : null;
        }
        catch (Exception ex)
        {
            Logger.Instance.LogOnce(Logger.Level.DEBUG, "vd-oncurrent|" + ex.GetType().Name,
                $"IsWindowOnCurrentVirtualDesktop failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The desktops in Task View order, left to right. Empty when Explorer has not written
    /// the list (a session that never had a second desktop) or it cannot be read.
    /// </summary>
    public static IReadOnlyList<Guid> Order()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ExplorerKey + @"\VirtualDesktops", writable: false);
            return ParseIds(key?.GetValue("VirtualDesktopIDs") as byte[]);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogOnce(Logger.Level.DEBUG, "vd-order|" + ex.GetType().Name,
                $"Could not read the desktop list: {ex.GetType().Name}: {ex.Message}");
            return Array.Empty<Guid>();
        }
    }

    /// <summary>The desktop in view according to Explorer's own record, or null.</summary>
    public static Guid? CurrentFromRegistry()
    {
        try
        {
            // Windows 11 keeps it beside the list; Windows 10 keeps it per logon session.
            using (var key = Registry.CurrentUser.OpenSubKey(ExplorerKey + @"\VirtualDesktops", writable: false))
            {
                if (ParseIds(key?.GetValue("CurrentVirtualDesktop") as byte[]) is { Count: 1 } now) return now[0];
            }

            int session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
            using (var key = Registry.CurrentUser.OpenSubKey($@"{ExplorerKey}\SessionInfo\{session}\VirtualDesktops", writable: false))
            {
                if (ParseIds(key?.GetValue("CurrentVirtualDesktop") as byte[]) is { Count: 1 } now) return now[0];
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.LogOnce(Logger.Level.DEBUG, "vd-current|" + ex.GetType().Name,
                $"Could not read the current desktop: {ex.GetType().Name}: {ex.Message}");
        }
        return null;
    }

    /// <summary>A registry value holding desktop ids back to back, 16 bytes each.</summary>
    public static IReadOnlyList<Guid> ParseIds(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0 || bytes.Length % 16 != 0) return Array.Empty<Guid>();
        var ids = new List<Guid>(bytes.Length / 16);
        for (int i = 0; i < bytes.Length; i += 16)
            ids.Add(new Guid(bytes.AsSpan(i, 16)));
        return ids;
    }

    /// <summary>
    /// How to get from one desktop to desktop number <paramref name="target"/> (0-based)
    /// using only what a person can do from the keyboard: step left or right, or add
    /// desktops at the end (adding one also switches to it).
    /// </summary>
    /// <returns>
    /// Steps to take (negative = left) and desktops to add, or null when the current
    /// desktop cannot be placed in the list and so no route is known.
    /// </returns>
    public static (int Steps, int Create)? Route(IReadOnlyList<Guid> order, Guid current, int target)
    {
        if (target < 0) return null;
        if (order.Count == 0) return (0, target); // a session that has only ever had one desktop

        int from = -1;
        for (int i = 0; i < order.Count; i++)
            if (order[i] == current) { from = i; break; }
        if (from < 0) return null;

        if (target >= order.Count) return (0, target - (order.Count - 1));
        return (target - from, 0);
    }
}
