"""版面樣式：仿照 dashboard (QUANT STACK) 的配色、卡片、摘要小卡與品牌區，讓兩個畫面看起來是同一套產品。"""
from __future__ import annotations

import html

import plotly.graph_objects as go
import streamlit as st

BG = "#121318"
SIDEBAR = "#1a1c24"
CARD = "#1e222d"
TILE = "#151821"
BORDER = "#2a2e39"
TEXT = "#d1d4dc"
MUTED = "#787b86"
ACCENT = "#2962ff"
UP = "#ef5350"      # 台股：漲紅
DOWN = "#26a69a"    # 台股：跌綠

CSS = f"""
html, body, [data-testid="stAppViewContainer"], [data-testid="stMain"] {{ background-color: {BG}; color: {TEXT}; }}
[data-testid="stHeader"] {{ background: transparent; height: 2.2rem; }}
[data-testid="stToolbar"], [data-testid="stDecoration"], #MainMenu, footer {{ visibility: hidden; }}
[data-testid="stMainBlockContainer"] {{ max-width: 1400px; padding: 0.6rem 1.2rem 2rem; }}
h1, h2, h3, h4 {{ color: {TEXT}; letter-spacing: 0; }}

/* 側邊欄：品牌標誌 (st.logo) 與導覽 */
[data-testid="stSidebarHeader"] {{ border-bottom: 1px solid {BORDER}; padding: 14px 12px 12px; margin-bottom: 8px; }}
[data-testid="stLogo"] {{ height: 2.4rem; }}
[data-testid="stSidebar"] {{ background-color: {SIDEBAR}; border-right: 1px solid {BORDER}; }}
[data-testid="stSidebar"] [data-testid="stSidebarContent"] {{ padding-top: 0; }}
[data-testid="stSidebarNav"] a, [data-testid="stSidebarNavLink"] {{ border-radius: 8px; color: {TEXT}; }}
[data-testid="stSidebarNavLink"][aria-current="page"] {{ background: rgba(41, 98, 255, 0.16); color: #fff; }}
.qs-side-note {{ color: {MUTED}; font-size: 0.74rem; line-height: 1.5; padding: 10px 6px; }}

/* 頁首：圖示 + 標題 + 說明同一行 */
.qs-header {{ display: flex; align-items: baseline; flex-wrap: wrap; gap: 12px; margin: 2px 0 12px; padding-bottom: 8px; border-bottom: 1px solid {BORDER}; }}
.qs-header .title {{ font-size: 1.35rem; font-weight: 700; color: #fff; }}
.qs-header .desc {{ font-size: 0.85rem; color: {MUTED}; }}

/* 面板 (st.container(key="panel_*"))：同 dashboard 的 card */
div[class*="st-key-panel_"] {{ background-color: {CARD}; border: 1px solid {BORDER}; border-radius: 8px; padding: 14px 16px 12px; margin-bottom: 12px; }}
.qs-section {{ border-left: 3px solid {ACCENT}; padding-left: 8px; font-weight: 600; font-size: 0.95rem; color: #fff; margin: 0 0 10px; }}
.qs-section small {{ font-weight: 400; color: {MUTED}; margin-left: 8px; font-size: 0.78rem; }}

/* 摘要小卡 */
.qs-tiles {{ display: flex; flex-wrap: wrap; gap: 10px; margin: 2px 0 12px; }}
.qs-tile {{ background-color: {TILE}; border: 1px solid {BORDER}; border-radius: 10px; padding: 8px 14px; min-width: 120px; }}
.qs-tile .label {{ font-size: 0.72rem; color: {MUTED}; letter-spacing: 0.3px; }}
.qs-tile .value {{ font-size: 1.15rem; font-weight: 700; color: #fff; font-variant-numeric: tabular-nums; }}
.qs-tile .sub {{ font-size: 0.7rem; color: {MUTED}; }}
.qs-tile.up .value {{ color: {UP}; }}
.qs-tile.down .value {{ color: {DOWN}; }}
.qs-tile.accent .value {{ color: #6f9bff; }}

/* 空狀態與提示 */
.qs-empty {{ text-align: center; padding: 34px 10px; color: {MUTED}; }}
.qs-empty .big {{ font-size: 1.05rem; color: {TEXT}; margin-bottom: 6px; }}
.qs-chip {{ display: inline-block; background: {TILE}; border: 1px solid {BORDER}; border-radius: 999px; padding: 2px 10px; font-size: 0.74rem; color: {MUTED}; margin-right: 6px; }}
.qs-chip.warn {{ color: #ffb74d; border-color: #5a4524; }}

/* 控制項 */
[data-testid="stWidgetLabel"] p, label p {{ color: {MUTED}; font-size: 0.8rem; }}
.stButton button, .stDownloadButton button {{ border-radius: 6px; border: 1px solid {BORDER}; background: {TILE}; color: {TEXT}; }}
.stButton button:hover {{ border-color: {ACCENT}; color: #fff; }}
.stButton button[kind="primary"] {{ background: {ACCENT}; border-color: {ACCENT}; color: #fff; font-weight: 600; }}
.stButton button[kind="primary"]:hover {{ background: #4c82ff; border-color: #4c82ff; }}
[data-baseweb="input"], [data-baseweb="select"] > div, [data-baseweb="textarea"] {{ background-color: {TILE} !important; border-color: {BORDER} !important; }}
[data-testid="stDataFrame"] {{ border: 1px solid {BORDER}; border-radius: 8px; }}
[data-testid="stExpander"] {{ border: 1px solid {BORDER}; border-radius: 8px; background: {TILE}; }}
hr {{ border-color: {BORDER}; }}
"""

