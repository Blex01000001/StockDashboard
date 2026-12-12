using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>FinMind 每日融資融券 (TaiwanStockMarginPurchaseShortSale)：每檔 1 個請求，7 天內同步過視為最新。</summary>
    public class MarginSyncService : FinMindDatasetSyncBase
    {
        public const string DatasetName = "TaiwanStockMarginPurchaseShortSale";

        private readonly IFinMindDatasetClient _client;
        private readonly IStockMarginRepository _repository;

        public MarginSyncService(IFinMindDatasetClient client, IStockMarginRepository repository, IFinMindSyncLogRepository log, IConfiguration configuration)
            : base(log, configuration) { _client = client; _repository = repository; }

        // 測試用
        public MarginSyncService(IFinMindDatasetClient client, IStockMarginRepository repository, IFinMindSyncLogRepository log, int delayMs, Func<DateTime> now)
            : base(log, delayMs, now) { _client = client; _repository = repository; }

        public override string Dataset => DatasetName;
        public override string Label => "融資融券";
        public override int FreshDays => 7;
        protected override DateTime EarliestDate => new(2005, 1, 1);
        protected override int OverlapDays => 7;

        protected override async Task<int> FetchAndSaveAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken)
        {
            var rows = await _client.GetMarginAsync(stockId, from, to, cancellationToken);
            return rows.Count > 0 ? await _repository.UpsertAsync(rows) : 0;
        }
    }
}
