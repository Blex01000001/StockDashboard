"""產生示範用特徵資料庫 (隨機走勢 + 微弱規律)，沒有真實 stock.db 時用來試用訓練介面與測試。

  python make_demo_data.py [輸出路徑] [列數]

資料格式與 dashboard「機器學習」頁匯出的完全相同 (Features / Meta)；正式訓練請用 dashboard 匯出的真實資料。
"""
from __future__ import annotations

import sqlite3
import sys
from datetime import date, timedelta
from pathlib import Path

import numpy as np

from stockml.config import DATA_DIR
from stockml.data import FEATURE_GROUPS

FEATURES = [f for names in FEATURE_GROUPS.values() for f in names]


def make(path: Path, rows: int = 60000, seed: int = 7, hold_days: int = 10) -> None:
    rng = np.random.default_rng(seed)
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists():
        path.unlink()
    days = [date(2016, 1, 1) + timedelta(days=i) for i in range(0, 3300) if (date(2016, 1, 1) + timedelta(days=i)).weekday() < 5]
    stocks = [f"{1101 + i}" for i in range(60)]
    di = np.sort(rng.integers(0, len(days) - hold_days - 1, rows))
    si = rng.integers(0, len(stocks), rows)
    x = rng.normal(0, 1, (rows, len(FEATURES))).astype("float64")
    col = {n: i for i, n in enumerate(FEATURES)}
    # 弱規律：短期動能 + 超賣反彈 + 大盤強度 → 淨報酬略偏正
    signal = 0.6 * x[:, col["ret_5"]] - 0.4 * x[:, col["rsi_6"]] + 0.3 * x[:, col["rel_ret_20"]] + 0.2 * x[:, col["ma20_dev"]]
    ret = signal * 0.8 + rng.normal(0, 4.0, rows) - 0.3
    x[rng.random(x.shape) < 0.03] = np.nan   # 3% 缺值
    x[:, col["ma_bull"]] = (x[:, col["ma_bull"]] > 0).astype(float)
    con = sqlite3.connect(path)
    con.execute(f"CREATE TABLE Features (stock_id TEXT NOT NULL, trade_date TEXT NOT NULL, {', '.join(f'{f} REAL' for f in FEATURES)}, "
                "ret_net REAL NOT NULL, win INTEGER NOT NULL, exit_date TEXT NOT NULL, is_signal INTEGER NOT NULL, pattern_key TEXT, strength REAL)")
    con.execute("CREATE TABLE Meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)")
    data = []
    for k in range(rows):
        d = days[di[k]]
        e = days[min(di[k] + hold_days, len(days) - 1)]
        data.append((stocks[si[k]], d.isoformat(), *[None if np.isnan(v) else float(v) for v in x[k]], float(ret[k]), int(ret[k] > 0), e.isoformat(), 0, None, None))
    con.executemany(f"INSERT INTO Features VALUES ({','.join('?' * (2 + len(FEATURES) + 6))})", data)
    meta = {"feature_version": "1", "features": ",".join(FEATURES), "hold_days": str(hold_days), "fee_discount": "0.2", "adjusted": "1",
            "sample_mode": "all", "stride": "3", "created": "demo", "rows": str(rows), "stocks": str(len(stocks)),
            "first_date": days[int(di[0])].isoformat(), "last_date": days[int(di[-1])].isoformat(), "win_rate": f"{(ret > 0).mean() * 100:.2f}"}
    con.executemany("INSERT INTO Meta VALUES (?, ?)", list(meta.items()))
    con.commit()
    con.close()


if __name__ == "__main__":
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else DATA_DIR / "demo.db"
    make(out, int(sys.argv[2]) if len(sys.argv) > 2 else 60000)
    print(f"已產生 {out}")
