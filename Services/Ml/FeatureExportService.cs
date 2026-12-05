using System.Globalization;
using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Ml;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Services.Ml
{
    public interface IFeatureExportService
    {
        /// <summary>
        /// 匯出訓練資料：每列 = 一檔股票的一個交易日 (特徵 + 標籤)。標籤 = 該日收盤後訊號、隔天開盤進場、持有 N 個交易日後收盤賣出的淨報酬 (與回測同一套 SimulateTrade 與成本)；
        /// 後面資料不足、算不出標籤的日子不輸出。progress 回報「處理到第幾檔」。
        /// </summary>
        Task<FeatureExportResult> ExportAsync(FeatureExportOptions options, string outputPath, IProgress<(int Done, int Total, string Message)>? progress = null, CancellationToken cancellationToken = default);
    }

    public class FeatureExportService : IFeatureExportService
    {
        private const int BatchSize = 20_000;

        private readonly IPatternScanService _scan;
        private readonly ICandleLoader _candles;
        private readonly IMarketIndexRepository _marketIndex;
        private readonly IFeatureStoreRepository _store;

        public FeatureExportService(IPatternScanService scan, ICandleLoader candles, IMarketIndexRepository marketIndex, IFeatureStoreRepository store)
        {
            _scan = scan;
            _candles = candles;
            _marketIndex = marketIndex;
            _store = store;
        }

        public async Task<FeatureExportResult> ExportAsync(FeatureExportOptions options, string outputPath, IProgress<(int Done, int Total, string Message)>? progress = null, CancellationToken cancellationToken = default)
        {
            var request = options.Scan;
            var twii = await _marketIndex.GetAllOrEmptyAsync(MarketIndexApiClient.TwiiCode);
            var rules = new BacktestRules { HoldDays = Math.Max(1, options.HoldDays), FeeDiscount = options.FeeDiscount };
            var ids = request.StockIds.Distinct().ToList();
            var result = new FeatureExportResult { Path = outputPath };

            // 型態訊號日模式：先掃描出多頭型態訊號 (套用訊號設定的全部篩選)，之後只在這些日子取樣
            PatternScanResult? scan = null;
            var signalsByStock = new Dictionary<string, Dictionary<int, PatternMatch>>();
            if (options.Mode == SampleMode.SignalDays)
            {
                var bullish = request.Patterns.Where(p => p.Pattern.Direction == PatternDirection.Bullish).ToList();
                if (bullish.Count == 0) throw new InvalidOperationException("型態訊號日模式需要至少一個多頭型態。");
                progress?.Report((0, ids.Count, "掃描型態訊號…"));
                scan = await _scan.ScanManyAsync(ids, bullish, 0, 0, new[] { 1 }, request.Indicators, request.Adjusted, request.MinVolumeLots,
                    request.DateFrom, request.DateTo, request.RecentDays, request.Technical, request.MinStrength, request.BreakoutDays);
                result.StocksWithoutData = scan.StocksWithoutData.Count;
                foreach (var group in scan.Matches.GroupBy(m => m.StockId))
                    // 同一天符合多個型態時，只留強度最高的一個 (一天一列)
                    signalsByStock[group.Key] = group.GroupBy(m => m.WindowStart + m.SignalIndex)
                        .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.Strength).First());
                ids = signalsByStock.Keys.OrderBy(i => i, StringComparer.Ordinal).ToList();
            }

            await using var writer = _store.Create(outputPath);
            var batch = new List<FeatureRow>(BatchSize);
            int wins = 0, done = 0;
            string? first = null, last = null;

            foreach (var stockId in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report((done, ids.Count, $"計算特徵 {stockId}（已 {result.Rows:N0} 列）"));
                done++;

                IReadOnlyList<StockDataPoint> candles;
                if (scan != null) candles = scan.FullCandles[stockId];
                else
                {
                    candles = await _candles.LoadAsync(stockId, request.Adjusted);
                    if (candles.Count == 0) { result.StocksWithoutData++; continue; }
                }
                var features = FeatureBuilder.Compute(candles, twii);

                IEnumerable<int> indices;
                if (scan != null) indices = signalsByStock[stockId].Keys.OrderBy(i => i);
                else
                {
                    int stride = Math.Max(1, options.Stride);
                    indices = Enumerable.Range(FeatureBuilder.MinHistory, Math.Max(0, candles.Count - FeatureBuilder.MinHistory)).Where(i => i % stride == 0);
                }

                int rowsOfStock = 0;
                foreach (int i in indices)
                {
                    var f = features[i];
                    if (f == null) continue;
                    var c = candles[i];
                    if (!PatternScanService.InDateRange(c.Date, request.DateFrom, request.DateTo)) continue;
                    if (!PatternScanService.PassesVolume(c, request.MinVolumeLots)) continue;
                    var trade = BacktestService.SimulateTrade(stockId, candles, i, rules);
                    if (trade == null || trade.IsOpen) continue;   // 後面資料不足：沒有標籤

                    signalsByStock.TryGetValue(stockId, out var signals);
                    PatternMatch? signal = null;
                    signals?.TryGetValue(i, out signal);
                    batch.Add(new FeatureRow
                    {
                        StockId = stockId, TradeDate = c.Date, Features = f,
                        NetReturn = trade.NetReturnPct, ExitDate = trade.ExitDate,
                        IsSignal = signal != null, PatternKey = signal?.PatternKey, Strength = signal?.Strength
                    });
                    if (trade.NetReturnPct > 0) wins++;
                    result.Rows++;
                    rowsOfStock++;
                    first = first == null || string.CompareOrdinal(c.Date, first) < 0 ? c.Date : first;
                    last = last == null || string.CompareOrdinal(c.Date, last) > 0 ? c.Date : last;
                    if (batch.Count >= BatchSize) { await writer.WriteAsync(batch); batch.Clear(); }
                }
                if (rowsOfStock > 0) result.Stocks++;
            }
            if (batch.Count > 0) await writer.WriteAsync(batch);

            result.WinRate = result.Rows == 0 ? 0 : wins * 100.0 / result.Rows;
            result.FirstDate = first;
            result.LastDate = last;
            await writer.CompleteAsync(new Dictionary<string, string>
            {
                ["feature_version"] = FeatureBuilder.Version.ToString(CultureInfo.InvariantCulture),
                ["features"] = string.Join(",", FeatureBuilder.Names),
                ["hold_days"] = rules.HoldDays!.Value.ToString(CultureInfo.InvariantCulture),
                ["fee_discount"] = options.FeeDiscount.ToString(CultureInfo.InvariantCulture),
                ["adjusted"] = request.Adjusted ? "1" : "0",
                ["sample_mode"] = options.Mode == SampleMode.SignalDays ? "signal" : "all",
                ["stride"] = options.Mode == SampleMode.AllDays ? Math.Max(1, options.Stride).ToString(CultureInfo.InvariantCulture) : "",
                ["created"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ["rows"] = result.Rows.ToString(CultureInfo.InvariantCulture),
                ["stocks"] = result.Stocks.ToString(CultureInfo.InvariantCulture),
                ["first_date"] = first ?? "",
                ["last_date"] = last ?? "",
                ["win_rate"] = result.WinRate.ToString("0.00", CultureInfo.InvariantCulture)
            });
            progress?.Report((ids.Count, ids.Count, $"完成：{result.Rows:N0} 列"));
            return result;
        }
    }
}
