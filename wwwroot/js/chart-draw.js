// chart-draw.js：加權指數頁左側繪圖工具欄的前端 (趨勢線、水平支撐壓力線、費波納契回撤、文字標註；磁鐵吸附、鎖定、刪除)。
// 畫線的座標存「日期＋價格」(不是畫面像素)，所以縮放、平移、換 K 棒週期後都跟著圖走；
// 畫出來的線用一條沒有資料的 'drawings' series 的 markLine / markArea / markPoint 顯示 (由 renderStockChart 每次重畫後呼叫 setupDrawing 補上)。
// 已畫的線依「標的」分開存在瀏覽器 localStorage (只在這個瀏覽器有效；讀寫失敗時安靜略過)：
// key 由頁面給 (加權指數 = 'TWII'；個股 = 代號，還原價格另存 '代號|adj'，因為還原前後的價位不同)。

const STORE_KEY = 'chart.drawings.v2';
const LEGACY_KEY = 'taiex.drawings.v1';   // 舊版只有加權指數，一個陣列
const FIB_LEVELS = [0, 0.236, 0.382, 0.5, 0.618, 0.786, 1];
const FIB_COLORS = ['#8392a5', '#ef5350', '#ff9800', '#ffd54f', '#26a69a', '#42a5f5', '#8392a5'];
const TREND_COLOR = '#2962ff', HLINE_COLOR = '#ffb300', FIB_ZONE = 'rgba(171, 71, 188, 0.10)', TEXT_BG = 'rgba(41, 98, 255, 0.88)';
const MAGNET_PX = 14;   // 磁鐵：滑鼠離某個價位 (開高低收) 幾個像素內就吸過去

// { key: [{ id, type: 'trend' | 'hline' | 'fib' | 'text', points: [{ date, price }], text? }] }
const store = load();
let nextId = Object.values(store).flat().reduce((m, d) => Math.max(m, d.id), 0) + 1;
const drawingsOf = key => store[key] ??= [];

function load() {
    try {
        const v = JSON.parse(localStorage.getItem(STORE_KEY) || 'null');
        if (v && typeof v === 'object' && !Array.isArray(v)) return v;
        const legacy = JSON.parse(localStorage.getItem(LEGACY_KEY) || '[]');   // 舊版的加權指數畫線搬過來
        return Array.isArray(legacy) && legacy.length > 0 ? { TWII: legacy } : {};
    } catch (e) { return {}; }
}
function save() {
    try { localStorage.setItem(STORE_KEY, JSON.stringify(store)); } catch (e) { /* 無痕模式等：這次畫面仍可用 */ }
}

const chartOf = containerId => { const dom = document.getElementById(containerId); return dom && echarts.getInstanceByDom(dom); };
const fmt = v => Number(v).toLocaleString('en-US', { maximumFractionDigits: 2 });

// draw：{ key (標的)、tool: 'cursor' | 'trend' | 'hline' | 'fib' | 'text', magnet, locked }；dotNetRef：畫完一筆時回呼 OnDrawDone (工具回到十字游標)
export function setupDrawing(chart, dom, draw, dotNetRef) {
    const cfg = chart.__draw ??= { key: 'default', tool: 'cursor', magnet: false, locked: false, pending: null, preview: null };
    Object.assign(cfg, draw || {});
    cfg.dotNetRef = dotNetRef;
    if (cfg.tool === 'cursor' || cfg.locked) cfg.pending = cfg.preview = null;
    chart.getZr().setCursorStyle(cfg.tool !== 'cursor' && !cfg.locked ? 'crosshair' : 'default');

    if (!chart.__drawBound) {
        chart.__drawBound = true;
        bindEvents(chart, cfg);
    }
    renderDrawings(chart);
}

