using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface ILlmChatRepository
    {
        Task<long> CreateConversationAsync(LlmConversationEntity conversation);
        Task<LlmConversationEntity?> GetConversationAsync(long id);
        /// <summary>依快取鍵找最近一份「已有助理回覆」的對話 (報告快取用)；沒有回傳 null</summary>
        Task<LlmConversationEntity?> FindReportByCacheKeyAsync(string cacheKey);
        Task<IReadOnlyList<LlmConversationEntity>> GetRecentAsync(int count);
        Task<long> AddMessageAsync(LlmMessageEntity message);
        Task<IReadOnlyList<LlmMessageEntity>> GetMessagesAsync(long conversationId);
        Task DeleteConversationAsync(long id);
        /// <summary>使用者修改過的提示詞 (範本代號 → 內容)</summary>
        Task<IReadOnlyDictionary<string, string>> GetPromptOverridesAsync();
        Task SavePromptOverrideAsync(string templateKey, string body);
        /// <summary>刪除修改 = 恢復預設提示詞</summary>
        Task DeletePromptOverrideAsync(string templateKey);
    }
}
