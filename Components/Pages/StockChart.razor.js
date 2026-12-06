// StockChart.razor.js：技術圖表 = K 線 + 均線 + 附圖 (成交量 / MACD / KD / RSI / 三大法人...) 依序疊在下方
// 附圖定義與組圖程式在 wwwroot/js/candle-chart.js (與型態掃描小卡共用)

// 版本參數沿用本檔網址的 ?v=，讓共用檔也跟著更新 (避免瀏覽器沿用快取中的舊版)
const { applyGaps, setupRuler, exportPng, exportCsv } = await import('../../js/chart-tools.js' + new URL(import.meta.url).search);
const { setupDrawing, setDrawConfig, clearDrawings, resetZoom, toggleFullscreen } = await import('../../js/chart-draw.js' + new URL(import.meta.url).search);
export { exportPng, exportCsv, setDrawConfig, clearDrawings, resetZoom, toggleFullscreen };   // 加權指數頁、技術圖表頁的「匯出」(實作在 wwwroot/js/chart-tools.js)
const { UP, DOWN, MA_LINES, SUB_CHARTS, buildStackedOption, stackedHeight, subRows, SUB_BG, infoWidths, infoTexts, infoRich, EVENT_COLOR, eventMarkLineData, bindEventLabelLayout, groupEventsByDate, changeInfos } = await import('../../js/candle-chart.js' + new URL(import.meta.url).search);

// 版面 (像素)：K 線區高度固定，每多一個附圖，圖表就增高 subLegend + subHeight + subPad (費半列加高，見 candle-chart.js 的 heightScale)
const DIVIDEND_COLOR = '#4dd0e1';   // 除權息標記 (青色)
const VALUATION_COLORS = { high: '#f06292', fair: '#cfd8dc', low: '#81c784' };   // 股利法估價線 (與 StockDetailPanel.razor.css 的小卡顏色一致)

const LAYOUT = {
    top: 60,           // 標題與均線圖例
    candleHeight: 340,
    subLegend: 27,     // 附圖列的標題 / 圖例區：subGap 的間隔 + subPad 的上內距 + 15px 的資訊文字
    subGap: 6,         // 附圖與附圖、K 線區與第一個附圖之間的間隔 (淡底色帶之間空這麼多)
    subPad: 6,         // 附圖淡底色帶的上下內距 (上內距算在 subLegend 裡，下內距加在繪圖區下方)
    subRadius: 8,      // 附圖淡底色帶的圓角
    subHeight: 70,
    bottom: 80,        // 日期標籤 + 縮放滑桿
    left: 60,
    right: 40
};
const VISIBLE_BARS = 60;                 // 預設縮放：顯示最近約 60 根 (不論載入半年或全部)
const FOCUS_BEFORE = 30, FOCUS_AFTER = 60;   // 有標示日期時：顯示該日前 30 根、後 60 根
const FOCUS_COLOR = '#ffd54f';           // 標示日期 (同型態掃描小卡的型態成立日)

// 預設縮放範圍 (百分比)
function defaultZoom(candles, focusDate) {
    const n = candles.length;
    if (n === 0) return { start: 0, end: 100 };
    const focus = focusDate ? candles.findIndex(c => c.date >= focusDate) : -1;
    if (focus >= 0) {
        const from = Math.max(0, focus - FOCUS_BEFORE), to = Math.min(n - 1, focus + FOCUS_AFTER);
        return { start: from / n * 100, end: (to + 1) / n * 100 };
    }
    return { start: Math.max(0, 100 - VISIBLE_BARS / n * 100), end: 100 };
}

// 圖表寬度跟著容器 (視窗大小改變、側邊欄收合) 自動調整
function bindResize(dom, chart) {
    if (dom.__resizeObserver) return;
    dom.__resizeObserver = new ResizeObserver(() => chart.resize());
    dom.__resizeObserver.observe(dom);
}

