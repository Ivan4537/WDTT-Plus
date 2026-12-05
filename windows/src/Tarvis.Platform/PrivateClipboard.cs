using System.Runtime.InteropServices;
using System.Text;
using System.Security.Cryptography;

namespace Tarvis.Platform;

public static class PrivateClipboard
{
    // Win32 clipboard data survives CLI exit. Set the documented history/cloud exclusions before text.
    public static bool Copy(string text)
    {
        if (text.Length is < 1 or > 512 || text.Any(char.IsControl)) return false;
        nint owner = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, 0, 0, 0, 0);
        if (owner == 0) return false;
        bool opened = false;
        try
        {
            if (!(opened = OpenClipboard(owner)) || !EmptyClipboard()) return false;
            foreach (string format in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            {
                uint id = RegisterClipboardFormatW(format);
                if (id == 0 || !Put(id, new byte[4])) { EmptyClipboard(); return false; }
            }
            if (!Put(13, Encoding.Unicode.GetBytes(text + '\0'))) { EmptyClipboard(); return false; }
            return true;
        }
        finally { if (opened) CloseClipboard(); DestroyWindow(owner); }
    }
    private static bool Put(uint format, byte[] bytes)
    {
        nint handle = GlobalAlloc(0x42, (nuint)bytes.Length);
        try
        {
            if (handle == 0) return false;
            nint pointer = GlobalLock(handle);
            if (pointer == 0) return false;
            try { Marshal.Copy(bytes, 0, pointer, bytes.Length); } finally { GlobalUnlock(handle); }
            if (SetClipboardData(format, handle) == 0) return false;
            handle = 0; return true; // Ownership transferred to Windows.
        }
        finally { CryptographicOperations.ZeroMemory(bytes); if (handle != 0) GlobalFree(handle); }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
