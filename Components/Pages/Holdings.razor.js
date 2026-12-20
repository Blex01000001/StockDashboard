// Holdings.razor.js：持股損益的累積損益曲線 (ECharts 由頁面載入)
const AXIS = '#8392A5';
const SPLIT = 'rgba(131, 146, 165, 0.15)';

let current = null;   // { chart, observer }
let pie = null;       // { chart, observer }
let assets = null;
let alloc = null;     // { chart, observer }    // { chart, observer }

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

const PALETTE = ['#5c8dff', '#ffd54f', '#b07cff', '#4dd0b0', '#ff8a65', '#7ed957', '#f06292', '#4fc3f7'];
const UP = '#ef5350', DOWN = '#26a69a';   // 台股：漲紅跌綠
let measureCtx;
const textWidth = (text, bold) => {
    measureCtx ??= document.createElement('canvas').getContext('2d');
    measureCtx.font = (bold ? 'bold ' : '') + '13px sans-serif';
    return measureCtx.measureText(text).width;
};
const fmt = v => Math.round(v).toLocaleString();
const fmtSigned = v => (v > 0 ? '+' : '') + fmt(v);
const axisMoney = v => Math.abs(v) >= 10000 ? (v / 10000).toFixed(v % 10000 === 0 ? 0 : 1) + ' 萬' : v;

