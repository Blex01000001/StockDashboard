using StockDashboard.Models;
using StockDashboard.Models.Ml;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services.Ml
{
    public interface IModelSignalService
    {
        /// <summary>
        /// 模型單獨：逐檔股票、逐日用模型打分，分數 ≥ 門檻的日子就是進場訊號 (收盤後才算分，隔天開盤進場，與型態訊號同一套規則)。
        /// 套用掃描設定的股票範圍、還原股價、訊號日範圍 (起訖日／近 N 日) 與成交量下限；型態、強度、技術條件等型態專屬的篩選不適用。
        /// 結果的 Strength = 模型分數 (資金模擬同一天太多訊號時依它排序)。
        /// </summary>
        Task<PatternScanResult> ScanAsync(ScanRequest request, ModelInfo model, double threshold, int cooldownDays, CancellationToken cancellationToken = default);

        /// <summary>
        /// 型態＋模型：只留模型分數 ≥ 門檻的型態訊號 (特徵不足、算不出分數的視為不合格)，被排除的筆數記在 ExcludedByModel；
        /// 留下來的訊號 Strength 改成模型分數。直接修改傳入的掃描結果。
        /// </summary>
        Task<int> FilterAsync(PatternScanResult scan, ModelInfo model, double threshold, CancellationToken cancellationToken = default);
    }

    public class ModelSignalService : IModelSignalService
    {
        private readonly ICandleLoader _candles;
        private readonly IMarketIndexRepository _marketIndex;
        private readonly IStockNameRepository _names;
        private readonly IModelScorerProvider _scorers;

        public ModelSignalService(ICandleLoader candles, IMarketIndexRepository marketIndex, IStockNameRepository names, IModelScorerProvider scorers)
        {
            _candles = candles;
            _marketIndex = marketIndex;
            _names = names;
            _scorers = scorers;
        }

        public async Task<PatternScanResult> ScanAsync(ScanRequest request, ModelInfo model, double threshold, int cooldownDays, CancellationToken cancellationToken = default)
        {
            var scorer = _scorers.Get(model);
            var twii = await _marketIndex.GetAllOrEmptyAsync(MarketIndexApiClient.TwiiCode);
            var ids = request.StockIds.Distinct().ToList();
            var names = await _names.GetStockNamesOrEmptyAsync(ids);
            var result = new PatternScanResult
            {
                PatternName = model.Meta.Name, IsBullish = true, Adjusted = request.Adjusted, MinVolumeLots = request.MinVolumeLots,
                DateFrom = request.DateFrom, DateTo = request.DateTo, Horizons = new List<int> { 1 }
            };

            foreach (var stockId in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candles = await _candles.LoadAsync(stockId, request.Adjusted);
                if (candles.Count == 0) { result.StocksWithoutData.Add(stockId); continue; }

                var features = FeatureBuilder.Compute(candles, twii);
                int firstRecent = request.RecentDays is > 0 ? Math.Max(0, candles.Count - request.RecentDays.Value) : 0;
                var indices = new List<int>();
                for (int i = Math.Max(FeatureBuilder.MinHistory, firstRecent); i < candles.Count; i++)
                {
                    if (features[i] == null) continue;
                    if (!PatternScanService.InDateRange(candles[i].Date, request.DateFrom, request.DateTo)) continue;
                    if (!PatternScanService.PassesVolume(candles[i], request.MinVolumeLots)) continue;
                    indices.Add(i);
                }
                if (indices.Count == 0) continue;

                var scores = scorer.Score(indices.Select(i => features[i]!).ToList());
                int lastSignal = -1_000_000;   // 不用 int.MinValue：相減會溢位
                var matches = new List<PatternMatch>();
                for (int k = 0; k < indices.Count; k++)
                {
                    int i = indices[k];
                    if (scores[k] < threshold) continue;
                    if (cooldownDays > 0 && i - lastSignal <= cooldownDays) continue;   // 冷卻期內的訊號略過 (冷卻期從上一個「保留的」訊號算起)
                    lastSignal = i;
                    names.TryGetValue(stockId, out var name);
                    matches.Add(new PatternMatch
                    {
                        StockId = stockId, StockName = name, PatternKey = "model", PatternName = model.Meta.Name, IsBullish = true,
                        Strength = scores[k], SignalDate = candles[i].Date, SignalIndex = i, WindowStart = 0
                    });
                }
                if (matches.Count == 0) continue;
                result.FullCandles[stockId] = candles;
                result.Matches.AddRange(matches);
            }
            result.Matches = result.Matches.OrderByDescending(m => m.SignalDate, StringComparer.Ordinal).ThenBy(m => m.StockId, StringComparer.Ordinal).ToList();
            return result;
        }

        public async Task<int> FilterAsync(PatternScanResult scan, ModelInfo model, double threshold, CancellationToken cancellationToken = default)
        {
            if (scan.Matches.Count == 0) return 0;
            var scorer = _scorers.Get(model);
            var twii = await _marketIndex.GetAllOrEmptyAsync(MarketIndexApiClient.TwiiCode);
            var kept = new List<PatternMatch>();
            int excluded = 0;
            foreach (var group in scan.Matches.GroupBy(m => m.StockId))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var features = FeatureBuilder.Compute(scan.FullCandles[group.Key], twii);
                var list = group.ToList();
                var rows = new List<double[]>();
                var index = new List<int>();   // rows 對應 list 的哪一筆
                for (int k = 0; k < list.Count; k++)
                {
                    var f = features[list[k].WindowStart + list[k].SignalIndex];
                    if (f == null) { excluded++; continue; }
                    rows.Add(f);
                    index.Add(k);
                }
                var scores = rows.Count == 0 ? Array.Empty<double>() : scorer.Score(rows);
                for (int r = 0; r < rows.Count; r++)
                {
                    if (scores[r] >= threshold)
                    {
                        list[index[r]].Strength = scores[r];
                        kept.Add(list[index[r]]);
                    }
                    else excluded++;
                }
            }
            scan.Matches = kept.OrderByDescending(m => m.SignalDate, StringComparer.Ordinal).ThenBy(m => m.StockId, StringComparer.Ordinal).ToList();
            return excluded;
        }
    }
}
