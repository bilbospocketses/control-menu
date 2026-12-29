using Microsoft.Extensions.Logging;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>Keeps what is logged.</summary>
internal class ListLogger : ILogger
{
    public List<(LogLevel Level, string Text, Exception? Error)> Entries { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception), exception));
}

/// <summary>The same for a page, which asks for the logger of its own type.</summary>
internal sealed class ListLogger<T> : ListLogger, ILogger<T>;