const stackedByStock = p => p.mode === 'market' && p.stacks.length > 0;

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
    const liability = p.liability ? [...p.liability] : null;   // 有融資借款才有 (含應付利息)
    const pnlPct = [...p.pnlPct];
    const dividends = [...p.dividends], realized = [...p.realized], unrealized = [...p.unrealized], interest = [...p.interest];
    const layered = !stackedByStock(p) && (p.mode === 'pnl' || p.mode === 'assets');   // 總資產／總損益用分層堆疊
    const stacked = stackedByStock(p);
    const dca = p.dca ? { value: [...p.dca.value], invested: [...p.dca.invested], pnl: [...p.dca.pnl], shares: p.dca.shares ? [...p.dca.shares] : null } : null;
    const FAINT = 'rgba(131, 146, 165, 0.55)', FAINTER = 'rgba(131, 146, 165, 0.35)';   // 對照組：淡色細線
    const series = [];
    if (stacked) {
        p.stacks.forEach((s, k) =>
            series.push({ name: s.name, type: 'line', stack: 'mv', areaStyle: { opacity: 0.55 }, showSymbol: false, lineStyle: { width: 1 }, itemStyle: { color: PALETTE[k % PALETTE.length] }, data: [...s.data] }));
    } else if (p.mode === 'pnl') {
        // 分層堆疊 (已實現＋未實現＋股利，融資利息為負)；黃線是合計，虛線 0 為損益平衡
        const layer = (name, data, color) => ({ name, type: 'line', stack: 'pnl', areaStyle: { color, opacity: 0.4 }, showSymbol: false, lineStyle: { width: 0 }, itemStyle: { color }, data });
        series.push(layer('已實現', realized, '#5c8dff'), layer('未實現', unrealized, '#26c6da'), layer('股利', dividends, '#ffb74d'));
        if (interest.some(v => v > 0)) series.push(layer('融資利息', interest.map(v => -v), '#ab47bc'));
        series.push({
            name: '總損益', type: 'line', data: pnl, showSymbol: false, lineStyle: { color: '#ffd54f', width: 1.8 }, itemStyle: { color: '#ffd54f' },
            markLine: { silent: true, symbol: 'none', label: { show: false }, lineStyle: { color: AXIS, type: 'dashed' }, data: [{ yAxis: 0 }] }
        });
    } else if (p.mode === 'market') {
        series.push({ name: '持股市值', type: 'line', data: market, showSymbol: false, lineStyle: { color: '#5c8dff', width: 1.6 }, itemStyle: { color: '#5c8dff' }, areaStyle: { color: '#5c8dff', opacity: 0.18 } });
    } else {
        // 持股市值＋累積股利堆疊；有融資時市值拆成「自有」與「融資」兩層 (融資和股利一樣往上疊)，
        // 所以堆疊頂端 = 市值＋股利，會高過總資產 (黃線 = 頂端 − 融資)；虛線 = 淨投入本金
        const layer = (name, data, color) => ({ name, type: 'line', stack: 'ta', areaStyle: { color, opacity: 0.4 }, showSymbol: false, lineStyle: { width: 0 }, itemStyle: { color }, data });
        if (liability) series.push(layer('持股市值（自有）', market.map((v, i) => v - liability[i]), '#5c8dff'), layer('融資', liability, '#ab47bc'));
        else series.push(layer('持股市值', market, '#5c8dff'));
        series.push(layer('累積股利', dividends, '#ffb74d'));
        series.push({ name: '總資產', type: 'line', data: total, showSymbol: false, lineStyle: { color: '#ffd54f', width: 1.8 }, itemStyle: { color: '#ffd54f' } });
        series.push({ name: '淨投入本金', type: 'line', data: invested, showSymbol: false, lineStyle: { color: AXIS, width: 1.4, type: 'dashed' }, itemStyle: { color: AXIS } });
    }
    if (p.mode === 'pnl')
        series.push({ name: '總損益 %', type: 'line', yAxisIndex: 1, data: pnlPct, showSymbol: false, connectNulls: false, lineStyle: { color: '#ff8a65', width: 1.4, type: 'dotted' }, itemStyle: { color: '#ff8a65' } });
    if (dca && p.mode === 'pnl')
        series.push({ name: p.dca.name + '損益', type: 'line', data: dca.pnl, showSymbol: false, lineStyle: { color: FAINT, width: 1 }, itemStyle: { color: FAINT } });
    else if (dca && p.mode === 'assets') {
        series.push({ name: p.dca.name, type: 'line', data: dca.value, showSymbol: false, lineStyle: { color: FAINT, width: 1 }, itemStyle: { color: FAINT } });
        series.push({ name: p.dca.name + '投入', type: 'line', data: dca.invested, showSymbol: false, lineStyle: { color: FAINTER, width: 1, type: 'dashed' }, itemStyle: { color: FAINTER } });
    }
    // 當天數值顯示在圖上方 (和 K 線頁一樣：不用提示框，只留十字線)；預設最新一天，滑鼠移動時跟著，移開後回到最新一天
    const fieldsOf = i => {
        const cost = invested[i], gain = pnl[i];
        const pct = pnlPct[i];   // 分母 = 累計投入，和上方 KPI 報酬率一致
        const color = gain > 0 ? UP : gain < 0 ? DOWN : '#d1d4dc';
        const row1 = [
            { key: 'date', text: dates[i], color: '#fff', bold: true },
            { key: 'mv', text: `持股市值 ${fmt(market[i])}`, color: '#5c8dff' },
            { key: 'dv0', text: `累積股利 ${fmt(dividends[i])}`, color: '#ffb74d' },
            { key: 'ta', text: `總資產 ${fmt(total[i])}`, color: '#ffd54f' },
            { key: 'inv', text: `淨投入本金 ${fmt(cost)}`, color: '#a9b4c2' },
            ...(liability ? [{ key: 'debt', text: `融資 ${fmt(liability[i])}`, color: '#a9b4c2' }] : []),
            { key: 'pnl', text: `總損益 ${fmtSigned(gain)}${pct == null ? '' : '（' + (pct > 0 ? '+' : '') + pct.toFixed(2) + '%）'}`, color }
        ];
        const row2 = [];
        if (p.mode === 'pnl')
            row2.push({ key: 'l1', text: `已實現 ${fmtSigned(realized[i])}`, color: '#5c8dff' },
                { key: 'l2', text: `未實現 ${fmtSigned(unrealized[i])}`, color: '#26c6da' },
                { key: 'l3', text: `股利 ${fmtSigned(dividends[i])}`, color: '#ffb74d' },
                ...(interest.some(v => v > 0) ? [{ key: 'l4', text: `融資利息 ${fmtSigned(-interest[i])}`, color: '#ab47bc' }] : []));
        if (dca) {
            const dc = dca.invested[i], dp = dca.pnl[i];
            const dpct = dc > 0 ? dp / dc * 100 : null;
            row2.push({ key: 'dn', text: p.dca.name, color: FAINT },
                { key: 'dv', text: `資產 ${fmt(dca.value[i])}`, color: FAINT },
                { key: 'di', text: `投入 ${fmt(dc)}`, color: FAINT },
                // 股數用還原股價換算 (股利自動再投入，含再投入買到的股數)；均價 = 淨投入 ÷ 股數 (還原價基準)
                ...(dca.shares ? [{ key: 'ds', text: `持有 ${dca.shares[i].toLocaleString(undefined, { maximumFractionDigits: 1 })} 股`, color: FAINT },
                    { key: 'da', text: dca.shares[i] > 0 && dc > 0 ? `均價 ${(dc / dca.shares[i]).toFixed(2)}` : '均價 -', color: FAINT }] : []),
                { key: 'dr', text: dpct == null ? '報酬 -' : `報酬 ${dpct > 0 ? '+' : ''}${dpct.toFixed(2)}%`, color: FAINT });
        }
        const row3 = stacked ? p.stacks.map((st, k) => ({ key: 'st' + k, text: `${st.name} ${fmt(st.data[i])}`, color: PALETTE[k % PALETTE.length] })) : [];
        return [row1, row2, row3];
    };
    // 每個欄位固定寬度 (取所有日子最長的文字)，滑鼠移動時後面的欄位不會左右跳動
    const widths = {};
    for (let i = 0; i < dates.length; i++)
        for (const f of fieldsOf(i).flat()) widths[f.key] = Math.max(widths[f.key] ?? 0, textWidth(f.text, f.bold));
    const rich = {};
    const render = i => fieldsOf(i).filter(r => r.length).map(row => row.map(f => {
        const st = `r${f.color.replace(/[^0-9a-z]/gi, '')}${f.bold ? 'b' : ''}${f.key}`;
        rich[st] = { fill: f.color, width: Math.ceil(widths[f.key]) + 14, align: 'left', ...(f.bold ? { fontWeight: 'bold' } : {}) };
        return `{${st}|${f.text}}`;
    }).join('')).join('\n');
    const infoLines = 1 + (dca ? 1 : 0) + (stacked ? 1 : 0) + (p.mode === 'pnl' ? 1 : 0);
    const infoH = infoLines * 20 + 6;
    const showInfo = i => assets.chart.setOption({ graphic: [{ id: 'asset-info', type: 'text', style: { text: render(i), rich } }] });
    // 總損益視圖：右側副座標軸 = 總損益 %。兩軸的 0 對齊 (負的一側按同比例擴張)，0 線才會是同一條
    let zeroAligned = null;
    if (p.mode === 'pnl') {
        const ext = arr => arr.filter(v => v != null).reduce((e, v) => [Math.min(e[0], v), Math.max(e[1], v)], [0, 0]);
        const partial = [realized, unrealized, dividends, interest.map(v => -v)].reduce((acc, a) => {
            const prev = acc.length ? acc[acc.length - 1] : a.map(() => 0);
            acc.push(a.map((v, i) => prev[i] + v)); return acc;
        }, []);
        const eL = ext([...pnl, ...partial.flat(), ...(dca ? dca.pnl : [])]), eR = ext(pnlPct);
        const b1 = Math.max(eL[1], 1), b2 = Math.max(eR[1], 1);
        const k = Math.max(-eL[0] / b1, -eR[0] / b2);
        zeroAligned = { l: [-k * b1, b1], r: [-k * b2, b2] };
    }
    const last = dates.length - 1;
    assets.chart.setOption({
        animation: false,
        grid: { left: 70, right: p.mode === 'pnl' ? 50 : 16, top: infoH + (stacked ? 28 : 8), bottom: 28 },
        legend: { show: stacked || layered, data: undefined, top: infoH, textStyle: { color: '#d1d4dc' }, type: 'scroll' },
        graphic: [{ id: 'asset-info', type: 'text', left: 70, top: 4, silent: true, style: { text: render(last), rich, fontSize: 13, lineHeight: 20, fill: '#d1d4dc' } }],
        tooltip: { trigger: 'axis', showContent: false, axisPointer: { type: 'line', lineStyle: { color: AXIS, type: 'dashed' } } },
        xAxis: { type: 'category', data: dates, boundaryGap: false, axisLine: { lineStyle: { color: AXIS } }, axisLabel: { color: AXIS } },
        yAxis: [
            { type: 'value', scale: !layered && p.mode !== 'market', axisLabel: { color: AXIS, formatter: axisMoney }, splitLine: { lineStyle: { color: SPLIT } }, ...(zeroAligned ? { min: zeroAligned.l[0], max: zeroAligned.l[1] } : {}) },
            ...(zeroAligned ? [{ type: 'value', position: 'right', min: zeroAligned.r[0], max: zeroAligned.r[1], axisLabel: { color: '#ff8a65', formatter: v => v.toFixed(0) + '%' }, splitLine: { show: false } }] : [])
        ],
        dataZoom: [{ type: 'inside' }],
        series
    }, true);
    assets.chart.off('updateAxisPointer');
    assets.chart.off('globalout');
    assets.chart.on('updateAxisPointer', e => {
        const v = e.axesInfo?.[0]?.value;
        const i = typeof v === 'number' ? v : dates.indexOf(v);
        if (i >= 0 && i < dates.length) showInfo(i);
    });
    assets.chart.on('globalout', () => showInfo(last));
}

// 持股占比圓餅：items = [{ name, value }] (市值，由大到小)
export function renderAllocation(items) {
    const dom = document.getElementById('holding-allocation');
    if (!dom) return;
    if (!alloc || alloc.chart.getDom() !== dom) {
        if (alloc) { alloc.observer.disconnect(); alloc.chart.dispose(); }
        const chart = echarts.init(dom);
        const observer = new ResizeObserver(() => chart.resize());
        observer.observe(dom);
        alloc = { chart, observer };
    }
    const data = items.map((d, i) => ({ name: d.name, value: d.value, itemStyle: { color: PALETTE[i % PALETTE.length] } }));
    alloc.chart.setOption({
        animation: false,
        tooltip: { formatter: p => `${p.marker}${p.name}<br/>${Math.round(p.value).toLocaleString()} 元（占 ${p.percent}%）` },
        series: [{
            type: 'pie', radius: ['30%', '55%'], center: ['50%', '50%'], data,
            label: { color: '#d1d4dc', formatter: '{b}\n{d}%', lineHeight: 16 }, labelLine: { lineStyle: { color: AXIS } },
            itemStyle: { borderColor: '#1e222d', borderWidth: 2 }
        }]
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
