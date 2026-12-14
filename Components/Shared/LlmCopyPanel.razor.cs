using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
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

        private int Days { get; set; } = 60;
        private bool Custom { get; set; }
        private DateTime? StartDate { get; set; }
        private DateTime? EndDate { get; set; }
        private DateTime? TargetDate { get; set; }
        private string TemplateKey { get; set; } = LlmPromptTemplates.All[0].Key;
        private LlmPromptTemplate Template => LlmPromptTemplates.All.First(t => t.Key == TemplateKey);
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

        // 即時估算 token：實際組出文字再粗估 (資料在伺服器端，所以和按複製時的內容一致)；失敗就不顯示，不影響複製
        private async Task RefreshEstimateAsync()
        {
            _estimateStockId = StockId;
            var seq = ++_estimateSeq;
            if (string.IsNullOrWhiteSpace(StockId) || (Custom && StartDate == null || Custom && StartDate > EndDate && EndDate != null))
            { DataTokens = PromptTokens = null; return; }
            try
            {
                var data = await Export.BuildAsync(StockId.Trim(), Days, EndDate?.ToString("yyyy-MM-dd"), Custom ? StartDate?.ToString("yyyy-MM-dd") : null);
                if (seq != _estimateSeq) return;   // 已有更新的選項，丟掉舊結果
                if (data == null) { DataTokens = PromptTokens = null; return; }
                DataTokens = TokenEstimator.Estimate(data);
                PromptTokens = TokenEstimator.Estimate(LlmPromptTemplates.Compose(Template, data, TargetDate?.ToString("yyyy-MM-dd") ?? "資料中漲跌幅最大的那一天"));
            }
            catch (Exception)
            {
                if (seq == _estimateSeq) DataTokens = PromptTokens = null;
            }
        }

        protected override void OnInitialized() => Chat.Changed += OnChatChanged;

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
                EndDate?.ToString("yyyy-MM-dd"), TemplateKey, TargetDate?.ToString("yyyy-MM-dd")));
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
                var data = await Export.BuildAsync(StockId.Trim(), Days, EndDate?.ToString("yyyy-MM-dd"), Custom ? StartDate?.ToString("yyyy-MM-dd") : null);
                if (data == null) { Message = "查無價量資料，請先同步日線"; return; }
                var text = withPrompt ? LlmPromptTemplates.Compose(Template, data, TargetDate?.ToString("yyyy-MM-dd") ?? "資料中漲跌幅最大的那一天") : data;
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
