using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>資產負債表 (StockBalanceSheet) 與現金流量表 (StockCashFlow)：兩張表結構相同，一科目一列。</summary>
    public interface IStockFinancialRepository
    {
        // 寫入 (同股票同日同科目覆蓋)，回傳寫入筆數
        Task<int> UpsertBalanceSheetAsync(IEnumerable<StockFinancialItemEntity> rows);
        Task<int> UpsertCashFlowAsync(IEnumerable<StockFinancialItemEntity> rows);

        // 單一股票全部科目 (依日期、科目)
        Task<IEnumerable<StockFinancialItemEntity>> GetBalanceSheetAsync(string stockId);
        Task<IEnumerable<StockFinancialItemEntity>> GetCashFlowAsync(string stockId);
    }
}