function bindEvents(chart, cfg) {
    const zr = chart.getZr();
    let down = null;
    zr.on('mousedown', e => { down = [e.offsetX, e.offsetY]; });
    zr.on('mouseup', e => {
        if (!down) return;
        const moved = Math.hypot(e.offsetX - down[0], e.offsetY - down[1]) > 4;   // 拖曳平移不算點擊
        down = null;
        if (!moved) onClick(chart, cfg, e.offsetX, e.offsetY);
    });
    zr.on('mousemove', e => {
        if (!cfg.pending) return;
        const p = pointAt(chart, cfg, e.offsetX, e.offsetY);
        if (!p) return;
        cfg.preview = p;
        renderDrawings(chart);
    });
    // Esc：取消正在畫的線並回到十字游標；Ctrl+Z：復原上一筆
    document.addEventListener('keydown', e => {
        if (!document.body.contains(chart.getDom())) return;
        if (e.key === 'Escape' && (cfg.pending || cfg.tool !== 'cursor')) { finish(chart, cfg, false); }
        else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z' && drawingsOf(cfg.key).length > 0 && !cfg.locked && !/^(INPUT|TEXTAREA)$/.test(document.activeElement?.tagName ?? '')) {
            drawingsOf(cfg.key).pop(); save(); renderDrawings(chart);
        }
    });
}

// 畫面像素 → { date, price }；不在主圖範圍內回傳 null；磁鐵開啟時吸附到該根 K 棒最近的開高低收
function pointAt(chart, cfg, x, y) {
    if (!chart.containPixel({ gridIndex: 0 }, [x, y])) return null;
    const candles = chart.__info?.candles ?? [];
    if (candles.length === 0) return null;
    const [index, rawPrice] = chart.convertFromPixel({ gridIndex: 0 }, [x, y]);
    const i = Math.max(0, Math.min(candles.length - 1, Math.round(index)));
    let price = rawPrice;
    if (cfg.magnet) {
        const c = candles[i];
        let best = null;
        for (const v of [c.open, c.high, c.low, c.close]) {
            const py = chart.convertToPixel({ gridIndex: 0 }, [i, v])?.[1];
            const dist = Math.abs(py - y);
            if (py != null && dist <= MAGNET_PX && (best == null || dist < best.dist)) best = { v, dist };
        }
        if (best) price = best.v;
    }
    return { date: candles[i].date, price: Math.round(price * 100) / 100 };
}

function onClick(chart, cfg, x, y) {
    if (cfg.tool === 'cursor' || cfg.locked) return;
    const p = pointAt(chart, cfg, x, y);
    if (!p) return;
    switch (cfg.tool) {
        case 'hline':
            drawingsOf(cfg.key).push({ id: nextId++, type: 'hline', points: [p] });
            return finish(chart, cfg, true);
        case 'text': {
            const text = window.prompt('輸入要標註的文字', '');
            if (text && text.trim()) drawingsOf(cfg.key).push({ id: nextId++, type: 'text', points: [p], text: text.trim().slice(0, 40) });
            return finish(chart, cfg, !!(text && text.trim()));
        }
        case 'trend':
        case 'fib':
            if (!cfg.pending) { cfg.pending = { type: cfg.tool, points: [p] }; cfg.preview = p; renderDrawings(chart); return; }
            drawingsOf(cfg.key).push({ id: nextId++, type: cfg.pending.type, points: [cfg.pending.points[0], p] });
            return finish(chart, cfg, true);
    }
}

// 一筆畫完 (或取消)：存檔、工具回到十字游標、通知頁面更新工具欄的選取狀態
function finish(chart, cfg, saved) {
    cfg.pending = cfg.preview = null;
    cfg.tool = 'cursor';
    chart.getZr().setCursorStyle('default');
    if (saved) save();
    renderDrawings(chart);
    try { cfg.dotNetRef?.invokeMethodAsync('OnDrawDone'); } catch (e) { /* 連線中斷時略過 */ }
}

