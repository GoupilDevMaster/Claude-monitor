using System.Collections.Concurrent;
using System.IO;
using System.Management;

namespace ClaudeMonitor;

public class InstanceStore : IDisposable
{
    private readonly ConcurrentDictionary<string, InstanceState> _instances = new();

    // normalizedCwd → sessionId for hook-created sessions waiting on a PID
    private readonly ConcurrentDictionary<string, string> _pendingSessions = new();

    private readonly ProcessWatcher _watcher;

    public event Action? Changed;

    public InstanceStore()
    {
        _watcher = new ProcessWatcher();
        _watcher.ProcessDiscovered += OnProcessDiscovered;
        _watcher.ProcessExited     += OnProcessExited;
        Task.Run(WatchdogLoop);
    }

    /// <summary>
    /// Scans already-running processes + rescans sessions without PID.
    /// Safe to call any time after Changed has been subscribed.
    /// </summary>
    public void Refresh()
    {
        Task.Run(() =>
        {
            _watcher.ScanExisting();
            RescanPids();
        });
    }

    public void Apply(HookPayload payload)
    {
        AppLog.Write($"[HOOK] {payload.HookEventName} session={payload.SessionId} cwd={payload.Cwd}");

        // Absorb any WMI-provisional session for the same CWD so the widget entry
        // transitions seamlessly to the real session (PID already known).
        string wmiKey = "wmi:" + Normalize(payload.Cwd ?? "");
        int inheritedPid = 0;
        if (_instances.TryRemove(wmiKey, out var wmiState))
        {
            lock (wmiState) { inheritedPid = wmiState.Pid; }
            AppLog.Write($"[HOOK] absorbed wmi session, inherited pid={inheritedPid}");
        }

        bool isNew = !_instances.ContainsKey(payload.SessionId);

        var state = _instances.GetOrAdd(payload.SessionId, id => new InstanceState
        {
            SessionId = id,
            Cwd = payload.Cwd ?? "",
            Pid = inheritedPid
        });

        lock (state)
        {
            state.LastSeen = DateTime.UtcNow;
            if (!string.IsNullOrEmpty(payload.Cwd))
                state.Cwd = payload.Cwd;

            // Inherit PID even if the state already existed (rare race case)
            if (inheritedPid > 0 && state.Pid == 0)
                state.Pid = inheritedPid;

            if (isNew && state.Pid == 0)
                TryAssignPid(state);

            switch (payload.HookEventName)
            {
                case "SessionStart":
                    state.Status = ClaudeStatus.Idle;
                    state.Message = "";
                    break;

                case "UserPromptSubmit":
                    state.Status = ClaudeStatus.Running;
                    state.Message = Truncate(payload.Message ?? "", 60);
                    break;

                case "PreToolUse":
                    state.Status = ClaudeStatus.Running;
                    state.Message = BuildPreToolMessage(payload);
                    break;

                case "PermissionRequest":
                    state.Status = ClaudeStatus.Question;
                    state.Message = "Permission requested";
                    break;

                case "PostToolUse":
                    state.Status = ClaudeStatus.Running;
                    state.Message = "";
                    break;

                case "PostToolUseFailure":
                    state.Status = payload.IsInterrupt ? ClaudeStatus.Idle : ClaudeStatus.Running;
                    state.Message = "";
                    break;

                case "Notification":
                    switch (payload.NotificationType)
                    {
                        case "idle_prompt":
                            state.Status = ClaudeStatus.Idle;
                            state.Message = "";
                            break;
                        case "permission_prompt":
                        case "elicitation_dialog":
                            state.Status = ClaudeStatus.Question;
                            state.Message = "Permission requested";
                            break;
                        case "auth_success":
                            state.Status = ClaudeStatus.Running;
                            state.Message = "";
                            break;
                    }
                    break;

                case "SubagentStart":
                    state.Status = ClaudeStatus.Running;
                    state.Message = "Agent";
                    break;

                case "SubagentStop":
                    state.Status = ClaudeStatus.Running;
                    state.Message = "";
                    break;

                case "Stop":
                    state.Status = ClaudeStatus.Idle;
                    state.Message = Truncate(payload.LastAssistantMessage ?? "", 60);
                    break;

                case "PreCompact":
                    state.Status = ClaudeStatus.Running;
                    state.Message = "";
                    break;

                case "PostCompact":
                    state.Status = ClaudeStatus.Idle;
                    state.Message = "";
                    break;

                case "ConfigChange":
                    // Ignore — do not modify state
                    break;

                case "SessionEnd":
                    MarkDead(payload.SessionId);
                    return;
            }
        }

        Changed?.Invoke();
    }

