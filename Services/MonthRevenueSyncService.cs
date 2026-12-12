using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>FinMind 月營收 (TaiwanStockMonthRevenue)：每檔 1 個請求；營收每月 10 日前公布，20 天內同步過視為最新。</summary>
    public class MonthRevenueSyncService : FinMindDatasetSyncBase
    {
        public const string DatasetName = "TaiwanStockMonthRevenue";

        private readonly IFinMindDatasetClient _client;
        private readonly IStockMonthRevenueRepository _repository;

        public MonthRevenueSyncService(IFinMindDatasetClient client, IStockMonthRevenueRepository repository, IFinMindSyncLogRepository log, IConfiguration configuration)
            : base(log, configuration) { _client = client; _repository = repository; }

        // 測試用
        public MonthRevenueSyncService(IFinMindDatasetClient client, IStockMonthRevenueRepository repository, IFinMindSyncLogRepository log, int delayMs, Func<DateTime> now)
            : base(log, delayMs, now) { _client = client; _repository = repository; }

        public override string Dataset => DatasetName;
        public override string Label => "月營收";
        public override int FreshDays => 20;
        public override DateTime FreshSince(DateTime today) => ReleaseCalendar.MonthlySince(today);   // 每月只更新一次 (11 日起才有上月營收)
        protected override DateTime EarliestDate => new(2005, 1, 1);
        protected override int OverlapDays => 90;   // 往前多抓 3 個月，補上事後更正的營收

        protected override async Task<int> FetchAndSaveAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken)
        {
            var rows = await _client.GetMonthRevenueAsync(stockId, from, to, cancellationToken);
            return rows.Count > 0 ? await _repository.UpsertAsync(rows) : 0;
        }
    }
}
