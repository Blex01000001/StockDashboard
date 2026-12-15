using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockAnnouncementRepository
    {
        // 寫入重大訊息；同股票同日同時間同主旨已存在就略過 (去重，不覆蓋)，回傳實際新增筆數
        Task<int> InsertNewAsync(IEnumerable<StockAnnouncementEntity> rows);

        // 單一股票全部重大訊息 (新到舊)
        Task<IEnumerable<StockAnnouncementEntity>> GetByStockIdAsync(string stockId);

        // 單一股票某年 (西元) 已由觀測站回補的筆數 (只算 mops 來源，每日 OpenAPI 的零星資料不算)，回補用來略過已補過的年度
        Task<int> CountByYearAsync(string stockId, int year);
    }
}
