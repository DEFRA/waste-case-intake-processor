using System.Net;
using System.Text;

namespace WasteCaseIntakeProcessor.Test.Services;

public sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private static readonly string[] s_filters = ["&status=", "&obligationYear=", "&registrationType=", "&country="];

    private readonly Queue<Func<HttpResponseMessage>> _responses = new();
    private Func<Uri, string>? _filteredSearch;

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Each request's body, read while it is sent (the client disposes it once the call returns).</summary>
    public List<string?> Bodies { get; } = [];

    public StubHttpMessageHandler RespondWith(
        HttpStatusCode statusCode,
        string body = "",
        params (string Name, string Value)[] headers
    )
    {
        _responses.Enqueue(() =>
        {
            var response = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            foreach (var (name, value) in headers)
                response.Headers.Add(name, value);
            return response;
        });

        return this;
    }

    public StubHttpMessageHandler RespondWith(Exception exception)
    {
        _responses.Enqueue(() => throw exception);

        return this;
    }

    /// <summary>
    /// Answers Waste Obligations searches that send a filter (the extract's check) with the body this gives for the URL,
    /// outside the queue, so the queued pages stay in order.
    /// </summary>
    public StubHttpMessageHandler RespondToFilteredSearches(Func<Uri, string> body)
    {
        _filteredSearch = body;

        return this;
    }

    /// <summary>Sends the headers, then a body that never finishes until the request is cancelled.</summary>
    public StubHttpMessageHandler RespondWithStalledBody()
    {
        _responses.Enqueue(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) }
        );

        return this;
    }

    /// <summary>Sends the headers, then a body that fails part way, as when the connection drops.</summary>
    public StubHttpMessageHandler RespondWithBrokenBody()
    {
        _responses.Enqueue(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) }
        );

        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));

        if (_filteredSearch is not null && IsFilteredSearch(request.RequestUri))
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_filteredSearch(request.RequestUri!), Encoding.UTF8, "application/json"),
            };

        if (_responses.Count == 0)
            throw new InvalidOperationException("No stub response left for " + request.RequestUri);

        return _responses.Dequeue()();
    }

    private static bool IsFilteredSearch(Uri? uri) =>
        uri?.Query is { } query && s_filters.Any(filter => query.Contains(filter, StringComparison.Ordinal));
}

internal class StalledStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class BrokenStream : StalledStream
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ValueTask.FromException<int>(new IOException("Connection reset"));
}
