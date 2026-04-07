using System.Collections.Concurrent;
using System.Management;

namespace ClaudeMonitor;

/// <summary>
/// Subscribes to WMI creation/deletion events for node.exe claude-code processes.
/// Replaces the polling approach in SchedulePidResolution and WatchdogLoop.
/// </summary>
public sealed class ProcessWatcher : IDisposable
{
    /// <summary>Fired when a node.exe claude-code process is detected (pid, cwd).</summary>
    public event Action<int, string>? ProcessDiscovered;

    /// <summary>Fired when any process exits (pid).</summary>
    public event Action<int>? ProcessExited;

    // CWD (normalized) → PID for processes discovered before the hook arrived
    private readonly ConcurrentDictionary<string, int> _pendingByPath = new();

    // PID → parentPid for recently discovered claude processes (live events)
    private readonly ConcurrentDictionary<int, int> _recentClaudePids = new();

    private readonly ManagementEventWatcher _createWatcher;
    private readonly ManagementEventWatcher _deleteWatcher;

    /// <summary>
    /// One-shot scan of already-running node.exe claude-code processes.
    /// Fires ProcessDiscovered for each match found, exactly like the live watcher would.
    /// Filters out launcher/shim processes (e.g. Volta) whose PID is the parent of another candidate.
    /// </summary>
    public void ScanExisting()
    {
        AppLog.Write("[SCAN-INIT] démarrage");
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, ParentProcessId, CommandLine FROM Win32_Process WHERE Name LIKE '%node%'");

            var candidates = new List<(int pid, int parentPid, string cwd)>();

            foreach (ManagementObject obj in searcher.Get())
            {
                try
                {
                    if (obj["ProcessId"] is not uint pidRaw) continue;
                    int pid = (int)pidRaw;
                    int parentPid = obj["ParentProcessId"] is uint ppRaw ? (int)ppRaw : 0;

                    string cmd = obj["CommandLine"]?.ToString() ?? "";
                    bool isClaude = cmd.Contains("@anthropic-ai", StringComparison.OrdinalIgnoreCase) ||
                                    cmd.Contains("claude-code",    StringComparison.OrdinalIgnoreCase);

                    AppLog.Write($"[SCAN-INIT] pid={pid} parent={parentPid} claude={isClaude} cmd={Truncate(cmd, 120)}");
                    if (!isClaude) continue;

                    string? cwd = PidResolver.GetWorkingDirectory(pid);
                    AppLog.Write($"[SCAN-INIT] pid={pid} cwd={cwd ?? "(null)"}");
                    if (string.IsNullOrEmpty(cwd)) continue;

                    candidates.Add((pid, parentPid, cwd));
                }
                catch (Exception ex) { AppLog.Write($"[SCAN-INIT] erreur process: {ex.Message}"); }
            }

            // Filter out shims: any candidate whose PID is the parent of another candidate
            var candidatePids = new HashSet<int>(candidates.Select(c => c.pid));
            var parentPids    = new HashSet<int>(candidates.Select(c => c.parentPid));
            var filtered = candidates.Where(c => !parentPids.Contains(c.pid)).ToList();

            AppLog.Write($"[SCAN-INIT] {candidates.Count} candidat(s), {filtered.Count} après filtre shim");

            foreach (var (pid, _, cwd) in filtered)
            {
                _pendingByPath[Normalize(cwd)] = pid;
                ProcessDiscovered?.Invoke(pid, cwd);
            }
        }
        catch (Exception ex) { AppLog.Write($"[SCAN-INIT] erreur WMI: {ex.Message}"); }

        AppLog.Write("[SCAN-INIT] terminé");
    }

    public ProcessWatcher()
    {
        _createWatcher = new ManagementEventWatcher(new WqlEventQuery(
            "SELECT * FROM __InstanceCreationEvent WITHIN 2 " +
            "WHERE TargetInstance ISA 'Win32_Process' " +
            "AND TargetInstance.Name LIKE '%node%'"));
        _createWatcher.EventArrived += OnProcessCreated;
        _createWatcher.Start();

        _deleteWatcher = new ManagementEventWatcher(new WqlEventQuery(
            "SELECT * FROM __InstanceDeletionEvent WITHIN 2 " +
            "WHERE TargetInstance ISA 'Win32_Process'"));
        _deleteWatcher.EventArrived += OnProcessDeleted;
        _deleteWatcher.Start();
    }

    /// <summary>
    /// Returns and removes the PID for a given CWD if already discovered, or null.
    /// </summary>
    public int? ClaimPid(string cwd)
    {
        if (_pendingByPath.TryRemove(Normalize(cwd), out int pid))
            return pid;
        return null;
    }

    private void OnProcessCreated(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var target = (ManagementBaseObject)e.NewEvent["TargetInstance"];
            if (target["ProcessId"] is not uint pidRaw) return;
            int pid = (int)pidRaw;
            int parentPid = target["ParentProcessId"] is uint ppRaw ? (int)ppRaw : 0;

            string cmd = target["CommandLine"]?.ToString() ?? "";

            bool isClaude = cmd.Contains("@anthropic-ai", StringComparison.OrdinalIgnoreCase) ||
                            cmd.Contains("claude-code",    StringComparison.OrdinalIgnoreCase);

            AppLog.Write($"[WMI-CREATE] node.exe pid={pid} parent={parentPid} claude={isClaude} cmd={Truncate(cmd, 120)}");

            if (!isClaude) return;

            string? cwd = PidResolver.GetWorkingDirectory(pid);
            AppLog.Write($"[WMI-CREATE] pid={pid} cwd={cwd ?? "(null)"}");

            if (string.IsNullOrEmpty(cwd)) return;

            // Register this PID with its parent for shim detection
            _recentClaudePids[pid] = parentPid;

            // If this process's parent is itself a known claude candidate → parent is a shim.
            // Remove the parent's pending entry so its provisional session won't be created.
            if (parentPid > 0 && _recentClaudePids.ContainsKey(parentPid))
            {
                AppLog.Write($"[WMI-CREATE] pid={parentPid} est un shim parent de pid={pid}, ignoré");
                // Remove parent from pending so InstanceStore won't see it (or will ignore it)
                foreach (var key in _pendingByPath.Where(kv => kv.Value == parentPid).Select(kv => kv.Key).ToList())
                    _pendingByPath.TryRemove(key, out _);
                // Note: if a provisional session was already created for the parent,
                // InstanceStore.OnProcessDiscovered Case 2a will prevent a duplicate for the child.
            }

            _pendingByPath[Normalize(cwd)] = pid;
            ProcessDiscovered?.Invoke(pid, cwd);
        }
        catch (Exception ex) { AppLog.Write($"[WMI-CREATE] error: {ex.Message}"); }
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    private void OnProcessDeleted(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var target = (ManagementBaseObject)e.NewEvent["TargetInstance"];
            if (target["ProcessId"] is not uint pidRaw) return;
            int pid = (int)pidRaw;
            _recentClaudePids.TryRemove(pid, out _);
            ProcessExited?.Invoke(pid);
        }
        catch { }
    }

    private static string Normalize(string path) =>
        path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    public void Dispose()
    {
        _createWatcher.Stop();
        _createWatcher.Dispose();
        _deleteWatcher.Stop();
        _deleteWatcher.Dispose();
    }
}
