// MiniChart.razor.js：在指定元素畫 ECharts (CDN 的全域 echarts)；重畫時沿用同一個實例

const resizers = new WeakMap();

export function render(el, json) {
    if (!el || typeof echarts === 'undefined') return;
    let chart = echarts.getInstanceByDom(el);
    if (!chart) {
        chart = echarts.init(el);
        const onResize = () => chart.resize();
        window.addEventListener('resize', onResize);
        resizers.set(el, onResize);
    }
    chart.setOption(JSON.parse(json), true);
    chart.resize();
}

export function dispose(el) {
    if (!el) return;
    const onResize = resizers.get(el);
    if (onResize) window.removeEventListener('resize', onResize);
    echarts.getInstanceByDom(el)?.dispose();
}
