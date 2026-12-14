using StockDashboard.Models.Entities;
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
        public void Holding_SumsBigHolders()
        {
            var input = Sample();
            input.HoldingLevels.AddRange(new[]
            {
                new StockHoldingLevelEntity { StockId = "2330", Date = "2026-10-02", Level = "1-999", People = 500, Percent = 1 },
                new StockHoldingLevelEntity { StockId = "2330", Date = "2026-10-02", Level = "400,001-600,000", People = 10, Percent = 5 },
                new StockHoldingLevelEntity { StockId = "2330", Date = "2026-10-02", Level = "more than 1,000,001", People = 3, Percent = 80 },
            });
            Assert.Contains("1002,85,80,500", LlmDataBuilder.Build(input)!);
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
        public void Templates_ComposeReplacesDate()
        {
            var t = LlmPromptTemplates.All.First(x => x.Key == "move");
            var s = LlmPromptTemplates.Compose(t, "DATA", "2026-12-05");
            Assert.Contains("2026-12-05", s); Assert.DoesNotContain("{DATE}", s); Assert.EndsWith("DATA\n```", s);
        }
    }
}