// ── 把已畫的線 (加上正在畫的預覽) 畫到圖上 ──
function renderDrawings(chart) {
    const candles = chart.__info?.candles ?? [];
    if (candles.length === 0) return;
    const cfg = chart.__draw;
    const last = candles[candles.length - 1].date;
    // 日期對應到圖上有的 K 棒 (換成月線、年線後，取該日期之後第一根；超過範圍夾到頭尾)
    const axisDate = d => candles.find(c => c.date >= d)?.date ?? last;

    const lines = [], areas = [], points = [];
    const drawings = drawingsOf(cfg?.key ?? 'default');
    const all = cfg?.pending && cfg.preview ? [...drawings, { type: cfg.pending.type, points: [cfg.pending.points[0], cfg.preview], preview: true }] : drawings;
    for (const d of all) {
        const [a, b] = d.points;
        const x1 = axisDate(a.date);
        if (d.type === 'trend') {
            const x2 = axisDate(b.date);
            lines.push([
                { coord: [x1, a.price], symbol: 'circle', symbolSize: 6, lineStyle: { color: TREND_COLOR, width: 1.5, type: d.preview ? 'dashed' : 'solid' } },
                { coord: [x2, b.price], symbol: 'circle', symbolSize: 6 }
            ]);
        } else if (d.type === 'hline') {
            lines.push({ yAxis: a.price, lineStyle: { color: HLINE_COLOR, width: 1, type: 'dashed' }, label: { show: true, position: 'insideEndTop', formatter: fmt(a.price), color: HLINE_COLOR, fontSize: 10 } });
        } else if (d.type === 'fib') {
            // 0 在終點 (b)、1 在起點 (a)；水平線從兩點較左邊畫到最右邊
            const left = axisDate(a.date < b.date ? a.date : b.date);
            const priceAt = level => b.price - (b.price - a.price) * level;
            FIB_LEVELS.forEach((level, k) => {
                lines.push([
                    { coord: [left, priceAt(level)], symbol: 'none', lineStyle: { color: FIB_COLORS[k], width: 1, type: d.preview ? 'dashed' : 'solid' },
                      label: { show: true, position: 'insideStartTop', formatter: `${level}  (${fmt(priceAt(level))})`, color: FIB_COLORS[k], fontSize: 10 } },
                    { coord: [last, priceAt(level)], symbol: 'none' }
                ]);
            });
            areas.push([{ xAxis: left, yAxis: priceAt(0.382), itemStyle: { color: FIB_ZONE } }, { xAxis: last, yAxis: priceAt(0.618) }]);   // 黃金分割區
        } else if (d.type === 'text') {
            points.push({
                coord: [x1, a.price], symbol: 'rect', symbolSize: 1, itemStyle: { opacity: 0 },
                label: { show: true, position: 'inside', formatter: d.text, color: '#fff', backgroundColor: TEXT_BG, padding: [3, 7], borderRadius: 3, fontSize: 11 }
            });
        }
    }

    chart.setOption({
        series: [{
            id: 'drawings', type: 'line', xAxisIndex: 0, yAxisIndex: 0, data: [], silent: true, z: 10, tooltip: { show: false },
            markLine: { silent: true, animation: false, symbol: ['none', 'none'], data: lines },
            markArea: { silent: true, animation: false, data: areas },
            markPoint: { silent: true, animation: false, data: points }
        }]
    });
}

// ── 頁面呼叫 ──
// 工具欄選了工具 / 切換磁鐵、鎖定
export function setDrawConfig(containerId, tool, magnet, locked) {
    const chart = chartOf(containerId);
    if (!chart) return;
    const cfg = chart.__draw ??= { key: 'default', tool: 'cursor', magnet: false, locked: false, pending: null, preview: null };
    Object.assign(cfg, { tool, magnet, locked });
    if (tool === 'cursor' || locked) cfg.pending = cfg.preview = null;
    chart.getZr().setCursorStyle(tool !== 'cursor' && !locked ? 'crosshair' : 'default');
    renderDrawings(chart);
}

// 刪除全部畫線 (先確認)
export function clearDrawings(containerId) {
    const chart = chartOf(containerId);
    const list = drawingsOf(chart?.__draw?.key ?? 'default');
    if (list.length === 0) return;
    if (!window.confirm(`確定要刪除這個標的全部 ${list.length} 筆畫線嗎？`)) return;
    list.length = 0;
    save();
    if (chart) renderDrawings(chart);
}

// 重置視圖：縮放回預設 (最近約 60 根)
export function resetZoom(containerId) {
    const chart = chartOf(containerId);
    const n = chart?.__info?.candles?.length ?? 0;
    if (n === 0) return;
    chart.dispatchAction({ type: 'dataZoom', start: Math.max(0, 100 - 60 / n * 100), end: 100 });
}

// 全螢幕 (整個看盤終端)
export function toggleFullscreen(selector) {
    const el = document.querySelector(selector);
    if (!el) return;
    if (document.fullscreenElement) document.exitFullscreen();
    else el.requestFullscreen?.();
}
