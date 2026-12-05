// PatternScan.razor.js：繪製型態掃描的小卡 (型態範例預覽在 Components/Shared/ScanSignalSettings.razor.js)
// 小卡 = K 線區 (固定高度) + 0 ~ 多個附圖 (成交量 / MACD / KD / RSI / 三大法人 / 外資 / 投信 / 自營商) 依序疊在下方
// 附圖定義與組圖程式在 wwwroot/js/candle-chart.js (與技術圖表頁共用)

// 版本參數沿用本檔網址的 ?v=，讓共用檔也跟著更新 (避免瀏覽器沿用快取中的舊版)
const { MA_LINES, SUB_CHARTS, buildStackedOption, stackedHeight, stackedBackground, patternCandleSeries } = await import('../../js/candle-chart.js' + new URL(import.meta.url).search);

// 小卡版面 (像素)：K 線區高度固定，每多一個附圖，小卡就增高一列
const LAYOUT = {
    top: 36,          // 上方留給均線圖例與觀察日標籤
    candleHeight: 150,
    subLegend: 18,    // 附圖上方的圖例列
    subHeight: 48,
    bottom: 26,       // 最下方的日期標籤
    left: 48,
    right: 12
};

// 小卡高度：K 線區 + 每個附圖列 (費半列加高，見 candle-chart.js 的 heightScale)
export function cardHeight(subs) {
    return stackedHeight(LAYOUT, subs);
}

let cardCharts = [];

// 小卡與預覽的寬度跟著容器 (視窗寬度、欄數改變) 自動調整；每個圖表各一個 ResizeObserver，釋放圖表時一併取消
const observers = new Map();
function observeResize(chart, dom) {
    const observer = new ResizeObserver(() => chart.resize());
    observer.observe(dom);
    observers.set(chart, observer);
}
function release(chart) {
    observers.get(chart)?.disconnect();
    observers.delete(chart);
    chart.dispose();
}

// 離開頁面時釋放所有圖表
export function disposeAll() {
    cardCharts.forEach(release);
    cardCharts = [];
}

// 換頁或重新掃描時，先釋放上一批小卡圖表，避免記憶體累積
// visibleMas：預設顯示的均線名稱 (例如 ['MA5','MA20'])；其他均線仍在圖例中 (灰色)，點一下可單張顯示
// horizons：觀察天數 (例如 [5, 10, 20, 60])，在型態成立日之後第 N 根 K 棒畫淡色直線
// subCharts：要疊在 K 線下方的附圖，依序排列，例如 ['volume', 'macd']
// settings：指標參數 (RSI 的圖例名稱會用到)
export function renderPatternCards(cards, visibleMas, horizons, subCharts, settings) {
    cardCharts.forEach(release);
    cardCharts = [];
    const subs = (subCharts || []).filter(s => SUB_CHARTS[s]);
    const selected = Object.fromEntries(MA_LINES.map(m => [m.name, (visibleMas || []).includes(m.name)]));
    for (const card of cards) {
        const dom = document.getElementById(card.containerId);
        if (!dom) continue;
        dom.style.height = cardHeight(subs) + 'px';   // 先設定高度再建立圖表
        dom.style.backgroundImage = stackedBackground(LAYOUT, subs);   // 各附圖列的淡底色
        const chart = echarts.init(dom);
        const option = buildCardOption(card.candles, card.signalIndex, card.barCount, horizons || [], subs, settings || {});
        option.legend[0].selected = selected;
        chart.setOption(option);
        observeResize(chart, dom);
        cardCharts.push(chart);
    }
}

// ── 小卡 ──
function buildCardOption(candles, signalIndex, barCount, horizons, subs, settings) {
    const signalDate = candles[signalIndex]?.date;
    return buildStackedOption({
        candles, subs, settings, layout: LAYOUT,
        mainSeries: patternCandleSeries(candles, signalIndex, barCount, horizons),
        tooltipTitle: c => `${c.date}${c.date === signalDate ? '（型態成立）' : ''}`,
        dateFormatter: d => d.slice(5),
        maLegend: { top: 0, right: 8 }
    });
}
