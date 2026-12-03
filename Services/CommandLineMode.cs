using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>
    /// 命令列模式 (給 BAT／Windows 工作排程器用，不啟動網站、不開瀏覽器，跑完就結束)：
    ///   --update    一鍵更新到今天 (全市場日線、三大法人、加權指數、費半；同網頁上的「一鍵更新」)
    ///   --backfill  全市場日線回補 (2004 年起；可隨時按 Ctrl+C 暫停，之後再跑會接著跑)
    /// 結束碼：0 = 成功，1 = 有步驟失敗 (例如被證交所封鎖)，2 = 被中斷 (Ctrl+C)。
    /// </summary>
    public static class CommandLineMode
    {
        public const int Success = 0, Failed = 1, Cancelled = 2;

        /// <summary>命令列參數對應的模式 (update / backfill)；沒有指定回傳 null (= 正常啟動網站)</summary>
        public static string? GetMode(string[] args) =>
            args.Contains("--update", StringComparer.OrdinalIgnoreCase) ? "update"
            : args.Contains("--backfill", StringComparer.OrdinalIgnoreCase) ? "backfill"
            : null;

        public static async Task<int> RunAsync(IServiceProvider services, string mode, TextWriter output, CancellationToken cancellationToken)
        {
            using var scope = services.CreateScope();
            return mode == "backfill"
                ? await BackfillAsync(scope.ServiceProvider.GetRequiredService<IMarketDailySyncService>(), output, cancellationToken)
                : await UpdateAsync(scope.ServiceProvider.GetRequiredService<IDailyUpdateService>(), output, cancellationToken);
        }

        public static async Task<int> UpdateAsync(IDailyUpdateService service, TextWriter output, CancellationToken cancellationToken)
        {
            output.WriteLine("一鍵更新到今天：全市場日線 → 三大法人 → 加權指數 → 費半（Ctrl+C 可中斷）");
            string last = string.Empty;
            var progress = new Callback<DailyUpdateProgress>(p =>
            {
                string line = $"  {p.Step}：{p.Message}";
                if (line != last) output.WriteLine(line);
                last = line;
            });

            var result = await service.RunAsync(progress, cancellationToken);

            output.WriteLine();
            foreach (var step in result.Steps)
                output.WriteLine($"{Icon(step.Status)} {step.Name}：{step.Summary}");
            output.WriteLine(result.Cancelled ? "已中斷。" : result.HasError ? "完成，但有步驟失敗。" : "更新完成。");
            return result.Cancelled ? Cancelled : result.HasError ? Failed : Success;
        }

        public static async Task<int> BackfillAsync(IMarketDailySyncService service, TextWriter output, CancellationToken cancellationToken)
        {
            output.WriteLine("全市場日線回補（2004 年起，約 5 小時；Ctrl+C 可隨時暫停，下次再跑會接著跑，已查過的日期不會重抓）");
            int lastPrinted = -1;
            var progress = new Callback<MarketDailySyncProgress>(p =>
            {
                // 每 20 個平日印一行，避免上千行洗版
                if (p.Done == lastPrinted || (p.Done % 20 != 0 && p.Done != p.Total)) return;
                lastPrinted = p.Done;
                output.WriteLine($"  {p.Done}/{p.Total} 個平日（目前 {p.Date}；已請求 {p.Requests} 次、寫入 {p.RowsWritten} 筆）");
            });

            var r = await service.BackfillAsync(progress, cancellationToken);

            output.WriteLine();
            output.WriteLine($"範圍內 {r.DaysTotal} 個平日，略過已查過的 {r.SkippedDays} 天，新抓到 {r.DaysWithData} 個交易日、寫入 {r.RowsWritten} 筆（請求 {r.Requests} 次）。");
            if (r.Error != null) { output.WriteLine($"中斷：{r.Error}。已抓到的資料都已存入，再跑一次會接著跑。"); return Failed; }
            if (r.Cancelled) { output.WriteLine("已暫停，再跑一次會接著跑。"); return Cancelled; }
            output.WriteLine("回補完成。");
            return Success;
        }

        private static string Icon(DailyStepStatus status) => status switch
        {
            DailyStepStatus.Done => "[完成]",
            DailyStepStatus.Failed => "[失敗]",
            DailyStepStatus.Cancelled => "[中斷]",
            _ => "[略過]"
        };

        // 不用 Progress<T>：它會用 SynchronizationContext 轉送，命令列沒有同步內容，直接呼叫即可
        private sealed class Callback<T> : IProgress<T>
        {
            private readonly Action<T> _action;
            public Callback(Action<T> action) => _action = action;
            public void Report(T value) => _action(value);
        }
    }
}
