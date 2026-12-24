using System.Runtime.InteropServices;
using System.Text;

namespace DhurtaHost.Services;

/// <summary>
/// Finds the folder behind a point or the window in front: the desktop or a File
/// Explorer window. The path always comes from Windows, never from the other device.
/// </summary>
public sealed class DropTargetService
{
    public Task<string?> FolderAtAsync(int x, int y) => Sta.Run(() =>
        FolderOf(GetAncestor(WindowFromPoint(new Point(x, y)), 2)));

    public Task<string?> ForegroundFolderAsync() => Sta.Run(() => FolderOf(GetForegroundWindow()));

    private static string? FolderOf(IntPtr window)
    {
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString() switch
        {
            "Progman" or "WorkerW" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "CabinetWClass" => ExplorerFolder(window),
            _ => null,
        };
    }

    private static string? ExplorerFolder(IntPtr window)
    {
        // With tabs, several entries share one window; the first tab child is the visible one
        var activeTab = FindWindowEx(window, IntPtr.Zero, "ShellTabWindowClass", null);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        foreach (dynamic view in shell.Windows())
        {
            try
            {
                if ((long)view.HWND != window.ToInt64()) continue;
                if (activeTab != IntPtr.Zero && TabOf((object)view) != activeTab) continue;
                string path = view.Document.Folder.Self.Path;
                // "This PC" and similar are not real folders
                return Directory.Exists(path) ? path : null;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException
                or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        }
        return null;
    }

    private static IntPtr TabOf(object view)
    {
        var browserService = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        var browserId = typeof(IShellBrowser).GUID;
        ((IComServiceProvider)view).QueryService(ref browserService, ref browserId, out var browser);
        ((IShellBrowser)browser).GetWindow(out var tab);
        return tab;
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        void QueryService(ref Guid service, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out IntPtr window); // first method, inherited from IOleWindow
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? type, string? title);
}
