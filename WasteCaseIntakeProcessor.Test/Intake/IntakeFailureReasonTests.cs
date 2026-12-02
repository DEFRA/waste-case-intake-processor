using System.Text.Json;
using WasteCaseIntakeProcessor.Intake;

namespace WasteCaseIntakeProcessor.Test.Intake;

public class IntakeFailureReasonTests
{
    [Theory]
    [InlineData(typeof(JsonException), true)]
    [InlineData(typeof(InvalidOperationException), false)]
    public void IsNonRetryable_when_known_exception_returns_expected(Type exceptionType, bool expected)
    {
        var exception = (Exception)Activator.CreateInstance(exceptionType, "test")!;

        Assert.Equal(expected, IntakeFailureReason.IsNonRetryable(exception));
    }

    [Fact]
    public void IsNonRetryable_when_timeout_returns_false()
    {
        var exception = new TimeoutException("Intake processing budget exhausted.");

        Assert.False(IntakeFailureReason.IsNonRetryable(exception));
    }

    [Theory]
    [InlineData("invalid-entity-id", false, true)]
    [InlineData("case-management-rejected", false, true)]
    [InlineData("case-management-unauthorised", true, false)]
    [InlineData("case-management-not-configured", true, false)]
    public void IsNonRetryable_when_processing_exception_honours_retryable_flag(
        string reason,
        bool retryable,
        bool expectedNonRetryable
    )
    {
        var exception = new IntakeEventProcessingException(reason, retryable);

        Assert.Equal(expectedNonRetryable, IntakeFailureReason.IsNonRetryable(exception));
    }
}
