// Holdings.razor.js：持股損益的累積損益曲線 (ECharts 由頁面載入)
const AXIS = '#8392A5';
const SPLIT = 'rgba(131, 146, 165, 0.15)';

let current = null;   // { chart, observer }

export function dispose() {
    if (!current) return;
    current.observer.disconnect();
    current.chart.dispose();
    current = null;
}

export function renderCurve(dates, values) {
    const dom = document.getElementById('holding-curve');
    if (!dom) return;
    if (!current || current.chart.getDom() !== dom) {
        dispose();
        const chart = echarts.init(dom);
        const observer = new ResizeObserver(() => chart.resize());
        observer.observe(dom);
        current = { chart, observer };
    }
    const x = [...dates], y = [...values];
    current.chart.setOption({
        animation: false,
        grid: { left: 70, right: 16, top: 16, bottom: 28 },
        tooltip: { trigger: 'axis', valueFormatter: v => Number(v).toLocaleString() + ' 元' },
        xAxis: { type: 'category', data: x, axisLine: { lineStyle: { color: AXIS } }, axisLabel: { color: AXIS } },
        yAxis: { type: 'value', scale: true, axisLabel: { color: AXIS, formatter: v => Math.abs(v) >= 10000 ? (v / 10000).toFixed(1) + ' 萬' : v }, splitLine: { lineStyle: { color: SPLIT } } },
        dataZoom: [{ type: 'inside' }],
        series: [{
            type: 'line', data: y, showSymbol: false, lineStyle: { color: '#ffd54f', width: 1.6 }, itemStyle: { color: '#ffd54f' },
            markLine: { silent: true, symbol: 'none', label: { show: false }, lineStyle: { color: AXIS, type: 'dashed' }, data: [{ yAxis: 0 }] }
        }]
    }, true);
}
