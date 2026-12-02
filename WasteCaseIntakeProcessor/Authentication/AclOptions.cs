namespace WasteCaseIntakeProcessor.Authentication;

/// <summary>
/// Clients allowed to call the admin routes, keyed by client id (exact match, including case). Empty means every
/// admin call is refused, which is how admin access is switched off.
/// </summary>
/// <remarks>
/// Every value binds as a string, so a malformed entry can't stop the service from starting; it just can't
/// authenticate (<see cref="AclClient.CanAuthenticate"/>).
/// </remarks>
public sealed record AclOptions
{
    public const string SectionName = "Acl";

    public Dictionary<string, AclClient> Clients { get; init; } = new(StringComparer.Ordinal);
}
