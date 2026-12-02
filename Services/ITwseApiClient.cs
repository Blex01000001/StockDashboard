using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 證交所 (TWSE) 公開 API 的存取介面
    /// </summary>
    public interface ITwseApiClient
    {
        /// <summary>
        /// 下載單一股票「某個月份」的日成交資訊，並清洗成資料庫實體。
        /// 證交所回應無資料時回傳空清單；網路或解析錯誤則拋出例外，由呼叫端決定如何處理。
        /// </summary>
        Task<List<StockDailyPriceEntity>> GetMonthlyPricesAsync(string stockId, DateTime month, CancellationToken cancellationToken = default);

        /// <summary>
        /// 下載所有上市股票 (含 ETF) 的代號與名稱。
        /// </summary>
        Task<List<StockNameEntity>> GetListedStocksAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 下載某一天「所有上市證券」的收盤行情 (MI_INDEX，一個請求就是一整天、不含權證)，並清洗成資料庫實體。
        /// 非交易日 (證交所回「沒有符合條件的資料」) 回傳空清單；當天沒有成交的證券 (價格為 "--") 略過；
        /// 回應格式不符 (找不到「每日收盤行情」表格、缺必要欄位) 或網路錯誤則拋出例外，不可當成沒資料。
        /// </summary>
        Task<List<StockDailyPriceEntity>> GetMarketDailyAsync(DateTime date, CancellationToken cancellationToken = default);

        /// <summary>
        /// 下載某一天所有上市股票的三大法人買賣超 (T86)。非交易日回傳空清單。
        /// </summary>
        Task<List<InstitutionalDailyEntity>> GetInstitutionalTradingAsync(DateTime date, CancellationToken cancellationToken = default);

        /// <summary>
        /// 下載某一天所有上市股票的外資持股 (MI_QFIIS)。非交易日回傳空清單。
        /// </summary>
        Task<List<InstitutionalDailyEntity>> GetForeignHoldingAsync(DateTime date, CancellationToken cancellationToken = default);
    }
}
