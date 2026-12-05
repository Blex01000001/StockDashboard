using StockDashboard.Models.Ml;

namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>
    /// 特徵資料庫 (獨立的 SQLite 檔，不放在 stock.db)：Python 訓練介面直接讀它。
    /// 資料表 Features：stock_id、trade_date、每個特徵一欄 (REAL，NaN 存 NULL)、ret_net (標籤：淨報酬 %)、win (1 = 淨報酬 &gt; 0)、exit_date、is_signal、pattern_key、strength；資料表 Meta：key / value。
    /// </summary>
    public interface IFeatureStoreRepository
    {
        /// <summary>建立 (已存在就覆蓋) 特徵資料庫並回傳寫入器</summary>
        IFeatureStoreWriter Create(string path);

        /// <summary>讀取資料夾裡每個 .db 的摘要 (筆數、Meta)；讀不了的檔案略過</summary>
        Task<List<FeatureDatasetInfo>> ListAsync(string dataDir);
    }

    public interface IFeatureStoreWriter : IAsyncDisposable
    {
        Task WriteAsync(IReadOnlyList<FeatureRow> rows);

        /// <summary>寫入 Meta 並建立索引 (最後呼叫)</summary>
        Task CompleteAsync(IReadOnlyDictionary<string, string> meta);
    }
}