// ── 附圖的淡底色帶 ──
// 用圓角的 HTML 方塊放在圖表 (透明) 後面，所以寬度隨容器；每次重畫都重建。
// (型態掃描小卡仍用 candle-chart.js 的 stackedBackground 漸層，不是圓角)
function renderSubBands(dom, subs) {
    dom.querySelectorAll('.sub-bg-layer').forEach(el => el.remove());
    if (subs.length === 0) return;
    const layer = document.createElement('div');
    layer.className = 'sub-bg-layer';
    Object.assign(layer.style, { position: 'absolute', left: '0', top: '0', width: '100%', height: '100%', pointerEvents: 'none' });
    for (const r of subRows(LAYOUT, subs)) {
        const band = document.createElement('div');
        Object.assign(band.style, {
            position: 'absolute', left: '0', width: '100%', top: r.bandTop + 'px', height: (r.bandBottom - r.bandTop) + 'px',
            background: SUB_BG, borderRadius: LAYOUT.subRadius + 'px'
        });
        layer.append(band);
    }
    dom.prepend(layer);   // 放在最前面 = 疊在最下層，ECharts 的畫布 (之後才加入) 蓋在上面
}

// ── 拖曳 ≡ 把手調整附圖順序 ──
// 每個附圖左側 (Y 軸刻度的左邊、垂直置中) 放一個 ≡ 把手，只有它可以拖，圖表本身的拖曳平移、縮放不受影響。
// 開始拖曳時才在每個附圖列上蓋一層「放開區」，經過時畫出插入位置的線；放開後呼叫 C# 的 OnSubChartMoved 重排並重畫。
// 用 HTML5 拖放 (滑鼠)，暫不支援觸控。
const GRIP_WIDTH = 18, GRIP_HEIGHT = 30, GRIP_COLOR = '#8392a5', DROP_LINE = '2px solid #4c8dff';
function bindSubDrag(dom, subs, dotNetRef) {
    dom.querySelectorAll('.sub-drag-layer').forEach(el => el.remove());   // 每次重畫都重建
    if (!dotNetRef || subs.length < 2) return;                              // 只有一個附圖不必排序
    dom.style.position = 'relative';
    const layer = document.createElement('div');
    layer.className = 'sub-drag-layer';
    Object.assign(layer.style, { position: 'absolute', left: '0', top: '0', width: '100%', height: '100%', pointerEvents: 'none', zIndex: '5' });

    const rows = subRows(LAYOUT, subs).map(r => ({ sub: r.sub, top: r.top, h: r.height, bandTop: r.bandTop, bandBottom: r.bandBottom }));
    const zones = [];
    let dragged = null;
    const setZones = on => zones.forEach(z => { z.style.pointerEvents = on ? 'auto' : 'none'; if (!on) z.style.borderTop = z.style.borderBottom = ''; });

    rows.forEach((row, index) => {
        const grip = document.createElement('div');
        grip.draggable = true;
        grip.title = '拖曳調整附圖順序';
        grip.textContent = '≡';
        Object.assign(grip.style, {
            position: 'absolute', left: '2px', top: ((row.bandTop + row.bandBottom) / 2 - GRIP_HEIGHT / 2) + 'px',   // 該附圖淡底色帶的垂直中央
            width: GRIP_WIDTH + 'px', height: GRIP_HEIGHT + 'px', lineHeight: GRIP_HEIGHT + 'px', textAlign: 'center',
            fontSize: '20px', color: GRIP_COLOR, cursor: 'grab', userSelect: 'none', pointerEvents: 'auto'
        });
        grip.addEventListener('mouseenter', () => { grip.style.color = '#fff'; });
        grip.addEventListener('mouseleave', () => { grip.style.color = GRIP_COLOR; });
        grip.addEventListener('dragstart', e => {
            dragged = row.sub;
            e.dataTransfer.setData('text/plain', row.sub);   // Firefox 要求
            e.dataTransfer.effectAllowed = 'move';
            setTimeout(() => setZones(true), 0);              // 拖曳開始後才啟用放開區 (同步改 DOM 會讓瀏覽器取消拖曳)
        });
        grip.addEventListener('dragend', () => { dragged = null; setZones(false); });

        const zone = document.createElement('div');
        Object.assign(zone.style, { position: 'absolute', left: '0', top: row.top + 'px', width: '100%', height: row.h + 'px', pointerEvents: 'none', boxSizing: 'border-box' });
        zone.addEventListener('dragover', e => {
            if (!dragged) return;
            e.preventDefault();
            // 往下拖排在該列之後 (線畫在下緣)，往上拖排在該列之前 (線畫在上緣)，與勾選列的拖曳規則一致
            const from = rows.findIndex(r => r.sub === dragged);
            zone.style.borderTop = from > index ? DROP_LINE : '';
            zone.style.borderBottom = from < index ? DROP_LINE : '';
        });
        zone.addEventListener('dragleave', () => { zone.style.borderTop = zone.style.borderBottom = ''; });
        zone.addEventListener('drop', e => {
            e.preventDefault();
            const from = dragged;
            dragged = null;
            setZones(false);
            if (from && from !== row.sub) dotNetRef.invokeMethodAsync('OnSubChartMoved', from, row.sub);
        });
        zones.push(zone);
        layer.append(zone, grip);
    });
    dom.append(layer);
}

