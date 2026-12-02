namespace WasteCaseIntakeProcessor.Authentication;

public sealed record AclClient
{
    public const string ApiKeyType = "ApiKey";

    public string? Type { get; init; }

    public string? Secret { get; init; }

    public string[] Scopes { get; init; } = [];

    public bool CanAuthenticate =>
        string.Equals(Type, ApiKeyType, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(Secret)
        && !Secret.StartsWith("set-automatically", StringComparison.Ordinal);
}
