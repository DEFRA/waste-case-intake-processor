namespace WasteCaseIntakeProcessor.Authentication;

public static class PolicyNames
{
    /// <summary>Any admin client: the <c>/admin</c> group requires it.</summary>
    public const string Admin = "Admin";

    public const string Run = "AdminRun";

    public const string Read = "AdminRead";
}
