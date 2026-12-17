// dotnet run --project tests/WindowsDisplay -c Release
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

internal static class CurtainBounds
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, [Out] int[] bounds);

    [STAThread]
    private static void Main()
    {
        BridgeChecks.RunAsync().GetAwaiter().GetResult();
        // Exercise the actual WPF HWND without showing a curtain or installing input hooks.
        var controller = Assembly.Load("RemoteDesk").GetType("RemoteDesk.PrivacyCurtainController", true);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var window = (Window)controller.GetMethod("CreateCurtainWindow", flags).Invoke(null, null);
        try
        {
            var sync = controller.GetMethod("SyncVirtualBounds", flags).CreateDelegate<Action<Window>>();
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
            var source = HwndSource.FromHwnd(hwnd);
            IntPtr Shrink(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
            {
                if (msg == 0x0046) // WM_WINDOWPOSCHANGING, force 80% coverage
                {
                    Marshal.WriteInt32(l, 2 * IntPtr.Size + 8, width * 4 / 5);
                    Marshal.WriteInt32(l, 2 * IntPtr.Size + 12, height * 4 / 5);
                }
                return IntPtr.Zero;
            }

            source.AddHook(Shrink);
            bool rejected = false;
            try { sync(window); }
            catch (InvalidOperationException) { rejected = true; }
            source.RemoveHook(Shrink);
            if (!rejected) throw new Exception("Partial coverage was accepted.");

            sync(window);
            var rect = new int[4];
            if (!GetWindowRect(hwnd, rect) || rect[0] != GetSystemMetrics(76) || rect[1] != GetSystemMetrics(77) ||
                rect[2] - rect[0] != width || rect[3] - rect[1] != height)
                throw new Exception("Curtain did not recover full virtual desktop coverage.");
            Console.WriteLine($"PASS curtain coverage {width}x{height}");
        }
        finally
        {
            window.Close();
        }
    }
}
