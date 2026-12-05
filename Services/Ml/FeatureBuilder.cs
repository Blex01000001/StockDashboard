using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Services.Ml
{
    /// <summary>
    /// 機器學習特徵 (使用者指定：特徵只在 C# 算一次；匯出訓練資料與回測打分共用這一份，避免兩邊算法不一致)。
    /// 每個交易日一列，只用「當天收盤以前」的資料 (沒有偷看未來)；全部是比例／無單位數值，不同價位的股票可以放在一起訓練。
    /// 資料不足或算不出來的欄位為 NaN (LightGBM 能直接處理；之後換 MLP 時由訓練端填補)。
    /// 改特徵 (新增、刪除、改公式、改順序) 一律要升 <see cref="Version"/>：舊模型的 meta.json 記著版本，版本不符回測會拒絕使用。
    /// </summary>
    public static class FeatureBuilder
    {
        public const int Version = 1;

        /// <summary>前面不足這麼多根 K 線的日子不產生特徵 (60 日報酬、60 日均線需要)</summary>
        public const int MinHistory = 60;

        /// <summary>特徵名稱與順序 (ONNX 模型輸入的欄位順序必須一致)</summary>
        public static readonly string[] Names =
        {
            // 報酬：收盤相對 N 日前
            "ret_1", "ret_3", "ret_5", "ret_10", "ret_20", "ret_60",
            // 當天 K 棒型態：跳空、實體、上下影線、振幅 (都除以前一天收盤)、收盤在當天區間的位置 (0 = 最低、1 = 最高)
            "gap", "body", "upper_shadow", "lower_shadow", "day_range", "close_pos",
            // 均線：收盤相對均線的乖離、均線斜率、多頭排列 (MA5 > MA10 > MA20 = 1)
            "ma5_dev", "ma10_dev", "ma20_dev", "ma60_dev", "ma5_slope", "ma20_slope", "ma_bull",
            // 波動與位置：20 日報酬標準差、14 日平均真實波幅 / 收盤、離 60 日高低點的距離、布林位置 (收盤 − MA20) / (2 倍標準差)
            "vol_20", "atr_14", "dist_high_60", "dist_low_60", "bb_pos",
            // 量：成交量 / 前 5、20 日均量、20 日平均成交金額 (取對數，反映流動性)
            "vol_ratio_5", "vol_ratio_20", "log_amount_20",
            // 指標：RSI (6、12)、MACD 的 DIF 與柱狀 (都除以收盤)、KD (9, 3, 3)
            "rsi_6", "rsi_12", "macd_dif", "macd_osc", "kd_k", "kd_d", "kd_diff",
            // 大盤 (加權指數 TWII)：報酬、離 20 日均線的乖離、個股相對大盤的 20 日報酬；沒有大盤資料為 NaN
            "twii_ret_1", "twii_ret_5", "twii_ret_20", "twii_ma20_dev", "rel_ret_20"
        };

        public static int Count => Names.Length;

        /// <summary>
        /// 計算整檔股票每個交易日的特徵 (回傳長度 = K 線數；前 <see cref="MinHistory"/> 根為 null)。
        /// twii：加權指數日線 (由舊到新)，可為 null；個股交易日沒有大盤資料時取最近一個較早的交易日。
        /// </summary>
        public static double[]?[] Compute(IReadOnlyList<StockDataPoint> candles, IReadOnlyList<MarketIndexEntity>? twii = null)
        {
            int n = candles.Count;
            var rows = new double[]?[n];
            if (n <= MinHistory) return rows;

            var open = new double[n]; var high = new double[n]; var low = new double[n]; var close = new double[n]; var vol = new double[n];
            for (int i = 0; i < n; i++)
            {
                open[i] = candles[i].Open; high[i] = candles[i].High; low[i] = candles[i].Low; close[i] = candles[i].Close; vol[i] = candles[i].Volume;
            }

            // 前綴和：任意區間平均 O(1)
            var sumClose = Prefix(close);
            var sumVol = Prefix(vol);
            var amount = new double[n];
            for (int i = 0; i < n; i++) amount[i] = close[i] * vol[i];
            var sumAmount = Prefix(amount);

            var dayRet = new double[n];   // 當天相對前一天收盤的報酬
            var trueRange = new double[n];
            for (int i = 1; i < n; i++)
            {
                dayRet[i] = Ratio(close[i], close[i - 1]);
                trueRange[i] = Math.Max(high[i] - low[i], Math.Max(Math.Abs(high[i] - close[i - 1]), Math.Abs(low[i] - close[i - 1])));
            }

            const int d = 6;   // 指標小數位 (比預設的位數多，避免特徵被四捨五入吃掉資訊)
            var rsi6 = TechnicalIndicators.Rsi(close, 6, d);
            var rsi12 = TechnicalIndicators.Rsi(close, 12, d);
            var (dif, _, osc) = TechnicalIndicators.Macd(close, 12, 26, 9, d);
            var (kv, dv) = TechnicalIndicators.Kd(high, low, close, 9, 3, 3, d);

            // 加權指數：每個個股交易日對應到「當天或之前最近一個」大盤交易日
            int[]? twiiPos = null;
            double[]? twiiClose = null;
            if (twii is { Count: > 0 })
            {
                twiiClose = twii.Select(r => r.Close).ToArray();
                twiiPos = new int[n];
                int p = -1;
                for (int i = 0; i < n; i++)
                {
                    while (p + 1 < twii.Count && string.CompareOrdinal(twii[p + 1].TradeDate, candles[i].Date) <= 0) p++;
                    twiiPos[i] = p;
                }
            }
            double[]? twiiSum = twiiClose == null ? null : Prefix(twiiClose);

            for (int i = MinHistory; i < n; i++)
            {
                var f = new double[Names.Length];
                int k = 0;
                void Add(double v) => f[k++] = double.IsFinite(v) ? v : double.NaN;

                foreach (int back in new[] { 1, 3, 5, 10, 20, 60 }) Add(Ratio(close[i], close[i - back]));

                double prev = close[i - 1];
                Add(Ratio(open[i], prev));
                Add(prev > 0 ? (close[i] - open[i]) / prev : double.NaN);
                Add(prev > 0 ? (high[i] - Math.Max(open[i], close[i])) / prev : double.NaN);
                Add(prev > 0 ? (Math.Min(open[i], close[i]) - low[i]) / prev : double.NaN);
                Add(prev > 0 ? (high[i] - low[i]) / prev : double.NaN);
                Add(high[i] > low[i] ? (close[i] - low[i]) / (high[i] - low[i]) : 0.5);

                double ma5 = Avg(sumClose, i, 5), ma10 = Avg(sumClose, i, 10), ma20 = Avg(sumClose, i, 20), ma60 = Avg(sumClose, i, 60);
                Add(Ratio(close[i], ma5)); Add(Ratio(close[i], ma10)); Add(Ratio(close[i], ma20)); Add(Ratio(close[i], ma60));
                Add(Ratio(ma5, Avg(sumClose, i - 3, 5)));
                Add(Ratio(ma20, Avg(sumClose, i - 5, 20)));
                Add(ma5 > ma10 && ma10 > ma20 ? 1 : 0);

                double std20 = StdDev(dayRet, i, 20);
                Add(std20);
                double atr = 0;
                for (int j = i - 13; j <= i; j++) atr += trueRange[j];
                Add(close[i] > 0 ? atr / 14 / close[i] : double.NaN);
                double hi60 = double.MinValue, lo60 = double.MaxValue;
                for (int j = i - 59; j <= i; j++) { hi60 = Math.Max(hi60, high[j]); lo60 = Math.Min(lo60, low[j]); }
                Add(Ratio(close[i], hi60)); Add(Ratio(close[i], lo60));
                double std20Price = StdDev(close, i, 20);
                Add(std20Price > 0 ? (close[i] - ma20) / (2 * std20Price) : 0);

                // 量比：當天量 / 前 N 日均量 (不含當天)
                Add(Ratio(vol[i], Avg(sumVol, i - 1, 5)));
                Add(Ratio(vol[i], Avg(sumVol, i - 1, 20)));
                Add(Math.Log(1 + Avg(sumAmount, i, 20)));

                Add(rsi6[i] ?? double.NaN); Add(rsi12[i] ?? double.NaN);
                Add(dif[i] is double dd && close[i] > 0 ? dd / close[i] : double.NaN);
                Add(osc[i] is double oo && close[i] > 0 ? oo / close[i] : double.NaN);
                Add(kv[i] ?? double.NaN); Add(dv[i] ?? double.NaN);
                Add(kv[i] is double kk && dv[i] is double dk ? kk - dk : double.NaN);

                if (twiiPos != null && twiiClose != null && twiiSum != null && twiiPos[i] >= 60)
                {
                    int q = twiiPos[i];
                    double r20 = Ratio(twiiClose[q], twiiClose[q - 20]);
                    Add(Ratio(twiiClose[q], twiiClose[q - 1]));
                    Add(Ratio(twiiClose[q], twiiClose[q - 5]));
                    Add(r20);
                    Add(Ratio(twiiClose[q], Avg(twiiSum, q, 20)));
                    Add(f[4] - r20);   // 個股 20 日報酬 − 大盤 20 日報酬
                }
                else
                {
                    for (int t = 0; t < 5; t++) Add(double.NaN);
                }
                rows[i] = f;
            }
            return rows;
        }

        // 價格比 − 1 (分母 ≤ 0 → NaN)
        private static double Ratio(double value, double baseValue) => baseValue > 0 ? value / baseValue - 1 : double.NaN;

        private static double[] Prefix(double[] values)
        {
            var sum = new double[values.Length + 1];
            for (int i = 0; i < values.Length; i++) sum[i + 1] = sum[i] + values[i];
            return sum;
        }

        // 到 index 為止 (含) 最近 period 筆的平均；資料不足回傳 NaN
        private static double Avg(double[] prefix, int index, int period) =>
            index - period + 1 < 0 ? double.NaN : (prefix[index + 1] - prefix[index + 1 - period]) / period;

        // 最近 period 筆的標準差 (母體)
        private static double StdDev(double[] values, int index, int period)
        {
            if (index - period + 1 < 0) return double.NaN;
            double mean = 0;
            for (int j = index - period + 1; j <= index; j++) mean += values[j];
            mean /= period;
            double s = 0;
            for (int j = index - period + 1; j <= index; j++) s += (values[j] - mean) * (values[j] - mean);
            return Math.Sqrt(s / period);
        }
    }
}
