namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>開站自動更新的紀錄：記下「最後一次成功的日期」(台北時間 yyyy-MM-dd)，讓同一天多次開站只更新一次。</summary>
    public interface IAutoUpdateLogRepository
    {
        /// <summary>最後一次成功的日期；從沒成功過回傳 null</summary>
        Task<string?> GetLastSuccessDateAsync(string name);

        Task SetLastSuccessDateAsync(string name, string date);
    }
}
