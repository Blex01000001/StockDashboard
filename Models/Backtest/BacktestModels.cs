namespace StockDashboard.Models.Backtest
{
    /// <summary>進場訊號來源：手寫型態 / 模型單獨 (每天用模型替每檔股票打分) / 型態＋模型 (型態成立且模型分數達門檻才進場)</summary>
    public enum SignalSource { Pattern, Model, PatternAndModel }

    /// <summary>訊號來源設定 (Source = Pattern 時其餘欄位不用)</summary>
    public class SignalSourceOptions
    {
        public SignalSource Source { get; set; } = SignalSource.Pattern;
        public StockDashboard.Models.Ml.ModelInfo? Model { get; set; }

        /// <summary>模型分數 (淨報酬 &gt; 0 的機率) 達到這個值才算訊號</summary>
        public double Threshold { get; set; } = 0.5;

        /// <summary>模型單獨：同一檔股票出現訊號後，接下來這幾個交易日的訊號略過 (否則連續好幾天的訊號會重複計入、互相高度相關)；0 = 不略過</summary>
        public int CooldownDays { get; set; } = 10;
    }

    /// <summary>出場原因</summary>
    public enum ExitReason { Time, StopLoss, TakeProfit, Opposite, Open, TrailingStop, PriceTarget, BeforeExDividend }
    // PriceTarget = 潛力回測：收盤達賣出倍數價 (隔天開盤賣)；BeforeExDividend = 潛力回測：預估除息日前 N 天收盤賣出

    /// <summary>
    /// 回測規則 (使用者指定)：訊號隔天開盤價進場；出場條件 (持有滿 N 日收盤、停損、停利、移動停損、反向型態) 各自可啟用，符合任一個就出場 (先到先出)。
    /// 一個出場條件都沒設時永遠不會出場 (全部算未平倉)，頁面會要求至少啟用一個。
    /// 成本：手續費 0.1425% 買賣各一次 × 券商折扣、賣出證交稅 0.3% (ETF 0.1%)。
    /// </summary>
    public class BacktestRules
    {
        public const double FeeRate = 0.001425;       // 手續費 (無折扣)
        public const double TaxRate = 0.003;          // 證交稅 (股票)
        public const double EtfTaxRate = 0.001;       // 證交稅 (ETF，代號 00 開頭)

        // 持有幾個交易日 (含進場當天；進場日開盤買、第 N 天收盤賣，等於訊號日之後第 N 天收盤，與型態掃描的 N 日報酬一致)；null = 不設
        public int? HoldDays { get; set; } = 10;

        // 停損 / 停利 % (相對進場價；null = 不設)
        public double? StopLossPct { get; set; }
        public double? TakeProfitPct { get; set; }

        // 移動停損 % (null = 不設)：從進場後的最高價往下回落達此 % 就賣 (最高價用前一天以前的盤中最高價，進場價也算)
        public double? TrailingStopPct { get; set; }

        // 反向型態出場：持有期間出現空頭型態，隔天開盤賣出
        public bool ExitOnOpposite { get; set; }

        // 資金模擬 (null = 只做每筆獨立的交易統計)
        public CapitalRules? Capital { get; set; }

        // 樣本切分日 (yyyy-MM-dd，null = 不切分)：進場日早於它是樣本內，之後是樣本外
        public string? SplitDate { get; set; }

        // 券商折扣 (0 ~ 1；0.2 = 兩折)
        public double FeeDiscount { get; set; } = 0.2;

        public static double TaxRateOf(string stockId) => stockId.StartsWith("00", StringComparison.Ordinal) ? EtfTaxRate : TaxRate;
    }

    /// <summary>
    /// 資金模擬設定 (使用者指定第二版)：每筆投入 = 進場前一天收盤的總資產 × PositionPct；同時持有達 MaxPositions 檔就不再進場；
    /// 同一天訊號太多時依型態強度由高到低先買；賣出的錢隔天才能再用。LotSize 1 = 零股、1000 = 整張。
    /// </summary>
    /// <summary>每筆投入的算法：總資產的固定 % (預設)、固定金額、固定股數</summary>
    public enum PositionSizing { PercentOfEquity, FixedAmount, FixedShares }

    public class CapitalRules
    {
        public PositionSizing Sizing { get; set; } = PositionSizing.PercentOfEquity;
        /// <summary>Sizing = FixedAmount：每筆投入的金額 (元)，不超過現金</summary>
        public double FixedAmount { get; set; } = 100_000;
        /// <summary>Sizing = FixedShares：每筆買的股數 (無條件捨去到交易單位)，現金不夠就略過</summary>
        public int FixedShares { get; set; } = 1000;

        public double InitialCapital { get; set; } = 1_000_000;
        public double PositionPct { get; set; } = 10;
        public int MaxPositions { get; set; } = 10;
        public int LotSize { get; set; } = 1;

        // 手續費最低：整張 20 元、零股 1 元
        public double MinFee => LotSize >= 1000 ? 20 : 1;
    }

    /// <summary>一筆模擬交易 (每筆訊號獨立一單位，不考慮資金)</summary>
    public class BacktestTrade
    {
        public string StockId { get; set; } = string.Empty;
        public string? StockName { get; set; }
        public string PatternName { get; set; } = string.Empty;
        public double Strength { get; set; }
        public string SignalDate { get; set; } = string.Empty;
        public string EntryDate { get; set; } = string.Empty;
        public double EntryPrice { get; set; }
        public string ExitDate { get; set; } = string.Empty;
        public double ExitPrice { get; set; }
        public ExitReason Reason { get; set; }
        public int HoldTradingDays { get; set; }

        // 扣成本前後的報酬 %
        public double GrossReturnPct { get; set; }
        public double NetReturnPct { get; set; }

        // 資金模擬結果：Shares = 0 表示沒有執行 (Skipped 說明原因)；Pnl = 實際損益金額 (含成本)
        public int Shares { get; set; }
        public double Pnl { get; set; }
        public string? Skipped { get; set; }

        // 資料到最後一天還沒出場 (以最後收盤價估算)；不計入績效統計
        public bool IsOpen => Reason == ExitReason.Open;
    }

    public class BacktestStats
    {
        public int Count { get; set; }
        public int Wins { get; set; }
        public double WinRate => Count == 0 ? 0 : Wins * 100.0 / Count;
        public double AvgReturn { get; set; }
        public double MedianReturn { get; set; }
        public double AvgWin { get; set; }
        public double AvgLoss { get; set; }
        public double? PayoffRatio { get; set; }       // 平均獲利 / 平均虧損
        public double? ProfitFactor { get; set; }      // 總獲利 / 總虧損
        public double MaxWin { get; set; }
        public double MaxLoss { get; set; }
        public double AvgHoldDays { get; set; }
        public double TotalReturn { get; set; }        // 每筆等額、報酬 % 直接加總
        public double MaxDrawdown { get; set; }        // 累積報酬曲線的最大回落 (百分點)
    }

    public record EquityPoint(string Date, double Cumulative);

    /// <summary>資金模擬的績效</summary>
    public class CapitalResult
    {
        public double InitialCapital { get; set; }
        public double FinalEquity { get; set; }
        public double TotalReturnPct { get; set; }
        public double? AnnualizedPct { get; set; }       // 年化報酬 (期間不到 1 個月不算)
        public double MaxDrawdownPct { get; set; }       // 資產曲線由前高往下掉的最大 %
        public int Executed { get; set; }
        public int SkippedMaxPositions { get; set; }
        public int SkippedNoCash { get; set; }
        public double AvgPositions { get; set; }
        public double AvgExposurePct { get; set; }       // 平均持股市值 ÷ 總資產
        public int OpenPositions { get; set; }           // 期末還沒賣出的部位 (以收盤價計入資產，不含賣出成本)
        public List<EquityPoint> Curve { get; set; } = new();   // 每個交易日的總資產 (金額)
    }
    public record HistogramBin(string Label, int Count, bool IsLoss);
    public record YearRow(string Year, int Count, double WinRate, double AvgReturn);

    public class BacktestResult
    {
        public List<BacktestTrade> Trades { get; set; } = new();     // 全部 (含未平倉)，依進場日由新到舊
        public BacktestStats Stats { get; set; } = new();
        public List<EquityPoint> Equity { get; set; } = new();
        public List<HistogramBin> Histogram { get; set; } = new();
        public List<YearRow> Yearly { get; set; } = new();
        public CapitalResult? Capital { get; set; }

        // 樣本內 (進場日 < 切分日) / 樣本外 (≥ 切分日) 的績效；沒有設定切分日為 null
        public string? SplitDate { get; set; }
        public BacktestStats? InSample { get; set; }
        public BacktestStats? OutSample { get; set; }
        public Dictionary<ExitReason, int> ExitCounts { get; set; } = new();

        public int SignalCount { get; set; }           // 進場訊號數 (手寫型態：已套用所有訊號篩選；用模型時：分數達門檻、已略過冷卻期)
        public int ExcludedByModel { get; set; }       // 型態＋模型：型態成立但模型分數未達門檻 (或特徵不足) 而被排除的筆數
        public string SourceText { get; set; } = "手寫型態";   // 訊號來源說明 (顯示用)
        public int NoEntryCount { get; set; }          // 訊號是最後一天，還沒有隔天開盤價可進場
        public int OpenCount => Trades.Count(t => t.IsOpen);
        public List<string> StocksWithoutData { get; set; } = new();
        public string Adjusted { get; set; } = string.Empty;
    }
}
