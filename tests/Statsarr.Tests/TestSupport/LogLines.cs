using Microsoft.Extensions.Logging;

namespace Statsarr.Tests.TestSupport;

/// <summary>Keeps the text of what was logged.</summary>
internal sealed class LogLines<TService> : List<string>, ILogger<TService>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) => Add(format(state, error));
}
