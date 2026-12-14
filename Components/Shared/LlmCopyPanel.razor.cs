using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services.Llm;
using StockDashboard.Services.LlmExport;

namespace StockDashboard.Components.Shared
{
    public partial class LlmCopyPanel
    {
        [Parameter] public string StockId { get; set; } = string.Empty;
        [Inject] private ILlmExportService Export { get; set; } = default!;
        [Inject] private IJSRuntime JS { get; set; } = default!;
        [Inject] private LlmChatState Chat { get; set; } = default!;
        [Inject] private ILlmChatRepository ChatRepo { get; set; } = default!;

        private int Days { get; set; } = 60;
        private bool Custom { get; set; }
        private DateTime? StartDate { get; set; }
        private DateTime? EndDate { get; set; }
        private DateTime? TargetDate { get; set; }
        private string TemplateKey { get; set; } = LlmPromptTemplates.All[0].Key;
        private LlmPromptTemplate Default => LlmPromptTemplates.All.First(t => t.Key == TemplateKey);
        // 使用者改過的提示詞 (依範本)；沒改過的範本用預設內容
        private readonly Dictionary<string, string> _overrides = new();
        private string? _draft;           // 輸入中、還沒存的文字
        private string PromptText => _draft ?? Template.Body;
        private LlmPromptTemplate Template => _overrides.TryGetValue(TemplateKey, out var body) ? Default with { Body = body } : Default;
        private bool IsEdited => _overrides.ContainsKey(TemplateKey);
        private bool PromptOpen { get; set; }
        private string PromptStatus => _draft != null ? "編輯中…" : IsEdited ? "已儲存" : string.Empty;
        private bool Estimating { get; set; }
        private bool Busy { get; set; }
        private string? Message { get; set; }
        private string? Fallback { get; set; }

        private int? DataTokens { get; set; }
        private int? PromptTokens { get; set; }
        private int _estimateSeq;
        private string? _estimateStockId;

        protected override async Task OnParametersSetAsync()
        {
            // 代號改變時重算；其他選項由 @bind:after 觸發
            if (_estimateStockId != StockId) await RefreshEstimateAsync();
        }

        // 同一組條件在 2 分鐘內重複使用上次組好的資料 (來回切換選項、再按複製都不用重讀資料庫)
        private (string Key, DateTime At, string Data)? _dataCache;

        private async Task<string?> GetDataAsync()
        {
            string? start = Custom ? StartDate?.ToString("yyyy-MM-dd") : null;
            string? end = EndDate?.ToString("yyyy-MM-dd");
            string key = $"{StockId.Trim()}|{Days}|{start}|{end}";
            if (_dataCache is { } c && c.Key == key && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(2)) return c.Data;
            // SQLite 的「非同步」查詢其實是同步完成的：直接 await 會卡住整條連線，畫面要等資料讀完才更新 (曾經切換範圍要等 4 秒)，所以丟到背景執行緒
            var data = await Task.Run(() => Export.BuildAsync(StockId.Trim(), Days, end, start));
            if (data != null) _dataCache = (key, DateTime.UtcNow, data);
            return data;
        }

        private string ComposeText(string data) => LlmPromptTemplates.Compose(Template, data, TargetDate?.ToString("yyyy-MM-dd") ?? "資料中漲跌幅最大的那一天");

        // 即時估算 token：實際組出文字再粗估 (資料在伺服器端，所以和按複製時的內容一致)；失敗就不顯示，不影響複製
        private async Task RefreshEstimateAsync()
        {
            _estimateStockId = StockId;
            var seq = ++_estimateSeq;
            if (string.IsNullOrWhiteSpace(StockId) || (Custom && StartDate == null || Custom && StartDate > EndDate && EndDate != null))
            { DataTokens = PromptTokens = null; Estimating = false; return; }
            Estimating = true;
            await Task.Yield();   // 先讓畫面把剛點的選項更新出來
            try
            {
                var data = await GetDataAsync();
                if (seq != _estimateSeq) return;   // 已有更新的選項，丟掉舊結果
                if (data == null) { DataTokens = PromptTokens = null; return; }
                DataTokens = TokenEstimator.Estimate(data);
                PromptTokens = TokenEstimator.Estimate(ComposeText(data));
            }
            catch (Exception)
            {
                if (seq == _estimateSeq) DataTokens = PromptTokens = null;
            }
            finally { if (seq == _estimateSeq) Estimating = false; }
        }

