using System.Globalization;
using StockDashboard.Models;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Services
{
    /// <summary>
    /// 一次掃描要用的全部設定 (已從畫面狀態轉成服務參數)。型態掃描頁與回測頁共用同一份訊號設定。
    /// OppositePatterns：全部已註冊的空頭型態與目前的參數 (回測「反向型態出場」用，不受型態勾選影響)。
    /// </summary>
    public sealed record ScanRequest(
        List<string> StockIds,
        List<(ICandlePattern Pattern, PatternParameterValues Values)> Patterns,
        List<(ICandlePattern Pattern, PatternParameterValues Values)> OppositePatterns,
        long? MinVolumeLots, string? DateFrom, string? DateTo, int? RecentDays,
        TechnicalConditions Technical, double MinStrength, int BreakoutDays, bool Adjusted, IndicatorSettings Indicators);

    /// <summary>轉換結果：Request 與 Error 擇一 (有錯誤時顯示 Error 給使用者)</summary>
    public record ScanRequestResult(ScanRequest? Request, string? Error);

    public interface IScanRequestBuilder
    {
        Task<ScanRequestResult> BuildAsync(PatternScanState state);
    }

    /// <summary>
    /// 把 PatternScanState (下拉選單與輸入框的原始文字) 轉成 ScanRequest，並檢查輸入。
    /// 檢查順序與錯誤訊息沿用原本型態掃描頁的行為。
    /// </summary>
    public class ScanRequestBuilder : IScanRequestBuilder
    {
        private readonly IEnumerable<ICandlePattern> _patterns;
        private readonly IIndustryRepository _industryRepository;

        public ScanRequestBuilder(IEnumerable<ICandlePattern> patterns, IIndustryRepository industryRepository)
        {
            _patterns = patterns;
            _industryRepository = industryRepository;
        }

        public async Task<ScanRequestResult> BuildAsync(PatternScanState state)
        {
            var all = _patterns.ToList();
            bool isAll = state.PatternKey == PatternScanState.PatternKeyAll;
            // 多型態：型態掃描頁還沒開過 (尚未初始化勾選) 時視為全選，與該頁第一次開啟的預設一致
            var selected = isAll
                ? all.Where(p => !state.PatternSelectionInitialized || state.SelectedPatternKeys.Contains(p.Key)).ToList()
                : new List<ICandlePattern> { all.FirstOrDefault(p => p.Key == state.PatternKey) ?? all[0] };

            if (isAll && selected.Count == 0) return Fail("多型態：請先在「參數設定」勾選至少一個要掃描的型態。");
            if (state.RangePreset == "custom" && state.DateFrom.Length > 0 && state.DateTo.Length > 0 && string.CompareOrdinal(state.DateFrom, state.DateTo) > 0)
                return Fail("自訂範圍的起日不能晚於迄日。");
            if (!TryGetMinVolumeLots(state, out long? minVolumeLots)) return Fail("成交量下限請輸入大於 0 的整數 (單位：張)；不想限制請選「不限」。");
            if (!TryGetTechnical(state, out var technical, out string? technicalError)) return Fail(technicalError!);

            List<string> stockIds;
            try { stockIds = await ResolveStockIdsAsync(state); }
            catch (Exception ex) { return Fail($"讀取產業別失敗: {ex.Message}"); }
            if (stockIds.Count == 0)
                return Fail(state.IndustryCode.Length == 0 ? "請輸入至少一檔股票代號！" : "StockList 找不到這個產業分類的股票 (請先匯入 StockList 或到「API 資料更新」更新股票清單)");

            bool custom = state.RangePreset == "custom";
            return new ScanRequestResult(new ScanRequest(
                stockIds,
                selected.Select(p => (p, state.ValuesFor(p).Clone())).ToList(),
                all.Where(p => p.Direction == PatternDirection.Bearish).Select(p => (p, state.ValuesFor(p).Clone())).ToList(),
                minVolumeLots,
                custom ? state.DateFrom : null, custom ? state.DateTo : null,
                int.TryParse(state.RangePreset, out int recent) ? recent : null,
                technical, state.StrengthMin, int.TryParse(state.BreakoutDays, out int breakout) ? breakout : 0,
                state.Adjusted, state.Display.Indicators.Clone()), null);
        }

        private static ScanRequestResult Fail(string message) => new(null, message);

        // 成交量範圍下限 (張)：不限 = null；自訂要填大於 0 的整數
        private static bool TryGetMinVolumeLots(PatternScanState state, out long? lots)
        {
            lots = null;
            if (state.VolumeMinPreset == string.Empty) return true;
            if (state.VolumeMinPreset != "custom") { lots = long.Parse(state.VolumeMinPreset, CultureInfo.InvariantCulture); return true; }
            if (long.TryParse(state.VolumeMinCustom.Replace(",", "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) && v > 0)
            {
                lots = v;
                return true;
            }
            return false;
        }

        // 技術條件：把下拉選單的選擇轉成 TechnicalConditions (預設都不限)；自訂 RSI 範圍填錯回傳 false
        private static bool TryGetTechnical(PatternScanState state, out TechnicalConditions conditions, out string? error)
        {
            error = null;
            conditions = new TechnicalConditions
            {
                MaOrder = state.MaOrderPreset.Length == 0 ? Array.Empty<int>() : state.MaOrderPreset.Split('-').Select(int.Parse).ToArray(),
                Macd = state.MacdMode switch { "pos" => MacdCondition.Positive, "neg" => MacdCondition.Negative, "cross" => MacdCondition.CrossUp, _ => MacdCondition.None },
                KdCrossDays = int.TryParse(state.KdCrossDays, out int days) ? days : 0
            };
            if (state.RsiPreset == "custom")
            {
                double? Parse(string text, out bool bad)
                {
                    bad = false;
                    if (string.IsNullOrWhiteSpace(text)) return null;
                    if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 && v <= 100) return v;
                    bad = true;
                    return null;
                }
                conditions.RsiMin = Parse(state.RsiMinCustom, out bool badMin);
                conditions.RsiMax = Parse(state.RsiMaxCustom, out bool badMax);
                if (badMin || badMax || (conditions.RsiMin > conditions.RsiMax))
                {
                    error = "RSI 範圍請輸入 0 ~ 100 的數字，且下限不能大於上限 (留白 = 該端不限)。";
                    return false;
                }
            }
            else if (state.RsiPreset.Length > 0)
            {
                var parts = state.RsiPreset.Split('-');
                conditions.RsiMin = double.Parse(parts[0], CultureInfo.InvariantCulture);
                conditions.RsiMax = double.Parse(parts[1], CultureInfo.InvariantCulture);
            }
            return true;
        }

        // 掃描要用的股票代號：自訂 = 輸入框 (允許逗號、空白、頓號分隔)；全部產業 = 每個產業別 (含 ETF) 的聯集；其他 = 該產業別
        private async Task<List<string>> ResolveStockIdsAsync(PatternScanState state)
        {
            if (state.IndustryCode.Length == 0)
            {
                return state.StockIdsInput
                    .Split(new[] { ',', '，', '、', ' ', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().ToUpperInvariant())
                    .Distinct()
                    .ToList();
            }

            var codes = state.IndustryCode == "all"
                ? (await _industryRepository.GetIndustriesAsync()).Select(i => i.Code).ToList()
                : new List<string> { state.IndustryCode };
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var code in codes)
                foreach (var id in await _industryRepository.GetStockIdsByIndustryAsync(code)) ids.Add(id);
            return ids.OrderBy(i => i, StringComparer.Ordinal).ToList();
        }
    }
}
