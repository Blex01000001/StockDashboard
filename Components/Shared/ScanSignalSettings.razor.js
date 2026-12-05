// ScanSignalSettings.razor.js：訊號設定的「型態範例」小圖 (參數旁的預覽，型態掃描與策略回測共用)
// 繪圖程式在 wwwroot/js/candle-chart.js (與結果小卡共用)

// 版本參數沿用本檔網址的 ?v=，讓共用檔也跟著更新 (避免瀏覽器沿用快取中的舊版)
const { AXIS_COLOR, SUB_CHARTS, patternCandleSeries } = await import('../../js/candle-chart.js' + new URL(import.meta.url).search);

const previewCharts = new Map();   // 型態範例：容器 id → 圖表 (多型態時每個型態一個)
const observers = new Map();

// 預覽的寬度跟著容器自動調整；每個圖表各一個 ResizeObserver，釋放圖表時一併取消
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
    previewCharts.forEach(release);
    previewCharts.clear();
}

// 型態範例：參數改變時重畫 (沿用同一個圖表實例；容器被收折或移除時一併釋放)
export function renderPreview(containerId, candles, signalIndex, barCount) {
    for (const [id, chart] of previewCharts) {
        if (!document.body.contains(chart.getDom())) { release(chart); previewCharts.delete(id); }
    }
    const dom = document.getElementById(containerId);
    if (!dom) return;
    let chart = previewCharts.get(containerId);
    if (chart && chart.getDom() !== dom) { release(chart); chart = null; }
    if (!chart) {
        chart = echarts.init(dom);
        observeResize(chart, dom);
        previewCharts.set(containerId, chart);
    }
    chart.setOption(buildPreviewOption(candles, signalIndex, barCount), true);
}

function buildPreviewOption(candles, signalIndex, barCount) {
    const dates = candles.map(c => c.date);
    const axisLine = { lineStyle: { color: AXIS_COLOR } };
    return {
        animation: false,
        grid: [{ left: 6, right: 6, top: 6, height: '68%' }, { left: 6, right: 6, top: '80%', height: '16%' }],
        xAxis: [
            { type: 'category', data: dates, axisLine, axisLabel: { show: false }, axisTick: { show: false } },
            { type: 'category', gridIndex: 1, data: dates, axisLine, axisLabel: { show: false }, axisTick: { show: false } }
        ],
        yAxis: [
            { scale: true, axisLine, axisLabel: { show: false }, splitLine: { show: false } },
            { gridIndex: 1, axisLabel: { show: false }, axisLine: { show: false }, splitLine: { show: false } }
        ],
        series: [
            patternCandleSeries(candles, signalIndex, barCount, []),
            { type: 'bar', xAxisIndex: 1, yAxisIndex: 1, data: candles.map(SUB_CHARTS.volume.bars) }
        ]
    };
}
