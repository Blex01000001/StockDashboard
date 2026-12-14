using System.Security.Cryptography;
using System.Text;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services.LlmExport;

namespace StockDashboard.Services.Llm
{
    /// <summary>產生報告所需的條件 (與「給 LLM 分析」面板的選項相同)</summary>
    public record LlmReportRequest(string StockId, int Days, string? StartDate, string? EndDate, string TemplateKey, string? TargetDate, string? PromptBody = null);

    /// <summary>畫面上的一則訊息 (資料庫 LlmMessage 的畫面版)</summary>
    public record ChatTurn(string Role, string Content, string? Model, int? PromptTokens, int? OutputTokens, string CreatedAt);

    /// <summary>
    /// LLM 報告與追問聊天室的畫面狀態 (Scoped：每個瀏覽器分頁一份，放在 Layout 的聊天視窗與個股頁的報告卡共用，切換頁面後保留)。
    /// 一段對話 = Turns[0] (資料＋提示詞，畫面不顯示) ＋ Turns[1] (報告) ＋ 之後的追問。
    /// LLM 本身沒有記憶，每次追問都把資料與歷史整包重送 (超過 HistoryRounds 輪的舊問答會被捨棄，見 LlmPrompts.TrimHistory)。
    /// </summary>
    public class LlmChatState
    {
        public const int DefaultMaxFollowUps = 10;
        public const int DefaultHistoryRounds = 4;

        private readonly ILlmExportService _export;
        private readonly ILlmChatRepository _repo;
        private readonly LlmProviderRegistry _providers;
        private readonly IStockNameRepository _names;
        private CancellationTokenSource? _cts;
        private DateTime _lastNotify = DateTime.MinValue;

        public LlmChatState(ILlmExportService export, ILlmChatRepository repo, LlmProviderRegistry providers, IStockNameRepository names, IConfiguration configuration)
        {
            _export = export; _repo = repo; _providers = providers; _names = names;
            MaxFollowUps = configuration.GetValue("Llm:MaxFollowUpRounds", DefaultMaxFollowUps);
            HistoryRounds = configuration.GetValue("Llm:HistoryRounds", DefaultHistoryRounds);
            ProviderId = providers.Default.Id;
            Model = providers.Default.DefaultModel;
        }

        public int MaxFollowUps { get; }
        public int HistoryRounds { get; }
        public IReadOnlyList<ILlmProvider> Providers => _providers.Providers;
        public ILlmProvider Provider => _providers.Find(ProviderId) ?? _providers.Default;

        public string ProviderId { get; private set; }
        public string Model { get; set; }

        public LlmConversationEntity? Conversation { get; private set; }
        public List<ChatTurn> Turns { get; private set; } = new();
        public bool Streaming { get; private set; }
        public string StreamText { get; private set; } = string.Empty;
        public string? Error { get; private set; }
        /// <summary>送出失敗的那個追問，聊天室輸入框會把它放回去讓使用者重送</summary>
        public string? RetryText { get; private set; }
        public bool FromCache { get; private set; }
        /// <summary>最近一次產生報告的條件 (「重新產生」用)</summary>
        public LlmReportRequest? LastRequest { get; private set; }

        // 聊天視窗狀態
        public bool IsOpen { get; set; }
        public bool IsMaximized { get; set; }
        public bool Unread { get; private set; }
        /// <summary>目前個股頁面正在看的股票 (視窗用來偵測「換股票了」)；StockMismatchDismissed = 使用者選了「繼續目前對話」</summary>
        public string? PageStockId { get; set; }
        public bool StockMismatchDismissed { get; set; }

        public event Action? Changed;

        public bool HasConversation => Conversation != null && Turns.Count >= 2;
        public ChatTurn? Report => Turns.Count >= 2 ? Turns[1] : null;
        /// <summary>追問已問了幾輪 (不含第一份報告)</summary>
        public int FollowUpCount => Math.Max(0, Turns.Count(t => t.Role == "user") - 1);
        public bool StockMismatch => Conversation != null && !StockMismatchDismissed && !string.IsNullOrEmpty(PageStockId)
            && !string.Equals(PageStockId, Conversation.StockId, StringComparison.OrdinalIgnoreCase);

