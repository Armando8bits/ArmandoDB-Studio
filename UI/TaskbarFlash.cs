using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MySmdb;

/// <summary>
/// Parpadeo del botón de una ventana en la barra de tareas, para avisar de que terminó algo largo mientras se
/// estaba en otra aplicación. Para solo cuando la ventana pasa a primer plano.
/// </summary>
public static class TaskbarFlash
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    // FLASHW_TRAY: el botón de la barra de tareas. FLASHW_TIMERNOFG: hasta que la ventana pase a primer plano.
    private const uint Tray = 0x2, UntilForeground = 0xC;

    public static void Flash(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = handle,
            Flags = Tray | UntilForeground,
            Count = uint.MaxValue,
        };
        try { FlashWindowEx(ref info); } catch { }
    }
}