def apply_theme() -> None:
    st.markdown(f"<style>{CSS}</style>", unsafe_allow_html=True)


def page_header(title: str, desc: str = "") -> None:
    st.markdown(f'<div class="qs-header"><span class="title">{html.escape(title)}</span><span class="desc">{html.escape(desc)}</span></div>', unsafe_allow_html=True)


def section(title: str, hint: str = "") -> None:
    small = f"<small>{html.escape(hint)}</small>" if hint else ""
    st.markdown(f'<div class="qs-section">{html.escape(title)}{small}</div>', unsafe_allow_html=True)


def panel(key: str):
    """卡片面板：with panel('xxx'): ..."""
    return st.container(key=f"panel_{key}")


def tiles(items: list[tuple]) -> None:
    """摘要小卡列。items: (標籤, 值, 說明, 色調 up/down/accent/空)"""
    parts = []
    for item in items:
        label, value, *rest = item
        sub = rest[0] if rest else ""
        tone = rest[1] if len(rest) > 1 else ""
        sub_html = f'<div class="sub">{html.escape(str(sub))}</div>' if sub else ""
        parts.append(f'<div class="qs-tile {tone}"><div class="label">{html.escape(str(label))}</div><div class="value">{html.escape(str(value))}</div>{sub_html}</div>')
    st.markdown(f'<div class="qs-tiles">{"".join(parts)}</div>', unsafe_allow_html=True)


def empty_state(title: str, lines: list[str]) -> None:
    body = "<br>".join(html.escape(l) for l in lines)
    st.markdown(f'<div class="qs-empty"><div class="big">{html.escape(title)}</div>{body}</div>', unsafe_allow_html=True)


def tone_of(value: float, base: float = 0.0) -> str:
    """台股配色：高於基準紅、低於綠"""
    if value != value:
        return ""
    return "up" if value > base else "down" if value < base else ""


def style_figure(fig: go.Figure, height: int = 320, legend: bool = True) -> go.Figure:
    fig.update_layout(
        height=height, margin=dict(l=48, r=16, t=28, b=40), paper_bgcolor=CARD, plot_bgcolor=CARD, font=dict(color=TEXT, size=12),
        legend=dict(orientation="h", y=1.12, x=0, bgcolor="rgba(0,0,0,0)", font=dict(color=MUTED)) if legend else dict(visible=False),
        hoverlabel=dict(bgcolor=TILE, bordercolor=BORDER, font=dict(color=TEXT)),
    )
    fig.update_xaxes(gridcolor=BORDER, zerolinecolor=BORDER, linecolor=BORDER)
    fig.update_yaxes(gridcolor=BORDER, zerolinecolor=BORDER, linecolor=BORDER)
    return fig


def copy_panel(key: str, title: str, text: str, hint: str = "按「複製」後直接貼給 LLM（內容含任務背景與要它回答的問題）") -> None:
    """「給 LLM 判斷」面板：複製到剪貼簿的按鈕＋可展開預覽。
    複製用瀏覽器剪貼簿；iframe 不允許時退回 execCommand (都需要在按下按鈕當下執行)。"""
    import json

    import streamlit.components.v1 as components

    with panel(key):
        section(title, hint)
        payload = json.dumps(text).replace("</", "<\\/")
        components.html(
            f"""<button id="b" style="background:#2962ff;color:#fff;border:none;border-radius:6px;height:32px;padding:0 18px;font-size:14px;cursor:pointer;font-family:sans-serif">📋 複製給 LLM</button>
<span id="m" style="margin-left:10px;color:#9aa0ad;font:13px sans-serif"></span>
<script>
const text = {payload};
const b = document.getElementById('b'), m = document.getElementById('m');
function fallback() {{
  const t = document.createElement('textarea'); t.value = text; document.body.appendChild(t); t.select();
  let ok = false; try {{ ok = document.execCommand('copy'); }} catch (e) {{}}
  document.body.removeChild(t); return ok;
}}
b.onclick = async () => {{
  let ok = false;
  try {{ await navigator.clipboard.writeText(text); ok = true; }} catch (e) {{ ok = fallback(); }}
  m.textContent = ok ? '已複製（' + text.length + ' 字）' : '複製失敗，請展開預覽手動複製';
  m.style.color = ok ? '#26a69a' : '#ef5350';
}};
</script>""",
            height=44,
        )
        with st.expander("預覽要複製的內容"):
            st.code(text, language="markdown")
