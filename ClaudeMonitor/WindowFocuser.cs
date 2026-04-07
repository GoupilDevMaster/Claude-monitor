using System.Runtime.InteropServices;

namespace ClaudeMonitor;

/// <summary>
/// Focuses the terminal window that hosts a given process.
/// Walks up the parent chain until a visible window is found.
/// </summary>
public static class WindowFocuser
{
    // ── P/Invoke ─────────────────────────────────────────────────────────────
    [DllImport("user32.dll")]
    public static extern bool ShowWindowAsync(HandleRef hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll")]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll")]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    private const int  SW_RESTORE         = 9;
    private const int  SW_SHOW = 5;
    private const int  SW_SHOWNOACTIVATE  = 4;
    private const uint TH32CS_SNAPPROCESS = 0x2;

    // ── Public API ───────────────────────────────────────────────────────────

    /// <summary>
    /// Brings to foreground the terminal window that owns <paramref name="pid"/>.
    /// Walks up to 8 levels of parent processes.
    /// Returns true if a window was found and focused.
    /// </summary>
    public static bool Focus(int pid)
    {
        var parents = BuildParentMap();

        int current = pid;
        for (int depth = 0; depth < 8; depth++)
        {
            IntPtr hwnd = FindMainWindow(current);
            if (hwnd != IntPtr.Zero)
            {
                ForceToForeground(hwnd);
                AppLog.Write($"[FOCUS] focused pid={current} hwnd={hwnd} (depth={depth} from pid={pid})");
                return true;
            }

            if (!parents.TryGetValue(current, out int parent) || parent <= 1)
                break;

            current = parent;
        }

        AppLog.Write($"[FOCUS] no window found for pid={pid}");
        return false;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Reliably brings a window to the foreground on modern Windows.
    /// Windows blocks SetForegroundWindow from background processes;
    /// borrowing the foreground thread's input queue bypasses the restriction.
    /// </summary>
    private static void ForceToForeground(IntPtr hwnd)
    {
        IntPtr fgHwnd    = GetForegroundWindow();
        uint   fgThread  = GetWindowThreadProcessId(fgHwnd, out _);
        uint   ourThread = GetCurrentThreadId();

        bool attached = fgThread != ourThread &&
                        AttachThreadInput(fgThread, ourThread, true);
        try
        {
            ShowWindowAsync(new HandleRef(null, hwnd), 11);
            ShowWindowAsync(new HandleRef(null, hwnd), 10);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
                AttachThreadInput(fgThread, ourThread, false);
        }
    }

    private static Dictionary<int, int> BuildParentMap()
    {
        var map = new Dictionary<int, int>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32First(snap, ref entry)) return map;
            do
            {
                map[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
            }
            while (Process32Next(snap, ref entry));
        }
        finally { CloseHandle(snap); }

        return map;
    }

    private static IntPtr FindMainWindow(int pid)
    {
        IntPtr result = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            GetWindowThreadProcessId(hWnd, out uint wPid);
            if ((int)wPid == pid)
            {
                result = hWnd;
                return false; // stop enumeration
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }
}
