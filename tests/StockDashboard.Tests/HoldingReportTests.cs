using StockDashboard.Models.Entities;
using StockDashboard.Services;
using Xunit;

namespace StockDashboard.Tests
{
    public class HoldingReportTests
    {
        private static StockHoldingLevelEntity Row(string date, string level, long people, long units, double pct) =>
            new() { StockId = "2330", Date = date, Level = level, People = people, Units = units, Percent = pct };

        private static List<StockHoldingLevelEntity> Week(string date) => new()
        {
            Row(date, "1-999", 400, 200_000, 2),
            Row(date, "40,001-50,000", 100, 4_000_000, 8),
            Row(date, "50,001-100,000", 100, 8_000_000, 16),
            Row(date, "400,001-600,000", 20, 10_000_000, 20),
            Row(date, "800,001-1,000,000", 5, 5_000_000, 10),
            Row(date, "more than 1,000,001", 10, 22_800_000, 44),
            Row(date, "total", 635, 50_000_000, 100),
        };

        [Theory]
        [InlineData(1, HoldingGroup.Retail)]
        [InlineData(50_000, HoldingGroup.Retail)]
        [InlineData(50_001, HoldingGroup.Mid)]
        [InlineData(400_001, HoldingGroup.Big)]
        [InlineData(800_001, HoldingGroup.Big)]
        [InlineData(1_000_001, HoldingGroup.Whale)]
        public void GroupOf_SplitsByLots(long lower, HoldingGroup expected) => Assert.Equal(expected, HoldingReport.GroupOf(lower));

        [Theory]
        [InlineData("1-999", "<1")]
        [InlineData("1,000-5,000", "1~5")]
        [InlineData("5,001-10,000", "5~10")]
        [InlineData("400,001-600,000", "400~600")]
        [InlineData("more than 1,000,001", ">1000")]
        public void BandLabel_ConvertsToLots(string level, string expected) => Assert.Equal(expected, HoldingReport.BandLabel(level));

        [Fact]
        public void BuildLatest_UsesLatestWeekAndSumsGroups()
        {
            var rows = Week("2025-01-03").Concat(Week("2025-01-10")).ToList();
            var snap = HoldingReport.BuildLatest(rows)!;
            Assert.Equal("2025-01-10", snap.Date);
            Assert.Equal(6, snap.Bands.Count);                       // total 列不算級距
            var retail = snap.Groups[0];
            Assert.Equal(4_200, retail.Lots);                         // (200,000 + 4,000,000) 股 = 4,200 張
            Assert.Equal(10, retail.HoldPct);
            Assert.Equal(500, retail.People);
            Assert.Equal(500 * 100.0 / 635, retail.PeoplePct!.Value, 6);
            Assert.Equal(15_000, snap.Groups[2].Lots);                // 大戶 = 400~600 + 800~1000
            Assert.Equal(30, snap.Groups[2].HoldPct);
            Assert.Equal(22_800, snap.Groups[3].Lots);
            Assert.Equal(100, snap.Groups.Sum(g => g.HoldPct!.Value), 6);
        }

        [Fact]
        public void BuildLatest_EmptyReturnsNull()
        {
            Assert.Null(HoldingReport.BuildLatest(new List<StockHoldingLevelEntity>()));
            Assert.Null(HoldingReport.BuildLatest(new[] { Row("2025-01-03", "total", 1, 1, 100) }));
        }

        [Fact]
        public void ChartOptions_BarsKeepOneColorPerGroup()
        {
            var snap = HoldingReport.BuildLatest(Week("2025-01-10"))!;
            Assert.Null(DetailChartOptions.HoldingPies(null));
            Assert.Null(DetailChartOptions.HoldingBars(null, false));
            string bars = System.Text.Json.JsonSerializer.Serialize(DetailChartOptions.HoldingBars(snap, false));
            foreach (var color in HoldingReport.GroupColors) Assert.Contains(color, bars);
            string pies = System.Text.Json.JsonSerializer.Serialize(DetailChartOptions.HoldingPies(snap));
            Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(pies, "\"type\":\"pie\"").Count);
        }

        [Fact]
        public void BuildHistory_NeedsTwoWeeksAndSumsGroupsPerWeek()
        {
            Assert.Null(HoldingReport.BuildHistory(Week("2025-01-03")));
            var h = HoldingReport.BuildHistory(Week("2025-01-10").Concat(Week("2025-01-03")))!;
            Assert.Equal(new[] { "2025-01-03", "2025-01-10" }, h.Dates);
            Assert.Equal(6, h.ByLevel.Count);
            Assert.Equal(10, h.ByGroup[0].Pct[1]);                 // <50 張：2 + 8
            Assert.Equal(30, h.ByGroup[2].Pct[0]);                 // 400-1K：20 + 10
            Assert.Equal(44, h.ByGroup[3].Pct[1]);
            string json = System.Text.Json.JsonSerializer.Serialize(DetailChartOptions.HoldingHistoryLines(h, true));
            Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(json, "\"connectNulls\"").Count);
            Assert.Null(DetailChartOptions.HoldingHistoryLines(null, false));
        }
    }
}
