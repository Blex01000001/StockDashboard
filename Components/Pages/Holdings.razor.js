// Holdings.razor.js：持股損益的累積損益曲線 (ECharts 由頁面載入)
const AXIS = '#8392A5';
const SPLIT = 'rgba(131, 146, 165, 0.15)';

let current = null;   // { chart, observer }
let pie = null;       // { chart, observer }
let assets = null;    // { chart, observer }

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
        title: data.length ? undefined : { text: '尚無損益', left: 'center', top: 'center', textStyle: { color: AXIS, fontSize: 13 } },
        series: [{
            type: 'pie', radius: ['26%', '40%'], center: ['50%', '50%'], data,
            label: { color: '#d1d4dc', formatter: '{b}\n{d}%', lineHeight: 16 }, labelLine: { lineStyle: { color: AXIS } },
            itemStyle: { borderColor: '#1e222d', borderWidth: 2 }
        }]
    }, true);
}

const UP = '#ef5350', DOWN = '#26a69a';   // 台股：漲紅跌綠
const fmt = v => Math.round(v).toLocaleString();
const fmtSigned = v => (v > 0 ? '+' : '') + fmt(v);
const axisMoney = v => Math.abs(v) >= 10000 ? (v / 10000).toFixed(v % 10000 === 0 ? 0 : 1) + ' 萬' : v;

// 資產變化圖：p = { mode, dates, market, invested, assets, pnl, stacks }
export function renderAssets(p) {
    const dom = document.getElementById('holding-assets');
    if (!dom) return;
    if (!assets || assets.chart.getDom() !== dom) {
        if (assets) { assets.observer.disconnect(); assets.chart.dispose(); }
        const chart = echarts.init(dom);
        const observer = new ResizeObserver(() => chart.resize());
        observer.observe(dom);
        assets = { chart, observer };
    }
    const dates = [...p.dates];
    const market = [...p.market], invested = [...p.invested], total = [...p.assets], pnl = [...p.pnl];
    const stacked = p.mode === 'market' && p.stacks.length > 0;
    const dca = p.dca ? { value: [...p.dca.value], invested: [...p.dca.invested], pnl: [...p.dca.pnl] } : null;
    const FAINT = 'rgba(131, 146, 165, 0.55)', FAINTER = 'rgba(131, 146, 165, 0.35)';   // 對照組：淡色細線
    const series = [];
    if (stacked) {
        for (const s of p.stacks)
            series.push({ name: s.name, type: 'line', stack: 'mv', areaStyle: { opacity: 0.55 }, showSymbol: false, lineStyle: { width: 1 }, data: [...s.data] });
    } else if (p.mode === 'pnl') {
        series.push({
            name: '總損益', type: 'line', data: pnl, showSymbol: false, lineStyle: { color: '#ffd54f', width: 1.6 }, itemStyle: { color: '#ffd54f' },
            areaStyle: { color: '#ffd54f', opacity: 0.12 },
            markLine: { silent: true, symbol: 'none', label: { show: false }, lineStyle: { color: AXIS, type: 'dashed' }, data: [{ yAxis: 0 }] }
        });
    } else if (p.mode === 'market') {
        series.push({ name: '持股市值', type: 'line', data: market, showSymbol: false, lineStyle: { color: '#5c8dff', width: 1.6 }, itemStyle: { color: '#5c8dff' }, areaStyle: { color: '#5c8dff', opacity: 0.18 } });
    } else {
        series.push({ name: '持股市值', type: 'line', data: market, showSymbol: false, lineStyle: { width: 0 }, itemStyle: { color: '#5c8dff' }, areaStyle: { color: '#5c8dff', opacity: 0.18 } });
        series.push({ name: '總資產', type: 'line', data: total, showSymbol: false, lineStyle: { color: '#ffd54f', width: 1.8 }, itemStyle: { color: '#ffd54f' } });
        series.push({ name: '累積投入成本', type: 'line', data: invested, showSymbol: false, lineStyle: { color: AXIS, width: 1.4, type: 'dashed' }, itemStyle: { color: AXIS } });
    }
    if (dca && p.mode === 'pnl')
        series.push({ name: p.dca.name + '損益', type: 'line', data: dca.pnl, showSymbol: false, lineStyle: { color: FAINT, width: 1 }, itemStyle: { color: FAINT } });
    else if (dca && p.mode === 'assets') {
        series.push({ name: p.dca.name, type: 'line', data: dca.value, showSymbol: false, lineStyle: { color: FAINT, width: 1 }, itemStyle: { color: FAINT } });
        series.push({ name: p.dca.name + '投入', type: 'line', data: dca.invested, showSymbol: false, lineStyle: { color: FAINTER, width: 1, type: 'dashed' }, itemStyle: { color: FAINTER } });
    }
    assets.chart.setOption({
        animation: false,
        grid: { left: 70, right: 16, top: stacked ? 44 : 28, bottom: 28 },
        legend: { top: 0, textStyle: { color: '#d1d4dc' }, type: 'scroll' },
        tooltip: {
            trigger: 'axis',
            formatter: params => {
                const i = params[0].dataIndex;
                const cost = invested[i], gain = pnl[i];
                const pct = cost > 0 ? (gain / cost * 100) : null;
                const cls = gain > 0 ? UP : gain < 0 ? DOWN : '#d1d4dc';
                let html = `${dates[i]}<br/>持股市值：${fmt(market[i])}<br/>總資產：${fmt(total[i])}<br/>累積投入：${fmt(cost)}<br/>`
                    + `<span style="color:${cls}">總損益：${fmtSigned(gain)}${pct == null ? '' : '（' + (pct > 0 ? '+' : '') + pct.toFixed(2) + '%）'}</span>`;
                if (dca) {
                    const dc = dca.invested[i], dp = dca.pnl[i];
                    const dpct = dc > 0 ? dp / dc * 100 : null;
                    html += `<br/><span style="color:#8392A5">${p.dca.name}：資產 ${fmt(dca.value[i])}／投入 ${fmt(dc)}`
                        + (dpct == null ? '' : `／報酬 ${dpct > 0 ? '+' : ''}${dpct.toFixed(2)}%`) + '</span>';
                }
                if (stacked) {
                    html += '<hr style="border:0;border-top:1px solid #444;margin:4px 0"/>';
                    for (const q of params) if (q.value) html += `${q.marker}${q.seriesName}：${fmt(q.value)}<br/>`;
                }
                return html;
            }
        },
        xAxis: { type: 'category', data: dates, boundaryGap: false, axisLine: { lineStyle: { color: AXIS } }, axisLabel: { color: AXIS } },
        yAxis: { type: 'value', scale: p.mode !== 'market', axisLabel: { color: AXIS, formatter: axisMoney }, splitLine: { lineStyle: { color: SPLIT } } },
        dataZoom: [{ type: 'inside' }],
        series
    }, true);
}

export function dispose() {
    if (assets) { assets.observer.disconnect(); assets.chart.dispose(); assets = null; }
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
