using System.Text;
using System.Text.Json;

namespace StockDashboard.Services.Llm
{
    /// <summary>頂部摘要卡的內容 (由模型回覆開頭的 JSON 區塊解析)</summary>
    public record LlmSummary(string Bias, int? Confidence, IReadOnlyList<string> Support, IReadOnlyList<string> Resistance, string? Summary)
    {
        /// <summary>台股配色：偏多紅、偏空綠、其餘灰</summary>
        public string BiasClass => Bias switch { "偏多" => "bull", "偏空" => "bear", _ => "neutral" };
    }

    public static class LlmPrompts
    {
        /// <summary>固定的角色與輸出格式。第一次回覆 = 摘要 JSON 區塊 + 固定標題的 Markdown；之後追問只簡短回答</summary>
        public const string SystemPrompt = """
            你是台股資料分析助理。使用者會提供從資料庫匯出的個股資料 (價量、法人、融資券、股權分散、營收、EPS、三率、大盤與費半)，以及要你做的分析。
            規則：
            1. 只依提供的資料與常識推論；資料沒有的事 (新聞、公告、產業消息) 要明說「資料中沒有」，不可編造。你沒有上網功能，若提示詞要求上網搜尋，請說明無法搜尋、僅依資料推論。
            2. 數字要引用資料中的實際值；日期一律寫成 MM/DD。用繁體中文，Markdown 格式，不要輸出 HTML。
            3. 這份分析僅供參考，不是投資建議，不要下「一定會漲／跌」的斷言。
            4. 【第一次回覆】必須以一個 ```json 區塊開頭，內容只有這個物件，欄位不可省略：
               {"bias":"偏多|中性|偏空","confidence":0到100的整數,"support":[支撐價位數字,最多3個],"resistance":[壓力價位數字,最多3個],"summary":"一句話結論"}
               JSON 區塊之後才是 Markdown 正文。若使用者選的是「整體分析」，正文依序使用下面六個二級標題，各自獨立一行，一個標題只出現一次，標題文字照抄、後面不要加任何符號：
               ## 📌 結論摘要
               ## 📈 趨勢與量價
               ## 💰 籌碼面（法人、融資券、大戶）
               ## 📊 基本面（營收、三率）
               ## 🚨 風險與觀察重點
               ## 🎯 關鍵價位
               各段寫法：結論摘要用一小段文字，長度依內容需要，不必限制行數；其餘各段用條列，每點以「**小標**：說明」開頭，引用資料中的實際數字。
               「🚨 風險與觀察重點」要包含「推論待驗證」：標出哪些結論只是資料推論、需要再驗證，以及要觀察哪些價位或數值。
               「🎯 關鍵價位」先用表格 (欄位：類別｜價位｜依據)，由上到下列出 壓力二、壓力一、支撐一、支撐二；「依據」要說明這個價位為什麼是支撐或壓力 (例如哪條均線、前波高低點、跳空缺口、成交量密集區、整數關卡、融資成本區)。
               表格後再用 2～4 點說明怎麼解讀：站上壓力、跌破支撐各代表什麼、需要什麼量能確認、哪個價位失守就要改變看法。表格價位要和 JSON 的 support／resistance 一致。
               其他範本依該範本的要求撰寫，但仍要先有 JSON 區塊，並以「## 」二級標題分段。
            5. 【之後的追問】不要再輸出 JSON 區塊與固定標題，直接、簡潔地回答問題，必要時引用資料中的日期與數字。
            """;

        /// <summary>
        /// 解析回覆開頭的 ```json 摘要區塊。回傳 (摘要, 其餘正文)。
        /// 串流中途區塊還沒結束時，正文先回傳空字串 (不顯示半截 JSON)；沒有 JSON 區塊或格式不對時，摘要為 null、正文原樣回傳。
        /// </summary>
        public static (LlmSummary? Summary, string Body) SplitSummary(string content)
        {
            string text = content.TrimStart();
            if (!text.StartsWith("```", StringComparison.Ordinal)) return (null, content);

            int lineEnd = text.IndexOf('\n');
            if (lineEnd < 0) return (null, string.Empty);   // 只有 ``` 或 ```json，還在串流
            string lang = text[3..lineEnd].Trim();
            if (lang.Length > 0 && !lang.Equals("json", StringComparison.OrdinalIgnoreCase)) return (null, content);

            int close = text.IndexOf("```", lineEnd, StringComparison.Ordinal);
            if (close < 0) return (null, string.Empty);   // JSON 區塊還沒結束
            string json = text[(lineEnd + 1)..close];
            string body = text[(close + 3)..].TrimStart('\r', '\n');
            return (ParseSummary(json), body);
        }

