using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>某一天全市場外資買賣超金額 (億元)、參與加總的股票檔數</summary>
    public record MarketForeignNet(string TradeDate, double Amount, int Stocks);

    public interface IInstitutionalRepository
    {
        // 寫入 T86 買賣超欄位 (不影響持股欄位)，回傳寫入筆數
        Task<int> UpsertTradingAsync(IEnumerable<InstitutionalDailyEntity> rows);

        // 寫入 MI_QFIIS 持股欄位 (不影響買賣超欄位)，回傳寫入筆數
        Task<int> UpsertHoldingAsync(IEnumerable<InstitutionalDailyEntity> rows);

        // 記錄某天某來源已查過
        Task LogCheckAsync(string tradeDate, string source, bool hasData, DateTime checkedAt);

        // 某來源已查過的日期：日期 → (是否有資料, 查詢時間)
        Task<Dictionary<string, (bool HasData, DateTime CheckedAt)>> GetCheckedDatesAsync(string source);

        // FinMind：記錄某檔股票某資料集已同步到哪一天
        Task LogFinMindSyncAsync(string stockId, string dataset, string lastDate, DateTime checkedAt);

        // FinMind：某資料集各股票已同步到的日期 (代號 → yyyy-MM-dd)
        Task<Dictionary<string, string>> GetFinMindSyncedAsync(string dataset);

        // 單檔股票全部三大法人資料 (由舊到新)
        Task<IEnumerable<InstitutionalDailyEntity>> GetByStockAsync(string stockId);

        // 全市場外資買賣超金額 (億元，約)：每檔 (外陸資＋外資自營商買賣超股數) × 當日收盤價，加總；
        // 只回傳「有外資買賣超且當日有收盤價」的檔數 ≥ minStocks 的日期 (只同步了幾檔時加總沒有意義)，由舊到新
        Task<List<MarketForeignNet>> GetMarketForeignNetAsync(string fromDate, string toDate, int minStocks);

        // 已有資料的日期範圍與天數 (資料更新頁顯示)
        Task<(string? FirstDate, string? LastDate, int Days)> GetSummaryAsync();
    }
}
