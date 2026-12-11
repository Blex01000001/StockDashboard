using System.Text.Json;
using StockDashboard.Services;
using Xunit;

namespace StockDashboard.Tests;

public class DetailChartOptionsTests
{
    private static DividendYearRow Year(int y, double cash, double stock, double? yield, double? payout) =>
        new(y, false, new DividendLine(y.ToString(), null, null, null, cash, stock, payout, yield), Array.Empty<DividendLine>());

    [Fact]
    public void Dividend_沒有資料回傳null()
    {
        Assert.Null(DetailChartOptions.Dividend(Array.Empty<DividendYearRow>()));
    }

    [Fact]
    public void Dividend_由舊到新排列且殖利率換成百分比()
    {
        var rows = new[] { Year(2024, 3.0, 0, 0.05, 60), Year(2023, 2.5, 0.5, null, null) };   // 由新到舊
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(DetailChartOptions.Dividend(rows)));
        var root = doc.RootElement;
        Assert.Equal("2023", root.GetProperty("xAxis").GetProperty("data")[0].GetString());
        var series = root.GetProperty("series");
        Assert.Equal(2.5, series[0].GetProperty("data")[0].GetDouble());
        Assert.Equal(JsonValueKind.Null, series[2].GetProperty("data")[0].ValueKind);
        Assert.Equal(5.0, series[2].GetProperty("data")[1].GetDouble());
    }

    [Fact]
    public void Eps_依年季由舊到新並跳過缺季()
    {
        var y2024 = new EpsYearRow(2024, new EpsRow?[] { new(2024, 1, 1.5, 1.5, 20), null, null, null }, null, null);
        var y2023 = new EpsYearRow(2023, new EpsRow?[] { null, new(2023, 2, -0.5, null, null), null, null }, null, null);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(DetailChartOptions.Eps(new[] { y2024, y2023 })));
        var x = doc.RootElement.GetProperty("xAxis").GetProperty("data");
        Assert.Equal(2, x.GetArrayLength());
        Assert.Equal("2023Q2", x[0].GetString());
        Assert.Equal("#26a69a", doc.RootElement.GetProperty("series")[0].GetProperty("data")[0].GetProperty("itemStyle").GetProperty("color").GetString());
    }

    [Fact]
    public void Eps_沒有資料回傳null()
    {
        Assert.Null(DetailChartOptions.Eps(Array.Empty<EpsYearRow>()));
    }
}
