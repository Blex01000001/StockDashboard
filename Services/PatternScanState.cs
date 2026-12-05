using StockDashboard.Models.Patterns;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Services
{
    /// <summary>
    /// 型態掃描頁的畫面狀態。註冊為 Scoped：Blazor Server 中每個瀏覽器分頁 (連線) 一份，
    /// 切換到其他頁面再回來時元件會重建，但狀態留在這裡，所以輸入、參數與結果都會保留。
    /// 重新整理瀏覽器 (F5) 會建立新連線，狀態會重置。
    /// </summary>
    public class PatternScanState
    {
        public string StockIdsInput { get; set; } = "2330,0050,006208";
        // 產業分類下拉選單目前的選擇：空 = 自訂股票代號 (用上面的輸入)；"all" = 全部產業 (StockList 全部股票與 ETF)；其他為產業別代碼
        public string IndustryCode { get; set; } = "all";   // 預設全部產業 (使用者指定)

        // 自訂範圍 (使用者指定是「日期」)：只列型態成立日在這個範圍內的結果；yyyy-MM-dd，空白 = 該端不限
        // RangePreset：空 = 不限、"20"/"60"/"120" = 每檔最近 N 個交易日、"custom" = 用 DateFrom／DateTo
        public string RangePreset { get; set; } = string.Empty;
        public string DateFrom { get; set; } = string.Empty;
        public string DateTo { get; set; } = string.Empty;

        // 型態：PatternKeyAll = 多型態 (每個型態各用自己的參數一起掃)，其他為單一型態的代號
        public const string PatternKeyAll = "all";
        public string PatternKey { get; set; } = PatternKeyAll;

        // 型態強度下限 (0 ~ 1，0 = 不限，使用者指定 A 做法：每個型態自己定義強度) 與突破條件 ("" 不限／"5"／"10"／"20"／"60" = 前 N 日盤中高低價)
        public double StrengthMin { get; set; }
        public string BreakoutDays { get; set; } = string.Empty;

        // 技術條件 (使用者指定，預設都不限)：均線多頭排列 ("" 不限／"5-20-60" 等)、RSI 範圍 ("" 不限／"30-70" 等／"custom")、
        // MACD 柱狀圖 ("" 不限／pos／neg／cross)、KD 黃金交叉 ("" 不限／"1"當天／"3"／"4"／"5" 近 N 天)
        public string MaOrderPreset { get; set; } = string.Empty;
        public string RsiPreset { get; set; } = string.Empty;
        public string RsiMinCustom { get; set; } = string.Empty;
        public string RsiMaxCustom { get; set; } = string.Empty;
        public string MacdMode { get; set; } = string.Empty;
        public string KdCrossDays { get; set; } = string.Empty;

        // 型態參數區塊是否展開 (預設收折)
        public bool ParamsOpen { get; set; }

        // 多型態：要掃描的型態 (頁面第一次開啟時預設全選，之後使用者可勾選)
        public HashSet<string> SelectedPatternKeys { get; } = new();
        public bool PatternSelectionInitialized { get; set; }

        // 結果排序 (date-desc／date-asc／stock／ret-N-desc／ret-N-asc) 與檢視方式 (chart＝純 K 線圖／split＝K 線圖在左、資料列表在右)
        public string SortKey { get; set; } = "date-desc";
        public string ViewMode { get; set; } = "chart";

        // 結果小卡篩選：all (全部)／bull (多頭型態)／bear (空頭型態)；只影響顯示與勝率，不重新掃描
        public string ResultFilter { get; set; } = "all";

        // 成交量範圍下限 (使用者指定：依型態成立當天的成交量、只設下限、預設不限)：預設值 "" = 不限、"custom" = 自訂 (數值在 VolumeMinCustom)，其他為張數
        public string VolumeMinPreset { get; set; } = string.Empty;
        public string VolumeMinCustom { get; set; } = string.Empty;
        public int PageSize { get; set; } = 10;

        // 用還原股價掃描 (預設原始價；下次掃描生效)
        public bool Adjusted { get; set; } = true;   // 預設用還原股價 (使用者指定)；技術圖表頁仍預設原始價

        // 除了 5 / 10 / 20 日之外，額外計算報酬與勝率的天數 (使用者輸入原文，例如 "60,120")
        public string ExtraHorizonsInput { get; set; } = string.Empty;

        // 附圖、均線、指標參數 (與技術圖表頁共用同一套設定類別)
        public ChartDisplaySettings Display { get; } = new();

        public int PageIndex { get; set; }
        public string Message { get; set; } = string.Empty;
        public PatternScanResult? Result { get; set; }

        // 每種型態各自保留參數，切換型態再切回來不會遺失
        private readonly Dictionary<string, PatternParameterValues> _valuesByPattern = new();

        public PatternParameterValues ValuesFor(ICandlePattern pattern)
        {
            if (!_valuesByPattern.TryGetValue(pattern.Key, out var values))
            {
                values = PatternParameterValues.FromDefaults(pattern.Parameters);
                _valuesByPattern[pattern.Key] = values;
            }
            return values;
        }

        public void ResetValues(ICandlePattern pattern) =>
            _valuesByPattern[pattern.Key] = PatternParameterValues.FromDefaults(pattern.Parameters);
    }
}
