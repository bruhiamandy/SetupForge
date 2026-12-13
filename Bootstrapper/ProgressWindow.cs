using System.Runtime.InteropServices;

namespace Forge.Core;

internal sealed partial class ProgressWindow : IDisposable
{
    private readonly nint window;
    private readonly nint text;
    private readonly nint bar;

    internal ProgressWindow(string title)
    {
        var controls = new CommonControls { Size = 8, Classes = 32 };
        InitCommonControlsEx(ref controls);
        window = CreateWindowExW(0, "STATIC", title, 0x10C00000, int.MinValue, int.MinValue, 440, 130, 0, 0, 0, 0);
        text = CreateWindowExW(0, "STATIC", "", 0x50000000, 18, 15, 390, 28, window, 0, 0, 0);
        bar = CreateWindowExW(0, "msctls_progress32", null, 0x50000000, 18, 51, 390, 17, window, 0, 0, 0);
    }

    internal void Set(string message, int percent)
    {
        SetWindowTextW(text, message);
        SendMessageW(bar, 0x402, percent, 0);
        Pump();
    }

    internal void Pump()
    {
        while (PeekMessageW(out var message, 0, 0, 0, 1) != 0)
        {
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
    }

    internal static void Error(string title, string message) => MessageBoxW(0, message, title, 0x10);

    public void Dispose()
    {
        if (window != 0)
            DestroyWindow(window);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommonControls { public uint Size, Classes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [LibraryImport("comctl32.dll")]
    private static partial int InitCommonControlsEx(ref CommonControls controls);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint styleEx, string className, string? title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetWindowTextW(nint window, string text);

    [LibraryImport("user32.dll")]
    private static partial nint SendMessageW(nint window, uint message, nint wparam, nint lparam);

    [LibraryImport("user32.dll")]
    private static partial int PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    private static partial int TranslateMessage(ref Message message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(ref Message message);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint window, string text, string caption, uint type);

    [LibraryImport("user32.dll")]
    private static partial int DestroyWindow(nint window);
}
