using System.Diagnostics;

namespace TheaterLog.App.Services;

/// <summary>
/// Sentry tracing, metrics, and logs for API calls. Spans and metrics use a route template such as
/// "GET /groups/*/feed"; identifiers, query strings, and bodies are never recorded.
/// </summary>
internal sealed class SentryHttpTelemetry(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private static readonly HashSet<string> KnownSegments = new(StringComparer.Ordinal)
    {
        "api", "v1", "identity", "recover", "me", "groups", "join", "membership", "shares", "owner", "name", "invite",
        "feed", "members", "wishlist", "viewings", "reaction", "comments", "movies", "stats", "search", "upcoming",
        "details", "diary", "sync", "matches", "wrapped"
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!SentrySdk.IsEnabled) return await base.SendAsync(request, cancellationToken);

        var route = request.Method.Method + " " + Route(request.RequestUri);
        var parent = SentrySdk.GetSpan();
        var transaction = parent is null ? SentrySdk.StartTransaction(route, "http.client") : null;
        // Bind standalone requests so their logs and metrics share the transaction's trace.
        if (transaction is not null) SentrySdk.ConfigureScope(scope => scope.Transaction = transaction);
        var span = parent?.StartChild("http.client", route) ?? transaction!;
        // A no-op span reports an all-zero trace; the API would only discard it.
        if (span.GetTraceHeader() is { } traceHeader && traceHeader.TraceId != SentryId.Empty)
            request.Headers.TryAddWithoutValidation("sentry-trace", traceHeader.ToString());
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            Record(route, span, (int)response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return response;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            var status = error is OperationCanceledException ? 408 : 0;
            Record(route, span, status, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
        finally
        {
            if (!span.IsFinished) span.Finish(SpanStatus.UnknownError);
            if (transaction is not null)
                SentrySdk.ConfigureScope(scope => { if (ReferenceEquals(scope.Transaction, transaction)) scope.Transaction = null; });
        }
    }

    private static void Record(string route, ISpan span, int status, double milliseconds)
    {
        IEnumerable<KeyValuePair<string, object>> attributes =
        [
            new("route", route),
            new("status", status),
            new("outcome", status is >= 200 and < 400 ? "ok" : status is >= 400 and < 500 ? "rejected" : "error")
        ];
        SentrySdk.Metrics.EmitCounter("theaterlog.client.request", 1, attributes, null);
        SentrySdk.Metrics.EmitDistribution("theaterlog.client.duration", milliseconds, MeasurementUnit.Duration.Millisecond, attributes, null);
        if (status == 0)
            SentrySdk.Logger.LogWarning("{0} could not reach the API after {1:0} ms", route, milliseconds);
        else if (status >= 400)
            SentrySdk.Logger.LogWarning("{0} returned status {1} after {2:0} ms", route, status, milliseconds);
        else
            SentrySdk.Logger.LogInfo("{0} returned status {1} in {2:0} ms", route, status, milliseconds);
        span.SetData("http.response.status_code", status);
        span.Finish(status switch
        {
            0 => SpanStatus.Unavailable,
            408 => SpanStatus.DeadlineExceeded,
            < 400 => SpanStatus.Ok,
            401 => SpanStatus.Unauthenticated,
            403 => SpanStatus.PermissionDenied,
            404 => SpanStatus.NotFound,
            429 => SpanStatus.ResourceExhausted,
            < 500 => SpanStatus.InvalidArgument,
            _ => SpanStatus.InternalError
        });
    }

    internal static string Route(Uri? uri)
    {
        if (uri is null) return "/";
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => KnownSegments.Contains(segment) ? segment : "*");
        return "/" + string.Join('/', segments);
    }
}
