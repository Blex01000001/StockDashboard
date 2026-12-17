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
        private int _tradeCount;
        private string _message = string.Empty;
        private string _info = string.Empty;
        private byte[]? _fileBytes;
        private HoldingImportPreview? _preview;
        private List<BrokerCsvRow> _parsedRows = new();
        private Dictionary<string, string> _codeByName = new();

        private int ImportCount => _preview?.Rows.Count(r => r.Include && r.CanImport) ?? 0;

        /// <summary>使用者填好找不到的名稱的代號後，用新的對應重新解析預覽 (預覽裡已改的價格會重置)</summary>
        private async Task ApplyCodesAsync()
        {
            _busy = true; _message = string.Empty;
            try
            {
                await Importer.SaveManualNamesAsync(_codeByName);   // 名稱存進名稱表：下次比對得到，持股頁也有名稱
                _preview = await Importer.BuildPreviewAsync(_parsedRows, _codeByName);
                await Importer.FindShortfallsAsync(_preview);
            }
            catch (Exception ex) { _message = $"重新解析失敗: {ex.Message}"; }
            finally { _busy = false; }
        }

        private string CodeOf(string name) => _codeByName.TryGetValue(name, out var c) ? c : string.Empty;
        private void SetCode(string name, string? code) => _codeByName[name] = code ?? string.Empty;

        private static int PairIndex(ReductionPair p) => p.Buy == null ? -1 : p.Candidates.IndexOf(p.Buy);

        private async Task OnPairBuyChanged(ReductionPair p, string? v)
        {
            if (!int.TryParse(v, out int i) || i < 0 || i >= p.Candidates.Count) p.SetBuy(null);
            else p.SetBuy(p.Candidates[i]);
            await RefreshShortfallsAsync();
        }

        private async Task OnExchangedChanged(ReductionPair p, string? v)
        {
            if (long.TryParse(v, out long n)) { p.ExchangedShares = n; p.Confirmed = false; }
            await RefreshShortfallsAsync();
        }

        private async Task OnAmountChanged(ReductionPair p, string? v)
        {
            p.OrdinaryAmount = double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double a) ? a : null;
            p.Confirmed = false;
            await RefreshShortfallsAsync();
        }

        private async Task OnIncludeChanged(HoldingImportRow r, bool value)
        {
            r.Include = value;
            await RefreshShortfallsAsync();
        }

        private async Task RefreshShortfallsAsync()
        {
            if (_preview != null) await Importer.FindShortfallsAsync(_preview);
        }

        private async Task AddOpeningAsync(ShortfallInfo info)
        {
            if (_preview == null) return;
            Importer.AddOpening(_preview, info);
            await Importer.FindShortfallsAsync(_preview);
        }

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

        protected override async Task OnInitializedAsync() => _tradeCount = await Importer.CountAllAsync();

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
                _parsedRows = parsed.Rows;
                _codeByName = new();
                _preview = await Importer.BuildPreviewAsync(_parsedRows);
                await Importer.FindShortfallsAsync(_preview);
                foreach (var w in parsed.Warnings) _preview.Warnings.Add(w);
                _info = $"讀到 {parsed.Rows.Count} 列交易，可匯入 {_preview.Rows.Count(r => r.CanImport)} 筆。請確認後再按匯入。";
            }
            catch (InvalidDataException ex) { _message = ex.Message; }
            catch (Exception ex) { _message = $"解析失敗: {ex.Message}"; }
            finally { _busy = false; }
        }

        private async Task DeleteAllAsync()
        {
            bool ok;
            try { ok = await JSRuntime.InvokeAsync<bool>("confirm", $"確定刪除全部 {_tradeCount} 筆交易 (包含手動輸入的)？\n股利手動修正也會一併清除，持股損益會從空白重新開始，刪除後無法復原。"); }
            catch (Exception) { ok = false; }
            if (!ok) return;
            _busy = true;
            try
            {
                int n = await Importer.DeleteAllAsync();
                _info = $"已清除全部 {n} 筆交易，可以重新匯入 CSV。";
                _tradeCount = await Importer.CountAllAsync();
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
