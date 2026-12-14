using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>
    /// 開網站時自動補缺 (使用者要求)：程式啟動後稍等，若資料庫已經有逐日全市場日線的紀錄 (代表已回補過)，
    /// 就在背景執行「一鍵更新」(日線、三大法人、加權指數、費半)，把上次到今天之間漏掉的補上。
    /// - 還沒有任何紀錄 (沒回補過) 時不會自動開始，回補要使用者自己按 (要跑好幾個小時)
    /// - 設定 Twse:AutoUpdateMarketDaily = false 可關閉
    /// - 一天最多成功一次 (使用者要求)：成功的日期 (台北時間) 記在 AutoUpdateLog；今天已成功就略過，上次失敗、部分失敗或被中斷則下次開站再試
    /// - 已經是最新時不會發出任何請求 (已查過的日期都記在 DailyMarketSyncLog)；遇到錯誤立即停止，不重試
    /// </summary>
    public class MarketDailyAutoUpdater : BackgroundService
    {
        public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IDailyUpdateRunner _runner;
        private readonly IConfiguration _configuration;
        private readonly ILogger<MarketDailyAutoUpdater> _logger;
        private readonly TimeProvider _time;

        public const string LogName = "MarketDaily";

        public MarketDailyAutoUpdater(IServiceScopeFactory scopeFactory, IDailyUpdateRunner runner, IConfiguration configuration, ILogger<MarketDailyAutoUpdater> logger, TimeProvider? time = null)
        {
            _time = time ?? TimeProvider.System;
            _scopeFactory = scopeFactory;
            _runner = runner;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (string.Equals(_configuration["Twse:AutoUpdateMarketDaily"], "false", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                await Task.Delay(StartupDelay, stoppingToken);

                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // 網站關閉
            }
            catch (Exception ex)
            {
                // 自動補缺只是方便功能：資料庫有問題等情況不影響網站
                _logger.LogWarning(ex, "開站自動補缺全市場日線失敗");
            }
        }

        /// <summary>今天 (台北時間，UTC+8，不受主機時區影響) 的日期字串</summary>
        private string TodayTaipei() => _time.GetUtcNow().UtcDateTime.AddHours(8).ToString("yyyy-MM-dd");

        /// <summary>依紀錄判斷要不要更新；要的話跑一鍵更新，完整成功才記下今天的日期。回傳是否有成功更新。</summary>
        public async Task<bool> RunOnceAsync(CancellationToken stoppingToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var coverage = scope.ServiceProvider.GetRequiredService<IPriceCoverageRepository>();
            var checkedDates = await coverage.GetMarketDailyCheckedAsync();
            if (!checkedDates.Values.Any(v => v.HasData)) return false;   // 沒回補過：不自動開始

            var log = scope.ServiceProvider.GetRequiredService<IAutoUpdateLogRepository>();
            string today = TodayTaipei();
            if (await log.GetLastSuccessDateAsync(LogName) == today) return false;   // 今天已成功更新過

            if (!_runner.Start()) return false;   // 已有其他同步在跑：這次不更新，也不記成功

            // 等這次更新跑完 (Runner 在背景執行)；網站關閉時由 stoppingToken 結束等待
            while (_runner.IsRunning) await Task.Delay(500, stoppingToken);

            var result = _runner.LastResult;
            if (result == null || result.Cancelled || result.HasError)
            {
                _logger.LogWarning("開站自動更新未完整成功，下次開站會再試");
                return false;
            }
            await log.SetLastSuccessDateAsync(LogName, today);
            return true;
        }
    }
}
