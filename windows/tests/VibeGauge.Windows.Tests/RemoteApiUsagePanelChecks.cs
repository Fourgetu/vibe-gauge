using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VibeGauge.Core;
using Xunit;

namespace VibeGauge.Windows.Tests;

internal static class RemoteApiUsagePanelChecks
{
    internal static void Verify()
    {
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var metrics = new RemoteUsageMetrics(80, 100000, 20000, 60000, 0, 5000, 120000, 0.25m, false);
        var buckets = Enumerable.Range(0, 30).Select(i => new RemoteUsageBucket(start.AddDays(i), 86400,
            start.AddDays(i).ToString("MM-dd"), metrics with { Total = (i + 1) * 4000 })).ToArray();
        var recent = new RemoteUsagePeriod(start, start.AddDays(30), RemoteUsageMetrics.Sum(buckets.Select(x => x.Metrics)), buckets, "ready");
        var today = new RemoteUsagePeriod(start.AddDays(29), start.AddDays(30), metrics, [buckets[^1]], "ready");
        var report = new RemoteUsageReport(start.AddDays(30), today, recent, buckets,
            [new("1", "2026-10-30 12:30:00", "gpt-test", "success", 12000, 350), new("2", "2026-10-30 12:31:00", "gpt-test", "running", null, null)]);
        var provider = new PlatformStatus("Test site · abc12345", CodexProxyRsParser.Kind, false, 0,
            ProviderDataState.Available, "", RemoteUsage: report);
        var panel = new RemoteApiUsagePanel();
        panel.Update([], TokenUnit.International); Assert.Equal(Visibility.Collapsed, panel.Visibility);
        panel.Update([provider], TokenUnit.International);
        var window = new Window { Content = panel, Width = 390, SizeToContent = SizeToContent.Height,
            Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.SetResourceReference(Control.BackgroundProperty, "WindowBrush");
        try
        {
            window.Show(); Layout(window);
            Assert.Contains("120 K", Text(panel));
            var expander = Assert.Single(Elements<Expander>(panel)); expander.IsExpanded = true; Layout(window);
            Assert.Contains("用量未知", Text(panel));
            panel.Update([provider], TokenUnit.Chinese); Layout(window);
            Assert.True(Assert.Single(Elements<Expander>(panel)).IsExpanded);
            Assert.Contains("12.0 万", Text(panel));
            foreach (var light in new[] { false, true })
            foreach (var english in new[] { false, true })
            foreach (var width in new[] { 380, 480 })
            {
                UiLocalization.SetLanguage(english ? "en" : "zh");
                ((ThemePalette)Application.Current.FindResource("ThemePalette")).IsLight = light;
                window.Width = width;
                panel.Update([provider], TokenUnit.International); Layout(window);
                foreach (var period in new[] { "today", "30d", "all" })
                {
                    var index = period == "today" ? 0 : period == "30d" ? 1 : 2;
                    Elements<Button>(panel).ElementAt(index).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout(window);
                    if (english) Assert.DoesNotMatch(@"[\u4e00-\u9fff]", Text(panel));
                    Assert.All(Elements<TextBlock>(panel).Where(x => x.IsVisible), block =>
                        Assert.True(block.TranslatePoint(new Point(block.ActualWidth, 0), panel).X <= panel.ActualWidth + 1));
                }
                Capture(panel, $"remote-{(light ? "light" : "dark")}-{(english ? "en" : "zh")}-{width}.png");
            }
            UiLocalization.SetLanguage("zh");
            panel.Update([provider with { DataState = ProviderDataState.ReadFailed, Detail = "站点响应超时，请稍后重试",
                RemoteUsage = report with { Note = "查询失败，以下为旧数据：站点响应超时，请稍后重试" } }], TokenUnit.International);
            Layout(window); Assert.Contains("以下为旧数据", Text(panel)); Assert.Contains("已同步历史范围", Text(panel));
            var bill = new PlatformStatus("Test bill", CpaBilling.Kind, false, 0, ProviderDataState.Available, "今日 30 Token · 2 次请求");
            panel.Update([bill], TokenUnit.International); Layout(window);
            Assert.Contains("今日 30 Token", Text(panel));
            Assert.DoesNotContain("Codex Proxy RS", Text(panel));
            Assert.Empty(Elements<Button>(panel));
            Assert.Empty(Elements<ProgressBar>(panel));
            bill = bill with { BillingMeters = [new("日额度", 9.86m, 200), new("周额度", 6, 5)] };
            var card = VibeGauge.Windows.ViewModels.PlatformRow.From(bill);
            Assert.True(card.ShowQuotaMeters);
            Assert.Equal(new[] { "余 95.07%", "余 0%" }, card.PrimaryQuotas.Select(q => q.PercentText));
            panel.Update([bill], TokenUnit.International); Layout(window);
            Assert.Contains("余 95.07%", Text(panel)); Assert.Contains("余 0%", Text(panel));
            Assert.Collection(Elements<ProgressBar>(panel), day => Assert.Equal(95.07, day.Value, 5),
                week => Assert.Equal(0d, week.Value));
            panel.Update([], TokenUnit.International); Assert.Equal(Visibility.Collapsed, panel.Visibility);
            using var sampleJson = System.Text.Json.JsonDocument.Parse("""
                {"range":"today","summary_range":"selected","summary":{"tokens":8054132,"requests":88,"cost_usd":11.203495},
                "quota":{"windows":true,"daily_spent_usd":9.86,"daily_limit_usd":200,"weekly_spent_usd":9.86,"weekly_limit_usd":500,"monthly_spent_usd":9.86,"monthly_limit_usd":2000}}
                """);
            var sample = CpaBilling.Parse("Test bill", sampleJson.RootElement);
            panel.Update([sample], TokenUnit.International); Layout(window);
            Assert.Contains("8.05 M Token", Text(panel));
            Assert.DoesNotContain("月额度", Text(panel));
            Assert.Single(Elements<Expander>(panel)).IsExpanded = true; Layout(window);
            Assert.Contains("月额度", Text(panel));
            panel.Update([sample], TokenUnit.Chinese); Layout(window);
            Assert.Contains("805.4 万 Token", Text(panel));
            Assert.Contains("99.51%", Text(panel));
            var intl = VibeGauge.Windows.ViewModels.PlatformRow.From(sample, unit: TokenUnit.International);
            Assert.Contains("8.05 M Token", intl.DisplayDetail);
            Assert.DoesNotContain("月额度", intl.FullTooltip);
            var plans = new PlansPanel { DataContext = new { Platforms = new[] { VibeGauge.Windows.ViewModels.PlatformRow.From(sample) } } };
            window.Width = 380; window.Height = 420; window.SizeToContent = SizeToContent.Manual;
            window.Content = plans; Layout(window);
            var tile = Assert.Single(Elements<Button>(plans), b => b.DataContext is VibeGauge.Windows.ViewModels.PlatformRow);
            Assert.Equal(2, Elements<ProgressBar>(tile).Count(b => b.IsVisible && b.ActualWidth > 0));
            foreach (var pct in new[] { "余 95.07%", "余 98.03%", "805.4 万 Token" }) Assert.Contains(pct, Text(tile));
            Assert.DoesNotContain("月额度", Text(tile));
            Assert.DoesNotContain("99.51%", Text(tile));
            Capture(tile, "cpa-card.png");
            var detail = new ProviderDetailPanel();
            window.Content = detail;
            detail.Update(sample, new DashboardSnapshot(start, new(50, 8, 16, 0, 1, 100, 500, 0),
                ProcessReport.Empty, [sample], UsageSummary.Empty, ApiUsageSummary.Empty), new AppPaths(), TokenUnit.International);
            Layout(window);
            var dials = Assert.Single(Elements<WrapPanel>(detail), p => p.Children.Count == 3);
            Assert.Empty(Elements<ProgressBar>(dials));
            Assert.Equal(3, Elements<System.Windows.Shapes.Ellipse>(dials).Count());
            foreach (var pct in new[] { "95.07%", "98.03%", "99.51%" }) Assert.Contains(pct, Text(dials));
            Capture(detail, "cpa-detail.png");
        }
        finally { window.Close(); UiLocalization.SetLanguage("zh"); }
    }
    private static void Layout(Window window)
    { window.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
    private static string Text(DependencyObject root) => string.Join("\n", Elements<TextBlock>(root).Where(x => x.IsVisible).Select(x => x.Text));
    private static IEnumerable<T> Elements<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var nested in Elements<T>(child)) yield return nested;
        }
    }
    private static void Capture(FrameworkElement element, string name)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var backdrop = new DrawingVisual();
        var bounds = new Rect(element.RenderSize);
        using (var drawing = backdrop.RenderOpen())
        {
            drawing.DrawRectangle((Brush)Application.Current.FindResource("WindowBrush"), null, bounds);
            drawing.DrawRectangle(new VisualBrush(element), null, bounds);
        }
        bitmap.Render(backdrop);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var folder = Path.Combine(AppContext.BaseDirectory, "remote-captures"); Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name)); encoder.Save(file);
    }
}
