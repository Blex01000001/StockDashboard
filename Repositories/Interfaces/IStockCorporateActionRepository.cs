using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockCorporateActionRepository
    {
        // 寫入 (同股票同除權息日覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockCorporateActionEntity> rows);

        // 單一股票全部除權息事件 (由舊到新)
        Task<IEnumerable<StockCorporateActionEntity>> GetByStockIdAsync(string stockId);

        // 同步紀錄 (沿用 FinMindSyncLog，Dataset = SyncDataset)：每檔股票最近一次三個請求都成功的時間；
        // 沒有資料的股票 (從未除權息) 也會記錄，才不會每次都重抓。預設實作 = 沒有紀錄 (測試用的假 Repository 不用實作)
        const string SyncDataset = "StockCorporateAction";
        Task<Dictionary<string, DateTime>> GetSyncedAtAsync() => Task.FromResult(new Dictionary<string, DateTime>());
        Task LogSyncedAsync(string stockId, DateTime syncedAt) => Task.CompletedTask;

        // 已有資料的股票數與事件筆數 (資料更新頁顯示)
        Task<(int Stocks, int Events)> GetSummaryAsync();
    }
}
