using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace ClaudeMonitor;

public static class HookHub
{
    public static WebApplication Build(InstanceStore store, int port = 9731)
    {
        var builder = WebApplication.CreateBuilder();

        builder.Logging.ClearProviders();

        var app = builder.Build();

        app.Urls.Add($"http://localhost:{port}");

        app.MapPost("/hook", async (HttpContext ctx) =>
        {
            try
            {
                using var reader = new System.IO.StreamReader(ctx.Request.Body);
                var body = await reader.ReadToEndAsync();

                var payload = JsonSerializer.Deserialize<HookPayload>(
                    body,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (payload != null)
                    store.Apply(payload);
            }
            catch
            {
                // Silently ignore malformed payloads
            }

            return Results.Json(new { ok = true });
        });

        app.MapGet("/state", () =>
        {
            var active = store.GetActive();
            return Results.Json(active);
        });

        app.MapGet("/health", () =>
        {
            var count = store.GetActive().Count;
            return Results.Json(new { ok = true, instances = count });
        });

        return app;
    }
}
