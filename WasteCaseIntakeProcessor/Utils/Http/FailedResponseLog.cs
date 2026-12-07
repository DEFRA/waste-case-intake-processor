namespace WasteCaseIntakeProcessor.Utils.Http;

/// <summary>
/// Logs a downstream service's failed response: the method, path and query, status and, when the body is text or JSON,
/// the body. A body that can't be read is left out rather than thrown; only the caller's own cancellation is passed on.
/// </summary>
public static class FailedResponseLog
{
    public static async Task Write(
        ILogger logger,
        string service,
        HttpRequestMessage request,
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        if (!logger.IsEnabled(LogLevel.Warning))
            return;

        var method = request.Method.Method;
        var target = Target(request.RequestUri);
        var statusCode = (int)response.StatusCode;
        var body = await ReadBody(response, cancellationToken);

        if (body is null)
            logger.LogWarning(
                "{Service} {Method} {Target} answered {StatusCode} without a text body",
                service,
                method,
                target,
                statusCode
            );
        else
            logger.LogWarning(
                "{Service} {Method} {Target} answered {StatusCode}: {Body}",
                service,
                method,
                target,
                statusCode,
                body
            );
    }

    private static async Task<string?> ReadBody(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!IsText(mediaType))
            return null;

        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return body.Length == 0 ? null : body;
        }
        catch (Exception exception) when (IsUnreadableBody(exception, cancellationToken))
        {
            return null;
        }
    }

    // HttpClient makes the request's URI absolute when it sends it, so the base address is left out either way.
    private static string? Target(Uri? uri)
    {
        if (uri is null)
            return null;

        return uri.IsAbsoluteUri ? uri.PathAndQuery : uri.OriginalString;
    }

    // A broken body, an invalid charset or a disposed body (InvalidOperationException and its ObjectDisposedException),
    // or a timeout the caller didn't cause.
    private static bool IsUnreadableBody(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or IOException or InvalidOperationException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static bool IsText(string? mediaType) =>
        mediaType is not null
        && (
            mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("json", StringComparison.OrdinalIgnoreCase)
        );
}
