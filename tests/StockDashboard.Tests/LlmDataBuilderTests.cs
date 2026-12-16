using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services.LlmExport;
using Xunit;

namespace StockDashboard.Tests
{
    public class LlmDataBuilderTests
    {
        private static LlmExportInput Sample(int days = 20, int count = 80)
        {
            var input = new LlmExportInput { StockId = "2330", StockName = "台積電", Days = days };
            var start = new DateTime(2026, 8, 3);
            for (int i = 0; i < count; i++)
            {
                var d = start.AddDays(i).ToString("yyyy-MM-dd");
                double c = 100 + i;
                input.Prices.Add(new StockDailyPriceEntity { StockId = "2330", TradeDate = d, OpenPrice = c - 1, HighPrice = c + 1, LowPrice = c - 2, ClosePrice = c, Volume = 10_000_000 });
                input.Twii.Add(new MarketIndexEntity { Code = "TWII", TradeDate = d, Close = 20000 + i * 10 });
                input.Institutional.Add(new InstitutionalDailyEntity { StockId = "2330", TradeDate = d, ForeignNet = 5_000_000, TrustNet = -1_000_000, DealerNet = 0, ForeignHoldingPct = 74.2 });
                input.Margin.Add(new StockMarginDailyEntity { StockId = "2330", TradeDate = d, MarginBalance = 8000 + i, ShortBalance = 100 });
            }
            return input;
        }

        [Fact]
        public void CustomRange_UsesStartAndEnd_WithWarmupIndicators()
        {
            var input = Sample(days: 20, count: 80);
            input.StartDate = "2026-09-20"; input.EndDate = "2026-10-10";   // 21 天
            var lines = LlmDataBuilder.Build(input)!.Split('\n');
            Assert.Contains("共21個交易日", lines[0]);
            var rows = lines.Where(l => l.Length > 4 && char.IsDigit(l[0])).ToList();
            Assert.Equal("0920", rows.First().Split(',')[0]);
            Assert.Equal("1010", rows.Last().Split(',')[0]);
            Assert.NotEqual("", rows.First().Split(',')[8]);   // 起日當天 ma20 仍有值 (取起日之前的暖機資料)
        }

        [Fact]
        public void CustomRange_CapsAtMaxRows()
        {
            var input = Sample(count: 400);
            input.StartDate = "2026-08-03";
            Assert.Contains($"共{LlmDataBuilder.MaxCustomRows}個交易日", LlmDataBuilder.Build(input)!);
        }

        [Fact]
        public void Announcements_ListedWithinWindow_MostRecentOnly_SubjectTruncated()
        {
            var input = Sample(days: 20, count: 80);   // 最後一天 2026-10-21，區間起日 2026-10-02
            input.Announcements.Add(new StockAnnouncementEntity { StockId = "2330", Date = "2026-09-01", Time = "10:00:00", Subject = "區間之前的公告" });
            for (int i = 0; i < 12; i++)
                input.Announcements.Add(new StockAnnouncementEntity { StockId = "2330", Date = "2026-10-" + (5 + i).ToString("00"), Time = "09:00:00", Subject = "公告" + i });
            input.Announcements.Add(new StockAnnouncementEntity { StockId = "2330", Date = "2026-10-20", Time = "10:00:00", Subject = new string('長', 100) });
            var text = LlmDataBuilder.Build(input)!;
            Assert.Contains("重大訊息", text);
            Assert.DoesNotContain("區間之前的公告", text);
            Assert.DoesNotContain("公告0\n", text + "\n");       // 超過上限的舊公告被捨棄
            Assert.Contains("1020," + new string('長', 60) + "…", text);
            Assert.Equal(LlmDataBuilder.MaxAnnouncements, text.Split('\n').Count(l => l.StartsWith("10") && l.Contains(',') && !l.Contains(",1") && l.Split(',').Length == 2));
        }

        [Fact]
        public void NoAnnouncements_NoSection() => Assert.DoesNotContain("重大訊息", LlmDataBuilder.Build(Sample())!);

        [Fact]
        public void NoPrices_ReturnsNull() => Assert.Null(LlmDataBuilder.Build(new LlmExportInput { StockId = "2330" }));

        [Fact]
        public void Header_AndRowCount_FollowDays()
        {
            var text = LlmDataBuilder.Build(Sample(days: 20))!;
            Assert.StartsWith("#2330 台積電", text);
            var lines = text.Split('\n');
            int header = Array.FindIndex(lines, l => l.StartsWith("d,o,h,l,c,"));
            int rows = lines.Skip(header + 1).TakeWhile(l => l.Length > 0 && char.IsDigit(l[0]) && l.Contains(',')).Count();
            Assert.Equal(20, rows);
            Assert.DoesNotContain("ma120", lines[header]);   // 20 天不含 MA120
        }

