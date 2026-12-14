// LlmChatWidget.razor.js：聊天視窗的拖曳 (拖標題列)、Enter 送出、自動捲到底。縮放用 CSS 的 resize: both。

export function init(win, head, input, dotnet) {
    if (!win || !head) return;

    // 拖曳：第一次拖時把 right/bottom 定位改成 left/top，之後跟著滑鼠移動，並限制在視窗內
    head.addEventListener('pointerdown', e => {
        if (e.target.closest('button') || win.classList.contains('max') || window.innerWidth <= 640) return;
        const rect = win.getBoundingClientRect();
        const dx = e.clientX - rect.left, dy = e.clientY - rect.top;
        head.setPointerCapture(e.pointerId);
        const move = ev => {
            const left = Math.min(Math.max(0, ev.clientX - dx), window.innerWidth - 80);
            const top = Math.min(Math.max(0, ev.clientY - dy), window.innerHeight - 40);
            win.style.right = 'auto'; win.style.bottom = 'auto';
            win.style.left = left + 'px'; win.style.top = top + 'px';
        };
        const up = () => { head.removeEventListener('pointermove', move); head.removeEventListener('pointerup', up); };
        head.addEventListener('pointermove', move);
        head.addEventListener('pointerup', up);
    });

    // Enter 送出、Shift+Enter 換行 (輸入法組字中的 Enter 不算)
    if (input) {
        input.addEventListener('keydown', e => {
            if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
                e.preventDefault();
                dotnet.invokeMethodAsync('SendFromKeyboard');
            }
        });
    }
}

// 新訊息 (force) 一律捲到底；串流中只在使用者本來就在底部附近時才跟著捲
export function scrollToEnd(el, force) {
    if (!el) return;
    const nearBottom = el.scrollHeight - el.scrollTop - el.clientHeight < 80;
    if (force || nearBottom) el.scrollTop = el.scrollHeight;
}
