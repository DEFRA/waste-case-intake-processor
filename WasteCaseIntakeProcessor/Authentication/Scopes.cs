namespace WasteCaseIntakeProcessor.Authentication;

/// <summary>Admin roles, given to a client through its <c>Scopes</c>. A client that needs both lists both.</summary>
public static class Scopes
{
    /// <summary>Start runs.</summary>
    public const string Run = "admin:run";

    /// <summary>Read runs and reports.</summary>
    public const string Read = "admin:read";
}
