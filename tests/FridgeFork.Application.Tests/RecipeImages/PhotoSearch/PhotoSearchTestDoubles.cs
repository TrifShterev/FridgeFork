using System.Net;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>A clock that only moves when a test says so (the day change, the 24-hour cache, the retry times).</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Keeps every log line (formatted, with its exception) so a test can prove a secret never reached a log.</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly List<string> _lines = [];

    /// <summary>Every logged message and exception text, in order.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return [.. _lines];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var text = formatter(state, exception);
        if (exception is not null)
        {
            text += Environment.NewLine + exception;
        }

        lock (_lines)
        {
            _lines.Add(text);
        }
    }
}

/// <summary>Answers every request from a delegate and counts them; the response always reports its request.</summary>
public sealed class CannedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    private readonly List<Uri> _urls = [];

    /// <summary>The number of requests sent.</summary>
    public int Requests => _urls.Count;

    /// <summary>The address of every request, in order.</summary>
    public IReadOnlyList<Uri> Urls => _urls;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _urls.Add(request.RequestUri!);
        var response = respond(request);
        response.RequestMessage ??= request;
        return Task.FromResult(response);
    }

    /// <summary>A 200 answer with a JSON body.</summary>
    public static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
    };
}

/// <summary>Hands out one HTTP client over a canned handler.</summary>
public sealed class CannedClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}
