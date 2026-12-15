namespace StockDashboard.Services
{
    /// <summary>
    /// 個股詳細面板的圖表 (股利政策、盈餘) 的 ECharts option 建構 (純函式，不查資料庫)。
    /// 股利：每年一組直條 (現金股利、股票股利堆疊)＋殖利率／現金配發率折線 (右軸 %，配發率預設不顯示，點圖例開關)。
    /// 盈餘：每年一條堆疊直條 (Q1~Q4 四季堆疊)＋全年年增率折線 (右軸 %)。皆由舊到新排列。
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

        private static readonly string[] QuarterColors = { "#4aa3ff", "#26c6da", "#f5b942", "#ef5350" };

        /// <summary>沒有資料回傳 null；EpsYears 由新到舊，Quarters[0..3] = Q1~Q4。一年一條，四季堆疊；折線 = 全年 EPS 年增率</summary>
        public static object? Eps(IReadOnlyList<EpsYearRow> years)
        {
            var asc = years.Where(y => y.Quarters.Any(q => q != null)).OrderBy(y => y.Year).ToList();
            if (asc.Count == 0) return null;
            var series = new List<object>();
            for (int q = 0; q < 4; q++)
            {
                int idx = q;
                series.Add(new
                {
                    name = $"Q{q + 1}", type = "bar", stack = "eps",
                    itemStyle = new { color = QuarterColors[q] },
                    data = asc.Select(y => y.Quarters[idx] is { } r ? (double?)Math.Round(r.Eps, 4) : null).ToArray(),
                });
            }
            series.Add(Line("全年年增率 %", Line2, asc.Select(y => Pct(y.YearYoyPct)).ToArray()));
            return Base(asc.Select(y => y.Year.ToString()).ToArray(), series.ToArray(), "元", legendOff: Array.Empty<string>());
        }

        /// <summary>月營收：每月一條直條 (億元)＋年增率折線 (右軸 %)；只畫最近 months 個月，由舊到新；沒有資料回傳 null</summary>
        public static object? Revenue(IReadOnlyList<RevenueRow> rows, int months = 60)
        {
            if (rows.Count == 0) return null;
            var asc = rows.Take(months).Reverse().ToList();   // rows 由新到舊
            return Base(
                asc.Select(r => $"{r.Year}/{r.Month:00}").ToArray(),
                new object[]
                {
                    new { name = "月營收 (億元)", type = "bar", itemStyle = new { color = Stock }, data = asc.Select(r => (double?)Math.Round(r.Revenue / 1e8, 4)).ToArray() },
                    Line("年增率 %", Line1, asc.Select(r => Pct(r.YoyPct)).ToArray()),
                    Line("月增率 %", Line2, asc.Select(r => Pct(r.MomPct)).ToArray()),
                },
                "億元", legendOff: new[] { "月增率 %" });
        }

        /// <summary>三率：毛利率、營業利益率、淨利率三條折線 (%)，只畫最近 quarters 季，由舊到新；沒有任何一個率回傳 null</summary>
        public static object? Margins(IReadOnlyList<MarginRow> rows, int quarters = 20)
        {
            var asc = rows.Take(quarters).Reverse().ToList();   // rows 由新到舊
            if (!asc.Any(r => r.GrossMargin != null || r.OperatingMargin != null || r.NetMargin != null)) return null;
            return Base(
                asc.Select(r => $"{r.Year} Q{r.Quarter}").ToArray(),
                new object[]
                {
                    MarginLine("毛利率 %", Up, asc.Select(r => Pct(r.GrossMargin)).ToArray()),
                    MarginLine("營業利益率 %", Line1, asc.Select(r => Pct(r.OperatingMargin)).ToArray()),
                    MarginLine("淨利率 %", Stock, asc.Select(r => Pct(r.NetMargin)).ToArray()),
                },
                "%", legendOff: Array.Empty<string>(), tooltipLine: true);
        }

        /// <summary>資產負債表：每季一條堆疊直條 (負債＋權益＝資產總額，億元)＋負債比折線 (右軸 %)；最近 quarters 季，由舊到新</summary>
        public static object? Balance(IReadOnlyList<BalanceRow> rows, int quarters = 20)
        {
            if (rows.Count == 0) return null;
            var asc = rows.Take(quarters).Reverse().ToList();   // rows 由新到舊
            static double? Yi(double? v) => v is { } x ? Math.Round(x / 1e8, 4) : null;
            return Base(
                asc.Select(r => $"{r.Year} Q{r.Quarter}").ToArray(),
                new object[]
                {
                    new { name = "負債 (億元)", type = "bar", stack = "bs", itemStyle = new { color = Down }, data = asc.Select(r => Yi(r.Liabilities)).ToArray() },
                    new { name = "權益 (億元)", type = "bar", stack = "bs", itemStyle = new { color = Stock }, data = asc.Select(r => Yi(r.Equity)).ToArray() },
                    Line("負債比 %", Line1, asc.Select(r => Pct(r.DebtRatio)).ToArray()),
                    Line("流動比率 %", Line2, asc.Select(r => Pct(r.CurrentRatio)).ToArray()),
                },
                "億元", legendOff: new[] { "流動比率 %" });
        }

        /// <summary>現金流量表：每季三條直條 (營業、投資、籌資活動單季現金流，億元)＋自由現金流折線 (同一軸)；最近 quarters 季，由舊到新</summary>
        public static object? CashFlow(IReadOnlyList<CashFlowRow> rows, int quarters = 20)
        {
            if (rows.Count == 0) return null;
            var asc = rows.Take(quarters).Reverse().ToList();
            static double? Yi(double? v) => v is { } x ? Math.Round(x / 1e8, 4) : null;
            return Base(
                asc.Select(r => $"{r.Year} Q{r.Quarter}").ToArray(),
                new object[]
                {
                    new { name = "營業活動", type = "bar", itemStyle = new { color = Up }, data = asc.Select(r => Yi(r.Operating)).ToArray() },
                    new { name = "投資活動", type = "bar", itemStyle = new { color = Stock }, data = asc.Select(r => Yi(r.Investing)).ToArray() },
                    new { name = "籌資活動", type = "bar", itemStyle = new { color = Line1 }, data = asc.Select(r => Yi(r.Financing)).ToArray() },
                    new { name = "營業＋投資", type = "line", connectNulls = false, symbol = "circle", symbolSize = 9, itemStyle = new { color = Line2 }, lineStyle = new { color = Line2, width = 2 }, data = asc.Select(r => Yi(r.FreeCashFlow)).ToArray() },
                },
                "億元", legendOff: Array.Empty<string>());
        }


        /// <summary>股權分散圓餅：持股張數、持股占比、人數占比三張並排 (四個族群各一個顏色)；沒有資料回傳 null</summary>
        public static object? HoldingPies(HoldingSnapshot? snap)
        {
            if (snap == null) return null;
            object Pie(string title, double cx, Func<HoldingGroupSum, double?> pick, string unit) => new
            {
                name = title, type = "pie", radius = new[] { "28%", "52%" }, center = new object[] { $"{cx}%", "50%" },
                label = new { color = "#c3ccda", formatter = "{b}\n{d}%" },
                tooltip = new { trigger = "item", formatter = "{a}<br/>{b}：{c} " + unit + " ({d}%)" },
                data = snap.Groups.Select(g => new
                {
                    name = g.Name, value = Math.Round(pick(g) ?? 0, 2),
                    itemStyle = new { color = HoldingReport.GroupColors[(int)g.Group] },
                }).ToArray(),
            };
            return new
            {
                backgroundColor = "transparent",
                textStyle = new { color = "#c3ccda" },
                title = new object[]
                {
                    new { text = "持股張數", left = "16.6%", top = 0, textAlign = "center", textStyle = new { color = "#c3ccda", fontSize = 13 } },
                    new { text = "持股占比", left = "50%", top = 0, textAlign = "center", textStyle = new { color = "#c3ccda", fontSize = 13 } },
                    new { text = "人數占比", left = "83.3%", top = 0, textAlign = "center", textStyle = new { color = "#c3ccda", fontSize = 13 } },
                },
                legend = new { bottom = 0, textStyle = new { color = "#c3ccda" } },
                series = new object[]
                {
                    Pie("持股張數", 16.6, g => g.Lots, "張"),
                    Pie("持股占比", 50, g => g.HoldPct, "%"),
                    Pie("人數占比", 83.3, g => g.PeoplePct, "%"),
                },
            };
        }

        /// <summary>股權分散長條：每個持股級距一條，同一族群同一顏色 (每族群一個 series 堆疊，圖例可開關)；byPeople=true 畫人數占比 %，否則畫持股張數</summary>
        public static object? HoldingBars(HoldingSnapshot? snap, bool byPeople)
        {
            if (snap == null) return null;
            string unit = byPeople ? "%" : "張";
            var series = Enum.GetValues<HoldingGroup>().Select(g => (object)new
            {
                name = $"{HoldingReport.GroupNames[(int)g]} ({HoldingReport.GroupRanges[(int)g]})", type = "bar", stack = "hold",
                itemStyle = new { color = HoldingReport.GroupColors[(int)g] },
                data = snap.Bands.Select(b => b.Group != g ? null : byPeople ? Pct(b.PeoplePct) : (double?)Math.Round(b.Lots, 0)).ToArray(),
            }).ToArray();
            return new
            {
                backgroundColor = "transparent",
                textStyle = new { color = "#c3ccda" },
                legend = new { top = 0, textStyle = new { color = "#c3ccda" } },
                tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
                grid = new { left = 56, right = 20, top = 34, bottom = 44 },
                xAxis = new { type = "category", name = "持股張數", nameLocation = "middle", nameGap = 28, nameTextStyle = new { color = "#8b97ad" }, data = snap.Bands.Select(b => b.Label).ToArray(), axisLine = new { lineStyle = new { color = "#2a3447" } }, axisLabel = new { color = "#8b97ad", interval = 0, fontSize = 10 } },
                yAxis = new { type = "value", name = unit, nameTextStyle = new { color = "#8b97ad" }, axisLabel = new { color = "#8b97ad" }, splitLine = new { lineStyle = new { color = "#1e2634" } } },
                series,
            };
        }

        /// <summary>
        /// 股權分散歷週折線：每週一個點 (持股占比 %)。byLevel=false 畫四個族群；true 畫每個級距 (顏色依族群由深到淺)。
        /// 圖例可點選開關要看哪幾條；少於 2 週回傳 null。
        /// </summary>
        public static object? HoldingHistoryLines(HoldingHistory? h, bool byLevel)
        {
            if (h == null) return null;
            var series = new List<object>();
            if (!byLevel)
            {
                foreach (var (g, pct) in h.ByGroup)
                    series.Add(HoldingLine($"{HoldingReport.GroupNames[(int)g]} ({HoldingReport.GroupRanges[(int)g]})", HoldingReport.GroupColors[(int)g], pct));
            }
            else
            {
                var counts = new int[4]; var seen = new int[4];
                foreach (var l in h.ByLevel) counts[(int)l.Group]++;
                foreach (var l in h.ByLevel)
                {
                    int gi = (int)l.Group; double shade = counts[gi] <= 1 ? 1 : 1 - 0.55 * seen[gi]++ / (counts[gi] - 1);
                    series.Add(HoldingLine($"{l.Label} 張", Shade(HoldingReport.GroupColors[gi], shade), l.Pct));
                }
            }
            return new
            {
                backgroundColor = "transparent",
                textStyle = new { color = "#c3ccda" },
                legend = new { top = 0, type = "scroll", textStyle = new { color = "#c3ccda" }, pageTextStyle = new { color = "#c3ccda" } },
                tooltip = new { trigger = "axis", axisPointer = new { type = "line" } },
                grid = new { left = 52, right = 24, top = 64, bottom = 30 },
                xAxis = new { type = "category", data = h.Dates, axisLine = new { lineStyle = new { color = "#2a3447" } }, axisLabel = new { color = "#8b97ad" } },
                yAxis = new { type = "value", name = "持股占比 %", scale = true, nameTextStyle = new { color = "#8b97ad" }, axisLabel = new { color = "#8b97ad" }, splitLine = new { lineStyle = new { color = "#1e2634" } } },
                series,
            };
        }

        private static object HoldingLine(string name, string color, double?[] pct) => new
        {
            name, type = "line", connectNulls = false, symbol = "circle", symbolSize = 4,
            itemStyle = new { color }, lineStyle = new { color, width = 2 }, data = pct.Select(Pct).ToArray(),
        };

        // 顏色乘上亮度係數 (1 = 原色，越小越暗)，同族群的級距用深淺區分
        private static string Shade(string hex, double f)
        {
            int Ch(int i) => (int)Math.Round(Convert.ToInt32(hex.Substring(1 + i * 2, 2), 16) * f);
            return $"#{Ch(0):x2}{Ch(1):x2}{Ch(2):x2}";
        }

        private static object MarginLine(string name, string color, double?[] data) => new
        {
            name, type = "line", connectNulls = false, symbol = "circle", symbolSize = 9,
            itemStyle = new { color }, lineStyle = new { color, width = 2 }, data,
        };

        private static double? Pct(double? v) => v is { } x ? Math.Round(x, 2) : null;

        private static object Line(string name, string color, double?[] data) => new
        {
            name, type = "line", yAxisIndex = 1, connectNulls = false, symbol = "circle", symbolSize = 9,
            itemStyle = new { color }, lineStyle = new { color, width = 2 }, data,
        };

        private static object Base(string[] x, object[] series, string leftUnit, string[] legendOff, bool tooltipLine = false) => new
        {
            backgroundColor = "transparent",
            textStyle = new { color = "#c3ccda" },
            legend = new
            {
                top = 0, textStyle = new { color = "#c3ccda" },
                selected = legendOff.ToDictionary(n => n, _ => false),
            },
            tooltip = new { trigger = "axis", axisPointer = new { type = tooltipLine ? "line" : "shadow" } },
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
