// ChartDisplayOptions.razor.js：⚙ 參數視窗開著時，點視窗以外的地方 (或按 Esc) 就收起來

let handlers = null;

// dotNetRef：元件的 DotNetObjectReference (回呼 CloseGear)
export function watchOutside(dotNetRef) {
    unwatchOutside();
    const close = () => dotNetRef.invokeMethodAsync('CloseGear');
    // 用 mousedown (擷取階段)：點到別的膠囊、勾選框時，視窗先收起，該次點擊照常作用，不會被吃掉
    const onDown = e => { if (!e.target.closest?.('.gear-pop, .gear')) close(); };
    const onKey = e => { if (e.key === 'Escape') close(); };
    document.addEventListener('mousedown', onDown, true);
    document.addEventListener('keydown', onKey, true);
    handlers = { onDown, onKey };
}

export function unwatchOutside() {
    if (!handlers) return;
    document.removeEventListener('mousedown', handlers.onDown, true);
    document.removeEventListener('keydown', handlers.onKey, true);
    handlers = null;
}