        private async Task OnTemplateChangedAsync()
        {
            _draft = null;
            await RefreshEstimateAsync();
        }

        private void OnPromptInput(ChangeEventArgs e) => _draft = e.Value?.ToString() ?? string.Empty;

        // 離開輸入框時存檔 (和預設相同或清空 = 恢復預設)
        private async Task SavePromptAsync(ChangeEventArgs e)
        {
            string text = (e.Value?.ToString() ?? string.Empty).Trim();
            _draft = null;
            if (text.Length == 0 || text == Default.Body) { _overrides.Remove(TemplateKey); await ChatRepo.DeletePromptOverrideAsync(TemplateKey); }
            else { _overrides[TemplateKey] = text; await ChatRepo.SavePromptOverrideAsync(TemplateKey, text); }
            await RefreshEstimateAsync();
        }

        private async Task ResetPromptAsync()
        {
            _draft = null;
            _overrides.Remove(TemplateKey);
            await ChatRepo.DeletePromptOverrideAsync(TemplateKey);
            await RefreshEstimateAsync();
        }

        protected override async Task OnInitializedAsync()
        {
            Chat.Changed += OnChatChanged;
            try { foreach (var (k, v) in await ChatRepo.GetPromptOverridesAsync()) _overrides[k] = v; }
            catch (Exception) { /* 讀不到修改過的提示詞就用預設，不影響其他功能 */ }
        }

        // 告訴聊天視窗現在看的是哪一檔 (換股票時它會問要開新對話還是繼續)；離開此頁就清掉
        protected override void OnParametersSet()
        {
            string id = StockId?.Trim() ?? string.Empty;
            if (id.Length > 0 && !string.Equals(Chat.PageStockId, id, StringComparison.OrdinalIgnoreCase)) { Chat.PageStockId = id; Chat.Notify(true); }
        }

        private void OnChatChanged() => _ = InvokeAsync(StateHasChanged);

        public void Dispose()
        {
            Chat.Changed -= OnChatChanged;
            Chat.PageStockId = null;
            Chat.Notify(true);
        }

        private async Task SetCustomAsync(bool custom)
        {
            if (Custom == custom) return;
            Custom = custom;
            await RefreshEstimateAsync();
        }

        private async Task AnalyzeAsync()
        {
            if (string.IsNullOrWhiteSpace(StockId)) { Message = "請先輸入股票代號"; return; }
            if (Custom)
            {
                if (StartDate == null) { Message = "請輸入起日"; return; }
                if (EndDate != null && StartDate > EndDate) { Message = "起日不能晚於迄日"; return; }
            }
            Message = null;
            await Chat.StartReportAsync(new LlmReportRequest(StockId.Trim(), Days, Custom ? StartDate?.ToString("yyyy-MM-dd") : null,
                EndDate?.ToString("yyyy-MM-dd"), TemplateKey, TargetDate?.ToString("yyyy-MM-dd"), IsEdited ? Template.Body : null));
        }

        private async Task CopyAsync(bool withPrompt)
        {
            if (string.IsNullOrWhiteSpace(StockId)) { Message = "請先輸入股票代號"; return; }
            if (Custom)
            {
                if (StartDate == null) { Message = "請輸入起日"; return; }
                if (EndDate != null && StartDate > EndDate) { Message = "起日不能晚於迄日"; return; }
            }
            Busy = true; Message = null; Fallback = null;
            try
            {
                var data = await GetDataAsync();
                if (data == null) { Message = "查無價量資料，請先同步日線"; return; }
                var text = withPrompt ? ComposeText(data) : data;
                try
                {
                    await JS.InvokeVoidAsync("navigator.clipboard.writeText", text);
                    Message = $"已複製 (約 {TokenEstimator.Estimate(text):N0} tokens)" + (Custom && data.Split('\n')[0].Contains("共" + LlmDataBuilder.MaxCustomRows + "個") ? $"；區間超過 {LlmDataBuilder.MaxCustomRows} 個交易日，只保留最近的" : "");
                }
                catch (Exception)
                {
                    Fallback = text;
                    Message = "瀏覽器不允許自動複製，請從下方文字框全選複製";
                }
            }
            catch (Exception ex)
            {
                Message = "產生資料失敗：" + ex.Message;
            }
            finally { Busy = false; }
        }
    }
}
