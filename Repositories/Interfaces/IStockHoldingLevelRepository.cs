using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockHoldingLevelRepository
    {
        // 寫入 (同股票同日同分級覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockHoldingLevelEntity> rows);

        // 單一股票全部股權分散表 (依日期、分級)
        Task<IEnumerable<StockHoldingLevelEntity>> GetByStockIdAsync(string stockId);
    }
}
