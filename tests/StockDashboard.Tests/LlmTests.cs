using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services.Llm;
using StockDashboard.Services.LlmExport;

namespace StockDashboard.Tests;

public class GeminiProviderTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;
        private readonly Func<HttpResponseMessage> _respond;
        public CaptureHandler(Func<HttpResponseMessage> respond) => _respond = respond;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            return _respond();
        }
    }

    private static IConfiguration Config(string apiKey = "KEY") => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Llm:Gemini:ApiKey"] = apiKey, ["Llm:Gemini:DefaultModel"] = "gemini-x", ["Llm:Gemini:Models:0"] = "gemini-y" })
        .Build();

    [Fact]
    public void 模型清單與預設模型來自設定_預設模型一定在清單內()
    {
        var p = new GeminiProvider(new HttpClient(), Config());
        Assert.Equal("gemini-x", p.DefaultModel);
        Assert.Contains("gemini-x", p.Models);
        Assert.Contains("gemini-y", p.Models);
        Assert.Equal(GeminiProvider.FallbackModels[0], new GeminiProvider(new HttpClient(), new ConfigurationBuilder().Build()).DefaultModel);
    }

    [Fact]
    public async Task 串流請求帶金鑰標頭_角色轉成model_並解析文字與用量()
    {
        string sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"你\"}]}}]}\r\n\r\n"
                   + "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"好\"},{\"text\":\"思考\",\"thought\":true}]}}],\"usageMetadata\":{\"promptTokenCount\":12,\"candidatesTokenCount\":3}}\r\n\r\n";
        var handler = new CaptureHandler(() => FakeHttpHandler.Response(sse, "text/event-stream"));
        var p = new GeminiProvider(new HttpClient(handler), Config());

        var chunks = new List<LlmChunk>();
        await foreach (var c in p.StreamAsync(new LlmRequest("gemini-x", "SYS", new[] { new LlmChatMessage("user", "Q"), new LlmChatMessage("assistant", "A"), new LlmChatMessage("user", "Q2") }), default))
            chunks.Add(c);

        Assert.Equal("你好", string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(new LlmUsage(12, 3), chunks.Last().Usage);
        Assert.Contains("/models/gemini-x:streamGenerateContent?alt=sse", handler.Request!.RequestUri!.ToString());
        Assert.Equal("KEY", handler.Request.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("KEY", handler.Request.RequestUri.ToString());   // 金鑰不放網址
        Assert.Contains("\"role\":\"model\"", handler.Body);
        Assert.Contains("\"systemInstruction\"", handler.Body);
    }

    [Fact]
    public async Task 沒有設定金鑰_丟出看得懂的錯誤且不送請求()
    {
        var handler = new CaptureHandler(() => FakeHttpHandler.Response("{}"));
        var p = new GeminiProvider(new HttpClient(handler), Config(""));
        Assert.False(p.IsConfigured);
        var ex = await Assert.ThrowsAsync<LlmException>(async () => { await foreach (var _ in p.StreamAsync(new LlmRequest("m", "s", new[] { new LlmChatMessage("user", "q") }), default)) { } });
        Assert.Contains("API 金鑰", ex.Message);
        Assert.Null(handler.Request);
    }

    [Fact]
    public async Task 額度用完429_轉成中文訊息()
    {
        var handler = new CaptureHandler(() => FakeHttpHandler.Response("{\"error\":{\"message\":\"Quota exceeded\"}}", status: HttpStatusCode.TooManyRequests));
        var p = new GeminiProvider(new HttpClient(handler), Config());
        var ex = await Assert.ThrowsAsync<LlmException>(async () => { await foreach (var _ in p.StreamAsync(new LlmRequest("m", "s", new[] { new LlmChatMessage("user", "q") }), default)) { } });
        Assert.Contains("額度", ex.Message);
        Assert.Contains("Quota exceeded", ex.Message);
    }

    [Fact]
    public void 內容被安全機制擋掉_丟出例外()
    {
        Assert.Throws<LlmException>(() => GeminiProvider.ParseEvent("{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}"));
        Assert.Null(GeminiProvider.ParseEvent("{\"candidates\":[{\"finishReason\":\"STOP\"}]}"));
    }
}

public class LlmPromptsTests
{
    [Fact]
    public void 解析開頭的JSON摘要區塊並移除出正文()
    {
        string content = "```json\n{\"bias\":\"偏多\",\"confidence\":72,\"support\":[100.5, 98],\"resistance\":[\"110\"],\"summary\":\"多頭排列\"}\n```\n## 📌 結論摘要\n內容";
        var (s, body) = LlmPrompts.SplitSummary(content);
        Assert.NotNull(s);
        Assert.Equal("偏多", s!.Bias);
        Assert.Equal("bull", s.BiasClass);
        Assert.Equal(72, s.Confidence);
        Assert.Equal(new[] { "100.5", "98" }, s.Support);
        Assert.Equal(new[] { "110" }, s.Resistance);
        Assert.StartsWith("## 📌 結論摘要", body);
    }

    [Theory]
    [InlineData("```")]
    [InlineData("```json")]
    [InlineData("```json\n{\"bias\":\"偏")]
    public void 串流中JSON區塊還沒結束_正文先留空不顯示半截JSON(string partial)
    {
        var (s, body) = LlmPrompts.SplitSummary(partial);
        Assert.Null(s);
        Assert.Equal(string.Empty, body);
    }

    [Fact]
    public void 沒有JSON區塊或格式不對_原文照顯示()
    {
        Assert.Equal((null, "直接回答"), LlmPrompts.SplitSummary("直接回答"));
        var (s, body) = LlmPrompts.SplitSummary("```python\nprint(1)\n```");
        Assert.Null(s);
        Assert.Contains("print(1)", body);
        Assert.Null(LlmPrompts.SplitSummary("```json\nnot json\n```\n正文").Summary);
    }

    [Fact]
    public void 偏空是綠色_信心度限制在0到100()
    {
        var s = LlmPrompts.ParseSummary("{\"bias\":\"bearish\",\"confidence\":\"150%\"}")!;
        Assert.Equal("偏空", s.Bias);
        Assert.Equal("bear", s.BiasClass);
        Assert.Equal(100, s.Confidence);
        Assert.Equal("中性", LlmPrompts.ParseSummary("{\"bias\":\"?\"}")!.Bias);
    }

    [Fact]
    public void 正文依二級標題切成區塊_辨識摘要與價位_程式碼區塊內的標題不算()
    {
        string body = "前言\n## 📌 結論摘要\n多頭\n## 📈 趨勢與量價\n- a\n```\n## 不是標題\n```\n## 🎯 關鍵價位\n|a|b|";
        var (pre, sections) = LlmPrompts.SplitSections(body)!.Value;
        Assert.Equal("前言", pre);
        Assert.Equal(3, sections.Count);
        Assert.True(sections[0].IsSummary);
        Assert.False(sections[1].IsSummary || sections[1].IsPrices);
        Assert.Contains("## 不是標題", sections[1].Markdown);
        Assert.True(sections[2].IsPrices);
    }

    [Fact]
    public void 標題尾巴的斜線去掉_模型把標題清單貼成一行的空區塊丟掉()
    {
        string body = "## 📌 結論摘要／## 📈 趨勢與量價／## 🎯 關鍵價位\n\n## 📌 結論摘要／\n內容\n## 📈 趨勢與量價/\n- a";
        var (_, sections) = LlmPrompts.SplitSections(body)!.Value;
        Assert.Equal(new[] { "📌 結論摘要", "📈 趨勢與量價" }, sections.Select(s => s.Title).ToArray());
    }

    [Fact]
    public void 系統提示詞_標題各自一行_風險標題用有顏色的符號()
    {
        Assert.Contains("## 📌 結論摘要\n", LlmPrompts.SystemPrompt);
        Assert.Contains("## 🚨 風險與觀察重點", LlmPrompts.SystemPrompt);
        Assert.DoesNotContain("／## ", LlmPrompts.SystemPrompt);
        Assert.DoesNotContain("⚠", LlmPrompts.SystemPrompt);
    }

    [Fact]
    public void 少於兩段_不套用區塊版面()
    {
        Assert.Null(LlmPrompts.SplitSections("直接回答，沒有標題"));
        Assert.Null(LlmPrompts.SplitSections("## 只有一段\n內容"));
    }

    [Fact]
    public void 系統提示詞_結論摘要不限行數_且要求價位依據()
    {
        Assert.DoesNotContain("3 行內", LlmPrompts.SystemPrompt);
        Assert.Contains("依據", LlmPrompts.SystemPrompt);
        Assert.Contains("推論待驗證", LlmPrompts.SystemPrompt);
    }

    private static List<LlmChatMessage> Conv(int followUps)
    {
        var l = new List<LlmChatMessage> { new("user", "DATA"), new("assistant", "REPORT") };
        for (int i = 1; i <= followUps; i++) { l.Add(new("user", "Q" + i)); if (i < followUps) l.Add(new("assistant", "A" + i)); }
        return l;   // 最後一則是剛送出、還沒回答的問題
    }

    [Fact]
    public void 歷史修剪_保留資料與報告_只留最近幾輪_角色交錯()
    {
        var trimmed = LlmPrompts.TrimHistory(Conv(8), 2);
        Assert.Equal("DATA", trimmed[0].Content);
        Assert.Equal("REPORT", trimmed[1].Content);
        Assert.Equal(new[] { "Q6", "A6", "Q7", "A7", "Q8" }, trimmed.Skip(2).Select(m => m.Content).ToArray());
        for (int i = 0; i < trimmed.Count; i++) Assert.Equal(i % 2 == 0 ? "user" : "assistant", trimmed[i].Role);
    }

    [Fact]
    public void 歷史不長就原樣送出()
    {
        var c = Conv(2);
        Assert.Equal(c.Count, LlmPrompts.TrimHistory(c, 4).Count);
        Assert.Single(LlmPrompts.TrimHistory(new List<LlmChatMessage> { new("user", "x") }, 4));
    }
}

public class MarkdownRendererTests
{
    [Fact]
    public void 一般Markdown轉成標題_表格_粗體()
    {
        string html = MarkdownRenderer.ToSafeHtml("## 標題\n\n**粗** 字\n\n|a|b|\n|-|-|\n|1|2|");
        Assert.Contains("<h2", html);
        Assert.Contains("<strong>粗</strong>", html);
        Assert.Contains("<table", html);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
    public void 原始HTML一律跳脫(string md)
    {
        string html = MarkdownRenderer.ToSafeHtml(md);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<a href=\"javascript", html);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JaVaScRiPt:alert(1))")]
    [InlineData("[x](data:text/html;base64,AAAA)")]
    [InlineData("[x](vbscript:msgbox)")]
    public void 危險連結改成井字號(string md)
    {
        string html = MarkdownRenderer.ToSafeHtml(md);
        Assert.Contains("href=\"#\"", html);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:", html);
    }

    [Fact]
    public void 外部連結在新分頁開啟且不帶referrer_圖片不載入()
    {
        string html = MarkdownRenderer.ToSafeHtml("[官網](https://example.com) ![追蹤](https://evil.example/x.png)");
        Assert.Contains("href=\"https://example.com\"", html);
        Assert.Contains("rel=\"noopener noreferrer\"", html);
        Assert.Contains("target=\"_blank\"", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("evil.example", html);
    }

    [Fact]
    public void 空字串回傳空字串()
    {
        Assert.Equal(string.Empty, MarkdownRenderer.ToSafeHtml("  "));
    }
}

public class LlmChatRepositoryTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private async Task<LlmChatRepository> InitAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        return new LlmChatRepository(_db.Configuration);
    }

    private static LlmConversationEntity Conv(string key = "k1") => new() { StockId = "2330", StockName = "台積電", Provider = "gemini", Model = "m", TemplateKey = "overall", RangeLabel = "近 60 天", CacheKey = key };

    [Fact]
    public async Task 建立對話_加入訊息_依序讀回()
    {
        var repo = await InitAsync();
        var c = Conv();
        long id = await repo.CreateConversationAsync(c);
        await repo.AddMessageAsync(new LlmMessageEntity { ConversationId = id, Role = "user", Content = "資料" });
        await repo.AddMessageAsync(new LlmMessageEntity { ConversationId = id, Role = "assistant", Content = "報告", Model = "m", PromptTokens = 10, OutputTokens = 5 });

        var msgs = await repo.GetMessagesAsync(id);
        Assert.Equal(new[] { "user", "assistant" }, msgs.Select(m => m.Role));
        Assert.Equal(10, msgs[1].PromptTokens);
        Assert.Equal("台積電", (await repo.GetConversationAsync(id))!.StockName);
    }

    [Fact]
    public async Task 快取只找已有助理回覆的對話_取最新一筆()
    {
        var repo = await InitAsync();
        long empty = await repo.CreateConversationAsync(Conv());
        await repo.AddMessageAsync(new LlmMessageEntity { ConversationId = empty, Role = "user", Content = "q" });
        Assert.Null(await repo.FindReportByCacheKeyAsync("k1"));

        long a = await repo.CreateConversationAsync(Conv());
        await repo.AddMessageAsync(new LlmMessageEntity { ConversationId = a, Role = "assistant", Content = "r" });
        long b = await repo.CreateConversationAsync(Conv());
        await repo.AddMessageAsync(new LlmMessageEntity { ConversationId = b, Role = "assistant", Content = "r2" });
        Assert.Equal(b, (await repo.FindReportByCacheKeyAsync("k1"))!.Id);
        Assert.Null(await repo.FindReportByCacheKeyAsync("other"));
    }

    [Fact]
    public async Task 最近對話依更新時間排序_刪除連同訊息一起刪()
    {
        var repo = await InitAsync();
        long a = await repo.CreateConversationAsync(Conv("a"));
        long b = await repo.CreateConversationAsync(Conv("b"));
        _db.Execute($"UPDATE LlmConversation SET UpdatedAt = '2000-01-01 00:00:00' WHERE Id = {b}");
        await repo.AddMessageAsync(new LlmMessageEntity { ConversationId = a, Role = "user", Content = "x" });
        Assert.Equal(new[] { a, b }, (await repo.GetRecentAsync(10)).Select(c => c.Id));

        await repo.DeleteConversationAsync(a);
        Assert.Empty(await repo.GetMessagesAsync(a));
        Assert.Null(await repo.GetConversationAsync(a));
        Assert.Single(await repo.GetRecentAsync(10));
    }
}