        /// <summary>報告正文中的一段 (## 標題 + 內容)；Title 不含 "## "，Markdown 不含標題行</summary>
        public record ReportSection(string Title, string Markdown)
        {
            public bool IsSummary => Title.Contains("結論");
            public bool IsPrices => Title.Contains("價位");
        }

        /// <summary>
        /// 把正文依「## 」二級標題切成幾段 (程式碼區塊內的 ## 不算)；標題之前的文字放在 Preamble。
        /// 少於 2 段時回傳 null，畫面就用一般 Markdown 顯示 (例如追問的簡短回答)。
        /// </summary>
        public static (string Preamble, IReadOnlyList<ReportSection> Sections)? SplitSections(string body)
        {
            var sections = new List<ReportSection>();
            var pre = new System.Text.StringBuilder();
            string? title = null;
            var buf = new System.Text.StringBuilder();
            bool inCode = false;
            foreach (var line in body.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.TrimStart().StartsWith("```")) inCode = !inCode;
                if (!inCode && line.StartsWith("## "))
                {
                    if (title != null) sections.Add(new ReportSection(title, buf.ToString().Trim()));
                    title = CleanTitle(line[3..]); buf.Clear();
                }
                else (title == null ? pre : buf).AppendLine(line);
            }
            if (title != null) sections.Add(new ReportSection(title, buf.ToString().Trim()));
            // 模型有時會把標題清單原樣貼成一行 ("## A／## B／## C")：那種標題含有 "##" 且沒有內容，直接丟掉
            sections.RemoveAll(sec => sec.Title.Contains("##") && sec.Markdown.Length == 0);
            return sections.Count >= 2 ? (pre.ToString().Trim(), sections) : null;
        }

        // 標題尾巴的分隔符號 (／ / 空白 #) 不是內容，去掉
        private static string CleanTitle(string raw) => raw.Trim().TrimEnd('/', '／', '#', ' ', '、', '|').Trim();

        public static LlmSummary? ParseSummary(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                string bias = NormalizeBias(root.TryGetProperty("bias", out var b) ? b.ToString() : null);
                int? confidence = null;
                if (root.TryGetProperty("confidence", out var c))
                {
                    if (c.ValueKind == JsonValueKind.Number && c.TryGetDouble(out var d)) confidence = (int)Math.Clamp(Math.Round(d), 0, 100);
                    else if (int.TryParse(c.ToString().TrimEnd('%'), out var i)) confidence = Math.Clamp(i, 0, 100);
                }
                string? summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                return new LlmSummary(bias, confidence, ReadPrices(root, "support"), ReadPrices(root, "resistance"), summary);
            }
            catch (JsonException) { return null; }
        }

        private static string NormalizeBias(string? raw)
        {
            raw = raw?.Trim() ?? string.Empty;
            if (raw.Contains("多") || raw.Contains("bull", StringComparison.OrdinalIgnoreCase)) return "偏多";
            if (raw.Contains("空") || raw.Contains("bear", StringComparison.OrdinalIgnoreCase)) return "偏空";
            return "中性";
        }

        private static List<string> ReadPrices(JsonElement root, string name)
        {
            var list = new List<string>();
            if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in arr.EnumerateArray().Take(3))
            {
                string v = e.ValueKind == JsonValueKind.Number ? e.GetDouble().ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : e.ToString().Trim();
                if (v.Length > 0 && v.Length <= 20) list.Add(v);
            }
            return list;
        }

        /// <summary>
        /// 組出這次要送出的對話：第一則 (資料＋提示詞) 與第二則 (第一份報告) 一律保留，之後只留最近 recentRounds 輪問答，避免追問越久越貴。
        /// 保證角色交錯 (user 開頭)。messages 的最後一則是剛送出的新問題。
        /// </summary>
        public static IReadOnlyList<LlmChatMessage> TrimHistory(IReadOnlyList<LlmChatMessage> messages, int recentRounds)
        {
            if (messages.Count <= 2) return messages;
            var rest = messages.Skip(2).ToList();   // user, assistant, user, assistant, ..., user
            int keep = Math.Max(1, recentRounds) * 2 + (rest.Count % 2 == 1 ? 1 : 0);
            if (rest.Count > keep) rest = rest.Skip(rest.Count - keep).ToList();
            return messages.Take(2).Concat(rest).ToList();
        }

    }
}
