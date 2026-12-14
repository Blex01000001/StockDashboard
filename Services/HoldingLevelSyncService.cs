using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>FinMind 股權分散表 (TaiwanStockHoldingSharesPer)：每檔 1 個請求，每週公布一次，7 天內同步過視為最新。</summary>
    public class HoldingLevelSyncService : FinMindDatasetSyncBase
    {
        public const string DatasetName = "TaiwanStockHoldingSharesPer";

        private readonly IFinMindDatasetClient _client;
        private readonly IStockHoldingLevelRepository _repository;

        public HoldingLevelSyncService(IFinMindDatasetClient client, IStockHoldingLevelRepository repository, IFinMindSyncLogRepository log, IConfiguration configuration)
            : base(log, configuration) { _client = client; _repository = repository; }

        // 測試用
        public HoldingLevelSyncService(IFinMindDatasetClient client, IStockHoldingLevelRepository repository, IFinMindSyncLogRepository log, int delayMs, Func<DateTime> now)
            : base(log, delayMs, now) { _client = client; _repository = repository; }

        public override string Dataset => DatasetName;
        public override string Label => "股權分散表";
        public override int FreshDays => 7;
        // 使用者決定只抓近 5 年 (全市場十幾年的資料量太大)；起點隨今天往後移，已存的舊資料不刪
        public const int HistoryYears = 5;
        protected override DateTime EarliestDate => Now.Date.AddYears(-HistoryYears);
        protected override int OverlapDays => 14;

        protected override async Task<int> FetchAndSaveAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken)
        {
            var rows = await _client.GetHoldingLevelsAsync(stockId, from, to, cancellationToken);
            return rows.Count > 0 ? await _repository.UpsertAsync(rows) : 0;
        }
    }
}
