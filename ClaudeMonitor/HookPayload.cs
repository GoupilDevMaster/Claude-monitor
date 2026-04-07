using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeMonitor;

public class HookPayload
{
    [JsonPropertyName("session_id")]
    public string SessionId { get; set; } = "";

    [JsonPropertyName("hook_event_name")]
    public string HookEventName { get; set; } = "";

    [JsonPropertyName("cwd")]
    public string Cwd { get; set; } = "";

    [JsonPropertyName("tool_name")]
    public string? ToolName { get; set; }

    [JsonPropertyName("tool_input")]
    public JsonElement? ToolInput { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("notification_type")]
    public string? NotificationType { get; set; }

    [JsonPropertyName("last_assistant_message")]
    public string? LastAssistantMessage { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("is_interrupt")]
    public bool IsInterrupt { get; set; }

    [JsonPropertyName("stop_hook_active")]
    public bool StopHookActive { get; set; }

    [JsonPropertyName("agent_type")]
    public string? AgentType { get; set; }

    public string? GetBashCommand()
    {
        if (ToolInput is not { } ti) return null;
        if (ti.ValueKind != JsonValueKind.Object) return null;
        if (ti.TryGetProperty("command", out var cmd))
            return cmd.GetString();
        return null;
    }
}
