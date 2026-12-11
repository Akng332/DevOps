using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace MusicStore.Api.Observability;

public sealed class RequestMetrics
{
    private static readonly double[] Buckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];
    private readonly ConcurrentDictionary<(string Method, string Route, int Status), Series> _series = new();

    public static string RouteFor(PathString path)
    {
        var value = path.Value ?? string.Empty;
        if (value.Equals("/api/health", StringComparison.OrdinalIgnoreCase)) return "/api/health";
        if (value.Equals("/version", StringComparison.OrdinalIgnoreCase)) return "/version";
        if (value.Equals("/metrics", StringComparison.OrdinalIgnoreCase)) return "/metrics";
        if (value.StartsWith("/api/discs", StringComparison.OrdinalIgnoreCase)) return "/api/discs";
        if (value.StartsWith("/api/auth", StringComparison.OrdinalIgnoreCase)) return "/api/auth";
        if (value.StartsWith("/api/sales", StringComparison.OrdinalIgnoreCase)) return "/api/sales";
        return "/other";
    }

    public void Record(string method, string route, int status, TimeSpan elapsed)
    {
        method = method.ToUpperInvariant() switch
        {
            "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS" => method.ToUpperInvariant(),
            _ => "OTHER"
        };
        var series = _series.GetOrAdd((method, route, status), _ => new Series());
        series.Record(elapsed.TotalSeconds);
    }

    public string Render(bool databaseUp, int? discCount)
    {
        var output = new StringBuilder();
        output.AppendLine("# HELP musicstore_app_up Application process is serving requests.");
        output.AppendLine("# TYPE musicstore_app_up gauge");
        output.AppendLine("musicstore_app_up 1");
        output.AppendLine("# HELP musicstore_db_up Database connectivity at scrape time.");
        output.AppendLine("# TYPE musicstore_db_up gauge");
        output.AppendLine($"musicstore_db_up {(databaseUp ? 1 : 0)}");
        output.AppendLine("# HELP musicstore_discs_total Number of discs in the catalogue.");
        output.AppendLine("# TYPE musicstore_discs_total gauge");
        if (discCount.HasValue)
            output.AppendLine($"musicstore_discs_total {discCount.Value}");
        output.AppendLine("# HELP musicstore_http_requests_total HTTP requests by method, route and status.");
        output.AppendLine("# TYPE musicstore_http_requests_total counter");
        output.AppendLine("# HELP musicstore_http_request_duration_seconds Request duration histogram.");
        output.AppendLine("# TYPE musicstore_http_request_duration_seconds histogram");

        foreach (var (key, series) in _series.OrderBy(item => item.Key.Method).ThenBy(item => item.Key.Route).ThenBy(item => item.Key.Status))
        {
            var labels = $"method=\"{key.Method}\",route=\"{key.Route}\",status=\"{key.Status}\"";
            var snapshot = series.Snapshot();
            output.AppendLine($"musicstore_http_requests_total{{{labels}}} {snapshot.Count}");
            for (var index = 0; index < Buckets.Length; index++)
            {
                var limit = Buckets[index].ToString("G", CultureInfo.InvariantCulture);
                output.AppendLine($"musicstore_http_request_duration_seconds_bucket{{{labels},le=\"{limit}\"}} {snapshot.Buckets[index]}");
            }
            output.AppendLine($"musicstore_http_request_duration_seconds_bucket{{{labels},le=\"+Inf\"}} {snapshot.Count}");
            output.AppendLine($"musicstore_http_request_duration_seconds_sum{{{labels}}} {snapshot.Sum.ToString("G17", CultureInfo.InvariantCulture)}");
            output.AppendLine($"musicstore_http_request_duration_seconds_count{{{labels}}} {snapshot.Count}");
        }
        return output.ToString();
    }

    private sealed class Series
    {
        private readonly long[] _buckets = new long[Buckets.Length];
        private long _count;
        private double _sum;
        private readonly object _gate = new();

        public void Record(double seconds)
        {
            lock (_gate)
            {
                _count++;
                _sum += seconds;
                for (var index = 0; index < Buckets.Length; index++)
                    if (seconds <= Buckets[index]) _buckets[index]++;
            }
        }

        public (long Count, double Sum, long[] Buckets) Snapshot()
        {
            lock (_gate)
                return (_count, _sum, (long[])_buckets.Clone());
        }
    }
}
