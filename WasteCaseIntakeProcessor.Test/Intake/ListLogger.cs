using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;

namespace WasteCaseIntakeProcessor.Test.Intake;

internal sealed class ListLoggerProvider : ILoggerProvider
{
    internal List<string> Messages { get; } = [];

    public ILogger CreateLogger(string categoryName) => new ListLogger(Messages);

    public void Dispose() { }
}

internal sealed class ListLogger(List<string> messages) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        if (formatter is null)
            return;

        messages.Add(formatter(state, exception));
    }
}

internal sealed class ListSink : ILogEventSink
{
    internal List<string> Messages { get; } = [];

    public void Emit(LogEvent logEvent) => Messages.Add(logEvent.RenderMessage());
}
