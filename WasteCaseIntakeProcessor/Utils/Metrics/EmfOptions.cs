using System.ComponentModel.DataAnnotations;
using Amazon.CloudWatch.EMF;
using Environments = Amazon.CloudWatch.EMF.Environment.Environments;

namespace WasteCaseIntakeProcessor.Utils.Metrics;

/// <summary>
/// CloudWatch embedded metric format settings, read from the root of the configuration. Off unless switched on: the
/// shipped settings switch it on when deployed, where CDP supplies the namespace and routing, and off in Development.
/// </summary>
public sealed record EmfOptions
{
    [ConfigurationKeyName("AWS_EMF_ENABLED")]
    public bool Enabled { get; init; }

    [ConfigurationKeyName("AWS_EMF_NAMESPACE")]
    public string? Namespace { get; init; }

    [ConfigurationKeyName("AWS_EMF_ENVIRONMENT")]
    public string? Environment { get; init; }

    /// <summary>The namespace, or locally (environment <c>Local</c>) the meter name when none is set.</summary>
    public string? EffectiveNamespace =>
        string.IsNullOrWhiteSpace(Namespace) && Environment == nameof(Environments.Local)
            ? Metrics.MeterName
            : Namespace;

    /// <summary>A namespace CloudWatch accepts, and not a deploy placeholder.</summary>
    public bool HasValidNamespace =>
        !string.IsNullOrWhiteSpace(EffectiveNamespace)
        && !EffectiveNamespace.StartsWith("set-automatically-", StringComparison.OrdinalIgnoreCase)
        && EffectiveNamespace.Length <= Constants.MaxNamespaceLength
        && new RegularExpressionAttribute(Constants.ValidNamespaceRegex).IsValid(EffectiveNamespace);
}
