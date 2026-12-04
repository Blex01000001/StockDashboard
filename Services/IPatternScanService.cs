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
        /// </summary>
        Task<PatternScanResult> ScanAsync(
            IEnumerable<string> stockIds, ICandlePattern pattern, PatternParameterValues values,
            int daysBefore = 10, int daysAfter = 20, IEnumerable<int>? horizons = null, IndicatorSettings? indicators = null, bool adjusted = false, long? minVolumeLots = null);
    }
}