    public List<InstanceState> GetActive() =>
        _instances.Values
            .Where(s => s.Status != ClaudeStatus.Dead)
            .OrderBy(s => s.Cwd)
            .ToList();

    public void MarkDead(string sessionId)
    {
        if (_instances.TryGetValue(sessionId, out var state))
        {
            lock (state)
            {
                state.Status = ClaudeStatus.Dead;
                state.LastSeen = DateTime.UtcNow;
            }
            Changed?.Invoke();
        }
    }

    // ── WMI event handlers ──────────────────────────────────────────────────

    private void OnProcessDiscovered(int pid, string cwd)
    {
        string key = Normalize(cwd);
        AppLog.Write($"[DISCOVERED] pid={pid} cwd={cwd} key={key}");

        // Remove any wmi: provisional session whose PID is the parent of this new process.
        // This cleans up Volta-style shim sessions before they appear in the widget.
        int parentPid = GetParentPid(pid);
        if (parentPid > 0)
        {
            foreach (var (id, state) in _instances)
            {
                if (id.StartsWith("wmi:") && state.Pid == parentPid)
                {
                    AppLog.Write($"[DISCOVERED] suppression du shim provisoire session={id} parentPid={parentPid}");
                    MarkDead(id);
                    break;
                }
            }
        }

        // Case 1: a hook-created session is already waiting for this PID
        if (_pendingSessions.TryRemove(key, out string? sessionId) &&
            _instances.TryGetValue(sessionId, out var waiting))
        {
            AppLog.Write($"[DISCOVERED] matched pending session={sessionId}");
            lock (waiting) { waiting.Pid = pid; }
            Changed?.Invoke();
            return;
        }

        // Case 2: no session waiting yet.

        // 2a. If a real (hook-created) session already covers this CWD, just update its PID.
        var realSession = _instances.Values.FirstOrDefault(
            s => !s.SessionId.StartsWith("wmi:") &&
                 s.Status != ClaudeStatus.Dead &&
                 Normalize(s.Cwd) == key);
        if (realSession != null)
        {
            AppLog.Write($"[DISCOVERED] real session exists, updating pid={pid}");
            lock (realSession) { if (realSession.Pid == 0) realSession.Pid = pid; }
            return;
        }

        // 2b. Create a provisional entry so the widget shows before any hook arrives.
        //     Also claim the pid from ProcessWatcher to keep _pendingByPath clean.
        _watcher.ClaimPid(cwd);

        string wmiId = "wmi:" + key;
        bool added = false;
        _instances.GetOrAdd(wmiId, _ =>
        {
            added = true;
            return new InstanceState
            {
                SessionId = wmiId,
                Cwd = cwd,
                Pid = pid,
                Status = ClaudeStatus.Idle,
                LastSeen = DateTime.UtcNow
            };
        });

        if (added)
        {
            AppLog.Write($"[DISCOVERED] created provisional session wmi:{key}");
            Changed?.Invoke();
        }
    }

    private void OnProcessExited(int pid)
    {
        foreach (var (id, state) in _instances)
        {
            bool changed = false;
            lock (state)
            {
                if (state.Pid == pid && state.Status != ClaudeStatus.Dead)
                {
                    state.Status = ClaudeStatus.Dead;
                    state.LastSeen = DateTime.UtcNow;
                    changed = true;
                }
            }
            if (changed)
            {
                AppLog.Write($"[EXITED] pid={pid} session={id}");
                Changed?.Invoke();
                return;
            }
        }
    }

    // ── PID assignment ──────────────────────────────────────────────────────

