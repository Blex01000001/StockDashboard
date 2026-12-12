namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>FinMind 個股同步紀錄 (FinMindSyncLog)：每檔股票、每個資料集最後同步到哪一天</summary>
    public interface IFinMindSyncLogRepository
    {
        Task LogAsync(string stockId, string dataset, string lastDate, DateTime checkedAt);
        Task<Dictionary<string, string>> GetSyncedAsync(string dataset);
    }
}