// ── 事件說明框 ──
// 這張圖的提示框內容已改顯示在上方資訊列，所以事件的完整說明另外用一個小框：滑到有事件的那一天才出現 (K 線區右上角)
function ensureEventTip(dom) {
    let el = dom.querySelector('.event-tip');
    if (!el) {
        el = document.createElement('div');
        el.className = 'event-tip';
        Object.assign(el.style, {
            position: 'absolute', right: (LAYOUT.right + 8) + 'px', top: (LAYOUT.top + 4) + 'px', maxWidth: '360px', display: 'none',
            padding: '6px 10px', background: 'rgba(30, 34, 45, 0.92)', border: `1px solid ${EVENT_COLOR}`, borderRadius: '4px',
            color: '#d1d4dc', fontSize: '12px', lineHeight: '1.5', pointerEvents: 'none', zIndex: '6'
        });
        dom.append(el);
    }
    return el;
}

function showEventTip(dom, byDate, date) {
    const el = ensureEventTip(dom);
    const list = date ? byDate.get(date) : null;
    if (!list) { el.style.display = 'none'; return; }
    el.replaceChildren(...list.map(e => {
        const row = document.createElement('div');
        const title = document.createElement('div');
        title.style.color = EVENT_COLOR;
        const moved = e.eventDate && e.eventDate !== e.date ? `（事件日 ${e.eventDate}）` : '';
        title.textContent = `📌 ${e.title}${moved}`;
        row.append(title);
        for (const c of changeInfos(e)) {
            const pct = document.createElement('div');
            pct.style.color = c.color;
            pct.textContent = c.extra ? `${c.text}（${c.extra}）` : c.text;
            row.append(pct);
        }
        if (e.note) { const note = document.createElement('div'); note.textContent = e.note; row.append(note); }
        return row;
    }));
    el.style.display = 'block';
}

