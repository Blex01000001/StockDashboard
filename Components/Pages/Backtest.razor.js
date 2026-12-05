// Backtest.razor.js：策略回測的累積報酬曲線與報酬分布圖 (ECharts 由頁面載入)
const UP = '#ef5350';     // 台股：漲紅
const DOWN = '#26a69a';   // 跌綠
const AXIS = '#8392A5';
const SPLIT = 'rgba(131, 146, 165, 0.15)';

const charts = new Map();   // 容器 id → { chart, observer }

function mount(id) {
    const dom = document.getElementById(id);
    if (!dom) return null;
    const old = charts.get(id);
    if (old && old.chart.getDom() === dom) return old.chart;
    if (old) release(id);
    const chart = echarts.init(dom);
    const observer = new ResizeObserver(() => chart.resize());
    observer.observe(dom);
    charts.set(id, { chart, observer });
    return chart;
}

function release(id) {
    const item = charts.get(id);
    if (!item) return;
    item.observer.disconnect();
    item.chart.dispose();
    charts.delete(id);
}

export function disposeAll() {
    [...charts.keys()].forEach(release);
}

export function renderCharts(equityDates, equityValues, histLabels, histCounts, histLoss) {
    const equity = mount('bt-equity');
    if (equity) {
        const dates = [...equityDates], values = [...equityValues];
        equity.setOption({
            animation: false,
            grid: { left: 52, right: 16, top: 16, bottom: 28 },
            tooltip: { trigger: 'axis', valueFormatter: v => v + '%' },
            xAxis: { type: 'category', data: dates, axisLine: { lineStyle: { color: AXIS } }, axisLabel: { color: AXIS } },
            yAxis: { type: 'value', axisLabel: { color: AXIS, formatter: '{value}%' }, splitLine: { lineStyle: { color: SPLIT } } },
            dataZoom: [{ type: 'inside' }],
            series: [{
                type: 'line', data: values, showSymbol: false, lineStyle: { color: UP, width: 1.5 },
                areaStyle: { color: 'rgba(239, 83, 80, 0.12)' },
                markLine: { silent: true, symbol: 'none', label: { show: false }, lineStyle: { color: AXIS, type: 'dashed' }, data: [{ yAxis: 0 }] }
            }]
        }, true);
    }

    const hist = mount('bt-hist');
    if (hist) {
        const labels = [...histLabels], counts = [...histCounts], loss = [...histLoss];
        hist.setOption({
            animation: false,
            grid: { left: 44, right: 16, top: 16, bottom: 46 },
            tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' }, valueFormatter: v => v + ' 筆' },
            xAxis: { type: 'category', data: labels, axisLine: { lineStyle: { color: AXIS } }, axisLabel: { color: AXIS, rotate: 45, fontSize: 10 } },
            yAxis: { type: 'value', axisLabel: { color: AXIS }, splitLine: { lineStyle: { color: SPLIT } } },
            series: [{
                type: 'bar', barCategoryGap: '15%',
                data: counts.map((c, i) => ({ value: c, itemStyle: { color: loss[i] ? DOWN : UP } }))
            }]
        }, true);
    }
}
