using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TenantLens.Tests.Fakes;

/// <summary>One request the services sent, as the fake received it.</summary>
/// <param name="Url">The URL with escapes decoded, for matching.</param>
/// <param name="RawUrl">The URL as sent, with escapes.</param>
internal sealed record SentRequest(HttpMethod Method, string Url, string RawUrl, string? Authorization, string? ConsistencyLevel, string? Accept, string? Body);

/// <summary>
/// Stands in for Microsoft Graph and SharePoint. Each route matches the decoded request URL (and method);
/// the first matching route answers. Requests without a route get 404, so a missing route shows up as a failure.
/// </summary>
internal sealed class FakeGraph : HttpMessageHandler
{
    private readonly List<(Func<SentRequest, bool> Match, Func<SentRequest, HttpResponseMessage> Respond)> _routes = new();
    private readonly object _lock = new();

    public List<SentRequest> Requests { get; } = new();

    public HttpClient Client() => new(this);

    /// <summary>Answers GET requests whose decoded URL contains the text.</summary>
    public FakeGraph Get(string urlContains, string json, HttpStatusCode status = HttpStatusCode.OK) =>
        On(r => r.Method == HttpMethod.Get && r.Url.Contains(urlContains, StringComparison.Ordinal), _ => Json(json, status));

    /// <summary>Answers matching requests with the responses in order; the last one repeats.</summary>
    public FakeGraph Sequence(string urlContains, params Func<HttpResponseMessage>[] responses)
    {
        var next = 0;
        return On(r => r.Url.Contains(urlContains, StringComparison.Ordinal), _ =>
        {
            var index = Math.Min(Interlocked.Increment(ref next) - 1, responses.Length - 1);
            return responses[index]();
        });
    }

    public FakeGraph On(Func<SentRequest, bool> match, Func<SentRequest, HttpResponseMessage> respond)
    {
        _routes.Add((match, respond));
        return this;
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Error(HttpStatusCode status, string message) =>
        Json($$$"""{"error":{"code":"Test","message":"{{{message}}}"}}""", status);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var sent = new SentRequest(
            request.Method,
            Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri),
            request.RequestUri.AbsoluteUri,
            request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("ConsistencyLevel", out var level) ? string.Join(",", level) : null,
            request.Headers.Accept.ToString(),
            body);

        lock (_lock)
        {
            Requests.Add(sent);
        }

        foreach (var (match, respond) in _routes)
        {
            if (match(sent))
            {
                return respond(sent);
            }
        }

        return Error(HttpStatusCode.NotFound, "No fake response for " + sent.Url);
    }
}

/// <summary>Collects reported values at once, unlike Progress&lt;T&gt;, which reports later on another thread.</summary>
internal sealed class Collect<T> : IProgress<T>
{
    private readonly object _lock = new();

    public List<T> Items { get; } = new();

    public void Report(T value)
    {
        lock (_lock)
        {
            Items.Add(value);
        }
    }
}