// candles：PatternCandle 陣列 (camelCase)；visibleMas：預設顯示的均線名稱；subCharts：附圖 (依序)；settings：指標參數
// focusDate：要標示的日期 (從型態掃描小卡開啟時)，沒有則為 null
// dotNetRef：頁面的 DotNetObjectReference (拖曳標題列重排附圖時回呼 OnSubChartMoved)
// events：事件標記 (已對齊到這張圖的交易日)，不顯示時傳空陣列
// gaps：尚未回補的跳空缺口 [{ date, isUp, bottom, top }] (null = 不顯示)；rulerOn：是否開啟區間測距 (頁面要有 [JSInvokable] MeasureRange)
// view：加權指數頁的看盤終端用 { axisRight: 價格軸移到右側, dividends: 除權息標記 [{ date, text }] (技術圖表頁；不顯示傳空陣列), valuation: 股利法估價線 [{ kind: high|fair|low, price, text }] (技術圖表頁；不畫傳空陣列), draw: { tool, magnet, locked } 繪圖工具 }；沒給 = 原本的版面
export function renderStockChart(containerId, stockLabel, candles, visibleMas, subCharts, settings, focusDate, dotNetRef, events, gaps, rulerOn, view) {
    const dom = document.getElementById(containerId);
    if (!dom) return;
    // 價格軸在右側時，左右邊界對調 (右邊留給刻度)；其他位置的數字 (高度、附圖列) 不變
    const L = view?.axisRight ? { ...LAYOUT, left: 24, right: 68 } : LAYOUT;
    const subs = (subCharts || []).filter(s => SUB_CHARTS[s]);
    dom.style.height = stackedHeight(LAYOUT, subs) + 'px';
    dom.style.backgroundImage = 'none';
    dom.style.position = 'relative';
    // 各附圖列的淡底色 (圓角)：看盤終端版面 (有 view 參數的兩個圖表頁，使用者要求) 不要底色，附圖之間靠格線區分
    if (view) dom.querySelectorAll('.sub-bg-layer').forEach(el => el.remove());
    else renderSubBands(dom, subs);

    // ECharts 由 App.razor 的 <script> 全域載入；重繪時沿用同一個圖表實例，並保留使用者目前的縮放範圍
    // 換股票、換顯示筆數或標示日期時，縮放範圍回到預設；只換附圖 / 參數時保留目前縮放
    const viewKey = `${stockLabel}|${candles.length}|${candles[0]?.date}|${focusDate ?? ''}`;
    let chart = echarts.getInstanceByDom(dom);
    let zoom = defaultZoom(candles, focusDate);
    if (chart) {
        const current = chart.getOption()?.dataZoom?.[0];
        if (current && chart.__viewKey === viewKey) zoom = { start: current.start, end: current.end };
        chart.resize();
    } else {
        chart = echarts.init(dom);
    }
    chart.__viewKey = viewKey;
    bindResize(dom, chart);

    // 主圖上的垂直虛線：型態成立日 (黃) + 事件標記 (橘黃)
    const focusLines = focusDate && candles.some(c => c.date === focusDate) ? [{ xAxis: focusDate }] : [];
    // 股利法估價線：高價／合理價／低價三條水平虛線，標籤靠右貼在線上方
    const valuationLines = (view?.valuation || []).map(v => ({
        yAxis: v.price,
        lineStyle: { color: VALUATION_COLORS[v.kind], type: 'dashed', width: 1 },
        label: { show: true, formatter: v.text, position: 'insideEndTop', color: VALUATION_COLORS[v.kind], fontSize: 10 }
    }));
    const markLines = [...focusLines, ...eventMarkLineData(events), ...valuationLines];
    const eventsByDate = groupEventsByDate(events);
    // 除權息標記：該日 K 棒最高點上方的小圓點與「息 2.75」「權 0.5」標籤 (青色，與事件的橘黃、型態的黃色區別)
    const high = new Map(candles.map(c => [c.date, c.high]));
    const dividendMarks = (view?.dividends || []).filter(d => high.has(d.date)).map(d => ({
        coord: [d.date, high.get(d.date)], value: d.text
    }));
    const option = buildStackedOption({
        candles, subs, settings: settings || {}, layout: L,
        mainSeries: {
            id: 'main-candles',
            type: 'candlestick',
            data: candles.map(c => [c.open, c.close, c.low, c.high]),
            itemStyle: { color: UP, color0: DOWN, borderColor: UP, borderColor0: DOWN },
            markLine: markLines.length ? {
                silent: true, symbol: 'none', lineStyle: { color: FOCUS_COLOR, type: 'dashed', width: 1 },
                label: { show: true, formatter: '型態成立', position: 'end', color: FOCUS_COLOR, fontSize: 10 },
                data: markLines
            } : undefined,
            markPoint: dividendMarks.length ? {
                silent: true, symbol: 'circle', symbolSize: 6, symbolOffset: [0, -8],
                itemStyle: { color: DIVIDEND_COLOR },
                label: {
                    show: true, position: 'top', distance: 2, formatter: p => p.value, color: DIVIDEND_COLOR, fontSize: 10,
                    backgroundColor: 'rgba(30, 34, 45, 0.85)', padding: [1, 3], borderRadius: 2
                },
                data: dividendMarks
            } : undefined
        },
        tooltipTitle: c => `日期：${c.date}${c.date === focusDate ? '（型態成立）' : ''}`,
        dateFormatter: d => d,
        maLegend: { top: 32, right: L.right },
        headerInfo: true,
        subAxes: true      // 每個附圖都顯示 Y 軸刻度
    });
    // 畫估價線時價格軸放大到涵蓋三條線 (估價可能離現價很遠；ECharts 的 markLine 不會撐開價格軸，所以自己把主圖 Y 軸的範圍與線的價位取聯集，上下各留 4%)
    const linePrices = (view?.valuation || []).map(v => v.price);
    if (linePrices.length) {
        const span = v => { const lo = Math.min(v.min, ...linePrices), hi = Math.max(v.max, ...linePrices); return { lo, hi, pad: (hi - lo) * 0.04 }; };
        option.yAxis[0].min = v => { const r = span(v); return Math.floor(r.lo - r.pad); };
        option.yAxis[0].max = v => { const r = span(v); return Math.ceil(r.hi + r.pad); };
    }
    option.title = { text: `${stockLabel} 技術分析圖`, left: 'center', textStyle: { color: '#fff' } };
    if (view?.axisRight) for (const y of option.yAxis) y.position = y.position === 'right' ? 'left' : 'right';   // 價格軸移到右側 (原本在右側的第二軸換到左側)
    option.legend[0].selected = Object.fromEntries(MA_LINES.map(m => [m.name, (visibleMas || []).includes(m.name)]));
    // 縮放與拖曳：滑鼠滾輪 / 拖曳 (inside) 與下方滑桿 (slider)，所有附圖一起連動
    option.dataZoom = [
        { type: 'inside', xAxisIndex: 'all', ...zoom },
        {
            type: 'slider', xAxisIndex: 'all', ...zoom, bottom: 12, height: 24,
            borderColor: '#2d3139', textStyle: { color: '#8392A5' }, handleStyle: { color: '#8392A5' }
        }
    ];
    // 當天數值顯示在各圖上方：預設最新一天（或標示日），滑鼠移動時跟著十字線，移開後回到預設
    const defaultIndex = Math.max(0, focusDate ? candles.findIndex(c => c.date === focusDate) : candles.length - 1);
    chart.__info = { candles, subs, settings: settings || {}, visibleMas: visibleMas || [], defaultIndex };
    chart.__info.widths = infoWidths(candles, subs, chart.__info.settings, chart.__info.visibleMas);   // 資訊列各欄位的固定寬度
    const rich = infoRich();
    const showInfo = index => {
        const i = chart.__info;
        const texts = infoTexts(i.candles, i.subs, i.settings, i.visibleMas, index, i.widths);
        chart.setOption({ graphic: Object.entries(texts).map(([id, text]) => ({ id, type: 'text', style: { text, rich } })) });
    };
    chart.setOption(option, true);
    bindEventLabelLayout(chart, events || [], 'main-candles', lanes => [...focusLines, ...eventMarkLineData(events, lanes), ...valuationLines]);   // 日期相近的標籤往下錯開
    showInfo(defaultIndex);
    chart.off('updateAxisPointer');
    chart.off('globalout');
    chart.on('updateAxisPointer', e => {
        const v = e.axesInfo?.[0]?.value;
        const idx = typeof v === 'number' ? v : candles.findIndex(c => c.date === v);
        if (idx >= 0 && idx < candles.length) { showInfo(idx); showEventTip(dom, eventsByDate, candles[idx].date); }
    });
    chart.on('globalout', () => { showInfo(chart.__info.defaultIndex); showEventTip(dom, eventsByDate, null); });
    showEventTip(dom, eventsByDate, null);
    bindSubDrag(dom, subs, dotNetRef);
    applyGaps(chart, candles, gaps || []);        // 實用工具：跳空缺口帶
    setupRuler(chart, dom, !!rulerOn, dotNetRef); // 實用工具：區間測距 (框選)
    if (view?.draw) setupDrawing(chart, dom, view.draw, dotNetRef);   // 繪圖工具 (趨勢線、水平線、費波納契、文字)
}

export function disposeChart(containerId) {
    const dom = document.getElementById(containerId);
    if (dom?.__resizeObserver) { dom.__resizeObserver.disconnect(); dom.__resizeObserver = null; }
    const chart = dom && echarts.getInstanceByDom(dom);
    if (chart) chart.dispose();
}
