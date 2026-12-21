using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockMarginRepository
    {
        // 寫入 (同股票同日覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockMarginDailyEntity> rows);

        // 單一股票全部每日融資融券 (由舊到新)
        Task<IEnumerable<StockMarginDailyEntity>> GetByStockIdAsync(string stockId);

        // 全市場最新一筆的日期 (yyyy-MM-dd)；沒有資料為 null
        Task<string?> GetLastDateAsync();

        // 筆數 >= minRows 的日期 (視為整天已抓齊，回補時略過)；FinMind 逐檔抓的零星日期不算
        Task<HashSet<string>> GetCompleteDatesAsync(int minRows);
    }
}
