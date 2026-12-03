using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IChartEventRepository
    {
        // 全部事件 (管理頁用)，依日期由舊到新
        Task<IEnumerable<ChartEventEntity>> GetAllAsync();

        // 適用於指定股票的事件：StockId 為空的 (全部股票) + StockId 在 stockIds 內的，依日期由舊到新
        Task<IEnumerable<ChartEventEntity>> GetForStocksAsync(IEnumerable<string> stockIds);

        // 新增，回傳新事件的 Id
        Task<long> AddAsync(ChartEventEntity entity);

        // 修改 (依 Id 更新日期、標題、說明、股票代號)，回傳是否有改到
        Task<bool> UpdateAsync(ChartEventEntity entity);

        // 刪除，回傳是否有刪到
        Task<bool> DeleteAsync(long id);
    }
}
