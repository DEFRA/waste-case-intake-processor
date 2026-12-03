using WasteCaseIntakeProcessor.CsocImport;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class ExtractRunsTests
{
    [Fact]
    public async Task Enqueue_hands_the_runs_over_in_order()
    {
        var runs = new ExtractRuns();
        var first = new ExtractRun("run-1", "operator");
        var second = new ExtractRun("run-2", "operator");

        runs.Enqueue(first);
        runs.Enqueue(second);

        await using var reader = runs.ReadAll(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(first, reader.Current);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(second, reader.Current);
    }
}
