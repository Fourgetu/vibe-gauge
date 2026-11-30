using System.Globalization;
using System.Text.Json;

namespace VibeGauge.Core;

public static class CpaBilling
{
    public const string Kind = "CPA Key Billing";
    private const string Path = "/v0/resource/plugins/cpa-key-billing/public";
    public static (string Endpoint, string Token) SplitLink(string input)
    {
        input = input.Trim();
        if (input.Length > 8192 || input.Contains('\\') || input.Any(char.IsControl) ||
            !Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != Path)
            throw new ArgumentException("请输入完整的 HTTPS CPA 账单分享链接");
        var tokens = uri.Query.TrimStart('?').Split('&').Select(s => s.Split('=', 2))
            .Where(p => p.Length == 2 && p[0] == "token").ToArray();
        if (tokens.Length != 1) throw new ArgumentException("分享链接需要一个 token 参数");
        var token = Uri.UnescapeDataString(tokens[0][1]);
        if (token.Length is 0 or > 1024 || token.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new ArgumentException("分享链接的 token 无效");
        return (uri.GetLeftPart(UriPartial.Path), token);
    }

    public static PlatformStatus Parse(string title, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || root.StringOrEmpty("range") != "today" ||
            !root.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.Object ||
            Number(summary, "tokens") is not { } tokens || tokens < 0 || decimal.Truncate(tokens) != tokens ||
            Number(summary, "requests") is not { } requests || requests < 0 || decimal.Truncate(requests) != requests)
            throw new JsonException();
        var lifetime = root.StringOrEmpty("summary_range") switch
        {
            "lifetime" => true, "selected" => false, _ => throw new JsonException()
        };
        var parts = new List<string> { $"{(lifetime ? "累计" : "今日")} {tokens:N0} Token · {requests:N0} 次请求" };
        if (Number(summary, "cost_usd") is { } cost) parts.Add($"已结算 {Money(cost)}");
        if (root.TryGetProperty("quota", out var quota) && quota.ValueKind == JsonValueKind.Object)
        {
            var windows = quota.TryGetProperty("windows", out var w) && w.ValueKind == JsonValueKind.True;
            foreach (var (prefix, label) in new[] { ("total", "总额度"), ("daily", "日额度"), ("weekly", "周额度"), ("monthly", "月额度") })
            {
                if (prefix != "total" && !windows) continue;
                if (Number(quota, prefix + "_spent_usd") is not { } used) continue;
                var cap = Number(quota, prefix + "_limit_usd");
                parts.Add($"{label} · 已用 {Money(used)}" + (cap is > 0 ? $" / {Money(cap.Value)} · 剩余 {Money(Math.Max(0, cap.Value - used))}" :
                    cap.HasValue ? " · 不限额" : ""));
            }
        }
        return new(title, Kind, false, 0, ProviderDataState.Available, string.Join("\n", parts), AlwaysShowDetail: true);
    }
    private static decimal? Number(JsonElement e, string key) => e.TryGetProperty(key, out var v) &&
        v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;
    private static string Money(decimal value) => value.ToString("0.00####", CultureInfo.InvariantCulture) + " USD";
    public static PlatformStatus Failure(string title, string detail) => new(title, Kind, false, 0, ProviderDataState.ReadFailed, detail, AlwaysShowDetail: true);
}
