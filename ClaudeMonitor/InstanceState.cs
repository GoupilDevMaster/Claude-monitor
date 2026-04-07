namespace ClaudeMonitor;

public enum ClaudeStatus { Idle, Running, Question, Dead }

public class InstanceState
{
    public string       SessionId { get; set; } = "";
    public ClaudeStatus Status    { get; set; } = ClaudeStatus.Idle;
    public string       Message   { get; set; } = "";
    public string       Cwd       { get; set; } = "";
    public int          Pid       { get; set; }
    public DateTime     LastSeen  { get; set; } = DateTime.UtcNow;
}
