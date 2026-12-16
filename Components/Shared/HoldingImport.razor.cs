using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.Shared
{
    /// <summary>持股損益頁的「匯入集保交易明細 PDF」：選檔 → 解析 → 預覽 (可改價格) → 匯入</summary>
    public partial class HoldingImport : ComponentBase
    {
        private const long MaxFileBytes = 30L * 1024 * 1024;

        [Inject] private IHoldingImportService Importer { get; set; } = default!;
        [Inject] private IStockNameRepository NameRepository { get; set; } = default!;
        [Inject] private IHoldingTradeRepository TradeRepository { get; set; } = default!;
        private double _feeFactor = 1.0;

        /// <summary>匯入成功後通知頁面重新載入持股</summary>
        [Parameter] public EventCallback OnImported { get; set; }

        private bool _open;
        private bool _busy;
        private bool _showLines;
        private string _password = string.Empty;
        private string _message = string.Empty;
        private string _info = string.Empty;
        private byte[]? _fileBytes;
        private List<string> _maskedLines = new();
        private HoldingImportPreview? _preview;
        private Dictionary<string, string> _names = new();

        private int ImportCount => _preview?.Rows.Count(r => r.Include && r.CanImport) ?? 0;

        private void ToggleOpen() => _open = !_open;

        private (double Fee, double Tax) AutoCost(HoldingImportRow r) =>
            r.Price is >= 0 ? HoldingPnl.DefaultCosts(r.StockId, r.Side, r.Shares, r.Price.Value, _feeFactor) : (0, 0);

        private async Task OnFileChosen(InputFileChangeEventArgs e)
        {
            _message = string.Empty; _info = string.Empty; _preview = null; _maskedLines = new(); _fileBytes = null;
            try
            {
                using var ms = new MemoryStream();
                await using var stream = e.File.OpenReadStream(MaxFileBytes);
                await stream.CopyToAsync(ms);
                _fileBytes = ms.ToArray();
            }
            catch (Exception ex) { _message = $"讀取檔案失敗: {ex.Message}"; }
        }

        private async Task ParseAsync()
        {
            if (_fileBytes == null) return;
            _busy = true; _message = string.Empty; _info = string.Empty; _preview = null; _showLines = false;
            try
            {
                TdccParseResult parsed;
                using (var ms = new MemoryStream(_fileBytes))
                    parsed = await Task.Run(() => TdccTransactionPdfParser.ParseFile(ms, _password));
                _maskedLines = parsed.MaskedLines;
                if (parsed.Rows.Count == 0)
                {
                    _message = "這份 PDF 裡沒有讀到任何交易列 (需要「日期 ＋ 證券代號 ＋ 摘要 ＋ 數量」在同一行)。可能是掃描圖片、不是交易明細，或版面與預期不同；請展開下方「讀到的文字」確認。";
                    _showLines = true;
                    return;
                }
                _feeFactor = await TradeRepository.GetFeeDiscountAsync();
                _preview = await Importer.BuildPreviewAsync(parsed.Rows);
                _names = await NameRepository.GetStockNamesOrEmptyAsync(_preview.Rows.Select(r => r.StockId).Distinct());
                foreach (var w in parsed.Warnings) _preview.Warnings.Add(w);
                _info = $"讀到 {parsed.Rows.Count} 列交易，可匯入 {_preview.Rows.Count(r => r.CanImport)} 筆。請確認價格後再按匯入。";
            }
            catch (InvalidDataException ex) { _message = ex.Message; }
            catch (Exception ex) { _message = $"解析失敗: {ex.Message}"; }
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
                _preview = null; _fileBytes = null; _maskedLines = new();
                await OnImported.InvokeAsync();
            }
            catch (Exception ex) { _message = $"匯入失敗: {ex.Message}"; }
            finally { _busy = false; }
        }
    }
}
