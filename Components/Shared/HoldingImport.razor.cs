using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.Shared
{
    /// <summary>持股損益頁的「匯入券商交易明細 CSV」：選檔 → 解析 → 預覽 (可改價格) → 匯入</summary>
    public partial class HoldingImport : ComponentBase
    {
        private const long MaxFileBytes = 5L * 1024 * 1024;

        [Inject] private IHoldingImportService Importer { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;
        [Inject] private IHoldingTradeRepository TradeRepository { get; set; } = default!;
        private double _feeFactor = 1.0;

        /// <summary>匯入成功後通知頁面重新載入持股</summary>
        [Parameter] public EventCallback OnImported { get; set; }

        private bool _open;
        private bool _busy;
        private int _legacyCount;
        private string _message = string.Empty;
        private string _info = string.Empty;
        private byte[]? _fileBytes;
        private HoldingImportPreview? _preview;

        private int ImportCount => _preview?.Rows.Count(r => r.Include && r.CanImport) ?? 0;

        private void ToggleOpen() => _open = !_open;

        private (double Fee, double Tax) AutoCost(HoldingImportRow r) =>
            r.Price is >= 0 ? HoldingPnl.DefaultCosts(r.StockId, r.Side, r.Shares, r.Price.Value, _feeFactor) : (0, 0);

        private async Task OnFileChosen(InputFileChangeEventArgs e)
        {
            _message = string.Empty; _info = string.Empty; _preview = null; _fileBytes = null;
            try
            {
                using var ms = new MemoryStream();
                await using var stream = e.File.OpenReadStream(MaxFileBytes);
                await stream.CopyToAsync(ms);
                _fileBytes = ms.ToArray();
            }
            catch (Exception ex) { _message = $"讀取檔案失敗: {ex.Message}"; }
        }

        protected override async Task OnInitializedAsync() => _legacyCount = await Importer.CountLegacyAsync();

        private async Task ParseAsync()
        {
            if (_fileBytes == null) return;
            _busy = true; _message = string.Empty; _info = string.Empty; _preview = null;
            try
            {
                var parsed = BrokerCsvParser.Parse(BrokerCsvParser.Decode(_fileBytes));
                if (parsed.Rows.Count == 0)
                {
                    _message = "沒有讀到任何交易列。" + string.Join("　", parsed.Warnings);
                    return;
                }
                _feeFactor = await TradeRepository.GetFeeDiscountAsync();
                _preview = await Importer.BuildPreviewAsync(parsed.Rows);
                foreach (var w in parsed.Warnings) _preview.Warnings.Add(w);
                _info = $"讀到 {parsed.Rows.Count} 列交易，可匯入 {_preview.Rows.Count(r => r.CanImport)} 筆。請確認後再按匯入。";
            }
            catch (InvalidDataException ex) { _message = ex.Message; }
            catch (Exception ex) { _message = $"解析失敗: {ex.Message}"; }
            finally { _busy = false; }
        }

        private async Task DeleteLegacyAsync()
        {
            bool ok;
            try { ok = await JSRuntime.InvokeAsync<bool>("confirm", $"確定刪除 {_legacyCount} 筆舊版集保PDF匯入的交易？\n刪除後無法復原。"); }
            catch (Exception) { ok = false; }
            if (!ok) return;
            _busy = true;
            try
            {
                int n = await Importer.DeleteLegacyAsync();
                _info = $"已清除 {n} 筆舊版匯入。";
                _legacyCount = await Importer.CountLegacyAsync();
                await OnImported.InvokeAsync();
            }
            catch (Exception ex) { _message = $"清除失敗: {ex.Message}"; }
            finally { _busy = false; }
        }

        private async Task SaveAsync()
        {
            if (_preview == null) return;
            _busy = true; _message = string.Empty; _info = string.Empty;
            try
            {
                var result = await Importer.SaveAsync(_preview.Rows);
                _info = $"已匯入 {result.Imported} 筆。";
                if (result.Problems.Count > 0) _message = string.Join("　", result.Problems);
                _preview = null; _fileBytes = null;
                await OnImported.InvokeAsync();
            }
            catch (Exception ex) { _message = $"匯入失敗: {ex.Message}"; }
            finally { _busy = false; }
        }
    }
}