        [Fact]
        public void Days120_AddsMa120Column() => Assert.Contains(",ma120,", LlmDataBuilder.Build(Sample(days: 120, count: 130))!);

        [Fact]
        public void EndDate_CutsLaterRows()
        {
            var input = Sample(); input.EndDate = "2026-08-20";
            var text = LlmDataBuilder.Build(input)!;
            Assert.Contains("~08/20", text);
            Assert.DoesNotContain("\n0821,", text);
        }

        [Fact]
        public void Units_InstitutionalInLots_MarginRaw()
        {
            var lines = LlmDataBuilder.Build(Sample())!.Split('\n');
            var cols = lines[Array.FindIndex(lines, l => l.StartsWith("d,o,"))].Split(',');
            var last = lines.Last(l => l.Length > 0 && char.IsDigit(l[0]) && l.Split(',').Length == cols.Length).Split(',');
            Assert.Equal("5000", last[Array.IndexOf(cols, "fi")]);     // 5,000,000 股 = 5000 張
            Assert.Equal("-1000", last[Array.IndexOf(cols, "it")]);
            Assert.Equal("8079", last[Array.IndexOf(cols, "mg")]);     // 融資本來就是張
            Assert.Equal("74.2", last[Array.IndexOf(cols, "fh")]);
        }

        [Fact]
        public void Summary_ShowsInstitutionalStreak() => Assert.Contains("外資連買", LlmDataBuilder.Build(Sample())!);

        [Theory]
        [InlineData("1-999", 1L)]
        [InlineData("400,001-600,000", 400001L)]
        [InlineData("more than 1,000,001", 1000001L)]
        [InlineData("total", null)]
        public void LevelLower_ParsesFinMindLevels(string level, long? expected) => Assert.Equal(expected, LlmDataBuilder.LevelLower(level));

        [Fact]
        public void Holding_SumsFourGroups()
        {
            var input = Sample();
            input.HoldingLevels.AddRange(new[]
            {
                new StockHoldingLevelEntity { StockId = "2330", Date = "2026-10-02", Level = "1-999", People = 500, Percent = 1 },
                new StockHoldingLevelEntity { StockId = "2330", Date = "2026-10-02", Level = "50,001-100,000", People = 40, Percent = 4 },
                new StockHoldingLevelEntity { StockId = "2330", Date = "2026-10-02", Level = "400,001-600,000", People = 10, Percent = 5 },
                new StockHoldingLevelEntity { StockId = "2330", Date = "2026-10-02", Level = "more than 1,000,001", People = 3, Percent = 80 },
            });
            Assert.Contains("1002,1,500,4,40,5,10,80,3", LlmDataBuilder.Build(input)!);
        }

        [Fact]
        public void Holding_WeeksFollowRange()
        {
            var input = Sample();   // 最後一天 2026-10-21，預設 Days 的區間
            input.Days = 20;
            string last = input.Prices.Max(p => p.TradeDate);
            for (int w = 0; w < 12; w++)
                input.HoldingLevels.Add(new StockHoldingLevelEntity { StockId = "2330", Date = DateTime.Parse(last).AddDays(-7 * w).ToString("yyyy-MM-dd"), Level = "1-999", People = 100 + w, Percent = 1 });
            var short20 = LlmDataBuilder.Build(input)!;
            input.Days = 120;
            var long120 = LlmDataBuilder.Build(input)!;
            int Rows(string text) => text.Split('\n').SkipWhile(l => !l.StartsWith("股權分散")).Skip(1).TakeWhile(l => l.Length > 0 && char.IsDigit(l[0])).Count();
            Assert.True(Rows(long120) > Rows(short20));
            Assert.InRange(Rows(short20), 2, 6);
        }

        [Fact]
        public void Revenue_NotYetPublishedMonth_IsHidden()
        {
            var input = Sample(); // 最後一天 2026-10-21
            input.Revenue.Add(new StockMonthRevenueEntity { StockId = "2330", RevenueYear = 2026, RevenueMonth = 9, Revenue = 300_000_000_00 });
            input.Revenue.Add(new StockMonthRevenueEntity { StockId = "2330", RevenueYear = 2026, RevenueMonth = 10, Revenue = 999_000_000_00 });
            var text = LlmDataBuilder.Build(input)!;
            Assert.Contains("2609,300", text);
            Assert.DoesNotContain("2610,", text);
        }