        public void SetProvider(string id)
        {
            var p = _providers.Find(id);
            if (p == null || p.Id == ProviderId) return;
            ProviderId = p.Id; Model = p.DefaultModel;
            Notify(true);
        }

        public void Notify(bool force = false)
        {
            if (!force && (DateTime.UtcNow - _lastNotify).TotalMilliseconds < 120) return;   // 串流時限制重繪頻率
            _lastNotify = DateTime.UtcNow;
            Changed?.Invoke();
        }

        public void Stop() => _cts?.Cancel();

        public void NewConversation()
        {
            if (Streaming) return;
            Conversation = null; Turns = new(); Error = null; RetryText = null; FromCache = false; StockMismatchDismissed = false;
            Notify(true);
        }

        public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

        /// <summary>產生報告：相同的供應商、模型、範本與資料已有紀錄就直接讀取 (省額度)；force = 重新產生</summary>
        public async Task StartReportAsync(LlmReportRequest req, bool force = false)
        {
            if (Streaming) return;
            Error = null; RetryText = null; LastRequest = req;
            var provider = Provider;
            if (!provider.IsConfigured) { Error = $"尚未設定 {provider.DisplayName} API 金鑰：請在 appsettings.json 的 Llm:{provider.Id}:ApiKey 填入 (見 appsettings.Example.json)"; Notify(true); return; }
            try
            {
                var template = LlmPromptTemplates.All.FirstOrDefault(t => t.Key == req.TemplateKey) ?? LlmPromptTemplates.All[0];
                if (!string.IsNullOrWhiteSpace(req.PromptBody)) template = template with { Body = req.PromptBody };   // 使用者在面板改過的提示詞
                string stockId = req.StockId.Trim();
                var data = await _export.BuildAsync(stockId, req.Days, req.EndDate, req.StartDate);
                if (data == null) { Error = "查無價量資料，請先同步日線"; Notify(true); return; }
                string prompt = LlmPromptTemplates.Compose(template, data, req.TargetDate ?? "資料中漲跌幅最大的那一天");
                string cacheKey = Hash($"{provider.Id}|{Model}|{template.Key}|{prompt}");

                if (!force && await _repo.FindReportByCacheKeyAsync(cacheKey) is { } cached)
                {
                    await LoadAsync(cached);
                    FromCache = true; StockMismatchDismissed = false;
                    Notify(true);
                    return;
                }

                string? name = await _names.GetStockNameOrNullAsync(stockId);   // 名稱只是附加顯示
                string range = !string.IsNullOrEmpty(req.StartDate) ? $"{req.StartDate}~{req.EndDate ?? "最新"}" : $"近 {req.Days} 天" + (string.IsNullOrEmpty(req.EndDate) ? string.Empty : $"，到 {req.EndDate}");
                var conv = new LlmConversationEntity
                {
                    StockId = stockId, StockName = name, Provider = provider.Id, Model = Model, TemplateKey = template.Key,
                    RangeLabel = $"{range}｜{template.Label}", CacheKey = cacheKey,
                };
                Conversation = null; Turns = new(); FromCache = false; StockMismatchDismissed = false;
                var history = new List<LlmChatMessage> { new("user", prompt) };
                // 先在記憶體中進行；成功拿到回覆才寫入資料庫 (失敗就不留下沒有回覆的空對話)
                bool ok = await StreamAsync(history, conv, persistUserText: prompt, isReport: true);
                if (!ok) { Conversation = null; Turns = new(); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Error = "產生報告失敗：" + ex.Message;
            }
            Notify(true);
        }

        /// <summary>追問：把資料、報告與最近幾輪問答連同新問題一起送出</summary>
        public async Task AskAsync(string question)
        {
            question = question.Trim();
            if (Streaming || question.Length == 0 || Conversation == null) return;
            Error = null; RetryText = null;
            if (FollowUpCount >= MaxFollowUps) { Error = $"已達追問上限 ({MaxFollowUps} 輪)，請按「新對話」重新開始"; RetryText = question; Notify(true); return; }
            var provider = Provider;
            if (!provider.IsConfigured) { Error = $"尚未設定 {provider.DisplayName} API 金鑰"; RetryText = question; Notify(true); return; }

            var history = Turns.Select(t => new LlmChatMessage(t.Role, t.Content)).Append(new LlmChatMessage("user", question)).ToList();
            await StreamAsync(history, Conversation, persistUserText: question, isReport: false);
            Notify(true);
        }

        // 串流一次回覆。成功 (有收到文字) 才把使用者訊息與助理訊息存進資料庫與畫面；失敗回傳 false
        private async Task<bool> StreamAsync(List<LlmChatMessage> history, LlmConversationEntity conv, string persistUserText, bool isReport)
        {
            var provider = Provider;
            string model = Model;
            _cts = new CancellationTokenSource();
            Streaming = true; StreamText = string.Empty; Notify(true);
            // 新報告在串流中就先顯示 (第一則是隱藏的資料訊息)
            if (isReport) { Conversation = conv; Turns = new() { new ChatTurn("user", persistUserText, null, null, null, Now) }; }
            else Turns.Add(new ChatTurn("user", persistUserText, null, null, null, Now));

            var sb = new StringBuilder();
            LlmUsage? usage = null;
            bool stopped = false;
            try
            {
                var request = new LlmRequest(model, LlmPrompts.SystemPrompt, LlmPrompts.TrimHistory(history, HistoryRounds));
                await foreach (var chunk in provider.StreamAsync(request, _cts.Token))
                {
                    sb.Append(chunk.Text);
                    if (chunk.Usage != null) usage = chunk.Usage;
                    StreamText = sb.ToString();
                    Notify();
                }
            }
            catch (OperationCanceledException) { stopped = true; }
            catch (LlmException ex) { Error = ex.Message; }
            catch (Exception ex) { Error = "呼叫 LLM 失敗：" + ex.Message; }
            finally { Streaming = false; _cts.Dispose(); _cts = null; }

            string text = sb.ToString();
            if (text.Length == 0)
            {
                // 沒有任何回覆：把這次的使用者訊息從畫面移除，追問的文字放回輸入框
                Turns.RemoveAt(Turns.Count - 1);
                if (!isReport) RetryText = persistUserText;
                if (stopped) Error = "已停止";
                StreamText = string.Empty;
                return false;
            }
            if (stopped) text += "\n\n_（已停止產生）_";

            try
            {
                if (isReport) await _repo.CreateConversationAsync(conv);
                await _repo.AddMessageAsync(new LlmMessageEntity { ConversationId = conv.Id, Role = "user", Content = persistUserText });
                await _repo.AddMessageAsync(new LlmMessageEntity
                {
                    ConversationId = conv.Id, Role = "assistant", Content = text, Model = model,
                    PromptTokens = usage?.PromptTokens, OutputTokens = usage?.OutputTokens,
                });
            }
            catch (Exception ex) { Error = "回覆已產生，但存入資料庫失敗 (重新整理後不會保留)：" + ex.Message; }
            Turns.Add(new ChatTurn("assistant", text, model, usage?.PromptTokens, usage?.OutputTokens, Now));
            StreamText = string.Empty;
            if (!IsOpen && !isReport) Unread = true;
            return true;
        }

        /// <summary>切換到資料庫中的某一段對話</summary>
        public async Task OpenAsync(long id)
        {
            if (Streaming) return;
            var conv = await _repo.GetConversationAsync(id);
            if (conv == null) return;
            await LoadAsync(conv);
            FromCache = false; StockMismatchDismissed = false; Error = null; RetryText = null;
            Notify(true);
        }

        private async Task LoadAsync(LlmConversationEntity conv)
        {
            var msgs = await _repo.GetMessagesAsync(conv.Id);
            Conversation = conv;
            Turns = msgs.Select(m => new ChatTurn(m.Role, m.Content, m.Model, m.PromptTokens, m.OutputTokens, m.CreatedAt)).ToList();
        }

        public Task<IReadOnlyList<LlmConversationEntity>> RecentAsync() => _repo.GetRecentAsync(20);

        public async Task DeleteAsync(long id)
        {
            if (Streaming) return;
            await _repo.DeleteConversationAsync(id);
            if (Conversation?.Id == id) NewConversation();
        }

        public void MarkRead() { if (Unread) { Unread = false; Notify(true); } }

        private static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    }
}
