using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>股權分散的四個族群 (依持股張數；1 張 = 1,000 股)</summary>
    public enum HoldingGroup { Retail = 0, Mid = 1, Big = 2, Whale = 3 }

    /// <summary>某一持股級距的一週資料 (張、占比皆已換算)</summary>
    public record HoldingBand(string Label, HoldingGroup Group, double Lots, double? HoldPct, long? People, double? PeoplePct);

    /// <summary>某一族群的合計</summary>
    public record HoldingGroupSum(HoldingGroup Group, string Name, double Lots, double? HoldPct, long People, double? PeoplePct);

    /// <summary>某檔股票某一週的股權分散 (族群合計＋各級距)</summary>
    public record HoldingSnapshot(string Date, IReadOnlyList<HoldingGroupSum> Groups, IReadOnlyList<HoldingBand> Bands);

    /// <summary>歷週持股占比：Dates 由舊到新；ByGroup／ByLevel 的每個值與 Dates 一一對應 (該週沒有該級距為 null)</summary>
    public record HoldingHistory(IReadOnlyList<string> Dates, IReadOnlyList<(HoldingGroup Group, double?[] Pct)> ByGroup, IReadOnlyList<(string Label, HoldingGroup Group, double?[] Pct)> ByLevel);

    /// <summary>
    /// 股權分散圖表用的整理 (純函式，不查資料庫)。
    /// 族群 (張，1K = 1000 張)：&lt;50、50-400、400-1K、≥1K。
    /// 集保的級距在 400,001~600,000 股一格橫跨 500 張，無法拆開，所以整格歸入 400-1K (與 LlmDataBuilder 的 400 張門檻一致)。
    /// </summary>
    public static class HoldingReport
    {
        public static readonly string[] GroupNames = { "<50 張", "50-400 張", "400-1K 張", "≥1K 張" };
        /// <summary>表格用的完整族群名稱 (名稱＋張數範圍)</summary>
        public static readonly string[] GroupTitles = { "散戶 < 50張", "中實戶 50-400張", "大戶 400-1K張", "千張大戶 ≥1K張" };
        public static readonly string[] GroupColors = { "#4aa3ff", "#26c6da", "#f5b942", "#b388ff" };

        /// <summary>依級距下限股數分族群</summary>
        public static HoldingGroup GroupOf(long lowerShares) =>
            lowerShares < 50_001 ? HoldingGroup.Retail
            : lowerShares < 400_001 ? HoldingGroup.Mid
            : lowerShares < 1_000_001 ? HoldingGroup.Big
            : HoldingGroup.Whale;

        /// <summary>取最新一週 (rows 可含多週、含 "total" 列)；沒有任何可辨識的級距回傳 null</summary>
        public static HoldingSnapshot? BuildLatest(IEnumerable<StockHoldingLevelEntity> rows)
        {
            var list = rows.ToList();
            string? date = list.Where(r => LlmExport.LlmDataBuilder.LevelLower(r.Level) != null).Select(r => r.Date).DefaultIfEmpty().Max(StringComparer.Ordinal);
            if (date == null) return null;
            var week = list.Where(r => r.Date == date).ToList();
            var levels = week
                .Select(r => (Row: r, Lower: LlmExport.LlmDataBuilder.LevelLower(r.Level)))
                .Where(x => x.Lower != null && !x.Row.Level.Equals("total", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Lower).ToList();
            if (levels.Count == 0) return null;

            long totalPeople = week.FirstOrDefault(r => r.Level.Equals("total", StringComparison.OrdinalIgnoreCase))?.People
                ?? levels.Sum(x => x.Row.People ?? 0);
            double totalUnits = levels.Sum(x => (double)(x.Row.Units ?? 0));

            var bands = levels.Select(x =>
            {
                double lots = (x.Row.Units ?? 0) / 1000.0;
                double? holdPct = x.Row.Percent ?? (totalUnits > 0 ? (x.Row.Units ?? 0) / totalUnits * 100 : null);
                double? peoplePct = totalPeople > 0 && x.Row.People != null ? x.Row.People.Value * 100.0 / totalPeople : null;
                return new HoldingBand(BandLabel(x.Row.Level), GroupOf(x.Lower!.Value), lots, holdPct, x.Row.People, peoplePct);
            }).ToList();

            var groups = Enum.GetValues<HoldingGroup>().Select(g =>
            {
                var b = bands.Where(x => x.Group == g).ToList();
                return new HoldingGroupSum(g, GroupNames[(int)g],
                    b.Sum(x => x.Lots),
                    b.Any(x => x.HoldPct != null) ? b.Sum(x => x.HoldPct ?? 0) : null,
                    b.Sum(x => x.People ?? 0),
                    totalPeople > 0 ? b.Sum(x => x.People ?? 0) * 100.0 / totalPeople : null);
            }).ToList();
            return new HoldingSnapshot(date, groups, bands);
        }

        /// <summary>每週的持股占比 (族群合計＋各級距)；少於 2 週回傳 null (畫不出折線)</summary>
        public static HoldingHistory? BuildHistory(IEnumerable<StockHoldingLevelEntity> rows)
        {
            var levels = rows
                .Select(r => (Row: r, Lower: LlmExport.LlmDataBuilder.LevelLower(r.Level)))
                .Where(x => x.Lower != null && !x.Row.Level.Equals("total", StringComparison.OrdinalIgnoreCase)).ToList();
            var dates = levels.Select(x => x.Row.Date).Distinct(StringComparer.Ordinal).OrderBy(d => d, StringComparer.Ordinal).ToList();
            if (dates.Count < 2) return null;
            var dateIdx = dates.Select((d, i) => (d, i)).ToDictionary(x => x.d, x => x.i);
            // 每週的總股數 (Percent 缺值時用股數推算)
            var totals = levels.GroupBy(x => x.Row.Date).ToDictionary(g => g.Key, g => g.Sum(x => (double)(x.Row.Units ?? 0)));
            double? PctOf(StockHoldingLevelEntity r) => r.Percent ?? (totals[r.Date] > 0 && r.Units != null ? r.Units.Value / totals[r.Date] * 100 : null);

            var byLevel = levels.GroupBy(x => x.Lower!.Value).OrderBy(g => g.Key).Select(g =>
            {
                var arr = new double?[dates.Count];
                foreach (var x in g) arr[dateIdx[x.Row.Date]] = PctOf(x.Row);
                return (BandLabel(g.First().Row.Level), GroupOf(g.Key), arr);
            }).ToList();
            var byGroup = Enum.GetValues<HoldingGroup>().Select(gr =>
            {
                var arr = new double?[dates.Count];
                foreach (var l in byLevel.Where(l => l.Item2 == gr))
                    for (int i = 0; i < arr.Length; i++)
                        if (l.arr[i] != null) arr[i] = (arr[i] ?? 0) + l.arr[i];
                return (gr, arr);
            }).ToList();
            return new HoldingHistory(dates, byGroup, byLevel);
        }

        /// <summary>級距原文換成張的標籤：「1-999」→「&lt;1」、「1,000-5,000」→「1~5」、「400,001-600,000」→「400~600」、「more than 1,000,001」→「&gt;1000」</summary>
        public static string BandLabel(string level)
        {
            var nums = new List<long>();
            var cur = new System.Text.StringBuilder();
            foreach (char ch in level + " ")
            {
                if (char.IsDigit(ch)) cur.Append(ch);
                else if (ch == ',') continue;
                else if (cur.Length > 0) { nums.Add(long.Parse(cur.ToString())); cur.Clear(); }
            }
            if (nums.Count == 0) return level;
            if (nums.Count == 1) return $">{(nums[0] - 1) / 1000}";
            long lower = nums[0] <= 1 || nums[0] == 1000 ? nums[0] / 1000 : (nums[0] - 1) / 1000;
            return lower == 0 ? $"<{(nums[1] + 1) / 1000}" : $"{lower}~{nums[1] / 1000}";
        }
    }
}
