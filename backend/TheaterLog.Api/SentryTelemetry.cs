using System.Diagnostics;
using Microsoft.Azure.Functions.Worker.Http;

namespace TheaterLog;

// Sentry tracing, metrics, and logs for one API request. Names and attributes use the identifier-free
// operation (for example "groups.feed.get"), never the URL. Every call is a no-op when Sentry is disabled.
internal sealed class RequestTrace : IDisposable
{
    private readonly IDisposable scope;
    private readonly ITransactionTracer transaction;
    private readonly string operation;
    private readonly long started = Stopwatch.GetTimestamp();
    private bool completed;

    private RequestTrace(IDisposable scope, ITransactionTracer transaction, string operation)
    {
        this.scope = scope;
        this.transaction = transaction;
        this.operation = operation;
    }

    public static RequestTrace Start(HttpRequestData request, string operation)
    {
        var scope = SentrySdk.PushScope();
        // An invalid or all-zero trace header (such as a client's no-op span) would make the SDK throw while
        // building the sampling context, so it starts a fresh trace instead and drops the paired baggage.
        var traceHeader = ValidTraceHeader(Header(request, "sentry-trace"));
        var context = traceHeader is null
            ? SentrySdk.ContinueTrace((string?)null, null, operation, "http.server")
            : SentrySdk.ContinueTrace(traceHeader, Header(request, "baggage"), operation, "http.server");
        var transaction = SentrySdk.StartTransaction(context);
        SentrySdk.ConfigureScope(current => current.Transaction = transaction);
        return new RequestTrace(scope, transaction, operation);
    }

    private static string? ValidTraceHeader(string? value)
    {
        try
        {
            return value is not null && SentryTraceHeader.Parse(value) is { } header
                && header.TraceId != SentryId.Empty && header.SpanId != SpanId.Empty ? value : null;
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            return null;
        }
    }

    public void Complete(int status)
    {
        if (completed) return;
        completed = true;
        var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        IEnumerable<KeyValuePair<string, object>> attributes =
        [
            new("operation", operation),
            new("status", status),
            new("outcome", Outcome(status))
        ];
        SentrySdk.Metrics.EmitCounter("theaterlog.api.request", 1, attributes, null);
        SentrySdk.Metrics.EmitDistribution("theaterlog.api.duration", milliseconds, MeasurementUnit.Duration.Millisecond, attributes, null);
        if (status >= 500)
            SentrySdk.Logger.LogError("Request {0} failed with status {1} after {2:0} ms", operation, status, milliseconds);
        else if (status >= 400)
            SentrySdk.Logger.LogWarning("Request {0} was rejected with status {1} after {2:0} ms", operation, status, milliseconds);
        else
            SentrySdk.Logger.LogInfo("Request {0} completed with status {1} in {2:0} ms", operation, status, milliseconds);
        transaction.SetData("http.response.status_code", status);
        transaction.Finish(SpanStatusFor(status));
    }

    public void Dispose()
    {
        if (!completed) transaction.Finish(SpanStatus.UnknownError);
        scope.Dispose();
    }

    // Wraps one TMDB call in a child span. The description never includes the path, because search text is user input.
    public static ISpan? Upstream(string kind) => SentrySdk.GetSpan()?.StartChild("http.client", "GET api.themoviedb.org " + kind);

    public static void Finish(ISpan? span, int status)
    {
        if (span is null) return;
        span.SetData("http.response.status_code", status);
        span.Finish(SpanStatusFor(status));
    }

    private static string? Header(HttpRequestData request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static string Outcome(int status) => status switch { >= 500 => "error", >= 400 => "rejected", _ => "ok" };

    private static SpanStatus SpanStatusFor(int status) => status switch
    {
        < 400 => SpanStatus.Ok,
        400 => SpanStatus.InvalidArgument,
        401 => SpanStatus.Unauthenticated,
        403 => SpanStatus.PermissionDenied,
        404 => SpanStatus.NotFound,
        409 => SpanStatus.AlreadyExists,
        429 => SpanStatus.ResourceExhausted,
        503 => SpanStatus.Unavailable,
        504 => SpanStatus.DeadlineExceeded,
        < 500 => SpanStatus.FailedPrecondition,
        _ => SpanStatus.InternalError
    };
}
