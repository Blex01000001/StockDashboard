using StockDashboard.Components;
using StockDashboard.Components.Pages;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using StockDashboard.Services.Llm;
using StockDashboard.Services.LlmExport;
using StockDashboard.Services.Ml;
using StockDashboard.Services.Patterns;

var builder = WebApplication.CreateBuilder(args);

// 命令列模式 (--update／--backfill) 只留警告以上的日誌，輸出才看得清楚
if (CommandLineMode.GetMode(args) != null) builder.Logging.AddFilter(null, LogLevel.Warning);   // 預設規則；晚於設定檔加入，所以蓋過設定檔的 Information

// 讓「直接執行 bin 資料夾中的 StockDashboard.exe」(非 Development 環境) 時，
// 也能找到專案的 wwwroot 與 scoped CSS 打包檔；dotnet publish 後的正式部署不受影響
builder.WebHost.UseStaticWebAssets();

// ── Blazor (Interactive Server) ──
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ── 外部 API：證交所 (TWSE) ──
// 型別化 HttpClient：由框架管理 HttpClient 生命週期，TwseApiClient 透過建構子取得
builder.Services.AddHttpClient<ITwseApiClient, TwseApiClient>(client =>
{
    // 部分網站會拒絕沒有 User-Agent 的程式請求，這裡模擬一般瀏覽器
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddTransient<FinMindTokenHandler>();   // 只有「會員回補」流程會帶 Token，其餘仍匿名

// ── 外部 API：FinMind (個股多年三大法人；預設匿名，會員回補時才帶 Token) ──
builder.Services.AddHttpClient<IFinMindApiClient, FinMindApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);   // 一次回傳十幾年資料，給長一點
})
    .AddHttpMessageHandler<FinMindTokenHandler>();

// ── 外部 API：FinMind 個股日線 (上櫃股票證交所查不到時補用；匿名使用) ──
builder.Services.AddHttpClient<IFinMindPriceApiClient, FinMindPriceApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);
})
    .AddHttpMessageHandler<FinMindTokenHandler>();

// ── 外部 API：FinMind 除權除息結果表 (還原股價用；匿名使用) ──
builder.Services.AddHttpClient<IStockCorporateActionApiClient, FinMindCorporateActionApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);
})
    .AddHttpMessageHandler<FinMindTokenHandler>();

// ── 外部 API：FinMind 股利政策表 (除權息資訊：現金／股票股利、所屬季別；匿名使用) ──
builder.Services.AddHttpClient<IStockDividendApiClient, FinMindDividendApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);
})
    .AddHttpMessageHandler<FinMindTokenHandler>();

// ── 外部 API：FinMind 綜合損益表 (單季 EPS：除權息表的 EPS 與現金配發率；匿名使用) ──
builder.Services.AddHttpClient<IStockEpsApiClient, FinMindEpsApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);
})
    .AddHttpMessageHandler<FinMindTokenHandler>();

// ── 外部 API：FinMind 其他資料集 (月營收、財報、本益比、融資融券、股權分散表；會員 Token 同樣由 FinMindTokenHandler 帶入) ──
builder.Services.AddHttpClient<IFinMindDatasetClient, FinMindDatasetClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);
})
    .AddHttpMessageHandler<FinMindTokenHandler>();

// ── 外部 API：oilpriceapi.com (Brent 原油；API Key 在設定 OilPrice:ApiKey) ──
builder.Services.AddHttpClient<IOilPriceApiClient, OilPriceApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);
});

// ── 外部 API：Yahoo Finance chart (美股指數日線，例如費半 SOX；不需金鑰，要帶瀏覽器 User-Agent) ──
builder.Services.AddHttpClient<IMarketIndexApiClient, MarketIndexApiClient>(client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(30);
});

// ── 外部 API：證交所 + 櫃買中心 全市場每日融資融券 (一天 2 個請求) ──
builder.Services.AddHttpClient<IMarginMarketApiClient, MarginMarketApiClient>(client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(30);
});

// ── 外部 API：櫃買中心開放資料 (櫃買指數近期日收盤；Yahoo 的 ^TWOII 已下架) ──
builder.Services.AddHttpClient<ITpexIndexApiClient, TpexIndexApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(30);
});

// ── 外部 API：集保結算所開放資料 (全市場最新一週股權分散表，免費) ──
builder.Services.AddHttpClient<ITdccHoldingApiClient, TdccHoldingApiClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(120);
});

// ── 外部 API：集保「股權分散表查詢」網頁 (單檔歷史回補，逐週查詢) ──
builder.Services.AddHttpClient<ITdccQueryApiClient, TdccQueryApiClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; StockDashboard)");
});

// ── 外部 API：證交所 OpenAPI 當日重大訊息 / 公開資訊觀測站歷史重大訊息 ──
builder.Services.AddHttpClient<ITwseAnnouncementApiClient, TwseAnnouncementApiClient>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddHttpClient<IMopsAnnouncementApiClient, MopsAnnouncementApiClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; StockDashboard)");
});

