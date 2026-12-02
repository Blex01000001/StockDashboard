using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>技術圖表頁的資料：完整日線 (重算指標用) + 畫在圖上的最近 N 根 (含均線、指標、三大法人)</summary>
    public class StockChartData
    {
        public string Label { get; set; } = string.Empty;              // 圖表標題，例如 "2330 台積電"；還原股價會加「（還原）」
        public bool Adjusted { get; set; }                              // 是否用還原股價
        public List<StockDataPoint> FullCandles { get; set; } = new();  // 由舊到新 (月線、年線時是合併後的)
        public List<string> DailyDates { get; set; } = new();           // 日線的日期 (月線、年線的事件標記要先用日線對齊再對應到該月／年那一根)
        public ChartPeriod Period { get; set; }                         // K 棒週期
        public List<InstitutionalDailyEntity> Institutional { get; set; } = new();   // 改顯示筆數時重填用
        public List<OilPriceEntity> Oil { get; set; } = new();                       // 同上 (原油，與個股無關)
        public List<OilPriceEntity> OilYahoo { get; set; } = new();                  // 同上 (Yahoo Brent 期貨)
        public List<MarketIndexEntity> MarketIndex { get; set; } = new();            // 同上 (費半)
        public List<MarketIndexEntity> Twii { get; set; } = new();                   // 同上 (加權指數)
        public int WindowStart { get; set; }                            // Candles 第一根在 FullCandles 的位置
        public List<PatternCandle> Candles { get; set; } = new();
    }

    public interface IStockChartService
    {
        // 查無日線時回傳 null；count = 0 表示全部
        // adjusted：true 時用還原股價 (依 StockExRightEvent 的除權息事件)；period：K 棒週期 (先還原再把日線合併成月線、年線)
        Task<StockChartData?> LoadAsync(string stockId, int count, IndicatorSettings indicators, bool adjusted = false, ChartPeriod period = ChartPeriod.Day);

        // 指數 (MarketIndexDaily，例如加權指數 TWII) 當主圖：沒有資料回傳 null；count = 0 表示全部
        // period：K 棒週期 (日線合併成月線、年線)
        Task<StockChartData?> LoadIndexAsync(string code, string label, int count, IndicatorSettings indicators, ChartPeriod period = ChartPeriod.Day);
    }

    /// <summary>
    /// 技術圖表：指標與均線用完整歷史計算 (圖最左邊的 MA120 等才正確)，只畫最近 count 根。
    /// 計算方式與型態掃描小卡相同 (共用 PatternScanService 的靜態方法)。
    /// </summary>
    public class StockChartService : IStockChartService
    {
        private readonly IStockPriceRepository _priceRepository;
        private readonly IStockNameRepository _stockNameRepository;
        private readonly IInstitutionalRepository _institutionalRepository;
        private readonly IOilPriceRepository _oilPriceRepository;
        private readonly IMarketIndexRepository _marketIndexRepository;
        private readonly IStockCorporateActionRepository _actionRepository;

        public StockChartService(IStockPriceRepository priceRepository, IStockNameRepository stockNameRepository,
            IInstitutionalRepository institutionalRepository, IOilPriceRepository oilPriceRepository, IMarketIndexRepository marketIndexRepository,
            IStockCorporateActionRepository actionRepository)
        {
            _actionRepository = actionRepository;
            _marketIndexRepository = marketIndexRepository;
            _priceRepository = priceRepository;
            _stockNameRepository = stockNameRepository;
            _institutionalRepository = institutionalRepository;
            _oilPriceRepository = oilPriceRepository;
        }

        public async Task<StockChartData?> LoadAsync(string stockId, int count, IndicatorSettings indicators, bool adjusted = false, ChartPeriod period = ChartPeriod.Day)
        {
            var daily = (await _priceRepository.GetAllCandlesAsync(stockId)).ToList();
            if (daily.Count == 0) return null;
            if (adjusted) daily = PriceAdjuster.ApplyToCandles(daily, await _actionRepository.GetByStockIdAsync(stockId));
            var full = PeriodAggregator.Aggregate(daily, period);   // 先還原再合併；指標與均線都在合併後的序列上算

            string? name = await _stockNameRepository.GetStockNameOrNullAsync(stockId);
            // 三大法人 (逐日買賣超) 月線、年線時依期間加總，日期對到該根 K 棒
            var institutional = PeriodAggregator.AggregateInstitutional(await _institutionalRepository.GetByStockOrEmptyAsync(stockId), full.Select(c => c.Date).ToList(), period);
            var data = Build(full, count, indicators, institutional,
                await _oilPriceRepository.GetAllOrEmptyAsync(OilPriceApiClient.BrentCode),
                await _marketIndexRepository.GetAllOrEmptyAsync(MarketIndexApiClient.SoxCode),
                await _oilPriceRepository.GetAllOrEmptyAsync(YahooOilSyncService.Code),
                await _marketIndexRepository.GetAllOrEmptyAsync(MarketIndexApiClient.TwiiCode));
            data.Label = (name == null ? stockId : $"{stockId} {name}") + (period switch { ChartPeriod.Month => "（月K）", ChartPeriod.Year => "（年K）", _ => "" }) + (adjusted ? "（還原）" : "");
            data.Adjusted = adjusted;
            data.Period = period;
            data.DailyDates = daily.Select(c => c.Date).ToList();
            return data;
        }

        public async Task<StockChartData?> LoadIndexAsync(string code, string label, int count, IndicatorSettings indicators, ChartPeriod period = ChartPeriod.Day)
        {
            var rows = (await _marketIndexRepository.GetAllAsync(code)).ToList();
            if (rows.Count == 0) return null;
            var daily = rows.Select(r => new StockDataPoint { Date = r.TradeDate, Open = r.Open, High = r.High, Low = r.Low, Close = r.Close, Volume = r.Volume }).ToList();
            var full = PeriodAggregator.Aggregate(daily, period);   // 月線、年線由日線合併；指標與均線都在合併後的序列上算

            // 沒有個股，所以沒有三大法人；原油、費半照常對齊到指數的交易日
            var data = Build(full, count, indicators, Array.Empty<InstitutionalDailyEntity>(),
                await _oilPriceRepository.GetAllOrEmptyAsync(OilPriceApiClient.BrentCode),
                code == MarketIndexApiClient.SoxCode ? null : await _marketIndexRepository.GetAllOrEmptyAsync(MarketIndexApiClient.SoxCode),
                await _oilPriceRepository.GetAllOrEmptyAsync(YahooOilSyncService.Code),
                rows);   // 事件標記的「當天大盤漲跌幅」要用 (指數自己當主圖時 TWII 附圖是隱藏的)
            data.Label = label;
            data.Period = period;
            data.DailyDates = daily.Select(c => c.Date).ToList();
            return data;
        }

        public static StockChartData Build(List<StockDataPoint> full, int count, IndicatorSettings indicators,
            IEnumerable<InstitutionalDailyEntity> institutional, IEnumerable<OilPriceEntity>? oil = null, IEnumerable<MarketIndexEntity>? marketIndex = null,
            IEnumerable<OilPriceEntity>? oilYahoo = null, IEnumerable<MarketIndexEntity>? twii = null)
        {
            var data = new StockChartData
            {
                FullCandles = full, Institutional = institutional.ToList(), Oil = oil?.ToList() ?? new(), OilYahoo = oilYahoo?.ToList() ?? new(), MarketIndex = marketIndex?.ToList() ?? new(), Twii = twii?.ToList() ?? new()
            };
            SetWindow(data, count, indicators);
            return data;
        }

        /// <summary>改變顯示筆數 (count = 0 為全部)：重切範圍並重填指標與三大法人，不查資料庫</summary>
        public static void SetWindow(StockChartData data, int count, IndicatorSettings indicators)
        {
            int start = count <= 0 ? 0 : Math.Max(0, data.FullCandles.Count - count);
            data.WindowStart = start;
            data.Candles = data.FullCandles.Skip(start).Select(PatternCandle.From).ToList();
            Recompute(data, indicators);
            PatternScanService.ApplyInstitutional(data.Candles, data.Institutional);
            PatternScanService.ApplyOil(data.Candles, data.Oil);
            PatternScanService.ApplyOilYahoo(data.Candles, data.OilYahoo);
            PatternScanService.ApplyMarketIndex(data.Candles, data.FullCandles.Select(c => c.Date).ToList(), data.MarketIndex);
            PatternScanService.ApplyTaiex(data.Candles, data.Twii);
        }

        /// <summary>
        /// 能顯示到 date 的最小筆數選項 (由小到大的 options，0 = 全部)；用於從型態掃描小卡跳過來時，確保型態日在圖上。
        /// </summary>
        public static int CountToInclude(IReadOnlyList<StockDataPoint> full, string date, IEnumerable<int> options, int preferred)
        {
            int index = full.Count - 1;
            while (index >= 0 && string.CompareOrdinal(full[index].Date, date) > 0) index--;
            int needed = full.Count - Math.Max(0, index);   // 從這一天到最後的根數
            // 前面再多留一些 K 棒，型態前的走勢才看得到
            needed += 30;
            if (preferred <= 0 || preferred >= needed) return preferred;
            foreach (var n in options.Where(n => n > 0).OrderBy(n => n))
                if (n >= needed) return n;
            return 0;
        }

        // 調整指標參數後重算 (不查資料庫)
        public static void Recompute(StockChartData data, IndicatorSettings indicators) =>
            PatternScanService.ApplyIndicators(new[] { (data.WindowStart, (IReadOnlyList<PatternCandle>)data.Candles) }, data.FullCandles, indicators);
    }
}
