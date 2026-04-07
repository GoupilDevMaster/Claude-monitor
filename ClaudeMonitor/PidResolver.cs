using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeMonitor;

public static class PidResolver
{
    // ── P/Invoke ────────────────────────────────────────────────────────────

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int    processInformationClass,   // 0 = ProcessBasicInformation
        ref    ProcessBasicInformation processInformation,
        int    processInformationLength,
        out    int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwAccess, bool bInherit, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(
        IntPtr hProcess, IntPtr lpBase, byte[] lpBuf, int nSize, out int nRead);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr Reserved3;
    }

    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint PROCESS_VM_READ           = 0x0010;

    private static readonly int _selfPid = Process.GetCurrentProcess().Id;

    // ── Public API ──────────────────────────────────────────────────────────

    public static int Resolve(string cwd)
    {
        string target = Normalize(cwd);

        int bestPid = 0;

        foreach (int pid in GetCandidatePids())
        {
            try
            {
                string? procCwd = GetWorkingDirectory(pid);
                if (procCwd != null && Normalize(procCwd) == target)
                {
                    if (pid > bestPid) bestPid = pid;
                }
            }
            catch { /* process may have exited */ }
        }

        return bestPid;
    }

    // ── Candidate discovery ─────────────────────────────────────────────────

    private static List<int> GetCandidatePids()
    {
        var result = new HashSet<int>();

        // Claude Code sur Windows = node.exe lancé par un shim npm
        // La cmdline contient le chemin npm global : ...\@anthropic-ai\claude-code\...
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name LIKE '%node%'");

            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["ProcessId"] is not uint pid) continue;
                if ((int)pid == _selfPid) continue;

                string cmd = obj["CommandLine"]?.ToString() ?? "";

                if (cmd.Contains("@anthropic-ai", StringComparison.OrdinalIgnoreCase) ||
                    cmd.Contains("claude-code",    StringComparison.OrdinalIgnoreCase))
                {
                    result.Add((int)pid);
                }
            }
        }
        catch { /* WMI unavailable */ }

        return result.ToList();
    }

    // ── CWD via PEB ─────────────────────────────────────────────────────────

    /// <summary>
    /// Reads the current working directory of a process by walking:
    ///   PEB → ProcessParameters → CurrentDirectory.DosPath
    /// Works on both 32-bit and 64-bit processes (same-bitness as this process).
    /// </summary>
    public static string? GetWorkingDirectory(int pid)
    {
        IntPtr hProcess = OpenProcess(
            PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);

        if (hProcess == IntPtr.Zero) return null;

        try
        {
            // 1. Get PEB address
            var pbi = new ProcessBasicInformation();
            int status = NtQueryInformationProcess(
                hProcess, 0, ref pbi,
                Marshal.SizeOf<ProcessBasicInformation>(), out _);

            if (status != 0 || pbi.PebBaseAddress == IntPtr.Zero) return null;

            // 2. Read the ProcessParameters pointer from PEB
            //    64-bit: PEB+0x20   32-bit: PEB+0x10
            int ppOffset = IntPtr.Size == 8 ? 0x20 : 0x10;
            IntPtr processParams = ReadPointer(hProcess,
                IntPtr.Add(pbi.PebBaseAddress, ppOffset));
            if (processParams == IntPtr.Zero) return null;

            // 3. Read CurrentDirectory (CURDIR) from ProcessParameters
            //    64-bit: +0x38   32-bit: +0x24
            //    CURDIR = { UNICODE_STRING DosPath; HANDLE Handle; }
            //    UNICODE_STRING = { USHORT Length; USHORT MaxLen; [4-pad on x64]; PWSTR Buffer; }
            int cwdOffset = IntPtr.Size == 8 ? 0x38 : 0x24;
            IntPtr cwdBase = IntPtr.Add(processParams, cwdOffset);

            // Read Length (2 bytes)
            byte[] lenBuf = new byte[2];
            if (!ReadProcessMemory(hProcess, cwdBase, lenBuf, 2, out _)) return null;
            ushort byteLen = BitConverter.ToUInt16(lenBuf, 0);
            if (byteLen == 0) return null;

            // Read Buffer pointer: at +8 on x64, +4 on x86
            int bufPtrOffset = IntPtr.Size == 8 ? 8 : 4;
            IntPtr bufPtr = ReadPointer(hProcess,
                IntPtr.Add(cwdBase, bufPtrOffset));
            if (bufPtr == IntPtr.Zero) return null;

            // 4. Read the UTF-16 string
            byte[] strBuf = new byte[byteLen];
            if (!ReadProcessMemory(hProcess, bufPtr, strBuf, byteLen, out _)) return null;

            return Encoding.Unicode.GetString(strBuf).TrimEnd('\\', '/');
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static IntPtr ReadPointer(IntPtr hProcess, IntPtr addr)
    {
        byte[] buf = new byte[IntPtr.Size];
        if (!ReadProcessMemory(hProcess, addr, buf, buf.Length, out _))
            return IntPtr.Zero;

        return IntPtr.Size == 8
            ? new IntPtr(BitConverter.ToInt64(buf, 0))
            : new IntPtr(BitConverter.ToInt32(buf, 0));
    }

    private static string Normalize(string path) =>
        path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
}
