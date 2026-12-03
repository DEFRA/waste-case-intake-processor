using System.Collections.Concurrent;
using System.Text.Json;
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
    /// <summary>A page of declarations with a status, each with its JSON as the client would return it.</summary>
    public static ComplianceDeclarationsPage Page(int count, int total, int page = 1) =>
        Of(
            total,
            page,
            [
                .. Enumerable
                    .Range(0, count)
                    .Select(i => $$"""{ "id": "declaration-{{page}}-{{i}}", "version": 1, "status": "Submitted" }"""),
            ]
        );

    /// <summary>A page built from each declaration's JSON, parsed as the client parses it.</summary>
    public static ComplianceDeclarationsPage Of(int total, int page, params string[] declarations)
    {
        var json = declarations.Select(declaration => JsonDocument.Parse(declaration).RootElement.Clone()).ToList();
        return new ComplianceDeclarationsPage(
            [.. json.Select(element => element.Deserialize<ComplianceDeclaration>(JsonSerializerOptions.Web)!)],
            total,
            page,
            ComplianceDeclarationSearch.MaximumPageSize
        )
        {
            ReceivedJson = json,
        };
    }
}
