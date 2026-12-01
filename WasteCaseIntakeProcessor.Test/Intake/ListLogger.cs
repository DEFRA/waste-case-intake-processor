using Microsoft.Extensions.Logging;

namespace WasteCaseIntakeProcessor.Test.Intake;

internal sealed class ListLoggerProvider : ILoggerProvider
{
    internal List<string> Messages { get; } = [];

    public ILogger CreateLogger(string categoryName) => new ListLogger(Messages);

    public void Dispose()
    { }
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