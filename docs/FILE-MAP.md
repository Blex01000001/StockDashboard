# 檔案地圖

各檔案負責什麼、常見修改在哪裡。找不到要改哪個檔時才讀（維護規則見 `CLAUDE.md`）。

| 檔案 | 負責 | 常見修改 |
|---|---|---|
| `Program.cs` | DI 註冊、HttpClient 設定、啟動流程 | 新增 Service / Repository 註冊 |
| `Components/App.razor` | HTML 外殼、CSS/JS 載入 | 新增全域 CSS（要加 `?v=@AssetVersion.Value`） |
| `wwwroot/favicon.svg`、`favicon.png` | 瀏覽器分頁圖示 📈（SVG 為 emoji 文字，PNG 是同圖的 64×64 備援；`App.razor` 的 `<link rel="icon">` 都加 `?v=`） | |
| `Components/AssetVersion.cs` | 靜態檔版本號（MVID）；頁面 JS 模組用 `AssetVersion.Module(path)` 載入 | |
| `Components/Layout/NavMenu.razor` | 側邊欄：品牌標誌（SVG）、分組標題（資料／分析）、線條 SVG 圖示、底部「本機模式」狀態；連結順序：API 資料更新、K線技術圖表、加權指數、K線型態掃描、多檔績效比較、事件標記；可收合（收合時標誌隱藏，只留圖示與切換按鈕） | 新增頁面時加連結（含 SVG 圖示） |
| `Components/Pages/StockChart.*` | `/stock-chart` 技術圖表：**看盤終端版面**（與加權指數頁共用 `ChartTerminalSurface`）：第一層（股票代號輸入＋繪製圖表、名稱與最新價漲跌、資料至、歷史區間下拉〔日線 半年／一年／三年／全部，月線、年線以年數〕；「顯示事件標記」在第二層、布林通道旁，經 `ChartTerminalSurface` 的 `SubBarExtra` 槽）、第二層 **日／月／年／還原日／還原月／還原年**（還原 = 依除權息還原股價；先還原再合併）；K 線＋均線＋附圖，可縮放；`?id=&date=&adj=` 開啟並標示型態日（型態掃描小卡「技術圖表」連結，只在日線）；狀態在 Scoped `StockChartState`（含 `Terminal`、`Period`）；畫線依標的分開存（key = 代號，還原另存 `代號\|adj`） | 圖表設定改 `.razor.js` |
| `Components/Pages/TaiexChart.*` | `/taiex-chart` 加權指數頁：看盤終端版面（共用 `ChartTerminalSurface`）：第一層（標的、最新價漲跌、資料同步、歷史區間下拉、重新載入；顯示事件標記在第二層布林通道旁）、第二層（日／月／年；指數沒有除權息，不提供還原）。`MarketIndexDaily` 的 TWII 當主圖（`StockChartService.LoadIndexAsync`），繪圖直接用 `StockChart.razor.js` 的 `renderStockChart`；`PeriodAggregator` 合併月線、年線，事件標記月線／年線先用日線對齊再 `Remap`；狀態在 Scoped `TaiexChartState`（含 `Terminal`）；預設勾選成交量；畫線 key = `TWII` | |
| `Components/Shared/ChartTerminalSurface.razor` | **看盤終端版面（兩頁共用）**：頂部雙層工具列（頁面給 `TopBar`／`TopRight`／`PeriodBar`，本元件接「顯示設定」與指標/附圖、均線設定、布林通道快捷鍵、快照、全螢幕）、左側繪圖工具欄、右側控制抽屜（`ChartDisplayOptions` 的 `Sidebar` 版型＋「分析與模擬工具」卡片）；工具欄／抽屜的操作直接呼叫頁面的 JS 模組（`Module`），要重畫圖表時用 `OnChartChanged`／`OnDisplayChanged` 通知頁面；`Services/TerminalState.cs` 是它的狀態（工具、磁鐵、鎖定、價格軸、工具欄／抽屜顯示、`Tools`） | 工具欄、抽屜、工具列按鈕 |
| `wwwroot/js/chart-draw.js` | 繪圖工具前端（兩頁共用）：趨勢線、水平線、費波納契、文字；座標存「日期＋價格」（縮放、換週期都跟著圖走），用沒有資料的 `drawings` series 的 `markLine`／`markArea`／`markPoint` 顯示；磁鐵吸附最近的開高低收、鎖定、Esc 取消、Ctrl+Z 復原、刪除全部；**畫線依標的分開存在瀏覽器 localStorage（`chart.drawings.v2`；舊版 `taiex.drawings.v1` 自動搬到 TWII）**；另有 `resetZoom`、`toggleFullscreen` | |
| `Components/Shared/ChartPageShell.razor(.css)` | 圖表頁共用版面（加權指數頁、技術圖表頁）：`Header`（標題列）、左側圖表容器（`ChartId`）、右側 `Side` 設定欄；`Terminal` 版型（雙層工具列、`Rail` 左側繪圖工具欄、深色背景、`ShowSide` 可收起抽屜；由 `ChartTerminalSurface` 使用）；**所有標題列、側欄樣式都在 `.css` 用 `::deep`**（側欄字體偏小，使用者要求）；根元素 `fluid-page` 讓 `app.css` 取消 `.content-container` 的 1400px 上限（圖表塞滿剩餘寬度） | 圖表頁版面、字體大小 |
| `Components/Shared/ChartToolsCard.razor` | 側欄「實用工具」卡片（兩頁共用）：多空損益區間測距、跳空缺口標記（⚙ 最小缺口 %）、匯出圖表/CSV；設定存在 `ChartToolsSettings`，改動後 `OnChanged` 由頁面重畫 | |
| `wwwroot/js/chart-tools.js` | 實用工具前端：`applyGaps`（缺口帶 `markArea`，延伸到右邊）、`setupRuler`（ECharts `brush` 框選，`brushEnd` 回呼頁面的 `MeasureRange`，結果小卡 `.range-card`）、`exportPng`（2 倍解析度，補畫附圖淡底色帶）、`exportCsv`（目前縮放範圍，UTF-8 BOM）；由 `StockChart.razor.js` 的 `renderStockChart` 呼叫 | |
| `Services/ChartToolsSettings.cs` | 實用工具設定（`RulerOn`、`ShowGaps`、`GapMinPct`），兩頁各一份放在畫面狀態裡 | |
| `Services/GapDetector.cs` | 跳空缺口偵測（純計算）：向上／向下缺口、大小 ≥ 最小缺口 % 才算、之後部分回補縮小區間、完全穿過就不列出 | 缺口定義與預設門檻 0.3%（**先問使用者**） |
| `Services/RangeMeasure.cs` | 區間測距（純計算，收盤對收盤）：漲跌點數、百分比、交易日數（含首尾）、最大回撤（高點→低點）、自低點修復幅度 | 公式（**先問使用者**） |
| `Services/PeriodAggregator.cs` | 日線合併成月線、年線（開首日、收末日、高取最大、低取最小、量加總、日期 = 期間最後交易日）與 `ChartPeriod`；`AggregateInstitutional` 把個股三大法人逐日買賣超合併（期間加總、持股取最後一筆）；純計算 | |
| `Components/Pages/StockCompare.*` | `/stock-compare` 多檔 N 日滾動報酬率；「更新並比較」先用 `PriceSyncService.SyncManyAsync` 更新輸入代號近三個月日線再比較（更新失敗仍用現有資料比較並提示）；「設為預設」把股票代號存在瀏覽器 localStorage（`stockCompare.defaultIds`，只在這個瀏覽器有效），開頁自動帶入 | 圖表設定改 `.razor.js` |
| `Components/Pages/ChartEvents.*` | `/chart-events` 事件標記管理：新增（日期、標題、說明、股票代號可空白）、**編輯**（按清單的「編輯」把事件帶回上方表單，「儲存修改」／「取消編輯」）與刪除（按兩次確認）；清單顯示全部事件 | |
| `Repositories/Implements/ChartEventRepository.cs` | `ChartEvent` 讀寫（新增、`UpdateAsync` 修改、刪除、`GetForStocksAsync` = 全部股票的事件 + 指定股票的事件）；`GetForStocksOrEmptyAsync` 失敗回傳空清單（事件只是附加顯示） | |
| `Services/ChartEventAligner.cs` | 事件日期對齊到圖表的下一個交易日（範圍外不畫）並算當天加權指數漲跌幅（`TwiiChangePct`）與事件日當天美股費半漲跌幅（`SoxChangePct`），純計算；兩個圖表頁在畫圖前呼叫 | 對齊規則（**先問使用者**） |
| `Components/Pages/PatternScan.*` | `/pattern-scan` 型態掃描：**緊湊卡片式版面**（使用者提供「K線型態掃描」參考圖，貼合視窗寬度〔`fluid-page`〕）。標題列右側：「開始掃描」＋「⚙ 設定」跳窗（**附圖設定**〔`ChartDisplayOptions` 膠囊樣式〕與**掃描選項**〔每頁筆數、額外觀察天數、還原股價〕；點窗外收起）。第一排 市場設定（市場別＝下拉〔目前只有上市〕、產業分類〔**全部產業**／自訂股票代號／各產業別，掃描時才取代號，只有「自訂股票代號」顯示代號輸入框〕、**自訂範圍＝下拉〔不限／近 20／60／120 日／自訂日期〕，限制型態成立日**、**成交量範圍**〔下限：不限／≥500／1,000／3,000／5,000／10,000 張／自訂〕）｜型態設定（**型態下拉含「多型態」**〔預設；每個型態各用自己的參數一起掃〕）｜（型態設定：型態、**型態強度 ≥ 滑桿**、**突破條件**〔前 5／10／20／60 日高低〕、K線週期〔停用〕）｜技術條件（均線多頭排列、RSI 範圍、MACD 柱狀圖、KD 黃金交叉，全是下拉、預設不限）；第二排型態參數（**可收折，預設收折**；選單一型態時自動帶入預設值；**每個型態的參數右側附型態範例（跟著收折）**；**選「多型態」時先勾選要掃描的型態，有勾選的才顯示參數與範例，掃描也只掃有勾選的**；勾選的進階設定（要求先下跌／成交量放大）各自一整列；依參數定義自動產生，勾選參數與其數值框成一組〔`PatternParameterLayout`〕，flex 換行排列）＋小型態範例卡（230px）；選「多型態」時改顯示一行說明。結果：統計列（符合筆數、型態、**多頭型態／空頭型態的筆數與占比**（使用者提供的範例樣式，各觀察日勝率在滑過小卡的提示文字））、**小卡篩選 全部／多頭型態／空頭型態（含筆數），同一列最右依序為上一頁／下一頁、排序（型態日期／股票代號／N 日報酬高低）、檢視切換（純 K 線圖／K 線圖在左＋資料列表在右〔日期、收盤、漲跌、成交量，型態日標色〕）**、小卡（標題 `#N 代號 簡稱 型態名稱 多頭／空頭`；欄數隨寬度，每張至少 460px，圖表用 `ResizeObserver` 跟著容器）。**參考圖有但沒有對應功能的欄位（型態強度、突破條件、K線週期、均線多頭排列、RSI 範圍、MACD 柱狀圖、KD 黃金交叉）放著但停用**；排除漲跌停、即時概覽、綜合評分不做（使用者指定） | 小卡與預覽圖改 `.razor.js` |
| `Components/Pages/StockUpdate.razor(.css)` | `/stock-update` 外殼：只放四個來源元件；**所有卡片樣式都在這個 `.razor.css`，以 `.dashboard-panel ::deep` 開頭**才套得到子元件 | 新增來源時加一個元件 |
| `Components/UpdateSources/*Section.razor(.cs)` | `/stock-update` 每個來源一個元件（`<section class="source-group">`）：`TwseSyncSection`（日線單檔／多檔、全市場日線回補〔2004 年起，可暫停續跑〕、三大法人逐日、股票清單、依產業別批次同步）、`FinMindSyncSection`（個股多年三大法人、除權除息）、`OilPriceApiSection`（Brent 均價、開啟 appsettings.json）、`YahooFinanceSection`（費半、加權指數、BZ=F）；離開頁面時各自取消進行中的同步 | 同步流程、錯誤訊息 |
| `Components/UpdateSources/SyncUi.cs` | 上面元件共用：停止確認視窗、產業別清單／代號讀取、同步式進度回報 `SyncUi.Progress<T>` | |
| `Components/Shared/StockIdDataList.razor` | 股票代號自動完成 `<datalist>` | |
| `Components/Shared/ChartDisplayOptions.razor(.css)` | 附圖、均線、指標參數的設定面板，**型態掃描**用膠囊樣式（使用者依版面圖指定）；**加權指數頁、技術圖表頁用 `Sidebar` 版型**（卡片＋⚙ 參數視窗＋≡ 收折，樣式在 `ChartPageShell.razor.css` 用 `::deep`，`SidebarTools` 接 `ChartToolsCard`）。膠囊樣式：附圖膠囊左側 ≡ 可拖曳調整堆疊順序（`Settings.MoveSubChart`，膠囊順序 = `SubChartOrder`）、MACD／KD／RSI 膠囊顯示目前參數並有 ⚙ 參數視窗（`IndicatorGroups`；點視窗外或按 Esc 收起，由 `ChartDisplayOptions.razor.js` 監聽）、均線膠囊依均線顏色上色（顏色與 `candle-chart.js` 的 `MA_LINES` 一致）、布林通道參數排在均線列；`HiddenSubCharts` 可隱藏不適用的附圖勾選；改動後 `OnChanged(指標是否改變)`。型態掃描頁把它放在右上角「⚙ 設定」跳窗裡 | 新增附圖／指標參數 |
| `wwwroot/js/candle-chart.js` | 共用繪圖（指數附圖 `sox`、`twii` 共用 `maKey` 取均線欄位）：事件標記函式（`EVENT_COLOR`、`eventMarkLineData`、`eventTooltipHtml`，技術圖表與比較頁共用）、`SUB_CHARTS`（附圖定義）、`MA_LINES`、`buildStackedOption`（K 線＋附圖堆疊）；頁面 `.razor.js` 以 `await import(... + import.meta.url 的 ?v=)` 載入 | 附圖外觀、新增附圖 |
| `Services/TwseApiClient.cs` | 證交所 API 呼叫與資料清洗（民國年、千分號）；T86／MI_QFIIS 依欄位名稱取值；`GetMarketDailyAsync`／`ParseMarketDaily`：MI_INDEX 某一天所有上市證券的收盤行情（依表格標題「每日收盤行情」與欄位名稱取值，漲跌欄的 HTML 轉正負號，沒成交的 `--` 略過；找不到表格或欄位丟例外，非交易日回傳空） | 證交所格式改變時（Fixtures `mi_index_*.json` 是 2004／2008／2015／2025 年的實際回應） |
| `Services/StockIdParser.cs` | 股票代號輸入拆解（逗號、全形逗號、頓號、空白、分號；轉大寫、去重）；`/stock-compare` 使用 | |
| `Services/PriceSyncService.cs` | 個股日線逐月同步（由本月往前、連續 3 個月無資料中斷、請求間隔 `Twse:RequestDelayMs`、可取消、進度回報），最後一次寫入 `StockDailyPrice`；`SyncManyAsync` 多檔依序同步（`/stock-update` 日線卡片可輸入 `006208,00981A` 這樣的多檔；某檔完全下載失敗即中斷整批） | |
| `Services/IndustryPriceSyncService.cs` | 依產業別（`StockList` 的「產業別」代碼，例如 24）批次同步日線：每檔由本月往前逐月抓到上市日（最多 480 個月）；可續跑（已完整月份〔最後交易日 ≥ 25 號且早於本月〕不重抓、`PriceSyncLog` 記錄已追溯到上市日）；任何下載錯誤立即停止整批（不當成沒資料）；間隔 `Twse:BatchRequestDelayMs`（預設 3 秒）；每檔抓完即寫入；`maxMonths` 可限制每檔往前幾個月（頁面有「近三個月」按鈕） | |
| `Services/IndustryPriceSyncRunner.cs` | 上面服務的背景執行者（**Singleton**，`Task.Run`，不綁頁面／連線；關閉分頁也繼續跑，網站程式關掉才中止）；`/stock-update` 訂閱 `Changed` 顯示進度 | |
| `Services/MarketDailySyncService.cs` | **逐日全市場日線同步**（MI_INDEX，一個請求 = 一天所有上市證券）：由新到舊、週末略過、每天寫入 `StockDailyPrice` 並記錄到 `DailyMarketSyncLog`（規則同三大法人 `NeedsCheck`：查過有資料不再查、假日隔天再確認後不再查）；今天 15:00 前不查今天；遇錯立即停止；`BackfillAsync`（2004-02-11 起）、`SyncRecentAsync`（從最後有資料的日期補到今天）；間隔 `Twse:BatchRequestDelayMs` | |
| `Services/MarketDailySyncRunner.cs` | 全市場日線「**回補**」的背景執行者（**Singleton**，不綁頁面／連線）；可暫停、之後續跑；`/stock-update` 訂閱 `Changed` | |
| `Services/MarketDailyAutoUpdater.cs` | 開站自動補缺（`BackgroundService`）：啟動 20 秒後，若 `DailyMarketSyncLog` 已有資料（回補過）就背景執行**一鍵更新**；沒回補過不自動開始；`Twse:AutoUpdateMarketDaily = false` 關閉 | |
| `Services/CommandLineMode.cs` | 命令列模式（不啟動網站、不開瀏覽器，跑完結束）：`--update` = 一鍵更新到今天（同網頁）、`--backfill` = 全市場日線回補（Ctrl+C 暫停、再跑續跑）；結束碼 0 成功／1 有步驟失敗／2 中斷；`Program.cs` 在資料表初始化後依參數進入，並把日誌降到警告以上 | |
| `tools/update-data.bat`、`tools/backfill-daily.bat`、`tools/start-dashboard.bat` | 不開 Visual Studio 的啟動檔（需 .NET 8 SDK，工作目錄切到專案資料夾、讀同一份 `appsettings.json`／資料庫）：一鍵更新（`/silent` 結尾不等按鍵，可給 Windows 工作排程器）、全市場日線回補、啟動網站（自動開瀏覽器）；檔內文字用英文（避免中文亂碼），中文輸出由程式印 | |
| `Services/DailyUpdateService.cs` | **一鍵更新到今天**（第 5 步「上櫃日線」= `FinMindPriceSyncService.SyncStalledAsync`，FinMind 自成一組）：依序 ①全市場日線（`SyncRecentAsync`）②三大法人（從最後有資料的日期補到今天，最多 30 天）③加權指數 ④費半 ⑤Brent 原油 BZ=F（`YahooOilSyncService`，Yahoo 各一次請求）⑥上櫃日線 ⑦FinMind 財報與籌碼（`Services/FinMindDailyUpdate.cs`：除權除息／股利／EPS／損益＋所有 `IFinMindDatasetSync`；略過規則 `IFinMindDatasetSync.FreshSince`，月營收每月 11 日起一輪、財報與除權除息每季一輪〔`Services/ReleaseCalendar.cs`〕，本益比／融資融券／股權分散表 7 天；達額度即停、下次接著做）；證交所兩步、Yahoo 三步、FinMind 兩步各自一組，組內出錯就略過同組後面的（不重試），另一組照常；取消後其餘步驟略過 | |
| `Services/DailyUpdateRunner.cs` | 一鍵更新的背景執行者（**Singleton**，不綁頁面／連線） | |
| `Services/TwseSyncGate.cs` | 證交所背景同步「一次只跑一個」的閘門（**Singleton**）：回補、一鍵更新、依產業別批次三個 Runner 都用它；別的在跑時 `/stock-update` 的開始按鈕停用並說明原因 | |
| `Components/UpdateSources/DailyUpdateSection.razor(.cs)` | `/stock-update` 最上方的「一鍵更新」卡片：進度、各步驟結果清單（✅❌⏭） | |
| `Services/InstitutionalSyncService.cs` | 三大法人逐日同步（T86 買賣超＋MI_QFIIS 外資持股），寫入 `InstitutionalDaily`、記錄 `InstitutionalSyncLog` | |
| `Services/FinMindApiClient.cs` | FinMind API（匿名、無 Token）：個股三大法人買賣超（每日多列合併）、外資持股；`ip banned`／402 丟 `FinMindBlockedException` | FinMind 格式改變時 |
| `Services/FinMindDatasetClient.cs`、`Services/FinMindDatasetSync.cs`（`FinMindDatasetSyncBase`：逐檔同步共用流程）、`Services/MonthRevenueSyncService.cs`／`FinancialStatementSyncServices.cs`（資產負債表、現金流量表）／`ValuationSyncService.cs`／`MarginSyncService.cs`／`HoldingLevelSyncService.cs`、`Repositories/Implements/StockMonthRevenueRepository.cs`／`StockFinancialRepository.cs`／`StockValuationRepository.cs`／`StockMarginRepository.cs`／`StockHoldingLevelRepository.cs`／`FinMindSyncLogRepository.cs`、`Models/Entities/Stock{MonthRevenue,FinancialItem,ValuationDaily,MarginDaily,HoldingLevel}Entity.cs` | FinMind 其他資料集：`TaiwanStockMonthRevenue`→`StockMonthRevenue`、`TaiwanStockBalanceSheet`→`StockBalanceSheet`、`TaiwanStockCashFlowsStatement`→`StockCashFlow`（現金流量是年初累計）、`TaiwanStockPER`→`StockValuationDaily`、`TaiwanStockMarginPurchaseShortSale`→`StockMarginDaily`、`TaiwanStockHoldingSharesPer`→`StockHoldingLevel`；每檔 1 個請求、進度記在 `FinMindSyncLog`；`FinMindBackfillRunner` 依序呼叫所有 `IFinMindDatasetSync`（略過幾天內已同步的） | FinMind 欄位改版、新增資料集 |
| `Services/FinMindSyncService.cs` | FinMind 逐檔同步，寫入 `InstitutionalDaily`、記錄 `FinMindSyncLog` | |
| `Services/FinMindPriceApiClient.cs`／`FinMindPriceSyncService.cs` | FinMind `TaiwanStockPrice` 日線（含上櫃）：欄位對應 `StockDailyPrice`；同步只補資料庫最後一天之後，每檔 1 個請求 | FinMind 格式改變、上櫃補資料行為 |
| `Services/OilPriceApiClient.cs` | oilpriceapi.com：Brent `past_year`（每天一筆當日均價 `daily_average`）；API Key 來自 `OilPrice:ApiKey`（錯誤訊息不可含 Key） | oilpriceapi 格式改變時 |
| `Services/YahooOilSyncService.cs` | Yahoo Brent 期貨 `BZ=F` 同步（暫時的比較用）：借用 `IMarketIndexApiClient` 一次取回 2007-07-30 起的日線，只存**收盤價**到 `OilPriceDaily`（代號 `BRENT_YAHOO_BZF`，與 oilpriceapi 的 `BRENT_CRUDE_USD` 分開） | |
| `Services/OilPriceSyncService.cs` | 原油同步：一次請求寫入 `OilPriceDaily`（同日覆蓋，舊資料不刪） | |
| `Repositories/Implements/OilPriceRepository.cs` | `OilPriceDaily` 讀寫；`OilPriceRepositoryExtensions.GetAllOrEmptyAsync` 失敗回傳空清單 | |
| `Services/MarketIndexApiClient.cs` | Yahoo Finance chart API（非官方、免金鑰）：指數日線 OHLC（費半 `^SOX`、加權指數 `^TWII`）；必須用 `period1/period2`（`range=max` 會降成月線）；日期取時間戳 UTC 日期，價格四捨五入到小數 2 位 | Yahoo 格式改變時 |
| `Services/MarketIndexSyncService.cs` | 費半（`SyncSoxAsync`：2020-01-01 起，Yahoo `^SOX`）與加權指數（`SyncTwiiAsync`：**1997-07-02 起**，Yahoo `^TWII`，代號 `TWII`）同步：資料庫歷史還不夠早時一次請求取回全部，歷史完整後每次只補最後一筆往前 30 天；寫入 `MarketIndexDaily`（同日覆蓋，舊資料不刪）；加權指數資料供「加權指數」附圖使用 | |
| `Repositories/Implements/MarketIndexRepository.cs` | `MarketIndexDaily` 讀寫；`MarketIndexRepositoryExtensions.GetAllOrEmptyAsync` 失敗回傳空清單 | |
| `Services/LocalPathOpener.cs` | 在執行網站的電腦上開啟 `appsettings.json`（Windows 用記事本、Mac `open -t`、Linux `xdg-open`）或其資料夾；只開固定路徑，不接受使用者輸入（原油卡片的按鈕用） | |
| `Services/StockPerformanceService.cs` | 滾動報酬率計算 | 報酬率公式（**先問使用者**） |
| `Services/Patterns/ICandlePattern.cs` | 型態介面：參數定義、判斷、範例 K 線 | |
| `Services/Patterns/*Pattern.cs` | 各型態（看漲吞沒、晨星、紅三兵／黑三兵）的方向、參數、預設值、判斷、範例 | 判斷條件與預設值（**先問使用者**） |
| `Services/Patterns/PatternFilters.cs` | 共用條件（先下跌／先上漲、量增）與範例 K 線輔助 | |
| `Services/Patterns/TechnicalIndicators.cs` | 技術指標（SMA、MACD、KD、RSI）純計算 | 新增指標時（補測試） |
| `Services/PatternScanService.cs` | 掃描：讀完整日線 → 判斷 → 切小卡範圍、均線、三大法人（`ApplyInstitutional`）、之後報酬、勝率；`ScanManyAsync` 一次掃多個型態（多型態，每筆帶 `PatternKey`／`PatternName`／`IsBullish`，勝率 `ComputeWinRatesPerMatch` 依每筆方向）；`ScanAsync`＝單一型態；`InDateRange` 自訂範圍 | |
| `Services/ScanRequestBuilder.cs` | 把 `PatternScanState`（下拉選單與輸入框原文）轉成掃描參數 `ScanRequest` 並檢查輸入（錯誤訊息文字在這）；型態掃描頁與回測頁共用 | 掃描設定的轉換與驗證 |
| `Services/BacktestService.cs`／`Models/Backtest/BacktestModels.cs` | 回測：用 `ScanManyAsync`（小卡範圍 0）取多頭訊號與完整日線 → `SimulateTrade` 單筆模擬 → 績效、累積報酬曲線、報酬分布、逐年績效（`Simulate` 為純計算） | 進出場規則、成本、績效定義 |
| `Services/CapitalSimulator.cs` | 回測的資金模擬：挑出實際執行的交易（持股上限、資金、同日依強度）、算股數與損益、每日總資產曲線、年化與最大回落 | 資金模擬規則 |
| `Services/BacktestState.cs` | 回測頁的畫面狀態（Scoped）：持有天數、停損停利、反向出場、券商折扣、排序分頁、結果；訊號設定沿用 `PatternScanState`；各出場條件各有啟用旗標 | |
| `Components/Pages/Backtest.razor(.cs/.css/.js)` | `/backtest` 策略回測頁：訊號設定（`ScanSignalSettings`）＋進出場規則（各條件可獨立啟用）＋交易成本＋資金模擬（未啟用時淡色）、績效摘要小卡、累積報酬曲線與報酬分布（ECharts）、逐年績效、交易清單（可連到技術圖表） | 回測頁版面與互動 |
| `Components/Shared/ScanSignalSettings.razor(.cs/.css/.js)` | 訊號設定區（產業／股票、型態與參數與範例預覽、成立日範圍、成交量、強度、突破、技術條件、還原股價）；型態掃描頁與回測頁共用，讀寫 `PatternScanState`；型態範例圖用 `candle-chart.js` 的 `patternCandleSeries` | 訊號設定介面 |
| `Services/Ml/FeatureBuilder.cs` | **機器學習特徵（唯一實作）**：每個交易日的 39 個比例特徵（報酬、K 棒、均線、波動、量、RSI／MACD／KD、大盤）；`Version` 與 `Names`（順序）是和 Python／模型的約定 | 新增或修改特徵（**先問使用者**；改了要升 `Version`） |
| `Services/Ml/FeatureExportService.cs`、`Repositories/*/FeatureStoreRepository.cs` | 匯出訓練資料到獨立的 SQLite（`ml/data/*.db`：`Features`＋`Meta`）；標籤用 `BacktestService.SimulateTrade` 算（與回測同一套成本） | 匯出欄位、取樣方式 |
| `Services/Ml/ModelCatalog.cs`、`OnnxModelScorer.cs` | 讀 `ml/models/*/meta.json`＋`model.onnx`（檢查特徵版本）；ONNX Runtime 打分（依 meta 的特徵清單、缺值填補、標準化） | 模型約定（與 `ml/stockml/exporter.py` 一致） |
| `Services/Ml/ModelSignalService.cs` | 模型當回測訊號：單獨（逐日打分、門檻、冷卻）／型態＋模型（過濾型態訊號） | 訊號規則 |
| `Services/Ml/MlUiLauncher.cs`、`MlPaths.cs`、`MlLabState.cs`、`CandleLoader.cs` | 從網站啟動／停止 Python 訓練介面（`ml/start-ml-ui.*`）、資料夾設定（`Ml:*`）、頁面狀態、讀（還原）日線 | |
| `Components/Pages/MlLab.*` | `/ml-lab` 機器學習頁：匯出特徵（沿用 `ScanSignalSettings` 的範圍）、啟動訓練介面、資料集與模型清單 | |
| `ml/` | **Python 訓練端（Streamlit）**：`app.py`、`views/`（資料集／訓練／評估與匯出／模型庫）、`stockml/`（`data`、`splits`、`metrics`、`exporter`、`theme`、`llm_report`＝產生「複製給 LLM 判斷」的報告文字、`trainers/`）、`make_demo_data.py`、`make_test_fixture.py`、`tests/`（pytest）；已排除於主專案編譯 | 新增模型類型＝寫 `Trainer` 子類別並加進 `trainers/__init__.py` |
| `Services/PatternScanState.cs` | 型態掃描頁的畫面狀態（Scoped）：產業分類、自訂日期範圍、型態（`PatternKeyAll`）、結果篩選；附圖／均線／指標設定在 `Display`（`ChartDisplaySettings`） | 新增要保留的輸入時 |
| `Services/ChartDisplaySettings.cs` | 附圖選項、顯示順序（`SubChartOrder`，預設 = `SubChartOptions` 順序，技術圖表頁 `MoveSubChart` 拖曳重排）、均線選項與預設、指標參數 | 新增附圖時加到 `SubChartOptions` |
| `Services/StockChartService.cs` | 技術圖表資料：完整日線算指標，取最近 N 根（`SetWindow`，0 = 全部），填三大法人；`CountToInclude` 確保標示日在範圍內 | |
| `Repositories/Implements/StockPriceRepository.cs` | `StockDailyPrice` 唯一讀寫入口；另實作 `IPriceCoverageRepository`（各月最後交易日、`PriceSyncLog` 的「已追溯到上市日」、`DailyMarketSyncLog` 逐日全市場同步紀錄） | 新查詢 |
| `Repositories/Implements/StockNameRepository.cs` | 股票名稱（合併 `StockList` ＋ `StockNameList`）；另實作 `IIndustryRepository`（產業別清單〔代碼統一兩位數、名稱對照在 `Models/IndustryOption.cs` 的 `IndustryNames`〕、依產業別查代號，忽略前導 0 與欄位空白；另有特別的「ETF」選項 = `StockNameList` 中代號以 00 開頭者（使用者指定的判斷依據），需先按過「更新股票清單」） | |
| `Repositories/Implements/InstitutionalRepository.cs` | `InstitutionalDaily`／`InstitutionalSyncLog`／`FinMindSyncLog` 讀寫 | |
| `Services/FinMindDividendApiClient.cs`、`Services/FinMindEpsApiClient.cs`、`Services/DividendReport.cs`、`Components/Pages/ValueScan.razor(.cs/.css)`、`Services/ValueScanner.cs`／`ValueScanService.cs`／`ValueScanState.cs`（潛力掃描頁 `/value-scan`：EPS、平均股利、收盤、22／30 倍價、預計報酬）、`Services/FinMindBackfillRunner.cs`（FinMind 全部股票「繼續回補」背景執行者：除權除息→三大法人；會員回補用 `Services/FinMindTokenHandler.cs` 的 AsyncLocal 帶使用者當次輸入的 Token）、`Services/ValueBacktestService.cs`／`ValueBacktestState.cs`、`Components/Pages/ValueBacktest.razor(.cs/.css)`（潛力回測 `/value-backtest`：Q4 進場、重用 `ValueScanner.Build`；與 `BacktestService.Finish`／`BuildTrade` 共用統計，圖表共用 `Backtest.razor.js`）、`Services/HistoricalValuation.cs`（歷史本益比／殖利率區間估價）、`Repositories/Implements/StockDividendRepository.cs`／`StockEpsRepository.cs`、`Models/Entities/StockDividendEntity.cs`／`StockEpsEntity.cs` | 個股除權息資訊：FinMind `TaiwanStockDividend`（股利政策表）→ `StockDividendPolicy`（每個股利所屬期間一列：現金／股票股利、除息日、除權日）；FinMind `TaiwanStockFinancialStatements`（只取 `type=EPS`）→ `StockQuarterEps`（單季 EPS）；同一個請求另取營收、營業毛利、營業利益、稅後淨利（`IncomeAfterTaxes`）→ `StockQuarterIncome`（`FinMindEpsApiClient.ParseIncome`、`StockIncomeRepository`；舊資料要勾「重新完整下載」才會補）；`StockCorporateActionSyncService` 每檔多兩個請求（股利、EPS＋損益）寫入；`DividendReport`（純函式）算歷史表（每年 Q1~Q4＋合計、殖利率）與 K 線標記；畫面在 `Components/Shared/StockDetailPanel.razor(.css)`（K 線正下方的個股詳細：資訊小卡一列〔股利法 `DividendReport.BuildPriceRange`、本益比法 `Services/PeValuation.cs`；開關互斥〕＋股利政策／盈餘／月營收／三率／資產負債表／現金流量表 tab，盈餘用 `Services/EpsReport.cs`、資產負債表／現金流量表用 `Services/FinancialReport.cs`（科目先比英文代號再比中文原名；現金流量年初累計相減成單季）、月營收／三率用 `Services/RevenueReport.cs`（月增／年增／累計；三率 = 毛利／營業利益／淨利 ÷ 營收，單季）；經 `ChartPageShell`／`ChartTerminalSurface` 的 `Below` 槽放進技術圖表頁，類名 `dp-`）與 `MiniChart.razor(.js/.css)`＋`Services/DetailChartOptions.cs`（兩個 tab 上方的圖表：股利＝每年現金／股票股利堆疊直條＋殖利率／配發率折線；盈餘＝每年一條、四季堆疊的 EPS 直條＋全年年增率折線；月營收＝最近 60 個月直條（億元）＋年增率／月增率折線；三率＝最近 20 季三條折線；列表預設收折，按鈕展開）與 `DividendCard.razor(.css)`（股利政策 tab 的表，類名 `dc-`；兩者都加前綴避免與終端版面撞名）、`StockChart.razor.js` 的 `markPoint` | 欄位對應、季別／殖利率算法 |
| `Repositories/StockNameRepositoryExtensions.cs` | 顯示用名稱查詢，失敗回傳 null／空字典 | |
| `Repositories/DatabaseInitializer.cs` | 啟動時 `CREATE TABLE IF NOT EXISTS`（Schema 在此） | 新增資料表 |
| `wwwroot/app.css` | 全域：色彩變數、版面、側邊欄、共用面板 `.panel-standard` | |
| `Components/Layout/NavMenu.razor.css` | 側邊欄**全部**樣式（深色漸層底、選取項目淡藍底＋左側藍色指示條、收合狀態；`app.css` 已不含側邊欄規則） | |
| `Components/Pages/*.razor.css` | 各頁 scoped CSS | |
| `docs/TODO.md` | 目前狀態：待辦（有編號與標記）、已知問題／限制、想法；**每次 commit 時同步更新** | 每次 commit |
| `appsettings.Example.json` | 設定範本（`appsettings.json` 被 gitignore） | 新增設定鍵時同步更新 |
| `tests/StockDashboard.Tests/` | xUnit：`TwseApiClient` 解析、報酬率計算、Repository（暫存 SQLite） | 改這些類別時補測試 |
| `tests/.../Fixtures/` | 證交所實際回應範例（測試與 `fake-twse.py` 共用） | 證交所格式改變時更新 |
| `tools/ui-snapshot.js` | UI 快照：擷取／比對 computed style 與截圖 | 新增頁面或互動狀態時加到 `STATES` |
| `tools/fake-twse.py`、`tools/make-test-db.py` | 假證交所（含 FinMind 端點）伺服器、確定性測試資料庫 | |

