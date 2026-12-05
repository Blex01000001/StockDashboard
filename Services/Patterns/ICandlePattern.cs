using StockDashboard.Models;
using StockDashboard.Models.Patterns;

namespace StockDashboard.Services.Patterns
{
    /// <summary>
    /// 型態的多空方向：決定「勝率」的定義 (看多型態：之後上漲算勝；看空型態：之後下跌算勝)
    /// </summary>
    public enum PatternDirection
    {
        Bullish,
        Bearish
    }

    /// <summary>
    /// 一種 K 線型態。新增型態：實作此介面 → 在 Program.cs 註冊為 ICandlePattern → 補測試，頁面會自動出現。
    /// </summary>
    public static class StrengthMath
    {
        /// <summary>把 value 從 [low, high] 線性對應到 0 ~ 1 (超出範圍截到 0 或 1)；high ≤ low 時回傳 0</summary>
        public static double Scale(double value, double low, double high) =>
            high <= low ? 0 : Math.Clamp((value - low) / (high - low), 0, 1);
    }

    public interface ICandlePattern
    {
        // 唯一識別碼 (英文，存在畫面狀態中)
        string Key { get; }

        // 顯示名稱，例如「看漲吞沒」
        string Name { get; }

        // 一句話說明型態 (顯示在預覽圖下方)
        string Description { get; }

        // 看多或看空 (影響勝率計算)
        PatternDirection Direction { get; }

        // 型態由幾根 K 棒組成；最後一根是「型態成立日」
        int BarCount { get; }

        // 可調參數 (頁面依此產生輸入框)
        IReadOnlyList<PatternParameter> Parameters { get; }

        // candles 由舊到新；判斷 index 那天 (型態最後一根) 是否成立
        bool IsMatch(IReadOnlyList<StockDataPoint> candles, int index, PatternParameterValues values);

        // 型態強度 0 ~ 1 (越大越標準、力道越強)：只在 IsMatch 為 true 的那天呼叫；每個型態自己定義 (見各型態的註解)，
        // 用來顯示在小卡上，並讓使用者設「型態強度 ≥」的下限
        double Strength(IReadOnlyList<StockDataPoint> candles, int index, PatternParameterValues values);

        // 依目前參數產生一段一定符合型態的範例 K 線 (預覽用)
        PatternExample BuildExample(PatternParameterValues values);
    }
}
