using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>FinMind 全部回補的進度：Stage = 目前階段 (除權除息／三大法人)，Done／Total = 該階段已完成／總共要做的檔數</summary>
    public record FinMindBackfillProgress(string Stage, int Done, int Total, string Message);

    /// <summary>某次 (或自動續跑後累計) 回補的結果</summary>
    public class FinMindBackfillResult
    {
        public int ActionStocks { get; set; }          // 除權除息本次完成的檔數
        public int InstitutionalStocks { get; set; }   // 三大法人本次完成的檔數
        public Dictionary<string, int> DatasetStocks { get; } = new();   // 其他資料集 (月營收、財報…) 本次各完成的檔數，鍵 = 畫面名稱
        public List<string> Denied { get; } = new();                    // 會員等級不足而略過的資料集說明
        public int Requests { get; set; }
        public bool Completed { get; set; }            // 兩個階段都沒有剩下的股票
        public bool Cancelled { get; set; }
        public bool Blocked { get; set; }              // FinMind 達請求上限或封鎖 IP 而停止
        public DateTime? BlockedAt { get; set; }
        public string? Error { get; set; }

        /// <summary>把另一輪 (資料庫鎖定重試、自動續跑) 的完成檔數與請求數加進來；結束狀態 (Completed／Blocked…) 由呼叫端自己取最新一輪</summary>
        public void Add(FinMindBackfillResult other)
        {
            ActionStocks += other.ActionStocks;
            InstitutionalStocks += other.InstitutionalStocks;
            Requests += other.Requests;
            foreach (var (label, n) in other.DatasetStocks) DatasetStocks[label] = DatasetStocks.GetValueOrDefault(label) + n;
            foreach (var d in other.Denied) if (!Denied.Contains(d)) Denied.Add(d);
        }
    }

    /// <summary>某個資料集 (月營收、財報…) 還沒同步 (或已過期) 的檔數與每檔請求數</summary>
    public record FinMindDatasetRemaining(string Label, int Pending, int RequestsPerStock);

    /// <summary>還沒同步 (或已過期) 的檔數；Datasets = 除權除息、三大法人以外的資料集</summary>
    public record FinMindBackfillRemaining(int Total, int Actions, int Institutional, IReadOnlyList<FinMindDatasetRemaining> Datasets)
    {
        public bool AllDone => Actions == 0 && Institutional == 0 && Datasets.All(d => d.Pending == 0);
    }

    public interface IFinMindBackfillRunner
    {
        bool IsRunning { get; }
        FinMindBackfillProgress? Progress { get; }
        FinMindBackfillResult? LastResult { get; }

        /// <summary>自動續跑模式下，下一次續跑的時間 (正在等額度恢復時才有值)</summary>
        DateTime? ResumeAt { get; }

        event Action? Changed;

        /// <summary>開始 (繼續) 回補，背景執行、立即返回；已在跑則忽略。autoResume = 額度用完後等一小時多自動接著跑；delayMs = 這次回補的請求間隔 (匿名與會員共用，null = 用 FinMind:RequestDelayMs)；memberToken = 使用者這次輸入的會員 Token (額度 600 次／小時)；只存在這次回補 (含自動續跑) 的記憶體裡，停止、中斷、結束就丟掉，不寫入設定檔或資料庫；null = 匿名</summary>
        void Start(bool autoResume, string? memberToken = null, int? delayMs = null);

        /// <summary>除權除息「全部重新下載」(可續傳)：只做除權除息 (含股利、EPS、三率)，不管 90 天內是否同步過；起算時間存在資料庫，中斷 (額度、停止、重啟網站) 後再呼叫一次就只做還沒重抓的股票，全部做完才清除標記。其餘參數同 <see cref="Start"/></summary>
        void StartActionReload(bool autoResume, string? memberToken = null, int? delayMs = null);

        /// <summary>只回補單一 FinMind 資料集 (例如股權分散表)：同一組「幾天內同步過就略過」規則，進度記在 FinMindSyncLog，所以中斷 (額度、停止、重啟網站) 後再呼叫一次就接著做還沒同步的股票。第一次同步的股票會從該資料集的最早日期抓到今天 (等於補歷史)。dataset = <see cref="IFinMindDatasetSync.Dataset"/>；其餘參數同 <see cref="Start"/></summary>
        void StartDataset(string dataset, bool autoResume, string? memberToken = null, int? delayMs = null);

        /// <summary>取消「全部重新下載」標記 (之後回到一般 90 天規則)；執行中不可取消</summary>
        Task CancelActionReloadAsync();

        /// <summary>全部重新下載的狀態：null = 沒有進行中；有值 = (起算時間, 還沒重抓的檔數)</summary>
        Task<(DateTime Cutoff, int Pending)?> GetActionReloadStatusAsync();
        void Stop();
        Task<FinMindBackfillRemaining> GetRemainingAsync();
    }

    /// <summary>
    /// FinMind 全部股票「繼續回補」的背景執行者 (單例，關閉頁面也繼續跑；做法同 MarketDailySyncRunner)：
    /// 股票範圍 = StockList 全部產業別 (含 ETF，ETF 排最後)，依序做 ① 除權除息 (含股利、EPS，90 天內已同步的略過)、
    /// ② 三大法人 (7 天內已同步的略過)、③ 其他 FinMind 資料集 (<see cref="IFinMindDatasetSync"/>：月營收、資產負債表、現金流量表、
    /// 本益比／殖利率／股價淨值比、融資融券、股權分散表，各自有「幾天內已同步就略過」)。達到 FinMind 請求上限就停止 (已完成的都已存入)，再按一次接著做剩下的。
    /// 不含上櫃日線補資料 (使用者決定先不做)。
    /// </summary>
    public class FinMindBackfillRunner : IFinMindBackfillRunner
    {
        public const int InstitutionalFreshDays = 7;
        /// <summary>額度用完後自動續跑要等多久 (FinMind 額度以小時計，多等一點避免剛好還沒恢復)</summary>
        public static readonly TimeSpan ResumeWait = TimeSpan.FromMinutes(61);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly object _lock = new();
        private CancellationTokenSource? _cts;
        private bool _actionReloadOnly;
        private string? _onlyDataset;   // 非 null = 只回補這個資料集 (見 StartDataset)
        private readonly HashSet<string> _denied = new();   // 這次回補已知會員等級不足的資料集 (不再重試)

        /// <summary>鎖定資料庫 (SQLite Error 5) 時，整輪最多重試幾次、每次等多久 (進度都已存入，重跑會接著做)</summary>
        public const int LockedRetries = 3;
        public static readonly TimeSpan LockedRetryWait = TimeSpan.FromSeconds(5);

        public FinMindBackfillRunner(IServiceScopeFactory scopeFactory) => _scopeFactory = scopeFactory;

        public bool IsRunning { get; private set; }
        public FinMindBackfillProgress? Progress { get; private set; }
        public FinMindBackfillResult? LastResult { get; private set; }
        public DateTime? ResumeAt { get; private set; }
        public event Action? Changed;

        public void Start(bool autoResume, string? memberToken = null, int? delayMs = null) => StartCore(false, autoResume, memberToken, delayMs);

        public void StartActionReload(bool autoResume, string? memberToken = null, int? delayMs = null) => StartCore(true, autoResume, memberToken, delayMs);

        public void StartDataset(string dataset, bool autoResume, string? memberToken = null, int? delayMs = null) => StartCore(false, autoResume, memberToken, delayMs, dataset);

        public async Task CancelActionReloadAsync()
        {
            if (IsRunning) return;
            using var scope = _scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IStockCorporateActionRepository>().SetReloadCutoffAsync(null);
        }

        public async Task<(DateTime Cutoff, int Pending)?> GetActionReloadStatusAsync()
        {
            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var repo = sp.GetRequiredService<IStockCorporateActionRepository>();
            if (await repo.GetReloadCutoffAsync() is not { } cutoff) return null;
            var ids = await LoadStockIdsAsync(sp.GetRequiredService<IIndustryRepository>());
            return (cutoff, (await PendingReloadIdsAsync(repo, ids, cutoff)).Count);
        }

        private void StartCore(bool actionReloadOnly, bool autoResume, string? memberToken, int? delayMs, string? onlyDataset = null)
        {
            lock (_lock)
            {
                if (IsRunning) return;
                _actionReloadOnly = actionReloadOnly;
                _onlyDataset = onlyDataset;
                IsRunning = true;
                Progress = null;
                LastResult = null;
                ResumeAt = null;
                _denied.Clear();
                _cts = new CancellationTokenSource();
            }
            Notify();
            var token = _cts!.Token;
            string? finMindToken = string.IsNullOrWhiteSpace(memberToken) ? null : memberToken.Trim();
            _ = Task.Run(() => RunAsync(autoResume, finMindToken, delayMs is >= 0 ? delayMs : null, token));
        }

        public void Stop()
        {
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { /* 剛好跑完 */ }
        }

        public async Task<FinMindBackfillRemaining> GetRemainingAsync()
        {
            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var ids = await LoadStockIdsAsync(sp.GetRequiredService<IIndustryRepository>());
            var actions = await PendingActionIdsAsync(sp.GetRequiredService<IStockCorporateActionRepository>(), ids);
            var inst = await PendingInstitutionalIdsAsync(sp.GetRequiredService<IInstitutionalRepository>(), ids);
            var datasets = new List<FinMindDatasetRemaining>();
            foreach (var d in sp.GetServices<IFinMindDatasetSync>())
                datasets.Add(new FinMindDatasetRemaining(d.Label, (await d.GetPendingAsync(ids)).Count, d.RequestsPerStock));
            return new FinMindBackfillRemaining(ids.Count, actions.Count, inst.Count, datasets);
        }

        private async Task RunAsync(bool autoResume, string? finMindToken, int? delayMs, CancellationToken token)
        {
            FinMindToken.DelayOverrideMs = delayMs;
            FinMindToken.Current = finMindToken;   // AsyncLocal：只影響這條回補流程裡發出的 FinMind 請求
            var total = new FinMindBackfillResult();
            try
            {
                while (true)
                {
                    var round = await RunOnceAsync(token);
                    // 資料庫剛好被別的程式鎖住：稍等再接著做 (已完成的檔都已存入，不會重抓)
                    for (int retry = 0; retry < LockedRetries && IsLocked(round.Error) && !token.IsCancellationRequested; retry++)
                    {
                        Report("等待", 0, 0, $"資料庫被鎖定，{LockedRetryWait.TotalSeconds:0} 秒後重試 ({retry + 1}/{LockedRetries})");
                        try { await Task.Delay(LockedRetryWait, token); }
                        catch (OperationCanceledException) { break; }
                        var again = await RunOnceAsync(token);
                        round.Add(again);
                        round.Completed = again.Completed;
                        round.Cancelled = again.Cancelled;
                        round.Blocked = again.Blocked;
                        round.BlockedAt = again.BlockedAt;
                        round.Error = again.Error;
                    }
                    total.Add(round);
                    total.Completed = round.Completed;
                    total.Cancelled = round.Cancelled;
                    total.Blocked = round.Blocked;
                    total.BlockedAt = round.BlockedAt;
                    total.Error = round.Error;

                    if (!(round.Blocked && autoResume && !token.IsCancellationRequested)) break;

                    // 額度用完：等一小時多再接著做 (可以隨時按停止)
                    ResumeAt = DateTime.Now + ResumeWait;
                    Progress = new FinMindBackfillProgress("等待", 0, 0, $"FinMind 額度用完，{ResumeAt:HH:mm} 自動續跑");
                    Notify();
                    try { await Task.Delay(ResumeWait, token); }
                    catch (OperationCanceledException) { total.Cancelled = true; break; }
                    ResumeAt = null;
                }
            }
            catch (Exception ex)
            {
                total.Error = ex.Message;
            }
            FinMindToken.Current = null;   // 結束 (含停止、錯誤) 就丟掉 Token，下次要重新輸入
            lock (_lock)
            {
                LastResult = total;
                ResumeAt = null;
                IsRunning = false;
                _cts?.Dispose();
                _cts = null;
            }
            Notify();
        }

        // 跑一輪：除權除息 → 三大法人；任何一個階段中斷 (取消、封鎖、錯誤) 就不做下一個
        private async Task<FinMindBackfillResult> RunOnceAsync(CancellationToken token)
        {
            var result = new FinMindBackfillResult();
            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var ids = await LoadStockIdsAsync(sp.GetRequiredService<IIndustryRepository>());

            if (_actionReloadOnly) return await RunActionReloadAsync(sp, ids, result, token);
            if (_onlyDataset != null) return await RunDatasetOnlyAsync(sp, ids, result, token);

            // ① 除權除息 (含股利、EPS)
            var actionIds = await PendingActionIdsAsync(sp.GetRequiredService<IStockCorporateActionRepository>(), ids);
            if (actionIds.Count > 0)
            {
                var actionResult = await sp.GetRequiredService<IStockCorporateActionSyncService>().SyncAsync(actionIds,
                    new Direct<StockCorporateActionSyncProgress>(p => Report("除權除息", p.Done, p.Total, p.Message)), token);
                result.ActionStocks = actionResult.StocksDone;
                result.Requests += actionResult.Requests;
                if (Stopped(result, actionResult.Cancelled, actionResult.Blocked, actionResult.Error)) return result;
            }

            // ② 三大法人
            var instIds = await PendingInstitutionalIdsAsync(sp.GetRequiredService<IInstitutionalRepository>(), ids);
            if (instIds.Count > 0)
            {
                var instResult = await sp.GetRequiredService<IFinMindSyncService>().SyncAsync(instIds, false,
                    new Direct<FinMindSyncProgress>(p => Report("三大法人", p.Done, p.Total, p.Message)), token);
                result.InstitutionalStocks = instResult.StocksDone;
                result.Requests += instResult.Requests;
                if (Stopped(result, instResult.Cancelled, instResult.Blocked, instResult.Error)) return result;
            }

            // ③ 其他資料集：會員等級不足的略過 (不影響後面的)，其餘中斷 (取消、封鎖、錯誤) 就停止
            foreach (var dataset in sp.GetServices<IFinMindDatasetSync>())
            {
                if (_denied.Contains(dataset.Dataset)) continue;
                var pending = await dataset.GetPendingAsync(ids);
                if (pending.Count == 0) continue;
                var dr = await dataset.SyncAsync(pending, false,
                    new Direct<FinMindSyncProgress>(p => Report(dataset.Label, p.Done, p.Total, p.Message)), token);
                result.DatasetStocks[dataset.Label] = result.DatasetStocks.GetValueOrDefault(dataset.Label) + dr.StocksDone;
                result.Requests += dr.Requests;
                if (dr.LevelDenied)
                {
                    _denied.Add(dataset.Dataset);
                    if (dr.Error != null) result.Denied.Add(dr.Error);
                    continue;
                }
                if (Stopped(result, dr.Cancelled, dr.Blocked, dr.Error)) return result;
            }

            result.Completed = true;
            return result;
        }

        // 只做單一資料集：沒同步過 (或已過期) 的股票才抓；會員等級不足就直接結束並說明
        private async Task<FinMindBackfillResult> RunDatasetOnlyAsync(IServiceProvider sp, List<string> ids, FinMindBackfillResult result, CancellationToken token)
        {
            var dataset = sp.GetServices<IFinMindDatasetSync>().FirstOrDefault(d => d.Dataset == _onlyDataset);
            if (dataset == null) { result.Error = $"找不到資料集 {_onlyDataset}"; return result; }
            var pending = await dataset.GetPendingAsync(ids);
            if (pending.Count > 0)
            {
                var dr = await dataset.SyncAsync(pending, false, new Direct<FinMindSyncProgress>(p => Report(dataset.Label, p.Done, p.Total, p.Message)), token);
                result.DatasetStocks[dataset.Label] = dr.StocksDone;
                result.Requests += dr.Requests;
                if (dr.LevelDenied)
                {
                    if (dr.Error != null) result.Denied.Add(dr.Error);
                    result.Completed = true;   // 重試也沒用：不算「還沒做完」，讓自動續跑停下來
                    return result;
                }
                if (Stopped(result, dr.Cancelled, dr.Blocked, dr.Error)) return result;
            }
            result.Completed = true;
            return result;
        }

        // 全部重新下載：起算時間第一次按下時記進資料庫 (之後續傳沿用)；同步時間早於它的股票才抓，抓完一檔就記新時間，所以中斷後不會重抓
        private async Task<FinMindBackfillResult> RunActionReloadAsync(IServiceProvider sp, List<string> ids, FinMindBackfillResult result, CancellationToken token)
        {
            var repo = sp.GetRequiredService<IStockCorporateActionRepository>();
            var cutoff = await repo.GetReloadCutoffAsync();
            if (cutoff == null)
            {
                cutoff = DateTime.Now;
                await repo.SetReloadCutoffAsync(cutoff);
            }
            var pending = await PendingReloadIdsAsync(repo, ids, cutoff.Value);
            if (pending.Count > 0)
            {
                var r = await sp.GetRequiredService<IStockCorporateActionSyncService>().SyncAsync(pending,
                    new Direct<StockCorporateActionSyncProgress>(p => Report("除權除息(重新下載)", p.Done, p.Total, p.Message)), token, forceReload: true);
                result.ActionStocks = r.StocksDone;
                result.Requests += r.Requests;
                if (Stopped(result, r.Cancelled, r.Blocked, r.Error)) return result;
            }
            await repo.SetReloadCutoffAsync(null);   // 全部重抓完才清掉標記
            result.Completed = true;
            return result;
        }

        private static async Task<List<string>> PendingReloadIdsAsync(IStockCorporateActionRepository repository, List<string> ids, DateTime cutoff)
        {
            Dictionary<string, DateTime> synced;
            try { synced = await repository.GetSyncedAtAsync(); }
            catch (Exception) { synced = new(); }
            return ids.Where(id => !synced.TryGetValue(id, out var at) || at < cutoff).ToList();
        }

        private static bool IsLocked(string? error) =>
            error != null && error.Contains("database is locked", StringComparison.OrdinalIgnoreCase);

        private static bool Stopped(FinMindBackfillResult result, bool cancelled, bool blocked, string? error)
        {
            if (!cancelled && !blocked && error == null) return false;
            result.Cancelled = cancelled;
            result.Blocked = blocked;
            result.BlockedAt = blocked ? DateTime.Now : null;
            result.Error = error;
            return true;
        }

        private void Report(string stage, int done, int total, string message)
        {
            Progress = new FinMindBackfillProgress(stage, done, total, message);
            Notify();
        }

        // 全部產業別 (含 ETF) 的股票代號；一般股票在前、ETF (00 開頭) 在後，各自依代號排序
        public static async Task<List<string>> LoadStockIdsAsync(IIndustryRepository industries)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var industry in await industries.GetIndustriesAsync())
                foreach (var id in await industries.GetStockIdsByIndustryAsync(industry.Code)) ids.Add(id);
            return ids.OrderBy(i => i.StartsWith("00", StringComparison.Ordinal) ? 1 : 0).ThenBy(i => i, StringComparer.Ordinal).ToList();
        }

        private static async Task<List<string>> PendingActionIdsAsync(IStockCorporateActionRepository repository, List<string> ids)
        {
            Dictionary<string, DateTime> synced;
            try { synced = await repository.GetSyncedAtAsync(); }
            catch (Exception) { synced = new(); }
            return ids.Where(id => !synced.TryGetValue(id, out var at) || (DateTime.Now - at).TotalDays >= StockCorporateActionSyncService.ExpireDays).ToList();
        }

        private static async Task<List<string>> PendingInstitutionalIdsAsync(IInstitutionalRepository repository, List<string> ids)
        {
            string from = DateTime.Today.AddDays(-InstitutionalFreshDays).ToString("yyyy-MM-dd");
            var trading = await repository.GetFinMindSyncedAsync(FinMindSyncService.TradingDataset);
            var holding = await repository.GetFinMindSyncedAsync(FinMindSyncService.HoldingDataset);
            bool Fresh(Dictionary<string, string> d, string id) => d.TryGetValue(id, out var last) && string.CompareOrdinal(last, from) >= 0;
            return ids.Where(id => !(Fresh(trading, id) && Fresh(holding, id))).ToList();
        }

        private void Notify()
        {
            try { Changed?.Invoke(); }
            catch (Exception) { /* 頁面已關閉等情況，不影響同步 */ }
        }

        // 不用 Progress<T>：它會用 SynchronizationContext 轉送，背景執行緒上直接更新即可
        private sealed class Direct<T>(Action<T> action) : IProgress<T>
        {
            public void Report(T value) => action(value);
        }
    }
}
