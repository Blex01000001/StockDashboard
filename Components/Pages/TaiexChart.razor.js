// TaiexChart.razor.js：加權指數頁 = 技術圖表的繪圖 (StockChart.razor.js) + 實用工具
//   ① 跳空缺口標記：尚未回補的缺口畫成延伸到右邊的支撐壓力帶 (缺口由 C# GapDetector 用完整歷史算好)
//   ② 區間測距：框選兩點，由 C# RangeMeasure 算漲跌與最大回撤，結果顯示在圖上的小卡
//   ③ 匯出：高解析 PNG、目前畫面的數據 CSV

// 版本參數沿用本檔網址的 ?v=，讓共用檔也跟著更新 (避免瀏覽器沿用快取中的舊版)
const search = new URL(import.meta.url).search;
const { renderStockChart, disposeChart } = await import('./StockChart.razor.js' + search);
const { UP, DOWN } = await import('../../js/candle-chart.js' + search);
export { disposeChart };

const BG = '#1e222d';
const GAP_UP = 'rgba(239, 83, 80, 0.16)', GAP_UP_LINE = 'rgba(239, 83, 80, 0.7)';      // 向上缺口：紅 (台股漲紅)
const GAP_DOWN = 'rgba(38, 166, 154, 0.16)', GAP_DOWN_LINE = 'rgba(38, 166, 154, 0.7)'; // 向下缺口：綠
const fmt = (v, digits = 2) => v == null ? '-' : Number(v).toLocaleString('en-US', { maximumFractionDigits: digits });
const signed = (v, digits = 2) => (v > 0 ? '+' : '') + fmt(v, digits);

// gaps：[{ date, isUp, bottom, top }] (null = 不顯示)；rulerOn：是否開啟區間測距
export function renderTaiex(containerId, label, candles, visibleMas, subCharts, settings, dotNetRef, events, gaps, rulerOn) {
    renderStockChart(containerId, label, candles, visibleMas, subCharts, settings, null, dotNetRef, events);
    const dom = document.getElementById(containerId);
    const chart = dom && echarts.getInstanceByDom(dom);
    if (!chart) return;
    applyGaps(chart, candles, gaps || []);
    setupRuler(chart, dom, !!rulerOn, dotNetRef);
}

// ── ① 跳空缺口帶 ──
// 缺口形成日在畫面左邊之前時，從畫面最左邊畫起；一律延伸到最右邊 (支撐／壓力帶)
function applyGaps(chart, candles, gaps) {
    if (candles.length === 0) return;
    const first = candles[0].date, last = candles[candles.length - 1].date;
    const data = gaps.filter(g => g.date <= last).map(g => {
        const color = g.isUp ? GAP_UP : GAP_DOWN, line = g.isUp ? GAP_UP_LINE : GAP_DOWN_LINE;
        return [
            {
                xAxis: g.date < first ? first : g.date, yAxis: g.bottom,
                itemStyle: { color, borderColor: line, borderWidth: 1, borderType: 'dashed' },
                label: { show: true, position: 'insideTopLeft', color: line, fontSize: 10, formatter: `${g.isUp ? '向上' : '向下'}缺口 ${fmt(g.bottom)}~${fmt(g.top)}` }
            },
            { xAxis: last, yAxis: g.top }
        ];
    });
    chart.setOption({ series: [{ id: 'main-candles', markArea: { silent: true, data } }] });
}

// ── ② 區間測距 (框選兩點) ──
function setupRuler(chart, dom, on, dotNetRef) {
    chart.off('brushEnd');
    hideRangeCard(dom);
    if (!on) return;   // 重畫時 setOption(option, true) 已清掉 brush 設定

    chart.setOption({
        brush: {
            xAxisIndex: 0, seriesIndex: 'none', brushType: 'lineX', brushMode: 'single', transformable: true, removeOnClick: true,   // seriesIndex: none = 框選不改變 K 棒外觀 (預設會把框內／框外的 K 棒變淡)
           
            brushStyle: { color: 'rgba(41, 98, 255, 0.18)', borderColor: '#2962ff', borderWidth: 1 }
        }
    });
    // 開啟「框選模式」：滑鼠在圖上拖曳就是框選 (滾輪縮放照常)
    chart.dispatchAction({ type: 'takeGlobalCursor', key: 'brush', brushOption: { brushType: 'lineX', brushMode: 'single' } });
    chart.on('brushEnd', async e => {
        const range = e.areas?.[0]?.coordRange;
        if (!range) { hideRangeCard(dom); return; }
        const n = chart.__info?.candles?.length ?? 0;
        const a = Math.max(0, Math.round(range[0])), b = Math.min(n - 1, Math.round(range[1]));
        if (n === 0 || b <= a) { hideRangeCard(dom); return; }
        try {
            const stats = await dotNetRef.invokeMethodAsync('MeasureRange', a, b);
            if (stats) showRangeCard(dom, chart, stats);
        } catch (err) { /* 連線中斷 (分頁關閉) 時略過 */ }
    });
}

function hideRangeCard(dom) { dom.querySelector('.range-card')?.remove(); }

