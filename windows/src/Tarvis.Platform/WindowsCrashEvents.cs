using System.Runtime.InteropServices;
using Tarvis.Core;

namespace Tarvis.Platform;

public static class WindowsCrashEvents
{
    public static (string State, IReadOnlyList<ApplicationCrash> Crashes) Read()
    {
        try { return ReadLocal(); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or System.ComponentModel.Win32Exception)
        { return ("недоступен", []); }
    }
    private static (string State, IReadOnlyList<ApplicationCrash> Crashes) ReadLocal()
    {
        // Fixed local read, three events at most, no event messages, paths, SIDs or computer name.
        const string filter = "*[System[(EventID=1000) and TimeCreated[timediff(@SystemTime)<=604800000]] and EventData[Data[@Name='AppName']='Tarvis.App.exe']]";
        nint query = EvtQuery(0, "Application", filter, 0x201); // Channel path, reverse order.
        if (query == 0) return ("недоступен", []);
        var crashes = new List<ApplicationCrash>();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                nint[] events = new nint[1];
                if (!EvtNext(query, 1, events, 100, 0, out int count))
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error != 259) return (error == 1460 ? "время чтения истекло; результат неполный" : "прочитан частично; ошибка доступа к событиям", crashes);
                    break;
                }
                if (count != 1) return ("результат чтения неполный", crashes);
                try
                {
                    _ = EvtRender(0, events[0], 1, 0, 0, out int required, out _);
                    if (required is < 2 or > 65536) continue;
                    nint buffer = Marshal.AllocHGlobal(required);
                    try
                    {
                        if (EvtRender(0, events[0], 1, required, buffer, out _, out _) &&
                            SupportDiagnostics.ParseCrash(Marshal.PtrToStringUni(buffer) ?? "") is { } crash) crashes.Add(crash);
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                finally { _ = EvtClose(events[0]); }
            }
            return ("прочитан; события только Tarvis.App.exe", crashes);
        }
        finally { _ = EvtClose(query); }
    }
    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint EvtQuery(nint session, string path, string query, int flags);
    [DllImport("wevtapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(nint query, int size, nint[] events, int timeout, int flags, out int returned);
    [DllImport("wevtapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(nint context, nint fragment, int flags, int size, nint buffer, out int used, out int count);
    [DllImport("wevtapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EvtClose(nint handle);
}
