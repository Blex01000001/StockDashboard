using StockDashboard.Models.Patterns;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Services
{
    public interface IPatternScanService
    {
        /// <summary>
        /// 掃描多檔股票的指定型態，每筆結果附前 daysBefore 天、後 daysAfter 天的 K 線。
        /// horizons：要計算報酬與勝率的觀察天數；null 時用 5 / 10 / 20。
        /// adjusted：true 時用還原股價 (依 StockExRightEvent 的除權息事件)；預設原始價。
        /// minVolumeLots：成交量範圍下限 (張，1 張 = 1,000 股)，依型態成立當天的成交量；null = 不限，被排除的筆數記在結果的 ExcludedByVolume。
        /// dateFrom / dateTo：型態成立日的範圍 (含頭尾，yyyy-MM-dd)；null = 不限 (成立日之前的資料仍會用來判斷型態)。
        /// recentDays：只留每檔股票最近 N 個交易日內成立的型態 (近 20／60／120 日)；null = 不限，可與日期範圍併用。
        /// technical：技術條件 (均線多頭排列、RSI 範圍、MACD 柱狀圖、KD 黃金交叉)，依型態成立當天的指標值過濾；null／全部不限 = 不過濾，被排除的筆數記在結果的 ExcludedByTechnical。
        /// minStrength：型態強度下限 (0 ~ 1，0 = 不限)；breakoutDays：突破條件 (0 = 不限)，看多型態要求成立日收盤 > 前 N 日盤中最高價、看空型態要求收盤 < 前 N 日盤中最低價 (不含成立日當天)。
        /// </summary>
        Task<PatternScanResult> ScanAsync(
            IEnumerable<string> stockIds, ICandlePattern pattern, PatternParameterValues values,
            int daysBefore = 10, int daysAfter = 20, IEnumerable<int>? horizons = null, IndicatorSettings? indicators = null, bool adjusted = false, long? minVolumeLots = null,
            string? dateFrom = null, string? dateTo = null, int? recentDays = null, TechnicalConditions? technical = null,
            double minStrength = 0, int breakoutDays = 0);

        /// <summary>
        /// 一次掃描多個型態 (多型態)：每個型態用自己的參數；結果合併成一份，每筆結果標明是哪個型態與多空方向。其餘參數同 ScanAsync。
        /// </summary>
        Task<PatternScanResult> ScanManyAsync(
            IEnumerable<string> stockIds, IReadOnlyList<(ICandlePattern Pattern, PatternParameterValues Values)> patterns,
            int daysBefore = 10, int daysAfter = 20, IEnumerable<int>? horizons = null, IndicatorSettings? indicators = null, bool adjusted = false, long? minVolumeLots = null,
            string? dateFrom = null, string? dateTo = null, int? recentDays = null, TechnicalConditions? technical = null,
            double minStrength = 0, int breakoutDays = 0);
    }
}
