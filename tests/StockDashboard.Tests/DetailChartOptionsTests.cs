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
    public void Eps_一年一條且四季堆疊()
    {
        var y2024 = new EpsYearRow(2024, new EpsRow?[] { new(2024, 1, 1.5, 1.5, 20), null, null, null }, null, null);
        var y2023 = new EpsYearRow(2023, new EpsRow?[] { null, new(2023, 2, -0.5, null, null), null, null }, null, 12.5);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(DetailChartOptions.Eps(new[] { y2024, y2023 })));   // 由新到舊
        var root = doc.RootElement;
        var x = root.GetProperty("xAxis").GetProperty("data");
        Assert.Equal(2, x.GetArrayLength());
        Assert.Equal("2023", x[0].GetString());
        var series = root.GetProperty("series");
        Assert.Equal(5, series.GetArrayLength());                                   // Q1~Q4 + 年增率折線
        Assert.Equal("eps", series[1].GetProperty("stack").GetString());
        Assert.Equal(-0.5, series[1].GetProperty("data")[0].GetDouble());            // 2023 Q2
        Assert.Equal(JsonValueKind.Null, series[0].GetProperty("data")[0].ValueKind); // 2023 缺 Q1
        Assert.Equal(1.5, series[0].GetProperty("data")[1].GetDouble());             // 2024 Q1
        Assert.Equal(12.5, series[4].GetProperty("data")[0].GetDouble());
    }

    [Fact]
    public void Eps_沒有資料回傳null()
    {
        Assert.Null(DetailChartOptions.Eps(Array.Empty<EpsYearRow>()));
    }

    [Fact]
    public void 折線資料點_一律實心圓且大小9()
    {
        var eps = new EpsYearRow(2024, new EpsRow?[] { new(2024, 1, 1.5, 1.5, 20), null, null, null }, null, 5);
        var margins = StockDashboard.Services.RevenueReport.BuildMargins(new[] { new StockDashboard.Models.Entities.StockIncomeEntity { StockId = "x", Year = 2024, Quarter = 1, Revenue = 100, GrossProfit = 40 } });
        foreach (var option in new[] { DetailChartOptions.Eps(new[] { eps }), DetailChartOptions.Margins(margins) })
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(option));
            foreach (var s in doc.RootElement.GetProperty("series").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "line"))
            {
                Assert.Equal("circle", s.GetProperty("symbol").GetString());   // 預設是空心圓 (emptyCircle)
                Assert.Equal(9, s.GetProperty("symbolSize").GetInt32());
            }
        }
    }
}
