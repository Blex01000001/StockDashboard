using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public record FinMindDailyUpdateResult(int Requests, int StocksDone, bool Cancelled, bool Blocked, string? Error, List<string> Details);

    public interface IFinMindDailyUpdateService
    {
        Task<FinMindDailyUpdateResult> RunAsync(IProgress<string>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 「一鍵更新到今天」裡的 FinMind 資料 (全部股票，匿名)：
    /// ① 除權除息／股利／EPS／單季損益 (季資料：每季只更新一次，見 <see cref="ReleaseCalendar.QuarterlySince"/>)
    /// ② 月營收 (每月一次)、資產負債表與現金流量表 (每季一次)、本益比／融資融券／股權分散表 (7 天內同步過的略過)，
    ///    各資料集的略過規則就是 <see cref="IFinMindDatasetSync.FreshSince"/>。
    /// 做法同 FinMindBackfillRunner 的單輪：已同步的略過、達額度或出錯就停止 (已完成的已存入，下次一鍵更新接著做)；會員等級不足的資料集略過。
    /// </summary>
    public class FinMindDailyUpdateService : IFinMindDailyUpdateService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly Func<DateTime> _now;

        public FinMindDailyUpdateService(IServiceScopeFactory scopeFactory) : this(scopeFactory, () => DateTime.Now) { }
        public FinMindDailyUpdateService(IServiceScopeFactory scopeFactory, Func<DateTime> now) { _scopeFactory = scopeFactory; _now = now; }

        public async Task<FinMindDailyUpdateResult> RunAsync(IProgress<string>? progress, CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var ids = await FinMindBackfillRunner.LoadStockIdsAsync(sp.GetRequiredService<IIndustryRepository>());
            var details = new List<string>();
            int requests = 0, done = 0;
            var today = _now();

            FinMindDailyUpdateResult Stop(bool cancelled, bool blocked, string? error) => new(requests, done, cancelled, blocked, error, details);

            // ① 除權除息 (含股利、EPS、單季損益)：季資料
            Dictionary<string, DateTime> synced;
            try { synced = await sp.GetRequiredService<IStockCorporateActionRepository>().GetSyncedAtAsync(); }
            catch (Exception) { synced = new(); }
            var since = ReleaseCalendar.QuarterlySince(today);
            var actionIds = ids.Where(id => !synced.TryGetValue(id, out var at) || at.Date < since).ToList();
            if (actionIds.Count > 0)
            {
                var r = await sp.GetRequiredService<IStockCorporateActionSyncService>().SyncAsync(actionIds,
                    new Direct<StockCorporateActionSyncProgress>(p => progress?.Report($"除權除息／財報 {p.Message}（{p.Done}/{p.Total}）")), cancellationToken, forceReload: true);
                requests += r.Requests; done += r.StocksDone;
                details.Add($"除權除息／股利／EPS／損益 {r.StocksDone} 檔");
                if (r.Cancelled || r.Blocked || r.Error != null) return Stop(r.Cancelled, r.Blocked, r.Error);
            }

            // ② 其他資料集
            foreach (var dataset in sp.GetServices<IFinMindDatasetSync>())
            {
                var pending = await dataset.GetPendingAsync(ids);
                if (pending.Count == 0) continue;
                var r = await dataset.SyncAsync(pending, false, new Direct<FinMindSyncProgress>(p => progress?.Report($"{dataset.Label} {p.Message}（{p.Done}/{p.Total}）")), cancellationToken);
                requests += r.Requests; done += r.StocksDone;
                details.Add($"{dataset.Label} {r.StocksDone} 檔");
                if (r.LevelDenied) { details.Add($"{dataset.Label} 會員等級不足，略過"); continue; }
                if (r.Cancelled || r.Blocked || r.Error != null) return Stop(r.Cancelled, r.Blocked, r.Error);
            }
            return Stop(false, false, null);
        }

        private sealed class Direct<T>(Action<T> action) : IProgress<T>
        {
            public void Report(T value) => action(value);
        }
    }
}
