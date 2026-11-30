using System.Text.Json;
using VibeGauge.Core;
using Xunit;

namespace VibeGauge.Core.Tests;

public class CpaBillingTests
{
    private const string Endpoint = "https://billing.example/v0/resource/plugins/cpa-key-billing/public";
    [Fact]
    public void LinkSeparatesCredentialFromEndpoint()
    {
        Assert.Equal((Endpoint, "test+only"), CpaBilling.SplitLink(Endpoint + "?range=30d&token=test%2Bonly"));
        foreach (var link in new[] { Endpoint, Endpoint + "?token=a&token=b", Endpoint.Replace("https:", "http:") + "?token=a",
            Endpoint.Replace("billing.example", "name@billing.example") + "?token=a", Endpoint + "?token=a#part" })
            Assert.Throws<ArgumentException>(() => CpaBilling.SplitLink(link));
    }
    [Fact]
    public void UsesReportedTokenTotalAndLabelsLifetimeFallback()
    {
        using var doc = JsonDocument.Parse("""
            {"range":"today","summary_range":"lifetime","summary":{"tokens":100,"requests":3,"cache_read_tokens":90},
            "quota":{"windows":true,"total_limit_usd":10,"total_spent_usd":3.5,"daily_spent_usd":0}}
            """);
        var detail = CpaBilling.Parse("fixture", doc.RootElement).Detail;
        Assert.Contains("累计 100 Token", detail);
        Assert.Contains("剩余 6.50 USD", detail);
        Assert.DoesNotContain("不限额", detail);
        Assert.DoesNotContain("已结算", detail);
        using var error = JsonDocument.Parse("""{"error":"invalid token"}""");
        Assert.Throws<JsonException>(() => CpaBilling.Parse("fixture", error.RootElement));
    }
}
