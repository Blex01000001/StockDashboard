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
    }
}
