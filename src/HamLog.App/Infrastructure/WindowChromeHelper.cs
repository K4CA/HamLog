using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace HamLog.App.Infrastructure;

public static class WindowChromeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Applies the Windows dark frame and rounded corners to a custom-chrome window.</summary>
    public static void ApplyDarkWindowFrame(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var dark = 1;
            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            {
                const int legacyImmersiveDarkMode = 19;
                DwmSetWindowAttribute(handle, legacyImmersiveDarkMode, ref dark, sizeof(int));
            }

            // DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2. Ignored on Windows 10.
            const int cornerPreference = 33;
            var round = 2;
            DwmSetWindowAttribute(handle, cornerPreference, ref round, sizeof(int));
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }
}
