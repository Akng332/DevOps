using MusicStore.Api.Observability;
using Microsoft.AspNetCore.Http;

namespace MusicStore.Tests;

public class RequestMetricsTests
{
    [Fact]
    public void Render_ReportsRequestCountersLatencyAndDomainGauge()
    {
        var metrics = new RequestMetrics();
        metrics.Record("GET", "/api/discs", 200, TimeSpan.FromMilliseconds(20));
        metrics.Record("GET", "/api/discs", 200, TimeSpan.FromMilliseconds(120));

        var text = metrics.Render(databaseUp: true, discCount: 6);

        Assert.Contains("musicstore_app_up 1", text);
        Assert.Contains("musicstore_db_up 1", text);
        Assert.Contains("musicstore_discs_total 6", text);
        Assert.Contains("musicstore_http_requests_total{method=\"GET\",route=\"/api/discs\",status=\"200\"} 2", text);
        Assert.Contains("le=\"+Inf\"} 2", text);
    }

    [Fact]
    public void RouteFor_UsesBoundedLabelsInsteadOfIdsOrArbitraryPaths()
    {
        Assert.Equal("/api/discs", RequestMetrics.RouteFor(new PathString("/api/discs/123")));
        Assert.Equal("/other", RequestMetrics.RouteFor(new PathString("/reset/secret-value")));
    }

    [Fact]
    public void Render_DatabaseFailureDoesNotPublishMisleadingDiscCount()
    {
        var metrics = new RequestMetrics();
        metrics.Record("UNUSUAL", "/other", 503, TimeSpan.FromSeconds(1));

        var text = metrics.Render(databaseUp: false, discCount: null);

        Assert.Contains("musicstore_db_up 0", text);
        Assert.DoesNotContain("musicstore_discs_total 0", text);
        Assert.Contains("method=\"OTHER\"", text);
    }
}