function showRangeCard(dom, chart, s) {
    hideRangeCard(dom);
    const card = document.createElement('div');
    card.className = 'range-card';
    Object.assign(card.style, {
        position: 'absolute', left: '72px', top: '66px', zIndex: '7', minWidth: '230px', padding: '8px 12px',
        background: 'rgba(30, 34, 45, 0.94)', border: '1px solid #2962ff', borderRadius: '6px', color: '#d1d4dc', fontSize: '12px', lineHeight: '1.65'
    });
    const row = (text, color) => { const d = document.createElement('div'); d.textContent = text; if (color) d.style.color = color; card.append(d); return d; };
    const head = row(`區間 ${s.startDate} → ${s.endDate}（${s.tradingDays} 個交易日）`, '#fff');
    head.style.fontWeight = 'bold';
    const color = s.changePoints > 0 ? UP : s.changePoints < 0 ? DOWN : '#d1d4dc';
    row(`漲跌 ${signed(s.changePoints)} 點（${signed(s.changePct)}%）`, color);
    row(`收盤 ${fmt(s.startClose)} → ${fmt(s.endClose)}`);
    if (s.maxDrawdownPct != null) {
        row(`最大回撤 ${fmt(s.maxDrawdownPct)}%（${fmt(s.maxDrawdownPoints)} 點）`, DOWN);
        row(`高點 ${s.drawdownPeakDate} → 低點 ${s.drawdownTroughDate}`);
        row(`自低點修復 ${signed(s.reboundPct)}%`, s.reboundPct > 0 ? UP : '#d1d4dc');
    } else {
        row('區間內沒有回撤');
    }
    const note = row('收盤對收盤；交易日數含首尾', '#787b86');
    note.style.fontSize = '11px';
    const close = document.createElement('button');
    close.textContent = '×';
    close.title = '關閉';
    Object.assign(close.style, { position: 'absolute', right: '6px', top: '2px', background: 'none', border: 'none', color: '#8392a5', fontSize: '16px', cursor: 'pointer' });
    close.addEventListener('click', () => { hideRangeCard(dom); chart.dispatchAction({ type: 'brush', areas: [] }); });
    card.append(close);
    dom.append(card);
}

// ── ③ 匯出 ──
function download(blob, filename) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = filename;
    document.body.append(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

// 高解析 PNG (2 倍)：ECharts 畫布 (含均線、附圖、事件標記、缺口帶、資訊列) + 附圖的淡底色帶 (那是圖後面的 HTML 方塊，不在畫布內，這裡補畫)
export function exportPng(containerId, filename) {
    const dom = document.getElementById(containerId);
    const chart = dom && echarts.getInstanceByDom(dom);
    if (!chart) return Promise.resolve();
    const ratio = 2, w = dom.clientWidth, h = dom.clientHeight;
    return new Promise(resolve => {
        const img = new Image();
        img.onload = () => {
            const out = document.createElement('canvas');
            out.width = w * ratio;
            out.height = h * ratio;
            const ctx = out.getContext('2d');
            ctx.scale(ratio, ratio);
            ctx.fillStyle = BG;
            ctx.fillRect(0, 0, w, h);
            dom.querySelectorAll('.sub-bg-layer > div').forEach(band => {
                ctx.fillStyle = getComputedStyle(band).backgroundColor;
                ctx.beginPath();
                ctx.roundRect(band.offsetLeft, band.offsetTop, band.offsetWidth, band.offsetHeight, 8);
                ctx.fill();
            });
            ctx.drawImage(img, 0, 0, w, h);
            out.toBlob(blob => { if (blob) download(blob, filename); resolve(); }, 'image/png');
        };
        img.src = chart.getDataURL({ type: 'png', pixelRatio: ratio, backgroundColor: 'transparent' });
    });
}

// 目前畫面 (縮放後看得到的那一段) 的數據：K 線、均線、布林、各指標；整欄都沒有值的欄位不輸出
const CSV_COLUMNS = [
    ['date', '日期'], ['open', '開盤'], ['high', '最高'], ['low', '最低'], ['close', '收盤'], ['volume', '成交量'],
    ['ma5', 'MA5'], ['ma10', 'MA10'], ['ma20', 'MA20'], ['ma60', 'MA60'], ['ma120', 'MA120'], ['bollUpper', '布林上軌'], ['bollLower', '布林下軌'],
    ['volMa5', '量MA5'], ['volMa10', '量MA10'], ['dif', 'DIF'], ['macd', 'MACD'], ['osc', 'OSC'], ['k', 'K'], ['d', 'D'],
    ['rsiFast', 'RSI短'], ['rsiSlow', 'RSI長'], ['oil', '原油(oilpriceapi)'], ['oilYahoo', '原油(Yahoo)'],
    ['soxOpen', '費半開'], ['soxHigh', '費半高'], ['soxLow', '費半低'], ['soxClose', '費半收']
];

export function exportCsv(containerId, filename) {
    const dom = document.getElementById(containerId);
    const chart = dom && echarts.getInstanceByDom(dom);
    const candles = chart?.__info?.candles;
    if (!candles || candles.length === 0) return;
    const zoom = chart.getOption().dataZoom?.[0] ?? { start: 0, end: 100 };
    const n = candles.length;
    const from = Math.max(0, Math.floor(zoom.start / 100 * n));
    const to = Math.min(n - 1, Math.ceil(zoom.end / 100 * n) - 1);
    const rows = candles.slice(from, to + 1);
    const columns = CSV_COLUMNS.filter(([key]) => key === 'date' || rows.some(r => r[key] != null));
    const lines = [columns.map(([, name]) => name).join(',')];
    for (const r of rows) lines.push(columns.map(([key]) => r[key] ?? '').join(','));
    download(new Blob(['﻿' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' }), filename);   // BOM：Excel 開啟中文欄位不亂碼
}