public class LlmPromptOverrideTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task 提示詞修改依範本儲存_覆蓋_刪除就恢復預設()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new LlmChatRepository(_db.Configuration);
        Assert.Empty(await repo.GetPromptOverridesAsync());

        await repo.SavePromptOverrideAsync("overall", "第一版");
        await repo.SavePromptOverrideAsync("overall", "第二版");
        await repo.SavePromptOverrideAsync("chip", "籌碼");
        var all = await repo.GetPromptOverridesAsync();
        Assert.Equal("第二版", all["overall"]);
        Assert.Equal(2, all.Count);

        await repo.DeletePromptOverrideAsync("overall");
        Assert.False((await repo.GetPromptOverridesAsync()).ContainsKey("overall"));
    }
}

public class LlmChatStateTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private sealed class FakeExport : ILlmExportService
    {
        public string? Data = "DATA-ROWS";
        public Task<string?> BuildAsync(string stockId, int days, string? endDate, string? startDate = null) => Task.FromResult(Data);
    }

    private sealed class FakeProvider : ILlmProvider
    {
        public List<LlmRequest> Requests { get; } = new();
        public Func<int, string[]> Reply = n => new[] { "```json\n{\"bias\":\"偏多\",\"confidence\":60}\n```\n", "報告" + n };
        public bool Fail;
        public string Id => "fake";
        public string DisplayName => "Fake";
        public bool IsConfigured { get; set; } = true;
        public IReadOnlyList<string> Models => new[] { "fm" };
        public string DefaultModel => "fm";
        public async IAsyncEnumerable<LlmChunk> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            if (Fail) throw new LlmException("額度用完");
            var parts = Reply(Requests.Count);
            for (int i = 0; i < parts.Length; i++)
            {
                await Task.Yield();
                yield return new LlmChunk(parts[i], i == parts.Length - 1 ? new LlmUsage(100, 20) : null);
            }
        }
    }

    private async Task<(LlmChatState State, FakeProvider Provider, FakeExport Export)> MakeAsync(int maxFollowUps = 10)
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var provider = new FakeProvider();
        var export = new FakeExport();
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Llm:MaxFollowUpRounds"] = maxFollowUps.ToString() }).Build();
        var state = new LlmChatState(export, new LlmChatRepository(_db.Configuration), new LlmProviderRegistry(new[] { provider }), new StockNameRepository(_db.Configuration), cfg);
        return (state, provider, export);
    }

    private static LlmReportRequest Req(string template = "overall") => new("2330", 60, null, null, template, null);

    [Fact]
    public async Task 產生報告_串流完成後存檔_含token用量()
    {
        var (s, p, _) = await MakeAsync();
        await s.StartReportAsync(Req());
        Assert.False(s.Streaming);
        Assert.Null(s.Error);
        Assert.Equal(2, s.Turns.Count);
        Assert.Contains("報告1", s.Report!.Content);
        Assert.Equal(100, s.Report.PromptTokens);
        Assert.Contains("DATA-ROWS", p.Requests[0].Messages[0].Content);   // 第一則 = 資料＋提示詞
        Assert.Equal(LlmPrompts.SystemPrompt, p.Requests[0].SystemPrompt);
        Assert.NotNull(s.Conversation);
        Assert.Equal(2, (await new LlmChatRepository(_db.Configuration).GetMessagesAsync(s.Conversation!.Id)).Count);
    }

    [Fact]
    public async Task 使用者改過提示詞_送出的是改過的內容_也不會命中舊快取()
    {
        var (s, p, _) = await MakeAsync();
        await s.StartReportAsync(Req());
        await s.StartReportAsync(Req() with { PromptBody = "只看籌碼，用一句話回答 {DATE}" });
        Assert.Equal(2, p.Requests.Count);
        Assert.Contains("只看籌碼，用一句話回答", p.Requests[1].Messages[0].Content);
        Assert.Contains("DATA-ROWS", p.Requests[1].Messages[0].Content);
    }

    [Fact]
    public async Task 相同條件再按一次_讀快取不再呼叫模型_重新產生才會呼叫()
    {
        var (s, p, _) = await MakeAsync();
        await s.StartReportAsync(Req());
        s.NewConversation();
        await s.StartReportAsync(Req());
        Assert.Single(p.Requests);
        Assert.True(s.FromCache);
        Assert.Contains("報告1", s.Report!.Content);

        await s.StartReportAsync(Req(), force: true);
        Assert.Equal(2, p.Requests.Count);
        Assert.False(s.FromCache);
    }

    [Fact]
    public async Task 資料變了或換模板_不會命中快取()
    {
        var (s, p, e) = await MakeAsync();
        await s.StartReportAsync(Req());
        e.Data = "NEW-DATA";
        await s.StartReportAsync(Req());
        await s.StartReportAsync(Req("chip"));
        Assert.Equal(3, p.Requests.Count);
    }

    [Fact]
    public async Task 追問帶著資料與歷史一起送出_超過上限會擋下()
    {
        var (s, p, _) = await MakeAsync(maxFollowUps: 2);
        await s.StartReportAsync(Req());
        await s.AskAsync("12/5 為什麼爆量？");
        var sent = p.Requests[1].Messages;
        Assert.Equal(new[] { "user", "assistant", "user" }, sent.Select(m => m.Role));
        Assert.Contains("DATA-ROWS", sent[0].Content);
        Assert.Equal("12/5 為什麼爆量？", sent[2].Content);
        Assert.Equal(4, s.Turns.Count);
        Assert.Equal(1, s.FollowUpCount);

        await s.AskAsync("再問");
        Assert.Equal(2, s.FollowUpCount);
        await s.AskAsync("超過了");
        Assert.Contains("上限", s.Error);
        Assert.Equal("超過了", s.RetryText);
        Assert.Equal(3, p.Requests.Count);
    }

    [Fact]
    public async Task 追問失敗_使用者訊息不留在對話中_問題放回重試文字()
    {
        var (s, p, _) = await MakeAsync();
        await s.StartReportAsync(Req());
        p.Fail = true;
        await s.AskAsync("問題");
        Assert.Equal("額度用完", s.Error);
        Assert.Equal("問題", s.RetryText);
        Assert.Equal(2, s.Turns.Count);   // 沒有殘留沒回答的 user 訊息 (角色才不會連續兩個 user)
        p.Fail = false;
        await s.AskAsync("問題");
        Assert.Equal(new[] { "user", "assistant", "user" }, p.Requests.Last().Messages.Select(m => m.Role));
    }

    [Fact]
    public async Task 報告失敗_不留下空對話()
    {
        var (s, p, _) = await MakeAsync();
        p.Fail = true;
        await s.StartReportAsync(Req());
        Assert.Equal("額度用完", s.Error);
        Assert.False(s.HasConversation);
        Assert.Empty(await new LlmChatRepository(_db.Configuration).GetRecentAsync(10));
    }

    [Fact]
    public async Task 沒設金鑰_或查無價量資料_直接回報而不呼叫模型()
    {
        var (s, p, e) = await MakeAsync();
        p.IsConfigured = false;
        await s.StartReportAsync(Req());
        Assert.Contains("API 金鑰", s.Error);
        p.IsConfigured = true;
        e.Data = null;
        await s.StartReportAsync(Req());
        Assert.Contains("查無價量資料", s.Error);
        Assert.Empty(p.Requests);
    }

    [Fact]
    public async Task 換股票偵測_與歷史對話還原()
    {
        var (s, _, _) = await MakeAsync();
        await s.StartReportAsync(Req());
        s.PageStockId = "2330";
        Assert.False(s.StockMismatch);
        s.PageStockId = "2317";
        Assert.True(s.StockMismatch);
        s.StockMismatchDismissed = true;
        Assert.False(s.StockMismatch);

        long id = s.Conversation!.Id;
        s.NewConversation();
        Assert.False(s.HasConversation);
        await s.OpenAsync(id);
        Assert.True(s.HasConversation);
        Assert.Equal(2, s.Turns.Count);
        Assert.Single(await s.RecentAsync());
    }

    [Fact]
    public async Task 視窗收折時追問完成_顯示未讀()
    {
        var (s, _, _) = await MakeAsync();
        await s.StartReportAsync(Req());
        s.IsOpen = false;
        await s.AskAsync("追問");
        Assert.True(s.Unread);
        s.MarkRead();
        Assert.False(s.Unread);
    }
}
