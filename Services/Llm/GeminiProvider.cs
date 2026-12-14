using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace StockDashboard.Services.Llm
{
    /// <summary>
    /// Google Gemini (generativelanguage.googleapis.com) 的串流呼叫。
    /// 設定 (appsettings.json 或使用者機密／環境變數 Llm__Gemini__ApiKey)：Llm:Gemini:ApiKey、Models (下拉選單的模型清單)、DefaultModel、BaseUrl。
    /// API 金鑰只在這裡放進請求標頭，不會傳到瀏覽器。
    /// </summary>
    public class GeminiProvider : ILlmProvider
    {
        public const string ProviderId = "gemini";
        // 模型代號依 Google 官方模型頁 (2026-11)：Flash-Lite 最輕量、最適合免費額度；實際免費額度請看 Google AI Studio，可在設定改清單
        public static readonly string[] FallbackModels = { "gemini-3.5-flash-lite", "gemini-3.8-flash", "gemini-3.6-flash" };

        private readonly HttpClient _http;
        private readonly string _apiKey;
        private readonly string _baseUrl;

        public GeminiProvider(HttpClient http, IConfiguration configuration)
        {
            _http = http;
            var section = configuration.GetSection("Llm:Gemini");
            _apiKey = section["ApiKey"]?.Trim() ?? string.Empty;
            _baseUrl = (section["BaseUrl"] ?? "https://generativelanguage.googleapis.com/v1beta").TrimEnd('/');
            var models = section.GetSection("Models").GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
            Models = models.Count > 0 ? models : FallbackModels;
            string? def = section["DefaultModel"]?.Trim();
            DefaultModel = !string.IsNullOrEmpty(def) ? def : Models[0];
            if (!Models.Contains(DefaultModel)) Models = Models.Prepend(DefaultModel).ToList();
        }

        public string Id => ProviderId;
        public string DisplayName => "Google Gemini";
        public bool IsConfigured => _apiKey.Length > 0;
        public IReadOnlyList<string> Models { get; }
        public string DefaultModel { get; }

        public async IAsyncEnumerable<LlmChunk> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (!IsConfigured) throw new LlmException("尚未設定 Gemini API 金鑰：請在 appsettings.json 的 Llm:Gemini:ApiKey 填入 (見 appsettings.Example.json)");

            var body = new
            {
                systemInstruction = new { parts = new[] { new { text = request.SystemPrompt } } },
                contents = request.Messages.Select(m => new { role = m.Role == "assistant" ? "model" : "user", parts = new[] { new { text = m.Content } } }),
                generationConfig = new { temperature = 0.4 },
            };
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/models/{Uri.EscapeDataString(request.Model)}:streamGenerateContent?alt=sse")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            message.Headers.Add("x-goog-api-key", _apiKey);

            HttpResponseMessage response;
            try { response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
            catch (HttpRequestException ex) { throw new LlmException("無法連線到 Gemini：" + ex.Message, ex); }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    throw new LlmException(DescribeError(response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken)));

                using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? line;
                while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    var chunk = ParseEvent(line[5..].Trim());
                    if (chunk != null) yield return chunk;
                }
            }
        }

        /// <summary>解析一筆 SSE 事件 (data: 後面的 JSON)；沒有文字也沒有用量時回傳 null。內容被安全機制擋掉時丟 LlmException</summary>
        public static LlmChunk? ParseEvent(string json)
        {
            if (json.Length == 0 || json == "[DONE]") return null;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("promptFeedback", out var fb) && fb.TryGetProperty("blockReason", out var reason))
                throw new LlmException("Gemini 拒絕處理這個請求 (" + reason.GetString() + ")");

            var text = new StringBuilder();
            if (root.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0
                && cands[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True) continue;   // 思考摘要不顯示
                    if (part.TryGetProperty("text", out var t)) text.Append(t.GetString());
                }
            }

            LlmUsage? usage = null;
            if (root.TryGetProperty("usageMetadata", out var um))
            {
                int prompt = um.TryGetProperty("promptTokenCount", out var p) ? p.GetInt32() : 0;
                int output = um.TryGetProperty("candidatesTokenCount", out var c) ? c.GetInt32() : 0;
                if (um.TryGetProperty("thoughtsTokenCount", out var th2)) output += th2.GetInt32();
                usage = new LlmUsage(prompt, output);
            }
            return text.Length == 0 && usage == null ? null : new LlmChunk(text.ToString(), usage);
        }

        public static string DescribeError(HttpStatusCode status, string body)
        {
            string detail = string.Empty;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var m)) detail = m.GetString() ?? string.Empty;
            }
            catch (JsonException) { }
            string hint = (int)status switch
            {
                400 => "請求格式或金鑰有誤",
                401 or 403 => "API 金鑰無效或沒有權限",
                404 => "找不到這個模型，請改選其他模型 (模型清單可在 Llm:Gemini:Models 修改)",
                429 => "已達免費額度或每分鐘上限，請稍後再試或換模型",
                >= 500 => "Gemini 伺服器暫時有問題，請稍後再試",
                _ => "呼叫失敗",
            };
            return $"Gemini：{hint} (HTTP {(int)status})" + (detail.Length > 0 ? "：" + (detail.Length > 200 ? detail[..200] : detail) : "");
        }
    }
}
