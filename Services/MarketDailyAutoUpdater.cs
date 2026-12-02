using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>
    /// 開網站時自動補缺 (使用者要求)：程式啟動後稍等，若資料庫已經有逐日全市場日線的紀錄 (代表已回補過)，
    /// 就在背景執行「更新到今天」，把上次到今天之間漏掉的交易日補上。
    /// - 還沒有任何紀錄 (沒回補過) 時不會自動開始，回補要使用者自己按 (要跑好幾個小時)
    /// - 設定 Twse:AutoUpdateMarketDaily = false 可關閉
    /// - 已經是最新時不會發出任何請求 (已查過的日期都記在 DailyMarketSyncLog)；遇到錯誤立即停止，不重試
    /// </summary>
    public class MarketDailyAutoUpdater : BackgroundService
    {
        public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IMarketDailySyncRunner _runner;
        private readonly IConfiguration _configuration;
        private readonly ILogger<MarketDailyAutoUpdater> _logger;

        public MarketDailyAutoUpdater(IServiceScopeFactory scopeFactory, IMarketDailySyncRunner runner, IConfiguration configuration, ILogger<MarketDailyAutoUpdater> logger)
        {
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

                using var scope = _scopeFactory.CreateScope();
                var coverage = scope.ServiceProvider.GetRequiredService<IPriceCoverageRepository>();
                var checkedDates = await coverage.GetMarketDailyCheckedAsync();
                if (!checkedDates.Values.Any(v => v.HasData)) return;   // 沒回補過：不自動開始

                _runner.Start(MarketDailyMode.Recent);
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
    }
}
