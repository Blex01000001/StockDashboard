namespace StockDashboard.Models.Entities
{
    /// <summary>一段 LLM 對話 (對應 SQLite LlmConversation 表)：第一則訊息是「資料＋提示詞」，第二則是分析報告，之後是追問。</summary>
    public class LlmConversationEntity
    {
        public long Id { get; set; }
        public string StockId { get; set; } = string.Empty;
        public string? StockName { get; set; }
        public string Provider { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string TemplateKey { get; set; } = string.Empty;
        public string RangeLabel { get; set; } = string.Empty;   // 例如「近 60 天，到 12/12」，顯示在視窗標題
        public string CacheKey { get; set; } = string.Empty;     // 供應商、模型、範本、範圍與資料內容的雜湊；相同就直接讀舊報告
        public string CreatedAt { get; set; } = string.Empty;    // yyyy-MM-dd HH:mm:ss (本機時間)
        public string UpdatedAt { get; set; } = string.Empty;
    }

    /// <summary>對話中的一則訊息 (對應 SQLite LlmMessage 表)。Role = user／assistant；Tokens 只有助理訊息有值</summary>
    public class LlmMessageEntity
    {
        public long Id { get; set; }
        public long ConversationId { get; set; }
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? Model { get; set; }
        public int? PromptTokens { get; set; }
        public int? OutputTokens { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
    }
}
