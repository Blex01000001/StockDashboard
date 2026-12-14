using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models.Entities;
using StockDashboard.Services.Llm;

namespace StockDashboard.Components.Shared
{
    public partial class LlmChatWidget
    {
        [Inject] private LlmChatState Chat { get; set; } = default!;
        [Inject] private IJSRuntime JS { get; set; } = default!;

        private ElementReference _win, _head, _msgs, _inputEl;
        private IJSObjectReference? _module;
        private DotNetObjectReference<LlmChatWidget>? _self;
        private string _input = string.Empty;
        private bool _showHistory;
        private IReadOnlyList<LlmConversationEntity>? _recent;
        private int _lastCount = -1;
        private string? _lastRetry;

        private string Title => Chat.Conversation == null
            ? "AI 分析聊天室"
            : $"{Chat.Conversation.StockId} {Chat.Conversation.StockName}｜{Chat.Conversation.RangeLabel}" + (Chat.Report?.PromptTokens is int p ? $"｜約 {p / 1000.0:0.#}k tokens" : "");
        private string Placeholder => Chat.HasConversation ? "追問，例如：12/5 為什麼爆量？ (Enter 送出，Shift+Enter 換行)" : "請先產生報告";

        protected override void OnInitialized() => Chat.Changed += OnChanged;

        private void OnChanged() => _ = InvokeAsync(() =>
        {
            // 追問失敗時把問題放回輸入框，讓使用者直接重送
            if (Chat.RetryText != null && Chat.RetryText != _lastRetry && string.IsNullOrWhiteSpace(_input)) _input = Chat.RetryText;
            _lastRetry = Chat.RetryText;
            StateHasChanged();
        });

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            try
            {
                if (firstRender)
                {
                    _module = await JS.InvokeAsync<IJSObjectReference>("import", AssetVersion.Module("./Components/Shared/LlmChatWidget.razor.js"));
                    _self = DotNetObjectReference.Create(this);
                    await _module.InvokeVoidAsync("init", _win, _head, _inputEl, _self);
                }
                // 有新內容時捲到底 (使用者往上看舊訊息時不拉回去，由 JS 判斷)
                int marker = Chat.Turns.Count * 1000 + Chat.StreamText.Length;
                if (_module != null && Chat.IsOpen && marker != _lastCount)
                {
                    bool newMessage = marker / 1000 != _lastCount / 1000;
                    _lastCount = marker;
                    await _module.InvokeVoidAsync("scrollToEnd", _msgs, newMessage);
                }
            }
            catch (JSDisconnectedException) { }
        }

        private void Open() { Chat.IsOpen = true; Chat.MarkRead(); _lastCount = -1; Chat.Notify(true); }
        private void Close() { Chat.IsOpen = false; Chat.Notify(true); }
        private void ToggleMax() { Chat.IsMaximized = !Chat.IsMaximized; }
        private void Dismiss() { Chat.StockMismatchDismissed = true; }
        private void NewChat() { Chat.NewConversation(); _input = string.Empty; _showHistory = false; }

        private async Task ToggleHistory()
        {
            _showHistory = !_showHistory;
            if (_showHistory) { _recent = null; _recent = await Chat.RecentAsync(); }
        }

        private async Task OpenConversationAsync(long id)
        {
            await Chat.OpenAsync(id);
            _showHistory = false; _lastCount = -1;
        }

        private async Task DeleteConversationAsync(long id)
        {
            await Chat.DeleteAsync(id);
            _recent = await Chat.RecentAsync();
        }

        private async Task SendAsync()
        {
            string q = _input;
            if (string.IsNullOrWhiteSpace(q) || !Chat.HasConversation || Chat.Streaming) return;
            _input = string.Empty;
            await Chat.AskAsync(q);
        }

        /// <summary>輸入框按 Enter (不含 Shift) 時由 JS 呼叫</summary>
        [JSInvokable]
        public async Task SendFromKeyboard()
        {
            await InvokeAsync(SendAsync);
        }

        public async ValueTask DisposeAsync()
        {
            Chat.Changed -= OnChanged;
            _self?.Dispose();
            try { if (_module != null) await _module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }
}
