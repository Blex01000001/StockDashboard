# StockDashboard (QUANT STACK)

A personal, local-first dashboard for analysing **Taiwan-listed stocks**. It downloads market data into a local SQLite database, then lets you explore it through a professional-style charting terminal, a candlestick pattern scanner, a strategy back-tester and an optional machine-learning workflow.

> The UI is in Traditional Chinese and follows the Taiwan market colour convention: **red = up, green = down**.

## Features

### Data sync (`/stock-update`)
- **Daily prices** from the Taiwan Stock Exchange (TWSE): single stock, several stocks at once, or a whole industry batch. A full-market backfill (listed securities incl. ETFs, from 2004) can be paused and resumed at any time.
- **One-click update** (also available as `--update` on the command line / Windows Task Scheduler): daily prices, institutional investors, TAIEX, SOX, Brent crude, OTC daily prices (FinMind), shareholding distribution (TDCC open data), material announcements and FinMind financials / chip data. The site also runs it automatically once a day on start-up, after the first backfill.
- **Institutional investor flows** (foreign, investment trust, dealers) from TWSE and FinMind.
- **Corporate actions** from FinMind: ex-rights/ex-dividend events, cash/stock dividends and quarterly EPS / income.
- **More FinMind datasets** (resumable "backfill all" with optional member token): monthly revenue, balance sheet, cash-flow statement, P/E & yield, margin trading, shareholding distribution.
- **Shareholding distribution** also from TDCC (weekly open-data CSV, plus a per-stock history backfill) and **material announcements** from TWSE / MOPS.
- **Macro series**: Brent crude oil (oilpriceapi and Yahoo Finance), the TAIEX index and the Philadelphia Semiconductor Index (SOX) from Yahoo Finance.
- Polite by design: request delays are configurable, and if an upstream API blocks or errors the sync stops immediately instead of retrying or treating it as "no data".

### Technical chart (`/stock-chart`) and TAIEX chart (`/taiex-chart`)
- Trading-terminal layout: two-row toolbar, left drawing rail (trend lines, horizontal lines, Fibonacci, text, magnet, lock), right-hand price axis and a collapsible control drawer. Drawings are saved.
- Day / month / year candles, plus **back-adjusted** (還原) day / month / year prices for dividends and splits.
- Moving averages (MA5/10/20/60/120), Bollinger bands, and sub-charts: volume, MACD, KD, RSI, institutional flows (total / foreign / trust / dealer), crude oil, SOX and TAIEX.
- Range measuring tool, gap markers, PNG and CSV export, and user-defined **event markers** (managed on `/chart-events`).
- **Stock detail panel** under the chart:
  - Dividend-yield and P/E valuation cards (fair / high / low price) that can be drawn as lines on the candles.
  - A dividend-policy tab with an expandable year → quarter history (cash and stock dividends, payout ratio, yield) and ex-dividend markers on the chart.
  - An earnings tab with quarterly EPS, cumulative EPS and year-over-year growth, in full or compact layout.
  - Monthly revenue, margin (gross / operating / net), balance sheet, cash-flow and shareholding-distribution tabs.
  - Historical P/E and yield percentile valuation lines.
- **AI analysis** (Gemini; provider abstraction for others): a streamed report plus a floating follow-up chat, and a "copy for LLM" button that builds a compact data / prompt text. API key stays server-side (`Llm:*`).

### Candlestick pattern scanner (`/pattern-scan`)
- Scans the whole market, an industry or a custom list for **bullish engulfing, morning star, three white soldiers and three black crows**, each with a pattern strength score.
- Filters on volume, trend and technical conditions; shows the following 5 / 10 / 20 (and custom) day returns and win rates, with a mini chart for every hit.

### Value scan (`/value-scan`) and value back-test (`/value-backtest`)
- Ranks stocks by EPS trend, average cash dividend, price vs. 22× / 30× dividend price and expected return.
- The back-test enters each year in Q4 using only data published at the time, and exits by price target or before the expected ex-dividend date.

