using System.Globalization;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    public interface ITdccHoldingApiClient
    {
        // 集保結算所開放資料：全市場最新一週的股權分散表 (只有最新一週，沒有歷史)
        Task<List<StockHoldingLevelEntity>> GetLatestAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 集保結算所開放資料 <c>getOD.ashx?id=1-5</c> (免費、免金鑰)：CSV，欄位 資料日期、證券代號、持股分級、人數、股數、占集保庫存數比例%。
    /// 一次回傳全市場「最新一週」，通常週五的資料於週末公布；沒有歷史，要靠每天檢查、有新的一週就存下來累積。
    /// 持股分級 1~15 與 FinMind 的分級原文對應 (見 <see cref="LevelNames"/>)，17 (合計) 存成 "total"；16 (差異數調整) 略過。
    /// </summary>
    public class TdccHoldingApiClient : ITdccHoldingApiClient
    {
        public const string DefaultUrl = "https://opendata.tdcc.com.tw/getOD.ashx?id=1-5";

        // 集保分級代碼 → FinMind 的分級原文 (與 StockHoldingLevel 既有資料、LlmDataBuilder.LevelLower 一致)
        public static readonly IReadOnlyDictionary<int, string> LevelNames = new Dictionary<int, string>
        {
            [1] = "1-999", [2] = "1,000-5,000", [3] = "5,001-10,000", [4] = "10,001-15,000", [5] = "15,001-20,000",
            [6] = "20,001-30,000", [7] = "30,001-40,000", [8] = "40,001-50,000", [9] = "50,001-100,000",
            [10] = "100,001-200,000", [11] = "200,001-400,000", [12] = "400,001-600,000", [13] = "600,001-800,000",
            [14] = "800,001-1,000,000", [15] = "more than 1,000,001", [17] = "total"
        };

        private readonly HttpClient _http;
        private readonly string _url;

        public TdccHoldingApiClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _url = configuration?["Tdcc:HoldingUrl"] ?? DefaultUrl;
        }

        public async Task<List<StockHoldingLevelEntity>> GetLatestAsync(CancellationToken cancellationToken = default)
        {
            using var response = await _http.GetAsync(_url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseCsv(body, (int)response.StatusCode);
        }

        /// <summary>
        /// 解析 CSV (第一列是標題，可能帶 BOM)：日期可為 yyyyMMdd；人數、股數可帶千分位逗號；
        /// 日期、代號或分級無法解析的列略過，同股同日同分級以最後一筆為準。HTTP 錯誤或不像 CSV (如 HTML 錯誤頁) 丟 InvalidOperationException。
        /// </summary>
        public static List<StockHoldingLevelEntity> ParseCsv(string body, int httpStatus)
        {
            if (httpStatus >= 400) throw new InvalidOperationException($"集保回應錯誤 (HTTP {httpStatus})");
            var lines = body.TrimStart('﻿').Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0 || !lines[0].Contains("證券代號")) throw new InvalidOperationException("集保回應格式不符 (找不到「證券代號」標題列)");

            var byKey = new Dictionary<(string, string, string), StockHoldingLevelEntity>();
            foreach (var raw in lines.Skip(1))
            {
                var cols = SplitCsv(raw.Trim());
                if (cols.Length < 6) continue;
                if (!DateTime.TryParseExact(cols[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
                string stockId = cols[1];
                if (stockId.Length == 0 || !int.TryParse(cols[2], out int code) || !LevelNames.TryGetValue(code, out var level)) continue;
                string date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                byKey[(stockId, date, level)] = new StockHoldingLevelEntity
                {
                    StockId = stockId,
                    Date = date,
                    Level = level,
                    People = ToLong(cols[3]),
                    Units = ToLong(cols[4]),
                    Percent = double.TryParse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : null
                };
            }
            return byKey.Values.OrderBy(r => r.StockId, StringComparer.Ordinal).ThenBy(r => r.Date, StringComparer.Ordinal).ToList();
        }

        // 簡易 CSV 切欄：雙引號內的逗號不切開
        private static string[] SplitCsv(string line)
        {
            var cols = new List<string>();
            var sb = new System.Text.StringBuilder();
            bool quoted = false;
            foreach (char ch in line)
            {
                if (ch == '"') quoted = !quoted;
                else if (ch == ',' && !quoted) { cols.Add(sb.ToString().Trim()); sb.Clear(); }
                else sb.Append(ch);
            }
            cols.Add(sb.ToString().Trim());
            return cols.ToArray();
        }

        private static long? ToLong(string s) => long.TryParse(s.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
