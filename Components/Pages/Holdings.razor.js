// Holdings.razor.js：持股損益的累積損益曲線 (ECharts 由頁面載入)
const AXIS = '#8392A5';
const SPLIT = 'rgba(131, 146, 165, 0.15)';

let current = null;   // { chart, observer }
let pie = null;       // { chart, observer }

export function renderBreakdown(values) {
    const dom = document.getElementById('holding-breakdown');
    if (!dom) return;
    if (!pie || pie.chart.getDom() !== dom) {
        if (pie) { pie.observer.disconnect(); pie.chart.dispose(); }
        const chart = echarts.init(dom);
        const observer = new ResizeObserver(() => chart.resize());
        observer.observe(dom);
        pie = { chart, observer };
    }
    const names = ['已實現資本利得', '未實現資本利得', '股利'];
    const colors = ['#5c8dff', '#ffd54f', '#b07cff'];
    const data = names.map((name, i) => ({ name, value: Math.abs(values[i]), actual: values[i], itemStyle: { color: colors[i] } }))
        .filter(d => d.value > 0);
    pie.chart.setOption({
        animation: false,
        tooltip: {
            formatter: p => `${p.marker}${p.name}<br/>${(p.data.actual > 0 ? '+' : '') + Math.round(p.data.actual).toLocaleString()} 元（占 ${p.percent}%）`
        },
        legend: { bottom: 0, textStyle: { color: AXIS }, itemWidth: 10, itemHeight: 10 },
        title: data.length ? undefined : { text: '尚無損益', left: 'center', top: 'center', textStyle: { color: AXIS, fontSize: 13 } },
        series: [{
            type: 'pie', radius: ['48%', '72%'], center: ['50%', '45%'], data,
            label: { color: '#d1d4dc', formatter: '{d}%' }, labelLine: { lineStyle: { color: AXIS } },
            itemStyle: { borderColor: '#1e222d', borderWidth: 2 }
        }]
    }, true);
}

export function dispose() {
    if (pie) { pie.observer.disconnect(); pie.chart.dispose(); pie = null; }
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