// ── 資料存取層 (Repository) ──
builder.Services.AddScoped<IStockPriceRepository, StockPriceRepository>();
builder.Services.AddScoped<IStockNameRepository, StockNameRepository>();
builder.Services.AddScoped<IInstitutionalRepository, InstitutionalRepository>();
builder.Services.AddScoped<IOilPriceRepository, OilPriceRepository>();
builder.Services.AddScoped<IMarketIndexRepository, MarketIndexRepository>();
builder.Services.AddScoped<IChartEventRepository, ChartEventRepository>();
builder.Services.AddScoped<IHoldingTradeRepository, HoldingTradeRepository>();
builder.Services.AddScoped<IHoldingPnlService, HoldingPnlService>();
builder.Services.AddScoped<IHoldingImportService, HoldingImportService>();
builder.Services.AddScoped<IStockAnnouncementRepository, StockAnnouncementRepository>();
builder.Services.AddScoped<IAutoUpdateLogRepository, AutoUpdateLogRepository>();
builder.Services.AddScoped<IIndustryRepository>(sp => (StockNameRepository)sp.GetRequiredService<IStockNameRepository>());
builder.Services.AddScoped<ILatestCloseRepository>(sp => (StockPriceRepository)sp.GetRequiredService<IStockPriceRepository>());
builder.Services.AddScoped<IPriceCoverageRepository>(sp => (StockPriceRepository)sp.GetRequiredService<IStockPriceRepository>());
builder.Services.AddScoped<IStockCorporateActionRepository, StockCorporateActionRepository>();
builder.Services.AddScoped<IStockDividendRepository, StockDividendRepository>();
builder.Services.AddScoped<IStockEpsRepository, StockEpsRepository>();
builder.Services.AddScoped<IStockIncomeRepository, StockIncomeRepository>();
builder.Services.AddScoped<IFinMindSyncLogRepository, FinMindSyncLogRepository>();
builder.Services.AddScoped<IStockMonthRevenueRepository, StockMonthRevenueRepository>();
builder.Services.AddScoped<IStockFinancialRepository, StockFinancialRepository>();
builder.Services.AddScoped<IStockValuationRepository, StockValuationRepository>();
builder.Services.AddScoped<IStockMarginRepository, StockMarginRepository>();
builder.Services.AddScoped<IStockHoldingLevelRepository, StockHoldingLevelRepository>();