        [Fact]
        public void MacroColumns_OnlyWhenDataExists_AndAlignedWithHeader()
        {
            var plain = LlmDataBuilder.Build(Sample())!;
            Assert.DoesNotContain(",otc", plain); Assert.DoesNotContain(",ffn", plain); Assert.DoesNotContain(",fx", plain); Assert.DoesNotContain("產業:", plain);

            var input = Sample();
            input.IndustryName = "半導體業";
            foreach (var p in input.Prices.ToList())
                foreach (var id in new[] { "A", "B", "C" })
                    input.IndustryPrices.Add(new StockDailyPriceEntity { StockId = id, TradeDate = p.TradeDate, ClosePrice = p.ClosePrice });
            for (int i = 0; i < 80; i++)
            {
                string d = input.Prices[i].TradeDate;
                input.Otc.Add(new MarketIndexEntity { Code = "OTC", TradeDate = d, Close = 200 + i });
                input.UsdTwd.Add(new MarketIndexEntity { Code = "USDTWD", TradeDate = d, Close = 31.5 });
                input.MarketForeign.Add(new MarketForeignNet(d, 12.6, 900));
            }
            var text = LlmDataBuilder.Build(input)!;
            Assert.Contains("產業:半導體業", text.Split('\n')[0]);
            var lines = text.Split('\n');
            int header = Array.FindIndex(lines, l => l.StartsWith("d,o,h,l,c,"));
            Assert.EndsWith(",otc,ind,ffn,fx", lines[header]);
            Assert.Equal(lines[header].Split(',').Length, lines[header + 1].Split(',').Length);
            Assert.EndsWith(",31.5", lines[header + 1]);
            Assert.Contains("13,31.5", lines[header + 1]);            // ffn 12.6 → 13
            Assert.Contains("全市場外資(億元):5日63 20日252", text);
        }

        [Fact]
        public void IndustryChange_AveragesAndSkipsOutliers()
        {
            var dates = new List<string> { "2026-12-01", "2026-12-02", "2026-12-03" };
            StockDailyPriceEntity P(string id, string d, double c) => new() { StockId = id, TradeDate = d, ClosePrice = c };
            var rows = new List<StockDailyPriceEntity>
            {
                P("A", dates[0], 100), P("A", dates[1], 102), P("A", dates[2], 102),
                P("B", dates[0], 100), P("B", dates[1], 104), P("B", dates[2], 104),
                P("C", dates[0], 100), P("C", dates[1], 100), P("C", dates[2], 99),
                P("X", dates[0], 100), P("X", dates[1], 50),                      // 除權息式的 -50% 不計入
            };
            var r = LlmDataBuilder.IndustryChange(rows, dates, out int count);
            Assert.Equal(4, count);
            Assert.Equal(2.0, r["2026-12-02"], 6);            // (2+4+0)/3
            Assert.Equal(-1.0 / 3, r["2026-12-03"], 6);       // (0+0-1)/3；X 沒有 12-03 不計
            Assert.False(LlmDataBuilder.IndustryChange(rows.Where(x => x.StockId != "C").ToList(), dates, out _).ContainsKey("2026-12-02"));   // 少於 3 檔不算
        }

        [Fact]
        public void Templates_ComposeReplacesDate()
        {
            var t = LlmPromptTemplates.All.First(x => x.Key == "move");
            var s = LlmPromptTemplates.Compose(t, "DATA", "2026-12-05");
            Assert.Contains("2026-12-05", s); Assert.DoesNotContain("{DATE}", s); Assert.EndsWith("DATA\n```", s);
        }
    }
}

namespace StockDashboard.Tests
{
    public class TokenEstimatorTests
    {
        [Fact]
        public void Estimate_EmptyIsZero() => Assert.Equal(0, StockDashboard.Services.LlmExport.TokenEstimator.Estimate(""));

        [Fact]
        public void Estimate_CjkCountsOnePerChar_AsciiAboutThreePointFive()
        {
            Assert.Equal(4, StockDashboard.Services.LlmExport.TokenEstimator.Estimate("請分析股票"[..4]));
            Assert.Equal(2, StockDashboard.Services.LlmExport.TokenEstimator.Estimate("1234567"));
        }

        [Theory]
        [InlineData(9_999, "ok")]
        [InlineData(10_000, "warn")]
        [InlineData(30_000, "warn")]
        [InlineData(30_001, "high")]
        public void Level_Thresholds(int tokens, string level) => Assert.Equal(level, StockDashboard.Services.LlmExport.TokenEstimator.Level(tokens));
    }
}