### Holdings P&L (`/holdings`)
- Enter trades (date, shares, price, buy / sell); fees and tax are filled automatically (average-cost method).
- Realised / unrealised P&L, dividends from ex-dates, return incl. dividends, XIRR, cumulative curve and reconciliation against broker holdings.

### Strategy back-test (`/backtest`)
- Back-tests the scanner signals with configurable entry / exit rules.
- Optional capital simulation (starting capital, position limit, board lots or odd lots) and in-sample / out-of-sample splitting.
- Can use signals from a trained ML model and compare them side by side with the hand-written patterns.

### Machine learning (`/ml-lab` and `ml/`)
- C# exports a feature dataset (the single implementation of the features lives in `Services/Ml/FeatureBuilder.cs`).
- A Python / Streamlit UI (`ml/`) trains LightGBM (an MLP trainer is also included), evaluates and exports **ONNX** models.
- The dashboard scores signals with the ONNX model for back-testing. See [`ml/README.md`](ml/README.md).

### Multi-stock comparison (`/stock-compare`)
- Rolling-return comparison of several stocks on one chart, with raw or adjusted prices and event markers.

## Tech stack

| Layer | Technology |
|---|---|
| Web | .NET 8, Blazor Web App (Interactive Server) |
| Data | SQLite via Dapper (no EF Core); all SQL lives in `Repositories/` |
| Charts | Apache ECharts (loaded from a CDN) |
| ML | Python, Streamlit, LightGBM, ONNX |
| Data sources | TWSE, TPEx, FinMind, TDCC, MOPS, Yahoo Finance, oilpriceapi |
| AI | Google Gemini (optional) |
| Tests | xUnit (`tests/StockDashboard.Tests`) |

## Getting started

Prerequisites: the [.NET 8 SDK](https://dotnet.microsoft.com/download). Python 3 is only needed for the machine-learning UI.

```bash
cp appsettings.Example.json appsettings.json
```

Edit `ConnectionStrings:DefaultConnection` in `appsettings.json` if you want the database somewhere else (default `stock.db`). Tables are created automatically on first start. Then run:

```bash
dotnet run --launch-profile http
```

and open <http://localhost:8888>. Go to **API 資料更新** (`/stock-update`) first to download some data.

On Windows you can use the scripts in `tools/` instead:

- `update-data.bat` – one-click data update (add `/silent` for scheduled runs)
- `start-dashboard.bat` – start the website
- `backfill-daily.bat` – full-market daily backfill (Ctrl+C to pause, run again to resume)

### Configuration

All options are in `appsettings.json` (see `appsettings.Example.json`): API URLs, request delays, the optional `OilPrice:ApiKey` (oilpriceapi), the optional `Llm:Gemini:ApiKey` (AI analysis), and the `Ml:*` paths and port. `appsettings.json` and `*.db` are git-ignored.

## Tests

```bash
dotnet test
```

Fixtures under `tests/StockDashboard.Tests/Fixtures/` are real TWSE / FinMind responses. `tools/fake-twse.py` serves fake API responses for offline testing, and `tools/make-test-db.py` builds a demo database.

## Project layout

```
Program.cs                 DI registration and start-up
Components/Pages/          StockUpdate, StockChart, TaiexChart, PatternScan, Backtest, ValueScan, ValueBacktest, MlLab, StockCompare, Holdings, ChartEvents
Components/Shared/         Chart terminal, display options, signal settings, stock detail panel
Services/                  API clients, sync services, calculations, K-line patterns, ML (Services/Ml)
Repositories/              All SQL (interfaces + implementations, schema in DatabaseInitializer.cs)
ml/                        Python training side (Streamlit, LightGBM, ONNX export)
wwwroot/js/candle-chart.js Shared chart rendering
docs/                      TODO, file map, core logic and design decisions (Traditional Chinese)
```

## Notes

- The `StockList` table is expected to be provided by you (read-only for this app); stock names are display-only.
- Yahoo Finance endpoints are unofficial and may be blocked; the TWSE and FinMind free tiers are rate-limited. Respect the configured delays.
- This project is for personal research only and is **not investment advice**.
