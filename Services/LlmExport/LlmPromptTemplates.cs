namespace StockDashboard.Services.LlmExport
{
    public record LlmPromptTemplate(string Key, string Label, string Body, bool NeedsDate = false);

    /// <summary>預設提示詞範本。{DATE} 會換成使用者指定的日期 (空白時由呼叫端帶入區間內漲跌幅最大的一天)</summary>
    public static class LlmPromptTemplates
    {
        private const string Notes = "資料說明：以下是從我的資料庫匯出的台股資料 (CSV 樣式，欄位代號在資料開頭有說明；法人與融資券單位為張；空白代表沒有資料)。資料不含新聞；公司公告只附近期重大訊息的主旨 (已排除除權息公告)，沒有全文。";

        public static readonly IReadOnlyList<LlmPromptTemplate> All = new[]
        {
            new LlmPromptTemplate("overall", "整體分析",
                Notes + "\n請依這份資料做整體分析：1) 趨勢與關鍵價位 2) 量價與均線狀態 3) 籌碼面 (法人、融資券、股權分散) 4) 基本面 (營收、EPS、三率、重大訊息) 5) 與大盤、費半的相對表現。最後列出多空各自的理由，並標示哪些結論只是資料推論、需要再驗證。請用繁體中文，條列清楚。"),
            new LlmPromptTemplate("move", "某日大漲／大跌原因",
                Notes + "\n請說明 {DATE} 為什麼大漲或大跌：先只依資料判斷——是大盤／費半連動的系統性漲跌，還是個股特有 (比較 chg 與 ixc、sox、rs)，量比 (vr) 是否異常放大，以及外資、投信、自營、融資券在前後幾天的動向。再請上網搜尋該日前後的新聞與公告佐證或修正你的推論，並註明資料來源。請用繁體中文，先給結論再給證據。", NeedsDate: true),
            new LlmPromptTemplate("chip", "籌碼面解讀",
                Notes + "\n請只針對籌碼面解讀：三大法人的買賣超與連續天數、外資持股比率變化、融資融券 (餘額、券資比) 的增減、股權分散 (大戶比例、小額人數) 的週變化。判斷目前是主力吸籌、出貨，還是散戶追價，並指出與股價走勢互相印證或背離的地方。請用繁體中文。"),
            new LlmPromptTemplate("risk", "風險檢查",
                Notes + "\n請站在風險控管的角度檢查：乖離率與 RSI／KD 是否過熱、量價是否背離、融資是否過高或快速增加、法人是否連續賣超、營收與毛利率是否轉弱、近期是否有除權息或其他可能的波動事件。列出最需要注意的前 3 項風險與各自的觀察指標 (價位或數值)。請用繁體中文。"),
        };

        public static string Compose(LlmPromptTemplate template, string data, string date) =>
            template.Body.Replace("{DATE}", date) + "\n\n```\n" + data + "\n```";
    }
}
