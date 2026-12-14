using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Components.Shared;
using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.UpdateSources
{
    /// <summary>FinMind 來源的同步卡片：個股多年三大法人、除權除息 (還原股價用)</summary>
    public partial class FinMindSyncSection : ComponentBase, IDisposable
    {
        [Inject] private IInstitutionalRepository InstitutionalRepository { get; set; } = default!;
        [Inject] private IFinMindSyncService FinMindSync { get; set; } = default!;
        [Inject] private IFinMindPriceSyncService PriceSync { get; set; } = default!;
        [Inject] private IStockCorporateActionSyncService ActionSync { get; set; } = default!;
        [Inject] private IStockCorporateActionRepository ActionRepository { get; set; } = default!;
        [Inject] private IIndustryRepository IndustryRepository { get; set; } = default!;
        [Inject] private IJSRuntime JS { get; set; } = default!;
        [Inject] private IFinMindBackfillRunner Backfill { get; set; } = default!;

        // ── FinMind 全部回補 (背景執行，關閉頁面也繼續跑) ──
        public bool BackfillAutoResume { get; set; }
        public FinMindBackfillRemaining? BackfillRemaining { get; private set; }
        private bool _backfillWasRunning;
        public const int DefaultBackfillDelayMs = 300;
        public int BackfillDelayMs { get; set; } = DefaultBackfillDelayMs;   // 回補的請求間隔 (匿名與會員共用)，每次回補依輸入框的值
        public void StartBackfill() => Backfill.Start(BackfillAutoResume, null, Math.Max(0, BackfillDelayMs));
        public string MemberToken { get; set; } = string.Empty;   // 只在畫面輸入框；按下會員回補就交給這次回補並清空，不存檔
        public void StartBackfillWithToken()
        {
            string token = MemberToken.Trim();
            MemberToken = string.Empty;
            if (token.Length == 0) return;
            Backfill.Start(BackfillAutoResume, token, Math.Max(0, BackfillDelayMs));
        }
        public void StartHoldingWithToken()
        {
            string token = MemberToken.Trim();
            MemberToken = string.Empty;
            if (token.Length == 0) return;
            Backfill.StartDataset(HoldingLevelSyncService.DatasetName, BackfillAutoResume, token, Math.Max(0, BackfillDelayMs));
        }
        public (DateTime Cutoff, int Pending)? ActionReload { get; private set; }
        public void StartActionReloadWithToken()
        {
            string token = MemberToken.Trim();
            MemberToken = string.Empty;
            if (token.Length == 0) return;
            Backfill.StartActionReload(BackfillAutoResume, token, Math.Max(0, BackfillDelayMs));
        }
        public async Task CancelActionReload()
        {
            await Backfill.CancelActionReloadAsync();
            await LoadBackfillRemainingAsync();
        }
        public async Task StopBackfill()
        {
            if (await ConfirmStopAsync("FinMind 全部回補", "之後再按「繼續回補」會接著做剩下的股票")) Backfill.Stop();
        }

        private void OnBackfillChanged() => InvokeAsync(async () =>
        {
            // 結束時重算剩餘檔數與摘要
            if (_backfillWasRunning && !Backfill.IsRunning)
            {
                await LoadBackfillRemainingAsync();
                await LoadFinMindSummaryAsync();
                await LoadActionSummaryAsync();
            }
            _backfillWasRunning = Backfill.IsRunning;
            StateHasChanged();
        });

        private async Task LoadBackfillRemainingAsync()
        {
            try { BackfillRemaining = await Backfill.GetRemainingAsync(); }
            catch (Exception) { BackfillRemaining = null; }
            try { ActionReload = await Backfill.GetActionReloadStatusAsync(); }
            catch (Exception) { ActionReload = null; }
        }

        public string BackfillMessage()
        {
            var p = Backfill.Progress;
            var r = Backfill.LastResult;
            if (Backfill.IsRunning)
            {
                if (Backfill.ResumeAt is { } at) return $"額度用完，等待中：{at:HH:mm} 自動續跑。{p?.Message}";
                return p == null ? "回補：準備中..." : $"回補［{p.Stage}］{p.Done}/{p.Total} — {p.Message}";
            }
            if (r == null) return string.Empty;
            string others = string.Concat(r.DatasetStocks.Where(kv => kv.Value > 0).Select(kv => $"、{kv.Key} {kv.Value} 檔"));
            string summary = $"本次完成 除權除息 {r.ActionStocks} 檔、三大法人 {r.InstitutionalStocks} 檔{others}，向 FinMind 請求 {r.Requests} 次。";
            if (r.Denied.Count > 0) summary += $"（略過：{string.Join("；", r.Denied)}）";
            if (r.Blocked) return $"FinMind 額度已用完（{r.BlockedAt:HH:mm}），已停止。{summary}約一小時後（{r.BlockedAt?.AddMinutes(61):HH:mm} 之後）再按「繼續回補」。";
            if (r.Error != null) return $"回補中斷：{r.Error}。已完成的都已存入，{summary}";
            if (r.Cancelled) return $"已停止。{summary}再按「繼續回補」會接著做剩下的。";
            return $"全部回補完成。{summary}";
        }

        public bool BackfillIsError => !Backfill.IsRunning && Backfill.LastResult is { Error: not null } or { Blocked: true };

        public List<IndustryOption> Industries { get; private set; } = new();   // 讀取失敗或沒有產業別欄位時為空

        // ── FinMind 個股三大法人同步 ──
        public string FinMindStockIds { get; set; } = string.Empty;
        public string FinMindIndustry { get; set; } = string.Empty;
        public bool FinMindFullReload { get; set; } = false;
        public int FinMindSyncedCount { get; set; }
        public bool ActionForceReload { get; set; }   // 除權除息：忽略同步紀錄、全部重抓
        public bool IsSyncingFinMind { get; set; } = false;
        public string FinMindStatusMessage { get; set; } = string.Empty;
        public bool FinMindIsError { get; set; } = false;
        private CancellationTokenSource? _finMindCts;
        private CancellationTokenSource? _actionCts;
        private CancellationTokenSource? _priceCts;

        // ── FinMind 上櫃日線補資料 ──
        public string PriceStockIds { get; set; } = string.Empty;
        public bool IsSyncingPrice { get; set; } = false;
        public string PriceStatusMessage { get; set; } = string.Empty;
        public bool PriceIsError { get; set; } = false;

        // ── FinMind 除權除息 (還原股價用) ──
        public string ActionStockIds { get; set; } = string.Empty;
        public string ActionIndustry { get; set; } = string.Empty;
        public (int Stocks, int Events)? ActionSummary { get; set; }
        public bool IsSyncingAction { get; set; } = false;
        public string ActionStatusMessage { get; set; } = string.Empty;
        public bool ActionIsError { get; set; } = false;

        protected override void OnInitialized()
        {
            _backfillWasRunning = Backfill.IsRunning;
            Backfill.Changed += OnBackfillChanged;
        }

        // 摘要查詢不擋畫面：先顯示頁面，查好再補上 (並行查、離開頁面後不再更新)
        protected override Task OnAfterRenderAsync(bool firstRender) =>
            firstRender ? SyncUi.LoadInBackgroundAsync(_disposed, LoadSummariesAsync, () => InvokeAsync(StateHasChanged)) : Task.CompletedTask;

        private async Task LoadSummariesAsync()
        {
            async Task LoadIndustriesAsync() => Industries = await SyncUi.LoadIndustriesAsync(IndustryRepository);
            await Task.WhenAll(LoadIndustriesAsync(), LoadFinMindSummaryAsync(), LoadActionSummaryAsync(), LoadBackfillRemainingAsync());
        }

        private readonly CancellationTokenSource _disposed = new();

        public void Dispose()
        {
            _disposed.Cancel();
            Backfill.Changed -= OnBackfillChanged;   // 只取消訂閱，背景回補繼續跑
            // 離開頁面時停止同步 (同步中的頁面元件已銷毀，進度無處顯示)
            _finMindCts?.Cancel();
            _actionCts?.Cancel();
            _priceCts?.Cancel();
        }

        private Task<bool> ConfirmStopAsync(string what, string note) => SyncUi.ConfirmStopAsync(JS, what, note);

        private Task<List<string>?> LoadIndustryIdsAsync(string industryCode, Action<string> report) =>
            SyncUi.LoadIndustryIdsAsync(IndustryRepository, industryCode, report);

        private async Task LoadFinMindSummaryAsync()
        {
            try
            {
                FinMindSyncedCount = (await InstitutionalRepository.GetFinMindSyncedAsync(FinMindSyncService.TradingDataset)).Count;
            }
            catch (Exception ex)
            {
                SetFinMindStatus($"讀取三大法人資料失敗: {ex.Message}", true);
            }
        }

        // 舊資料庫沒有這張表時只是不顯示摘要，不影響其他功能
        private async Task LoadActionSummaryAsync()
        {
            try { ActionSummary = await ActionRepository.GetSummaryAsync(); }
            catch (Exception) { ActionSummary = null; }
        }

        /// <summary>用 FinMind 逐檔補日線 (上櫃股票證交所查不到時用)；IP 被封鎖或達上限時立即停止</summary>
        public async Task SyncPrices()
        {
            if (IsSyncingPrice) return;

            var stockIds = StockIdParser.Parse(PriceStockIds);
            if (stockIds.Count == 0)
            {
                SetPriceStatus("請輸入至少一檔股票代號！", true);
                return;
            }

            IsSyncingPrice = true;
            _priceCts = new CancellationTokenSource();
            SetPriceStatus($"準備同步 {stockIds.Count} 檔...", false);
            var progress = new SyncUi.Progress<FinMindPriceSyncProgress>(p => SetPriceStatus($"[{p.Done}/{p.Total}] {p.Message}", false));

            try
            {
                var result = await PriceSync.SyncAsync(stockIds, progress, _priceCts.Token);

                string summary = $"完成 {result.StocksDone}/{stockIds.Count} 檔、寫入 {result.RowsWritten} 筆，向 FinMind 請求 {result.Requests} 次"
                    + (result.StocksUpToDate > 0 ? $"（{result.StocksUpToDate} 檔已是最新）" : "")
                    + (result.StocksWithoutData > 0 ? $"（{result.StocksWithoutData} 檔 FinMind 沒有新資料，請確認代號）" : "")
                    + "。";
                if (result.Error != null)
                {
                    string retry = result.Blocked ? "" : "已完成的股票都已存入，稍後再按一次同步即可。";
                    SetPriceStatus($"同步中斷：{result.Error}。{retry}{summary}", true);
                }
                else if (result.Cancelled)
                {
                    SetPriceStatus($"已停止。{summary}", false);
                }
                else
                {
                    SetPriceStatus($"上櫃日線補資料完成。{summary}", result.StocksWithoutData == stockIds.Count);
                }
            }
            catch (Exception ex)
            {
                SetPriceStatus($"上櫃日線同步失敗: {ex.Message}", true);
            }
            finally
            {
                IsSyncingPrice = false;
                _priceCts.Dispose();
                _priceCts = null;
                await InvokeAsync(StateHasChanged);
            }
        }

        public async Task StopPriceSync()
        {
            if (!await ConfirmStopAsync("上櫃日線同步", "再按一次同步即可接著跑")) return;
            _priceCts?.Cancel();
            SetPriceStatus("正在停止...", false);
        }

        private void SetPriceStatus(string msg, bool isError)
        {
            PriceStatusMessage = msg;
            PriceIsError = isError;
            InvokeAsync(StateHasChanged);
        }

        /// <summary>用 FinMind 逐檔下載除權除息結果表 (還原股價用)；IP 被封鎖或達上限時立即停止</summary>
        // 依產業別：把該產業全部股票代號帶入輸入框，再照原本的流程同步
        public async Task SyncActionsByIndustry()
        {
            if (IsSyncingAction) return;
            var ids = await LoadIndustryIdsAsync(ActionIndustry, m => SetActionStatus(m, true));
            if (ids == null) return;
            ActionStockIds = string.Join(",", ids);
            await SyncActions();
        }

        public async Task SyncActions()
        {
            if (IsSyncingAction) return;

            var stockIds = StockIdParser.Parse(ActionStockIds);
            if (stockIds.Count == 0)
            {
                SetActionStatus("請輸入至少一檔股票代號！", true);
                return;
            }

            IsSyncingAction = true;
            _actionCts = new CancellationTokenSource();
            SetActionStatus($"準備同步 {stockIds.Count} 檔...", false);
            var progress = new SyncUi.Progress<StockCorporateActionSyncProgress>(p => SetActionStatus($"[{p.Done}/{p.Total}] {p.Message}", false));

            try
            {
                var result = await ActionSync.SyncAsync(stockIds, progress, _actionCts.Token, ActionForceReload);
                await LoadActionSummaryAsync();

                string skipped = result.StocksSkipped > 0 ? $"（其中 {result.StocksSkipped} 檔 {StockCorporateActionSyncService.ExpireDays} 天內已同步而略過）" : "";
                string summary = $"完成 {result.StocksDone}/{stockIds.Count} 檔{skipped}、寫入 {result.RowsWritten} 筆除權息、{result.DividendRowsWritten} 筆股利、{result.EpsRowsWritten} 筆 EPS、{result.IncomeRowsWritten} 筆損益（{result.StocksWithoutEvents} 檔沒有除權息資料），向 FinMind 請求 {result.Requests} 次。";
                if (result.Error != null)
                {
                    string retry = result.Blocked ? "" : "已完成的股票都已存入，稍後再按一次同步即可。";
                    SetActionStatus($"同步中斷：{result.Error}。{retry}{summary}", true);
                }
                else if (result.Cancelled)
                {
                    SetActionStatus($"已停止。{summary}", false);
                }
                else
                {
                    SetActionStatus($"除權除息同步完成。{summary}", false);
                }
            }
            catch (Exception ex)
            {
                SetActionStatus($"除權除息同步失敗: {ex.Message}", true);
            }
            finally
            {
                IsSyncingAction = false;
                _actionCts.Dispose();
                _actionCts = null;
                await InvokeAsync(StateHasChanged);
            }
        }

        public async Task StopActionSync()
        {
            if (!await ConfirmStopAsync("除權除息同步", "再按一次同步即可接著跑")) return;
            _actionCts?.Cancel();
            SetActionStatus("正在停止...", false);
        }

        private void SetActionStatus(string msg, bool isError)
        {
            ActionStatusMessage = msg;
            ActionIsError = isError;
            InvokeAsync(StateHasChanged);
        }

        /// <summary>
        /// 用 FinMind 逐檔下載多年三大法人買賣超與外資持股；IP 被封鎖或達上限時立即停止
        /// </summary>
        // 依產業別：把該產業全部股票代號帶入輸入框，再照原本的流程同步
        public async Task SyncFinMindByIndustry()
        {
            if (IsSyncingFinMind) return;
            var ids = await LoadIndustryIdsAsync(FinMindIndustry, m => SetFinMindStatus(m, true));
            if (ids == null) return;
            FinMindStockIds = string.Join(",", ids);
            await SyncFinMind();
        }

        public async Task SyncFinMind()
        {
            if (IsSyncingFinMind) return;

            var stockIds = StockIdParser.Parse(FinMindStockIds);
            if (stockIds.Count == 0)
            {
                SetFinMindStatus("請輸入至少一檔股票代號！", true);
                return;
            }

            IsSyncingFinMind = true;
            _finMindCts = new CancellationTokenSource();
            SetFinMindStatus($"準備同步 {stockIds.Count} 檔...", false);
            var progress = new SyncUi.Progress<FinMindSyncProgress>(p => SetFinMindStatus($"[{p.Done}/{p.Total}] {p.Message}", false));

            try
            {
                var result = await FinMindSync.SyncAsync(stockIds, FinMindFullReload, progress, _finMindCts.Token);
                await LoadFinMindSummaryAsync();

                string summary = $"完成 {result.StocksDone}/{stockIds.Count} 檔、寫入 {result.RowsWritten} 筆，向 FinMind 請求 {result.Requests} 次。";
                if (result.Error != null)
                {
                    string retry = result.Blocked ? "" : "已完成的股票都已存入，稍後再按一次同步即可。";
                    SetFinMindStatus($"同步中斷：{result.Error}。{retry}{summary}", true);
                }
                else if (result.Cancelled)
                {
                    SetFinMindStatus($"已停止。{summary}", false);
                }
                else
                {
                    SetFinMindStatus($"FinMind 同步完成。{summary}", false);
                }
            }
            catch (Exception ex)
            {
                SetFinMindStatus($"FinMind 同步失敗: {ex.Message}", true);
            }
            finally
            {
                IsSyncingFinMind = false;
                _finMindCts.Dispose();
                _finMindCts = null;
                await InvokeAsync(StateHasChanged);
            }
        }

        public async Task StopFinMindSync()
        {
            if (!await ConfirmStopAsync("FinMind 三大法人同步", "再按一次同步即可接著跑")) return;
            _finMindCts?.Cancel();
            SetFinMindStatus("正在停止...", false);
        }

        private void SetFinMindStatus(string msg, bool isError)
        {
            FinMindStatusMessage = msg;
            FinMindIsError = isError;
            InvokeAsync(StateHasChanged);
        }
    }
}