還原股價（型態掃描、技術圖表有「還原股價」開關（型態掃描預設還原〔使用者指定〕，技術圖表預設原始價）；`PatternScanService.ScanAsync`／`StockChartService.LoadAsync` 的 `adjusted` 參數用 `PriceAdjuster.ApplyToCandles` 還原完整日線後才判斷／算指標；小卡連結帶 `&adj=1`；`/stock-compare` 有開關，預設原始價，`StockPerformanceService` 的 `adjusted` 參數）：`Services/PriceAdjuster.cs`（比例還原純計算：係數 = 參考價 / 前收盤，除權息日之前的 OHLC 與漲跌價差連乘）、`StockPriceService`（`isAdjusted` 才套用）、`StockExRightEvent` 表（**不是 `StockCorporateAction`：使用者的 stock.db 已有同名但欄位不同的表**）與 `StockCorporateActionRepository`、`StockCorporateActionSyncService`（逐檔、封鎖即停）＋`FinMindCorporateActionApiClient`（FinMind `TaiwanStockDividendResult`：`before_price` → PreClose、`reference_price`（無則 `after_price`）→ RefPrice，2003 年起整段一次取回；`/stock-update` 有同步卡片）。
主專案 `StockDashboard.csproj` 在 repo 根目錄，**已排除 `tests/**`、`tools/**`、`ml/**`**（否則會把測試碼編進網站）；新增資料夾若不屬於網站也要排除。
