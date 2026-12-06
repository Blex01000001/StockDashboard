using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockEpsRepository
    {
        // 寫入 (同股票同年同季覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockEpsEntity> rows);

        // 單一股票全部單季 EPS (依年、季由舊到新)
        Task<IEnumerable<StockEpsEntity>> GetByStockIdAsync(string stockId);
    }
}
