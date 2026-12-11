using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public class ValueScanResult
    {
        public List<ValueScanRow> Rows { get; set; } = new();     // 資料齊全的股票 (尚未套用畫面上的篩選)
        public int StocksTotal { get; set; }
        public int Years { get; set; } = ValueScanner.AvgYears;   // 這次掃描使用的平均年數
        public int SkippedNoClose { get; set; }
        public int SkippedNoEps { get; set; }
        public int SkippedNoDividend { get; set; }
    }

    public interface IValueScanService
    {
        /// <param name="industryCode">"all" = 全部產業 (含 ETF)、產業代碼 = 該產業、空白 = 用 customIds</param>
        Task<ValueScanResult> ScanAsync(string industryCode, string customIds, ValueScanOptions options);

        /// <summary>解析股票範圍成代號清單 (規則同 ScanAsync 的 industryCode／customIds)；潛力回測共用</summary>
        Task<List<string>> ResolveIdsAsync(string industryCode, string customIds);
    }

    /// <summary>
    /// EPS／股利潛力掃描：一次載入全部 EPS、股利與最新收盤 (原始價)，逐檔交給 <see cref="ValueScanner"/>。
    /// 資料不足的股票 (沒有 EPS、沒有股利、沒有收盤價) 不列入結果，只計數；ETF 通常沒有 EPS 所以不會出現。
    /// </summary>
    public class ValueScanService : IValueScanService
    {
        private readonly IStockEpsRepository _eps;
        private readonly IStockDividendRepository _dividends;
        private readonly ILatestCloseRepository _closes;
        private readonly IStockNameRepository _names;
        private readonly IIndustryRepository _industries;

        public ValueScanService(IStockEpsRepository eps, IStockDividendRepository dividends, ILatestCloseRepository closes, IStockNameRepository names, IIndustryRepository industries)
        {
            _eps = eps;
            _dividends = dividends;
            _closes = closes;
            _names = names;
            _industries = industries;
        }

        public async Task<ValueScanResult> ScanAsync(string industryCode, string customIds, ValueScanOptions options)
        {
            var ids = await ResolveIdsAsync(industryCode, customIds);
            var idSet = ids.ToHashSet(StringComparer.Ordinal);
            var eps = (await _eps.GetAllAsync()).Where(e => idSet.Contains(e.StockId)).GroupBy(e => e.StockId).ToDictionary(g => g.Key, g => g.ToList());
            var dividends = (await _dividends.GetAllAsync()).Where(d => idSet.Contains(d.StockId)).GroupBy(d => d.StockId).ToDictionary(g => g.Key, g => g.ToList());
            // 沒有 EPS 的股票 (ETF 等) 不需要查收盤價
            var closes = await _closes.GetLatestClosesAsync(ids.Where(eps.ContainsKey));
            var names = await _names.GetStockNamesOrEmptyAsync(eps.Keys);

            var result = new ValueScanResult { StocksTotal = ids.Count, Years = Math.Max(1, options.Years) };
            foreach (string id in ids)
            {
                if (!eps.TryGetValue(id, out var e)) { result.SkippedNoEps++; continue; }
                closes.TryGetValue(id, out var c);
                var (row, skip) = ValueScanner.Build(id, names.TryGetValue(id, out var n) ? n : null, e,
                    dividends.TryGetValue(id, out var d) ? d : new(), c == default ? null : c.Close, c == default ? null : c.Date, options);
                if (row != null) result.Rows.Add(row);
                else if (skip == ValueScanSkip.NoClose) result.SkippedNoClose++;
                else if (skip == ValueScanSkip.NoDividend) result.SkippedNoDividend++;
                else result.SkippedNoEps++;
            }
            return result;
        }

        public async Task<List<string>> ResolveIdsAsync(string industryCode, string customIds)
        {
            if (string.IsNullOrEmpty(industryCode))
                return customIds.Split(new[] { ',', '，', '、', ' ', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();

            var codes = industryCode == "all"
                ? (await _industries.GetIndustriesAsync()).Select(i => i.Code).ToList()
                : new List<string> { industryCode };
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var code in codes)
                foreach (var id in await _industries.GetStockIdsByIndustryAsync(code)) ids.Add(id);
            return ids.OrderBy(i => i, StringComparer.Ordinal).ToList();
        }
    }
}
