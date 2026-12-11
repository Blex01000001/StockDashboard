namespace StockDashboard.Services
{
    /// <summary>
    /// 個股詳細面板的圖表 (股利政策、盈餘) 的 ECharts option 建構 (純函式，不查資料庫)。
    /// 股利：每年一組直條 (現金股利、股票股利堆疊)＋殖利率／現金配發率折線 (右軸 %，配發率預設不顯示，點圖例開關)。
    /// 盈餘：每季一根直條 (單季 EPS，正紅負綠)＋年增率折線 (右軸 %)。皆由舊到新排列。
    /// </summary>
    public static class DetailChartOptions
    {
        private const string Up = "#ef5350";      // 台股：漲紅
        private const string Down = "#26a69a";    // 跌綠
        private const string Stock = "#4aa3ff";
        private const string Line1 = "#f5b942";
        private const string Line2 = "#b388ff";

        /// <summary>沒有資料回傳 null</summary>
        public static object? Dividend(IReadOnlyList<DividendYearRow> rows)
        {
            if (rows.Count == 0) return null;
            var asc = rows.OrderBy(r => r.Year).ToList();
            return Base(
                asc.Select(r => r.Year.ToString()).ToArray(),
                new object[]
                {
                    new { name = "現金股利", type = "bar", stack = "div", itemStyle = new { color = Up }, data = asc.Select(r => (double?)Math.Round(r.Total.Cash, 4)).ToArray() },
                    new { name = "股票股利", type = "bar", stack = "div", itemStyle = new { color = Stock }, data = asc.Select(r => (double?)Math.Round(r.Total.Stock, 4)).ToArray() },
                    Line("殖利率 %", Line1, asc.Select(r => Pct(r.Total.Yield * 100)).ToArray()),
                    Line("現金配發率 %", Line2, asc.Select(r => Pct(r.Total.PayoutPct)).ToArray()),
                },
                "元／股", legendOff: new[] { "現金配發率 %" });
        }

        /// <summary>沒有資料回傳 null；EpsYears 由新到舊，Quarters[0..3] = Q1~Q4</summary>
        public static object? Eps(IReadOnlyList<EpsYearRow> years)
        {
            var rows = years.OrderBy(y => y.Year).SelectMany(y => y.Quarters.Where(q => q != null).Select(q => q!)).ToList();
            if (rows.Count == 0) return null;
            return Base(
                rows.Select(r => $"{r.Year}Q{r.Quarter}").ToArray(),
                new object[]
                {
                    new
                    {
                        name = "單季 EPS", type = "bar",
                        data = rows.Select(r => new { value = r.Eps, itemStyle = new { color = r.Eps < 0 ? Down : Up } }).ToArray(),
                    },
                    Line("年增率 %", Line1, rows.Select(r => Pct(r.YoyPct)).ToArray()),
                },
                "元", legendOff: Array.Empty<string>());
        }

        private static double? Pct(double? v) => v is { } x ? Math.Round(x, 2) : null;

        private static object Line(string name, string color, double?[] data) => new
        {
            name, type = "line", yAxisIndex = 1, connectNulls = false, symbolSize = 6,
            itemStyle = new { color }, lineStyle = new { color, width = 2 }, data,
        };

        private static object Base(string[] x, object[] series, string leftUnit, string[] legendOff) => new
        {
            backgroundColor = "transparent",
            textStyle = new { color = "#c3ccda" },
            legend = new
            {
                top = 0, textStyle = new { color = "#c3ccda" },
                selected = legendOff.ToDictionary(n => n, _ => false),
            },
            tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
            grid = new { left = 48, right = 52, top = 34, bottom = 28 },
            xAxis = new { type = "category", data = x, axisLine = new { lineStyle = new { color = "#2a3447" } }, axisLabel = new { color = "#8b97ad" } },
            yAxis = new object[]
            {
                new { type = "value", name = leftUnit, nameTextStyle = new { color = "#8b97ad" }, axisLabel = new { color = "#8b97ad" }, splitLine = new { lineStyle = new { color = "#1e2634" } } },
                new { type = "value", name = "%", nameTextStyle = new { color = "#8b97ad" }, axisLabel = new { color = "#8b97ad" }, splitLine = new { show = false } },
            },
            series,
        };
    }
}
