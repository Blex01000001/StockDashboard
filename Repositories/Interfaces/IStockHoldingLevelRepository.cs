using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockHoldingLevelRepository
    {
        // 寫入 (同股票同日同分級覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockHoldingLevelEntity> rows);

        // 全部股票最新的資料日期 (yyyy-MM-dd)；表是空的回傳 null
        Task<string?> GetLatestDateAsync();

        // 單一股票全部股權分散表 (依日期、分級)
        Task<IEnumerable<StockHoldingLevelEntity>> GetByStockIdAsync(string stockId);
    }
}