    private void TryAssignPid(InstanceState state)
    {
        // Case 1: process already discovered by the watcher before the hook arrived
        int? pid = _watcher.ClaimPid(state.Cwd);
        AppLog.Write($"[PID] ClaimPid cwd={state.Cwd} → {pid?.ToString() ?? "null"}");
        if (pid.HasValue)
        {
            state.Pid = pid.Value;   // caller holds lock(state)
            return;
        }

        // Case 2: register for future notification from ProcessDiscovered event
        _pendingSessions[Normalize(state.Cwd)] = state.SessionId;

        // Fallback: try immediate WMI resolve in background in case the process
        // already existed and the WMI creation event was missed
        string cwd = state.Cwd;
        string sessionId = state.SessionId;
        Task.Run(() =>
        {
            int fallbackPid = PidResolver.Resolve(cwd);
            AppLog.Write($"[FALLBACK] session={sessionId} cwd={cwd} pid={fallbackPid}");
            if (fallbackPid > 0 &&
                _pendingSessions.TryRemove(Normalize(cwd), out _) &&
                _instances.TryGetValue(sessionId, out var s))
            {
                lock (s) { s.Pid = fallbackPid; }
                Changed?.Invoke();
            }
        });
    }

    // ── Watchdog — cleanup only ─────────────────────────────────────────────

    private async Task WatchdogLoop()
    {
        while (true)
        {
            await Task.Delay(5000);

            var now = DateTime.UtcNow;
            bool anyChange = false;

            foreach (var (id, state) in _instances)
            {
                lock (state)
                {
                    if (state.Status == ClaudeStatus.Dead)
                    {
                        if ((now - state.LastSeen).TotalSeconds > 60)
                        {
                            _instances.TryRemove(id, out _);
                            anyChange = true;
                        }
                        continue;
                    }

                    // Fallback: sessions with no PID for > 30s (watcher may have missed the event)
                    if (state.Pid == 0 && (now - state.LastSeen).TotalSeconds > 30)
                    {
                        state.Status = ClaudeStatus.Dead;
                        state.LastSeen = now;
                        anyChange = true;
                    }
                }
            }

            if (anyChange) Changed?.Invoke();
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string BuildPreToolMessage(HookPayload payload)
    {
        string tool = payload.ToolName ?? "";

        if (tool == "Bash")
        {
            string cmd = payload.GetBashCommand() ?? "";
            if (string.IsNullOrWhiteSpace(cmd)) return "Bash";

            string firstToken = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

            if (firstToken.StartsWith("./") || firstToken.StartsWith("/") ||
                firstToken.StartsWith("\\") ||
                (firstToken.Length > 1 && firstToken[1] == ':'))
            {
                return Path.GetFileName(firstToken.TrimEnd('/', '\\'));
            }

            return firstToken;
        }

        if (tool.StartsWith("mcp__"))
        {
            var parts = tool.Split("__");
            string segment = parts.Length > 1 ? parts[1] : tool;
            return $"MCP: {segment}";
        }

        return tool;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max];

    /// <summary>
    /// Force-rescans all active sessions with no PID using WMI (fallback for missed WMI events).
    /// </summary>
    public void RescanPids()
    {
        var pending = _instances.Values
            .Where(s => s.Status != ClaudeStatus.Dead && s.Pid == 0)
            .ToList();

        AppLog.Write($"[RESCAN] {pending.Count} session(s) sans PID");

        foreach (var state in pending)
        {
            string cwd = state.Cwd;
            string sessionId = state.SessionId;
            Task.Run(() =>
            {
                int pid = PidResolver.Resolve(cwd);
                AppLog.Write($"[RESCAN] session={sessionId} cwd={cwd} pid={pid}");
                if (pid > 0 &&
                    _pendingSessions.TryRemove(Normalize(cwd), out _) &&
                    _instances.TryGetValue(sessionId, out var s))
                {
                    lock (s) { s.Pid = pid; }
                    Changed?.Invoke();
                }
            });
        }
    }

    private static string Normalize(string path) =>
        path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    /// <summary>Returns the parent PID of the given process via WMI, or 0 on failure.</summary>
    private static int GetParentPid(int pid)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT ParentProcessId FROM Win32_Process WHERE ProcessId = {pid}");
            foreach (ManagementObject obj in searcher.Get())
                if (obj["ParentProcessId"] is uint ppRaw)
                    return (int)ppRaw;
        }
        catch { }
        return 0;
    }

    public void Dispose() => _watcher.Dispose();
}
