using System.Net;
using System.Text;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Application.Vision;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Tests.Vision;

/// <summary>Builders for the vision wire answers, so each test states only what it varies.</summary>
internal static class VisionAnswers
{
    public static VisionItemPayload Item(
        string name,
        string category = "dairy_and_eggs",
        string confidence = "high",
        string evidence = "item_visible",
        long visibleCount = 1) =>
        new(name, category, confidence, evidence, visibleCount);

    public static string Json(string photoIssue, params VisionItemPayload[] items) =>
        AiJson.Serialize(new VisionOutputPayload(items, photoIssue));

    public static string TwoItems() => Json("none", Item("milk"), Item("cherry tomato", "vegetables", "medium", "partly_hidden", 3));

    /// <summary>A completed answer from <paramref name="model"/>, with a fixed usage (1,200 in, 80 out, $0.00068).</summary>
    public static AiJsonResponse Completed(string json, string? model = "google/gemini-3.5-flash-lite", bool fromFallback = false) =>
        new(json, AiFinishReason.Completed, new AiUsage(1, 1_200, 80, 0.00068m), fromFallback, model);

    public static AiJsonResponse Truncated(string json = "{\"items\":[") =>
        new(json, AiFinishReason.Truncated, new AiUsage(1, 1_200, 2_000, 0.001m), false, "google/gemini-3.5-flash-lite");
}

/// <summary>Records every formatted log line (message and exception text) so a test can search them.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly List<string> _lines = [];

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

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var line = formatter(state, exception);
        if (exception is not null)
        {
            line += " | " + exception;
        }

        lock (_lines)
        {
            _lines.Add(line);
        }
    }
}

/// <summary>An <see cref="IStructuredAiClient"/> that honours the caller's token the way a real HTTP client does.</summary>
internal sealed class CancellingAiClient : IStructuredAiClient
{
    public int Calls { get; private set; }

    public Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        Calls++;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(VisionAnswers.Completed(VisionAnswers.TwoItems()));
    }
}

/// <summary>One request as the stub saw it: where it went and its body text.</summary>
internal sealed record StubRequest(Uri Uri, string Body);

/// <summary>An <see cref="HttpMessageHandler"/> that answers from a delegate and keeps every request it was sent.</summary>
internal sealed class StubHttpHandler(Func<StubRequest, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<StubRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var sent = new StubRequest(request.RequestUri!, body);
        Requests.Add(sent);
        return answer(sent);
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>Hands out one HttpClient over the stub handler, whatever the name.</summary>
internal sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}
