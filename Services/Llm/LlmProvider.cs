namespace StockDashboard.Services.Llm
{
    /// <summary>對話中的一則訊息；Role 只有 "user" 與 "assistant" (各家 API 的角色名稱由各 Provider 自己轉換)</summary>
    public record LlmChatMessage(string Role, string Content);

    public record LlmUsage(int PromptTokens, int OutputTokens);

    /// <summary>一次串流請求。SystemPrompt 是固定的角色與輸出格式規則，Messages 是完整對話 (含資料)</summary>
    public record LlmRequest(string Model, string SystemPrompt, IReadOnlyList<LlmChatMessage> Messages);

    /// <summary>串流的一個片段：Text 是新增的文字；Usage 只會在最後（或接近最後）的片段出現</summary>
    public record LlmChunk(string Text, LlmUsage? Usage = null);

    /// <summary>呼叫 LLM 失敗 (金鑰錯誤、額度用完、模型不存在…)；Message 已是給使用者看的繁體中文</summary>
    public class LlmException : Exception
    {
        public LlmException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// LLM 供應商。新增供應商 (OpenAI、Anthropic…) 時實作這個介面，並在 Program.cs 以 AddHttpClient&lt;ILlmProvider, XxxProvider&gt;() 註冊，
    /// 畫面的供應商下拉選單會自動列出；目前只實作 Google Gemini。
    /// </summary>
    public interface ILlmProvider
    {
        string Id { get; }
        string DisplayName { get; }
        /// <summary>是否已設定 API 金鑰 (只回報有沒有，金鑰本身不會離開後端)</summary>
        bool IsConfigured { get; }
        IReadOnlyList<string> Models { get; }
        string DefaultModel { get; }
        IAsyncEnumerable<LlmChunk> StreamAsync(LlmRequest request, CancellationToken cancellationToken);
    }

    /// <summary>所有已註冊的供應商；預設供應商取清單第一個</summary>
    public class LlmProviderRegistry
    {
        public IReadOnlyList<ILlmProvider> Providers { get; }

        public LlmProviderRegistry(IEnumerable<ILlmProvider> providers) => Providers = providers.ToList();

        public ILlmProvider Default => Providers[0];

        public ILlmProvider? Find(string? id) => Providers.FirstOrDefault(p => p.Id == id);
    }
}
