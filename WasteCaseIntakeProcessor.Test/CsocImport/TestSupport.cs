using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

internal sealed class LogCapture<T> : ILogger<T>
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Entries => [.. _entries];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) => _entries.Enqueue((logLevel, formatter(state, exception), exception));
}

internal static class Eventually
{
    public static async Task True(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Timed out waiting: {because}");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}

internal static class Declarations
{
    public static ComplianceDeclarationsPage Page(int count, int total, int page = 1) =>
        new(
            [.. Enumerable.Range(0, count).Select(i => new ComplianceDeclaration($"declaration-{page}-{i}", 1))],
            total,
            page,
            ComplianceDeclarationSearch.MaximumPageSize
        );
}
