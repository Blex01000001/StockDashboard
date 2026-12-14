using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>LlmConversation／LlmMessage (LLM 對話紀錄與報告快取) 的存取入口。</summary>
    public class LlmChatRepository : ILlmChatRepository
    {
        private readonly string _connectionString;

        public LlmChatRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        private const string ConversationColumns = "Id, StockId, StockName, Provider, Model, TemplateKey, RangeLabel, CacheKey, CreatedAt, UpdatedAt";

        private static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        public async Task<long> CreateConversationAsync(LlmConversationEntity c)
        {
            using var connection = new SqliteConnection(_connectionString);
            c.CreatedAt = c.UpdatedAt = Now;
            return c.Id = await connection.ExecuteScalarAsync<long>(@"
                INSERT INTO LlmConversation (StockId, StockName, Provider, Model, TemplateKey, RangeLabel, CacheKey, CreatedAt, UpdatedAt)
                VALUES (@StockId, @StockName, @Provider, @Model, @TemplateKey, @RangeLabel, @CacheKey, @CreatedAt, @UpdatedAt);
                SELECT last_insert_rowid();", c);
        }

        public async Task<LlmConversationEntity?> GetConversationAsync(long id)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QuerySingleOrDefaultAsync<LlmConversationEntity>(
                $"SELECT {ConversationColumns} FROM LlmConversation WHERE Id = @id", new { id });
        }

        public async Task<LlmConversationEntity?> FindReportByCacheKeyAsync(string cacheKey)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryFirstOrDefaultAsync<LlmConversationEntity>($@"
                SELECT {ConversationColumns} FROM LlmConversation c
                WHERE CacheKey = @cacheKey AND EXISTS (SELECT 1 FROM LlmMessage m WHERE m.ConversationId = c.Id AND m.Role = 'assistant')
                ORDER BY Id DESC LIMIT 1", new { cacheKey });
        }

        public async Task<IReadOnlyList<LlmConversationEntity>> GetRecentAsync(int count)
        {
            using var connection = new SqliteConnection(_connectionString);
            return (await connection.QueryAsync<LlmConversationEntity>(
                $"SELECT {ConversationColumns} FROM LlmConversation ORDER BY UpdatedAt DESC, Id DESC LIMIT @count", new { count })).ToList();
        }

        public async Task<long> AddMessageAsync(LlmMessageEntity m)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var tx = connection.BeginTransaction();
            m.CreatedAt = Now;
            m.Id = await connection.ExecuteScalarAsync<long>(@"
                INSERT INTO LlmMessage (ConversationId, Role, Content, Model, PromptTokens, OutputTokens, CreatedAt)
                VALUES (@ConversationId, @Role, @Content, @Model, @PromptTokens, @OutputTokens, @CreatedAt);
                SELECT last_insert_rowid();", m, tx);
            await connection.ExecuteAsync("UPDATE LlmConversation SET UpdatedAt = @CreatedAt WHERE Id = @ConversationId", m, tx);
            tx.Commit();
            return m.Id;
        }

        public async Task<IReadOnlyList<LlmMessageEntity>> GetMessagesAsync(long conversationId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return (await connection.QueryAsync<LlmMessageEntity>(@"
                SELECT Id, ConversationId, Role, Content, Model, PromptTokens, OutputTokens, CreatedAt
                FROM LlmMessage WHERE ConversationId = @conversationId ORDER BY Id", new { conversationId })).ToList();
        }

        public async Task DeleteConversationAsync(long id)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var tx = connection.BeginTransaction();
            await connection.ExecuteAsync("DELETE FROM LlmMessage WHERE ConversationId = @id", new { id }, tx);
            await connection.ExecuteAsync("DELETE FROM LlmConversation WHERE Id = @id", new { id }, tx);
            tx.Commit();
        }

        public async Task<IReadOnlyDictionary<string, string>> GetPromptOverridesAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            return (await connection.QueryAsync<(string TemplateKey, string Body)>("SELECT TemplateKey, Body FROM LlmPromptOverride"))
                .ToDictionary(r => r.TemplateKey, r => r.Body);
        }

        public async Task SavePromptOverrideAsync(string templateKey, string body)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(@"
                INSERT INTO LlmPromptOverride (TemplateKey, Body, UpdatedAt) VALUES (@templateKey, @body, @now)
                ON CONFLICT(TemplateKey) DO UPDATE SET Body = excluded.Body, UpdatedAt = excluded.UpdatedAt",
                new { templateKey, body, now = Now });
        }

        public async Task DeletePromptOverrideAsync(string templateKey)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync("DELETE FROM LlmPromptOverride WHERE TemplateKey = @templateKey", new { templateKey });
        }
    }
}
