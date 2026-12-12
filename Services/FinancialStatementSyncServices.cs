using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>FinMind 資產負債表 (TaiwanStockBalanceSheet)：每檔 1 個請求；季報約每季公布一次，30 天內同步過視為最新。</summary>
    public class BalanceSheetSyncService : FinMindDatasetSyncBase
    {
        public const string DatasetName = "TaiwanStockBalanceSheet";

        private readonly IFinMindDatasetClient _client;
        private readonly IStockFinancialRepository _repository;

        public BalanceSheetSyncService(IFinMindDatasetClient client, IStockFinancialRepository repository, IFinMindSyncLogRepository log, IConfiguration configuration)
            : base(log, configuration) { _client = client; _repository = repository; }

        // 測試用
        public BalanceSheetSyncService(IFinMindDatasetClient client, IStockFinancialRepository repository, IFinMindSyncLogRepository log, int delayMs, Func<DateTime> now)
            : base(log, delayMs, now) { _client = client; _repository = repository; }

        public override string Dataset => DatasetName;
        public override string Label => "資產負債表";
        public override int FreshDays => 30;
        public override DateTime FreshSince(DateTime today) => ReleaseCalendar.QuarterlySince(today);   // 每季只更新一次 (財報公布期限後)
        protected override DateTime EarliestDate => new(2005, 1, 1);
        protected override int OverlapDays => 200;   // 往前多抓兩季，補上事後更正的財報

        protected override async Task<int> FetchAndSaveAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken)
        {
            var rows = await _client.GetBalanceSheetAsync(stockId, from, to, cancellationToken);
            return rows.Count > 0 ? await _repository.UpsertBalanceSheetAsync(rows) : 0;
        }
    }

    /// <summary>FinMind 現金流量表 (TaiwanStockCashFlowsStatement)：每檔 1 個請求；數字是年初累計。</summary>
    public class CashFlowSyncService : FinMindDatasetSyncBase
    {
        public const string DatasetName = "TaiwanStockCashFlowsStatement";

        private readonly IFinMindDatasetClient _client;
        private readonly IStockFinancialRepository _repository;

        public CashFlowSyncService(IFinMindDatasetClient client, IStockFinancialRepository repository, IFinMindSyncLogRepository log, IConfiguration configuration)
            : base(log, configuration) { _client = client; _repository = repository; }

        // 測試用
        public CashFlowSyncService(IFinMindDatasetClient client, IStockFinancialRepository repository, IFinMindSyncLogRepository log, int delayMs, Func<DateTime> now)
            : base(log, delayMs, now) { _client = client; _repository = repository; }

        public override string Dataset => DatasetName;
        public override string Label => "現金流量表";
        public override int FreshDays => 30;
        public override DateTime FreshSince(DateTime today) => ReleaseCalendar.QuarterlySince(today);   // 每季只更新一次 (財報公布期限後)
        protected override DateTime EarliestDate => new(2005, 1, 1);
        protected override int OverlapDays => 200;

        protected override async Task<int> FetchAndSaveAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken)
        {
            var rows = await _client.GetCashFlowAsync(stockId, from, to, cancellationToken);
            return rows.Count > 0 ? await _repository.UpsertCashFlowAsync(rows) : 0;
        }
    }
}
