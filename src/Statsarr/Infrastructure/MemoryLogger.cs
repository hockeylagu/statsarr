using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace Statsarr.Infrastructure;

public class LogEntry
{
    public DateTime Timestamp { get; set; }
    public string LogLevel { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public class MemorySink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEntry> _logs = new();
    private readonly int _maxLogs;

    public event Action? OnLogAdded;

    public MemorySink(int maxLogs = 1000)
    {
        _maxLogs = maxLogs;
    }

    public void Emit(LogEvent logEvent)
    {
        // Suppress noisy Blazor framework logs in the UI tracker
        if (logEvent.Properties.TryGetValue("SourceContext", out var sourceContext) &&
            sourceContext.ToString().Contains("Microsoft.AspNetCore.Components.Server"))
        {
            return;
        }

        var entry = new LogEntry
        {
            Timestamp = logEvent.Timestamp.DateTime,
            LogLevel = logEvent.Level.ToString(),
            Category = sourceContext?.ToString().Trim('"') ?? "Global",
            Message = logEvent.RenderMessage()
        };

        if (logEvent.Exception != null)
        {
            entry.Message += Environment.NewLine + logEvent.Exception.ToString();
        }

        _logs.Enqueue(entry);
        while (_logs.Count > _maxLogs)
        {
            _logs.TryDequeue(out _);
        }

        OnLogAdded?.Invoke();
    }

    public IEnumerable<LogEntry> GetLogs() => _logs.ToArray().Reverse();

    public void Clear()
    {
        _logs.Clear();
        OnLogAdded?.Invoke();
    }
}
