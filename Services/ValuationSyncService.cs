using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>FinMind 每日本益比、殖利率、股價淨值比 (TaiwanStockPER)：每檔 1 個請求，7 天內同步過視為最新。</summary>
    public class ValuationSyncService : FinMindDatasetSyncBase
    {
        public const string DatasetName = "TaiwanStockPER";

        private readonly IFinMindDatasetClient _client;
        private readonly IStockValuationRepository _repository;

        public ValuationSyncService(IFinMindDatasetClient client, IStockValuationRepository repository, IFinMindSyncLogRepository log, IConfiguration configuration)
            : base(log, configuration) { _client = client; _repository = repository; }

        // 測試用
        public ValuationSyncService(IFinMindDatasetClient client, IStockValuationRepository repository, IFinMindSyncLogRepository log, int delayMs, Func<DateTime> now)
            : base(log, delayMs, now) { _client = client; _repository = repository; }

        public override string Dataset => DatasetName;
        public override string Label => "本益比／殖利率／股價淨值比";
        public override int FreshDays => 7;
        protected override bool SkipEtf => true;   // ETF 沒有 EPS／淨值比，回補時略過 (單檔手動同步不受影響)
        protected override DateTime EarliestDate => new(2005, 1, 1);
        protected override int OverlapDays => 7;

        protected override async Task<int> FetchAndSaveAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken)
        {
            var rows = await _client.GetValuationAsync(stockId, from, to, cancellationToken);
            return rows.Count > 0 ? await _repository.UpsertAsync(rows) : 0;
        }
    }
}