// ── 商業邏輯層 (Service) ──
builder.Services.AddScoped<IStockPerformanceService, StockPerformanceService>();
builder.Services.AddScoped<IPatternScanService, PatternScanService>();
builder.Services.AddScoped<IStockChartService, StockChartService>();
builder.Services.AddScoped<ILlmExportService, LlmExportService>();
// LLM 分析與聊天室：供應商用 AddHttpClient<ILlmProvider, XxxProvider>() 註冊 (之後加別家就多一行)；串流回應可能很久，逾時放寬到 5 分鐘
builder.Services.AddHttpClient<ILlmProvider, GeminiProvider>(client => client.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddScoped<LlmProviderRegistry>();
builder.Services.AddScoped<ILlmChatRepository, LlmChatRepository>();
builder.Services.AddScoped<LlmChatState>();
builder.Services.AddScoped<IInstitutionalSyncService, InstitutionalSyncService>();
builder.Services.AddScoped<IPriceSyncService, PriceSyncService>();
builder.Services.AddScoped<IIndustryPriceSyncService, IndustryPriceSyncService>();
builder.Services.AddSingleton<IIndustryPriceSyncRunner, IndustryPriceSyncRunner>();   // 單例：關閉頁面也繼續跑
builder.Services.AddSingleton<ITwseSyncGate, TwseSyncGate>();                       // 證交所背景同步一次只跑一個
builder.Services.AddScoped<IMarketDailySyncService, MarketDailySyncService>();
builder.Services.AddScoped<ITdccHoldingSyncService, TdccHoldingSyncService>();
builder.Services.AddScoped<ITdccHoldingBackfillService, TdccHoldingBackfillService>();
builder.Services.AddScoped<IAnnouncementSyncService, AnnouncementSyncService>();
builder.Services.AddScoped<IAnnouncementBackfillService, AnnouncementBackfillService>();
builder.Services.AddScoped<IMarginMarketSyncService, MarginMarketSyncService>();
builder.Services.AddScoped<IMarginMarketBackfillService, MarginMarketBackfillService>();
builder.Services.AddScoped<IDailyUpdateService, DailyUpdateService>();
builder.Services.AddScoped<IFinMindDailyUpdateService, FinMindDailyUpdateService>();
builder.Services.AddSingleton<IDailyUpdateRunner, DailyUpdateRunner>();            // 一鍵更新 (單例：關閉頁面也繼續跑)
builder.Services.AddSingleton<IMarketDailySyncRunner, MarketDailySyncRunner>();   // 單例：關閉頁面也繼續跑
builder.Services.AddSingleton<IFinMindBackfillRunner, FinMindBackfillRunner>();       // 單例：FinMind 全部「繼續回補」，關閉頁面也繼續跑
builder.Services.AddHostedService<MarketDailyAutoUpdater>();                       // 開站自動補缺 (回補過才會啟動；同一天成功過就略過)
builder.Services.AddScoped<IFinMindSyncService, FinMindSyncService>();
builder.Services.AddScoped<IFinMindDatasetSync, MonthRevenueSyncService>();
builder.Services.AddScoped<IFinMindDatasetSync, BalanceSheetSyncService>();
builder.Services.AddScoped<IFinMindDatasetSync, CashFlowSyncService>();
builder.Services.AddScoped<IFinMindDatasetSync, ValuationSyncService>();
builder.Services.AddScoped<IFinMindDatasetSync, HoldingLevelSyncService>();
builder.Services.AddScoped<IFinMindPriceSyncService, FinMindPriceSyncService>();
builder.Services.AddScoped<IScanRequestBuilder, ScanRequestBuilder>();
builder.Services.AddScoped<IBacktestService, BacktestService>();
builder.Services.AddScoped<IValueScanService, ValueScanService>();
builder.Services.AddScoped<IValueBacktestService, ValueBacktestService>();

// 機器學習：特徵匯出 (C#)、Python 訓練介面 (Streamlit，ml/)、ONNX 模型打分與回測訊號
builder.Services.AddSingleton<MlPaths>();
builder.Services.AddSingleton<MlUiLauncher>();
builder.Services.AddSingleton<IModelCatalog, ModelCatalog>();
builder.Services.AddSingleton<IModelScorerProvider, ModelScorerProvider>();
builder.Services.AddScoped<ICandleLoader, CandleLoader>();
builder.Services.AddSingleton<IFeatureStoreRepository, FeatureStoreRepository>();
builder.Services.AddScoped<IFeatureExportService, FeatureExportService>();
builder.Services.AddScoped<IModelSignalService, ModelSignalService>();
builder.Services.AddScoped<IOilPriceSyncService, OilPriceSyncService>();
builder.Services.AddScoped<IMarketIndexSyncService, MarketIndexSyncService>();
builder.Services.AddScoped<IYahooOilSyncService, YahooOilSyncService>();
builder.Services.AddScoped<IStockCorporateActionSyncService, StockCorporateActionSyncService>();
builder.Services.AddScoped<IStockPriceService, StockPriceService>();   // 還原股價 (尚無頁面使用)
builder.Services.AddSingleton<ILocalPathOpener, LocalPathOpener>();

// ── K 線型態：新增型態時在這裡註冊，型態掃描頁會自動列出 (顯示順序 = 註冊順序) ──
builder.Services.AddSingleton<ICandlePattern, BullishEngulfingPattern>();
builder.Services.AddSingleton<ICandlePattern, MorningStarPattern>();
builder.Services.AddSingleton<ICandlePattern, ThreeWhiteSoldiersPattern>();
builder.Services.AddSingleton<ICandlePattern, ThreeBlackCrowsPattern>();

// 型態掃描頁的畫面狀態 (每個瀏覽器分頁一份，切換頁面後保留)
builder.Services.AddScoped<PatternScanState>();
builder.Services.AddScoped<HoldingsState>();
builder.Services.AddScoped<BacktestState>();
builder.Services.AddScoped<ValueScanState>();
builder.Services.AddScoped<ValueBacktestState>();
builder.Services.AddScoped<MlLabState>();
builder.Services.AddScoped<StockChartState>();
builder.Services.AddScoped<TaiexChartState>();

var app = builder.Build();

// 確保 SQLite 資料表存在 (只會建立缺少的表，不會動到既有資料)
await DatabaseInitializer.InitializeAsync(app.Configuration, app.Logger);

// 命令列模式 (給 BAT／工作排程器用，不啟動網站、不開瀏覽器，跑完就結束)：--update 一鍵更新到今天、--backfill 全市場日線回補 (見 CommandLineMode)
if (CommandLineMode.GetMode(args) is { } commandLineMode)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.WriteLine("收到中斷，正在停止 (已完成的資料都已存入)..."); };
    return await CommandLineMode.RunAsync(app.Services, commandLineMode, Console.Out, cts.Token);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

#region 讓系統啟動後，自動用預設瀏覽器打開本機網頁
// 可在 appsettings.json 以 "StartupUrl" 覆寫；預設對應 launchSettings.json 的 http profile (port 8888)
var startupUrl = app.Configuration["StartupUrl"] ?? "http://localhost:8888/stock-update";

// 等伺服器真正開始監聽後才開瀏覽器，避免瀏覽器先開卻連不上
app.Lifetime.ApplicationStarted.Register(() =>
{
    try
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = startupUrl,
            UseShellExecute = true
        });
    }
    catch (Exception ex)
    {
        // 無桌面環境 (伺服器、容器) 時無法開瀏覽器，只記錄警告，不讓整個程式崩潰
        app.Logger.LogWarning("無法自動開啟瀏覽器 ({Url}): {Message}", startupUrl, ex.Message);
    }
});
#endregion

app.Run();
return 0;
