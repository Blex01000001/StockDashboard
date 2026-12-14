using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Components.Shared;
using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.UpdateSources
{
    /// <summary>Yahoo Finance 來源的同步卡片：費半 (SOX)、加權指數 (TWII)、櫃買指數 (OTC)、美元兌台幣 (USDTWD)、Brent 期貨 (BZ=F)</summary>
    public partial class YahooFinanceSection : ComponentBase, IDisposable
    {
        [Inject] private IMarketIndexSyncService MarketIndexSync { get; set; } = default!;
        [Inject] private IMarketIndexRepository MarketIndexRepository { get; set; } = default!;
        [Inject] private IOilPriceRepository OilRepository { get; set; } = default!;
        [Inject] private IYahooOilSyncService YahooOilSync { get; set; } = default!;

        public (string? FirstDate, string? LastDate, int Days)? YahooOilSummary { get; set; }
        public bool IsSyncingYahooOil { get; set; } = false;
        public string YahooOilStatusMessage { get; set; } = string.Empty;
        public bool YahooOilIsError { get; set; } = false;

        public (string? FirstDate, string? LastDate, int Days)? SoxSummary { get; set; }
        public bool IsSyncingSox { get; set; } = false;
        public string SoxStatusMessage { get; set; } = string.Empty;
        public bool SoxIsError { get; set; } = false;

        public (string? FirstDate, string? LastDate, int Days)? OtcSummary { get; set; }
        public (string? FirstDate, string? LastDate, int Days)? UsdTwdSummary { get; set; }
        public bool IsSyncingMacro { get; set; } = false;
        public string MacroStatusMessage { get; set; } = string.Empty;
        public bool MacroIsError { get; set; } = false;

        private static string Summary((string? FirstDate, string? LastDate, int Days)? s) =>
            s is { Days: > 0 } ? $"{s.Value.Days} 天（{s.Value.FirstDate} ~ {s.Value.LastDate}）" : "尚未同步";

        public (string? FirstDate, string? LastDate, int Days)? TwiiSummary { get; set; }
        public bool IsSyncingTwii { get; set; } = false;
        public string TwiiStatusMessage { get; set; } = string.Empty;
        public bool TwiiIsError { get; set; } = false;

        // 摘要查詢不擋畫面：先顯示頁面，查好再補上 (離開頁面後不再更新)
        protected override Task OnAfterRenderAsync(bool firstRender) =>
            firstRender ? SyncUi.LoadInBackgroundAsync(_disposed,
                () => Task.WhenAll(LoadSoxSummaryAsync(), LoadTwiiSummaryAsync(), LoadMacroSummaryAsync(), LoadYahooOilSummaryAsync()),
                () => InvokeAsync(StateHasChanged)) : Task.CompletedTask;

        private readonly CancellationTokenSource _disposed = new();

        public void Dispose() => _disposed.Cancel();

        // 舊資料庫沒有這張表時只是不顯示摘要，不影響其他功能
        private async Task LoadSoxSummaryAsync()
        {
            try { SoxSummary = await MarketIndexRepository.GetSummaryAsync(MarketIndexApiClient.SoxCode); }
            catch (Exception) { SoxSummary = null; }
        }

        private async Task LoadMacroSummaryAsync()
        {
            try { OtcSummary = await MarketIndexRepository.GetSummaryAsync(MarketIndexApiClient.OtcCode); }
            catch (Exception) { OtcSummary = null; }
            try { UsdTwdSummary = await MarketIndexRepository.GetSummaryAsync(MarketIndexApiClient.UsdTwdCode); }
            catch (Exception) { UsdTwdSummary = null; }
        }

        private async Task LoadTwiiSummaryAsync()
        {
            try { TwiiSummary = await MarketIndexRepository.GetSummaryAsync(MarketIndexApiClient.TwiiCode); }
            catch (Exception) { TwiiSummary = null; }
        }

        private async Task LoadYahooOilSummaryAsync()
        {
            try { YahooOilSummary = await OilRepository.GetSummaryAsync(YahooOilSyncService.Code); }
            catch (Exception) { YahooOilSummary = null; }
        }

        /// <summary>下載 Yahoo Brent 期貨 (BZ=F) 全部日線 (一次請求)</summary>
        public async Task SyncYahooOil()
        {
            if (IsSyncingYahooOil) return;
            IsSyncingYahooOil = true;
            YahooOilStatusMessage = "下載中...";
            YahooOilIsError = false;
            try
            {
                var result = await YahooOilSync.SyncAsync(CancellationToken.None);
                await LoadYahooOilSummaryAsync();
                if (result.Error != null)
                {
                    YahooOilStatusMessage = $"Yahoo 原油同步失敗：{result.Error}";
                    YahooOilIsError = true;
                }
                else
                {
                    YahooOilStatusMessage = $"Yahoo 原油同步完成：寫入 {result.RowsWritten} 筆（{result.FirstDate} ~ {result.LastDate}）。";
                }
            }
            finally
            {
                IsSyncingYahooOil = false;
            }
        }

        /// <summary>下載加權指數日線：歷史未補齊時一次取回 1997 年起，之後只補最近 30 天</summary>
        public async Task SyncTwii()
        {
            if (IsSyncingTwii) return;
            IsSyncingTwii = true;
            TwiiStatusMessage = "下載中...";
            TwiiIsError = false;
            try
            {
                var result = await MarketIndexSync.SyncTwiiAsync(CancellationToken.None);
                await LoadTwiiSummaryAsync();
                if (result.Error != null)
                {
                    TwiiStatusMessage = $"加權指數同步失敗：{result.Error}";
                    TwiiIsError = true;
                }
                else
                {
                    TwiiStatusMessage = $"加權指數同步完成：寫入 {result.RowsWritten} 筆（{result.FirstDate} ~ {result.LastDate}）。";
                }
            }
            finally
            {
                IsSyncingTwii = false;
            }
        }

        /// <summary>下載櫃買指數與美元兌台幣日線 (各一次請求；第一個出錯就不再請求第二個)</summary>
        public async Task SyncMacro()
        {
            if (IsSyncingMacro) return;
            IsSyncingMacro = true;
            MacroStatusMessage = "下載中...";
            MacroIsError = false;
            try
            {
                var otc = await MarketIndexSync.SyncOtcAsync(CancellationToken.None);
                var fx = otc.Error == null ? await MarketIndexSync.SyncUsdTwdAsync(CancellationToken.None) : null;
                await LoadMacroSummaryAsync();
                if (otc.Error != null) { MacroStatusMessage = $"櫃買指數同步失敗：{otc.Error}"; MacroIsError = true; }
                else if (fx!.Error != null) { MacroStatusMessage = $"櫃買指數已寫入 {otc.RowsWritten} 筆；美元兌台幣同步失敗：{fx.Error}"; MacroIsError = true; }
                else MacroStatusMessage = $"同步完成：櫃買指數 {otc.RowsWritten} 筆、美元兌台幣 {fx.RowsWritten} 筆。";
            }
            finally
            {
                IsSyncingMacro = false;
            }
        }

        /// <summary>下載費半日線：歷史未補齊時一次取回 2020 年起，之後只補最近 30 天</summary>
        public async Task SyncSox()
        {
            if (IsSyncingSox) return;
            IsSyncingSox = true;
            SoxStatusMessage = "下載中...";
            SoxIsError = false;
            try
            {
                var result = await MarketIndexSync.SyncSoxAsync(CancellationToken.None);
                await LoadSoxSummaryAsync();
                if (result.Error != null)
                {
                    SoxStatusMessage = $"費半同步失敗：{result.Error}";
                    SoxIsError = true;
                }
                else
                {
                    SoxStatusMessage = $"費半同步完成：寫入 {result.RowsWritten} 筆（{result.FirstDate} ~ {result.LastDate}）。";
                }
            }
            finally
            {
                IsSyncingSox = false;
            }
        }
    }
}
