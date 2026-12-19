using System.Diagnostics;

namespace Mentos.Host.Webend;

public sealed class RequestTelemetryStore(TimeProvider timeProvider)
{
    public const int WindowSeconds = 60;
    private const int MaximumSamples = 10_000;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(WindowSeconds);
    private readonly object sync = new();
    private readonly Queue<Sample> samples = new();

    public void RecordIncoming(TimeSpan duration) =>
        Add(SampleKind.Incoming, duration);

    public void RecordOutgoing(HttpMethod method, TimeSpan duration)
    {
        var kind = method.Method.ToUpperInvariant() switch
        {
            "GET" => SampleKind.Read,
            "POST" or "PUT" or "PATCH" or "DELETE" => SampleKind.Write,
            _ => SampleKind.OtherOutgoing,
        };
        Add(kind, duration);
    }

    public RequestTelemetrySnapshot GetSnapshot()
    {
        var capturedAt = timeProvider.GetUtcNow();
        lock (sync)
        {
            Prune(capturedAt);
            var currentSamples = samples.ToArray();
            return new RequestTelemetrySnapshot(
                capturedAt,
                WindowSeconds,
                Summarize(currentSamples, SampleKind.Read),
                Summarize(currentSamples, SampleKind.Write),
                Summarize(currentSamples, SampleKind.Incoming),
                Summarize(currentSamples, SampleKind.Read, SampleKind.Write, SampleKind.OtherOutgoing));
        }
    }

    private void Add(SampleKind kind, TimeSpan duration)
    {
        var recordedAt = timeProvider.GetUtcNow();
        var sample = new Sample(kind, recordedAt, Math.Max(0, duration.TotalMilliseconds));
        lock (sync)
        {
            Prune(recordedAt);
            samples.Enqueue(sample);
            while (samples.Count > MaximumSamples)
                samples.Dequeue();
        }
    }

    private void Prune(DateTimeOffset now)
    {
        var cutoff = now - Window;
        while (samples.TryPeek(out var sample) && sample.RecordedAt <= cutoff)
            samples.Dequeue();
    }

    private static RequestMetricSummary Summarize(
        IEnumerable<Sample> currentSamples,
        params SampleKind[] kinds)
    {
        var matching = currentSamples.Where(sample => kinds.Contains(sample.Kind)).ToArray();
        return new RequestMetricSummary(
            matching.Length,
            matching.Length == 0
                ? null
                : Math.Round(matching.Average(sample => sample.DurationMilliseconds), 1, MidpointRounding.AwayFromZero));
    }

    private enum SampleKind
    {
        Incoming,
        Read,
        Write,
        OtherOutgoing,
    }

    private sealed record Sample(SampleKind Kind, DateTimeOffset RecordedAt, double DurationMilliseconds);
}

public sealed record RequestMetricSummary(int Count, double? AverageMilliseconds);

public sealed record RequestTelemetrySnapshot(
    DateTimeOffset CapturedAt,
    int WindowSeconds,
    RequestMetricSummary Reads,
    RequestMetricSummary Writes,
    RequestMetricSummary Incoming,
    RequestMetricSummary Outgoing);

public sealed class RequestTelemetryHandler(RequestTelemetryStore telemetry) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        finally
        {
            telemetry.RecordOutgoing(request.Method, Stopwatch.GetElapsedTime(startedAt));
        }
    }
}

public sealed class IncomingApiTelemetryMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, RequestTelemetryStore telemetry)
    {
        if (!IsTrackedApiRequest(context.Request.Path))
        {
            await next(context);
            return;
        }

        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            telemetry.RecordIncoming(Stopwatch.GetElapsedTime(startedAt));
        }
    }

    private static bool IsTrackedApiRequest(PathString path)
    {
        if (string.Equals(path.Value, "/admin/api/telemetry", StringComparison.OrdinalIgnoreCase))
            return false;

        return path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/admin/api", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/admin/dev", StringComparison.OrdinalIgnoreCase);
    }
}
