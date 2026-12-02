using WasteCaseIntakeProcessor.CsocImport;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class ExtractRunsTests
{
    [Fact]
    public async Task TryStart_when_idle_accepts_a_run_and_hands_it_over()
    {
        var runs = new ExtractRuns();

        Assert.True(runs.TryStart("operator", out var run));

        Assert.Equal("operator", run.StartedBy);
        Assert.False(string.IsNullOrWhiteSpace(run.RunId));
        await using var reader = runs.ReadAll(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(run, reader.Current);
    }

    [Fact]
    public void TryStart_when_a_run_is_active_refuses_another()
    {
        var runs = new ExtractRuns();
        runs.TryStart("operator", out _);

        Assert.False(runs.TryStart("operator", out _));
    }

    [Fact]
    public void TryStart_after_the_active_run_finishes_accepts_a_new_one_with_a_new_id()
    {
        var runs = new ExtractRuns();
        Assert.True(runs.TryStart("operator", out var first));

        runs.Finished();

        Assert.True(runs.TryStart("operator", out var second));
        Assert.NotEqual(first.RunId, second.RunId);
    }
}
