using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Patterns;
using StockDashboard.Services.Ml;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Services
{
    public interface IBacktestService
    {
        /// <summary>
        /// 回測：用掃描設定找出多頭型態訊號，每筆訊號隔天開盤價進場，依規則出場，統計績效 (每筆獨立一單位，不模擬資金)。
        /// 掃描設定裡的空頭型態不當進場訊號；反向型態出場另外用全部空頭型態判斷 (不套用訊號篩選)。
        /// </summary>
        Task<BacktestResult> RunAsync(ScanRequest request, BacktestRules rules, SignalSourceOptions? source = null, CancellationToken cancellationToken = default);
    }

    public class BacktestService : IBacktestService
    {
        private readonly IPatternScanService _scan;
        private readonly IModelSignalService? _model;

        public BacktestService(IPatternScanService scan, IModelSignalService? model = null)
        {
            _scan = scan;
            _model = model;
        }

        public async Task<BacktestResult> RunAsync(ScanRequest request, BacktestRules rules, SignalSourceOptions? source = null, CancellationToken cancellationToken = default)
        {
            source ??= new SignalSourceOptions();
            if (source.Source != SignalSource.Pattern && (source.Model == null || _model == null))
                throw new InvalidOperationException("請先選擇要使用的模型。");
            if (source.Model is { Usable: false } unusable) throw new InvalidOperationException($"模型不能使用：{unusable.Problem}");

            PatternScanResult scan;
            int excludedByModel = 0;
            string sourceText = "手寫型態";
            if (source.Source == SignalSource.Model)
            {
                // 模型單獨：不看型態，每天用模型替每檔股票打分
                scan = await _model!.ScanAsync(request, source.Model!, source.Threshold, source.CooldownDays, cancellationToken);
                sourceText = $"模型 {source.Model!.Meta.Name}（分數 ≥ {source.Threshold:0.00}）";
            }
            else
            {
                var bullish = request.Patterns.Where(p => p.Pattern.Direction == PatternDirection.Bullish).ToList();
                if (bullish.Count == 0) throw new InvalidOperationException("回測需要至少一個多頭型態當進場訊號。");

                // 只要訊號日與完整日線：小卡範圍設 0 (每筆結果只含訊號當天)，完整日線由 FullCandles 取得
                scan = await _scan.ScanManyAsync(request.StockIds, bullish, 0, 0, new[] { 1 }, request.Indicators, request.Adjusted,
                    request.MinVolumeLots, request.DateFrom, request.DateTo, request.RecentDays, request.Technical, request.MinStrength, request.BreakoutDays);
                cancellationToken.ThrowIfCancellationRequested();
                if (source.Source == SignalSource.PatternAndModel)
                {
                    excludedByModel = await _model!.FilterAsync(scan, source.Model!, source.Threshold, cancellationToken);
                    sourceText = $"手寫型態＋模型 {source.Model!.Meta.Name}（分數 ≥ {source.Threshold:0.00}）";
                }
            }

            // 反向型態出場：只對有訊號的股票再掃一次空頭型態 (不套用訊號篩選，也不限日期範圍)
            var opposite = new Dictionary<string, HashSet<int>>();
            if (rules.ExitOnOpposite && request.OppositePatterns.Count > 0 && scan.Matches.Count > 0)
            {
                var bear = await _scan.ScanManyAsync(scan.Matches.Select(m => m.StockId).Distinct().ToList(), request.OppositePatterns, 0, 0, new[] { 1 },
                    request.Indicators, request.Adjusted);
                foreach (var group in bear.Matches.GroupBy(m => m.StockId))
                    opposite[group.Key] = group.Select(m => m.WindowStart + m.SignalIndex).ToHashSet();
            }

            var result = Simulate(scan, rules, opposite);
            result.ExcludedByModel = excludedByModel;
            result.SourceText = sourceText;
            result.StocksWithoutData = scan.StocksWithoutData;
            result.Adjusted = request.Adjusted ? "還原股價" : "原始價";
            return result;
        }

        /// <summary>依掃描結果的訊號與完整日線模擬交易並統計 (純計算，不查資料庫)</summary>
        public static BacktestResult Simulate(PatternScanResult scan, BacktestRules rules, IReadOnlyDictionary<string, HashSet<int>>? opposite = null)
        {
            var result = new BacktestResult { SignalCount = scan.Matches.Count };
            foreach (var match in scan.Matches)
            {
                if (!scan.FullCandles.TryGetValue(match.StockId, out var candles)) continue;
                HashSet<int>? oppositeSet = null;
                opposite?.TryGetValue(match.StockId, out oppositeSet);
                var trade = SimulateTrade(match.StockId, candles, match.WindowStart + match.SignalIndex, rules, oppositeSet);
                if (trade == null) { result.NoEntryCount++; continue; }
                trade.StockName = match.StockName;
                trade.PatternName = match.PatternName;
                trade.Strength = match.Strength;
                result.Trades.Add(trade);
            }

            return Finish(result, scan.FullCandles, rules);
        }

        /// <summary>交易清單排序並統計 (績效、累積曲線、年度、樣本內外、資金模擬)；result.Trades 先放好全部交易。型態回測與股利套利共用。</summary>
        public static BacktestResult Finish(BacktestResult result, IReadOnlyDictionary<string, List<StockDataPoint>> fullCandles, BacktestRules rules)
        {
            result.Trades = result.Trades.OrderByDescending(t => t.EntryDate, StringComparer.Ordinal).ThenBy(t => t.StockId, StringComparer.Ordinal).ToList();
            var closed = result.Trades.Where(t => !t.IsOpen).ToList();
            result.Stats = Summarize(closed);
            result.Equity = EquityCurve(closed, out double drawdown);
            result.Stats.MaxDrawdown = drawdown;
            result.Histogram = Histogram(closed);
            result.Yearly = closed.GroupBy(t => t.EntryDate[..4]).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new YearRow(g.Key, g.Count(), g.Count(t => t.NetReturnPct > 0) * 100.0 / g.Count(), g.Average(t => t.NetReturnPct))).ToList();
            result.ExitCounts = result.Trades.GroupBy(t => t.Reason).ToDictionary(g => g.Key, g => g.Count());

            if (!string.IsNullOrWhiteSpace(rules.SplitDate))
            {
                result.SplitDate = rules.SplitDate;
                result.InSample = Summarize(closed.Where(t => string.CompareOrdinal(t.EntryDate, rules.SplitDate) < 0).ToList());
                result.OutSample = Summarize(closed.Where(t => string.CompareOrdinal(t.EntryDate, rules.SplitDate) >= 0).ToList());
            }
            if (rules.Capital != null) result.Capital = CapitalSimulator.Run(result.Trades, fullCandles, rules);
            return result;
        }

        /// <summary>
        /// 單筆交易：訊號日 signalIndex 的隔天開盤進場 (沒有隔天回傳 null)。每天依序判斷：
        /// 開盤跳空觸及停損 (含移動停損) / 停利 (以開盤價成交) → 反向型態 (前一天出現空頭型態，開盤賣) → 盤中觸及停損 (以停損價) → 盤中觸及停利 → 持有滿 N 日 (收盤賣)。
        /// 移動停損 (TrailingStopPct) 與固定停損同時設時，取較高的停損價；同一根 K 棒同時觸及停損與停利時保守地算停損。進場當天不判斷開盤跳空 (開盤就是進場價)。資料用完還沒出場 = 未平倉 (以最後收盤估算)。
        /// </summary>
        public static BacktestTrade? SimulateTrade(string stockId, IReadOnlyList<StockDataPoint> candles, int signalIndex, BacktestRules rules, HashSet<int>? oppositeSignals = null)
        {
            int entry = signalIndex + 1;
            if (entry >= candles.Count || candles[entry].Open <= 0) return null;

            double entryPrice = candles[entry].Open;
            double? stop = rules.StopLossPct is > 0 ? entryPrice * (1 - rules.StopLossPct.Value / 100) : null;
            double? target = rules.TakeProfitPct is > 0 ? entryPrice * (1 + rules.TakeProfitPct.Value / 100) : null;
            double? trail = rules.TrailingStopPct is > 0 ? rules.TrailingStopPct.Value : null;
            double highest = entryPrice;   // 進場後的最高價 (前一天以前)，移動停損以它往下算
            int lastDay = rules.HoldDays is int hold ? entry + Math.Max(1, hold) - 1 : int.MaxValue;   // 沒設持有天數 = 不會因時間出場

            for (int d = entry; d < candles.Count; d++)
            {
                var bar = candles[d];

                // 目前有效的停損價：固定停損與移動停損取較高的那個 (較早觸發)
                double? stopNow = stop;
                var stopReason = ExitReason.StopLoss;
                if (trail != null && highest * (1 - trail.Value / 100) is double trailLevel && (stopNow == null || trailLevel > stopNow))
                {
                    stopNow = trailLevel;
                    stopReason = ExitReason.TrailingStop;
                }

                if (d > entry)
                {
                    if (stopNow != null && bar.Open <= stopNow) return Close(d, bar.Open, stopReason);
                    if (target != null && bar.Open >= target) return Close(d, bar.Open, ExitReason.TakeProfit);
                    if (rules.ExitOnOpposite && oppositeSignals != null && d - 1 >= entry && oppositeSignals.Contains(d - 1)) return Close(d, bar.Open, ExitReason.Opposite);
                }
                if (stopNow != null && bar.Low <= stopNow) return Close(d, stopNow.Value, stopReason);
                if (target != null && bar.High >= target) return Close(d, target.Value, ExitReason.TakeProfit);
                if (d == lastDay) return Close(d, bar.Close, ExitReason.Time);
                highest = Math.Max(highest, bar.High);
            }
            return Close(candles.Count - 1, candles[^1].Close, ExitReason.Open);

            BacktestTrade Close(int exitIndex, double exitPrice, ExitReason reason) =>
                BuildTrade(stockId, candles, signalIndex, entry, entryPrice, exitIndex, exitPrice, reason, rules);
        }

        /// <summary>組出一筆交易並算成本後報酬 (手續費買賣各一次 × 折扣、證交稅)</summary>
        public static BacktestTrade BuildTrade(string stockId, IReadOnlyList<StockDataPoint> candles, int signalIndex, int entryIndex, double entryPrice,
            int exitIndex, double exitPrice, ExitReason reason, BacktestRules rules)
        {
            double buyCost = 1 + BacktestRules.FeeRate * rules.FeeDiscount;
            double sellKeep = 1 - BacktestRules.FeeRate * rules.FeeDiscount - BacktestRules.TaxRateOf(stockId);
            return new BacktestTrade
            {
                StockId = stockId,
                SignalDate = candles[signalIndex].Date,
                EntryDate = candles[entryIndex].Date,
                EntryPrice = entryPrice,
                ExitDate = candles[exitIndex].Date,
                ExitPrice = exitPrice,
                Reason = reason,
                HoldTradingDays = exitIndex - entryIndex + 1,
                GrossReturnPct = (exitPrice / entryPrice - 1) * 100,
                NetReturnPct = (exitPrice * sellKeep / (entryPrice * buyCost) - 1) * 100
            };
        }

        /// <summary>績效統計 (只傳已出場的交易)；勝 = 扣成本後報酬 &gt; 0</summary>
        public static BacktestStats Summarize(IReadOnlyList<BacktestTrade> closed)
        {
            var stats = new BacktestStats { Count = closed.Count };
            if (closed.Count == 0) return stats;

            var returns = closed.Select(t => t.NetReturnPct).OrderBy(r => r).ToList();
            var wins = returns.Where(r => r > 0).ToList();
            var losses = returns.Where(r => r <= 0).ToList();
            stats.Wins = wins.Count;
            stats.AvgReturn = returns.Average();
            stats.MedianReturn = returns.Count % 2 == 1 ? returns[returns.Count / 2] : (returns[returns.Count / 2 - 1] + returns[returns.Count / 2]) / 2;
            stats.AvgWin = wins.Count == 0 ? 0 : wins.Average();
            stats.AvgLoss = losses.Count == 0 ? 0 : losses.Average();
            stats.PayoffRatio = wins.Count > 0 && losses.Count > 0 && stats.AvgLoss < 0 ? stats.AvgWin / -stats.AvgLoss : null;
            double lossSum = losses.Sum();
            stats.ProfitFactor = wins.Count > 0 && lossSum < 0 ? wins.Sum() / -lossSum : null;
            stats.MaxWin = returns[^1];
            stats.MaxLoss = returns[0];
            stats.AvgHoldDays = closed.Average(t => t.HoldTradingDays);
            stats.TotalReturn = returns.Sum();
            return stats;
        }

        /// <summary>
        /// 累積報酬曲線：依出場日加總每筆的報酬 % (每筆等額、單利加總，不是資金複利)；最大回落 = 曲線由前高往下掉的最大百分點 (起點 0 也算前高)。
        /// </summary>
        public static List<EquityPoint> EquityCurve(IReadOnlyList<BacktestTrade> closed, out double maxDrawdown)
        {
            var points = new List<EquityPoint>();
            double cumulative = 0, peak = 0;
            maxDrawdown = 0;
            foreach (var day in closed.GroupBy(t => t.ExitDate).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                cumulative += day.Sum(t => t.NetReturnPct);
                peak = Math.Max(peak, cumulative);
                maxDrawdown = Math.Max(maxDrawdown, peak - cumulative);
                points.Add(new EquityPoint(day.Key, Math.Round(cumulative, 2)));
            }
            maxDrawdown = Math.Round(maxDrawdown, 2);
            return points;
        }

        /// <summary>報酬分布：每 2% 一格，-20% 以下與 +20% 以上各併成一格</summary>
        public static List<HistogramBin> Histogram(IReadOnlyList<BacktestTrade> closed)
        {
            const int width = 2, limit = 20;
            int bins = limit * 2 / width + 2;   // 中間 20 格 + 兩端各 1 格
            var counts = new int[bins];
            foreach (var t in closed)
            {
                int index = t.NetReturnPct <= -limit ? 0 : t.NetReturnPct >= limit ? bins - 1 : 1 + (int)Math.Floor((t.NetReturnPct + limit) / width);
                counts[index]++;
            }
            var result = new List<HistogramBin>();
            for (int i = 0; i < bins; i++)
            {
                double low = -limit + (i - 1) * width;
                string label = i == 0 ? $"≤ {-limit}%" : i == bins - 1 ? $"≥ {limit}%" : $"{low:0}~{low + width:0}%";
                result.Add(new HistogramBin(label, counts[i], i == 0 || (i < bins - 1 && low + width <= 0)));
            }
            return result;
        }
    }
}
