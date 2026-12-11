using System.Globalization;
using Microsoft.AspNetCore.Components;
using StockDashboard.Models;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.Pages
{
    /// <summary>/value-scan：比對近 N 年平均現金股利、EPS 與現價，找出價格還沒反應的股票 (依預計報酬由高到低)</summary>
    public partial class ValueScan : ComponentBase
    {
        private const int PageSize = 50;

        [Inject] private IValueScanService Service { get; set; } = default!;
        [Inject] private IIndustryRepository IndustryRepository { get; set; } = default!;
        [Inject] protected ValueScanState State { get; set; } = default!;

        protected List<IndustryOption> Industries { get; private set; } = new();
        protected bool IsScanning { get; private set; }

        protected override async Task OnInitializedAsync()
        {
            try { Industries = await IndustryRepository.GetIndustriesAsync(); }
            catch (Exception) { Industries = new(); }   // 沒有 StockList 時只是沒有產業選項
        }

        protected double ParsedBuy => ParseMultiple(State.BuyMultiple, 22);
        protected double ParsedSell => ParseMultiple(State.SellMultiple, 30);

        private static double ParseMultiple(string text, double fallback) =>
            double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 ? v : fallback;

        protected async Task ScanAsync()
        {
            if (IsScanning) return;
            if (!double.TryParse(State.BuyMultiple?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double buy) || buy <= 0)
            { State.Message = "買進倍數請輸入大於 0 的數字（例如 22）。"; return; }
            if (!double.TryParse(State.SellMultiple?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sell) || sell <= buy)
            { State.Message = "賣出倍數請輸入大於買進倍數的數字（例如 30）。"; return; }
            if (!int.TryParse(State.Years?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int years) || years < 1 || years > 30)
            { State.Message = "N 年平均請輸入 1～30 的整數（預設 5）。"; return; }
            if (State.Scope == "custom" && string.IsNullOrWhiteSpace(State.CustomIds)) { State.Message = "請輸入至少一檔股票代號。"; return; }

            IsScanning = true;
            State.Message = string.Empty;
            StateHasChanged();
            await Task.Delay(30);   // SQLite 查詢實際上是同步完成的，先讓出執行緒讓「掃描中」畫面更新
            try
            {
                State.Result = await Service.ScanAsync(State.Scope == "custom" ? string.Empty : State.Scope, State.CustomIds ?? string.Empty, new ValueScanOptions(buy, sell, years));
                State.PageIndex = 0;
            }
            catch (Exception ex)
            {
                State.Result = null;
                State.Message = $"掃描失敗: {ex.Message}";
            }
            finally
            {
                IsScanning = false;
            }
        }

        protected void OnFilterChanged(Action apply)
        {
            apply();
            State.PageIndex = 0;
        }

        // 套用畫面上的篩選後依選定欄位排序 (預設預計報酬由高到低)
        protected List<ValueScanRow> Filtered => (State.Result?.Rows ?? new())
            .Where(r => (!State.OnlyEpsHolds || r.EpsHolds) && (!State.OnlyCheap || r.Cheap))
            .OrderBy(r => r, new RowComparer(State.SortKey, State.SortDesc)).ToList();

        protected int Y => State.Result?.Years ?? ValueScanner.AvgYears;
        protected int ShortCount => (State.Result?.Rows ?? new()).Count(r => r.EpsYears < Y || r.DividendYears < Y);

        protected int TotalPages => (Filtered.Count + PageSize - 1) / PageSize;
        protected List<ValueScanRow> Paged => Filtered.Skip(State.PageIndex * PageSize).Take(PageSize).ToList();

        protected void Sort(string key)
        {
            if (State.SortKey == key) State.SortDesc = !State.SortDesc;
            else { State.SortKey = key; State.SortDesc = key != "stock"; }
            State.PageIndex = 0;
        }

        // rowspan2：跨兩列表頭（有分組標題時）；tip：標題旁的 ? 圈圈提示
        protected RenderFragment Header(string key, string text, bool left = false, bool rowspan2 = false, string? tip = null) => builder =>
        {
            string arrow = State.SortKey == key ? (State.SortDesc ? " ▼" : " ▲") : string.Empty;
            builder.OpenElement(0, "th");
            builder.AddAttribute(1, "class", (left ? "left " : "") + "vs-sortable");
            if (rowspan2) builder.AddAttribute(2, "rowspan", 2);
            builder.AddAttribute(3, "onclick", EventCallback.Factory.Create(this, () => Sort(key)));
            builder.AddContent(4, text + arrow);
            if (tip != null)
            {
                builder.OpenElement(5, "span");
                builder.AddAttribute(6, "class", "vs-tip");
                builder.AddAttribute(7, "title", tip);
                builder.AddContent(8, "?");
                builder.CloseElement();
            }
            builder.CloseElement();
        };

        private sealed class RowComparer(string key, bool desc) : IComparer<ValueScanRow>
        {
            public int Compare(ValueScanRow? x, ValueScanRow? y)
            {
                if (x == null || y == null) return 0;
                int c = key switch
                {
                    "stock" => string.CompareOrdinal(x.StockId, y.StockId),
                    "ytd" => Nullable.Compare(x.YtdEps, y.YtdEps),
                    "ttm" => x.TtmEps.CompareTo(y.TtmEps),
                    "avg" => x.AvgEps.CompareTo(y.AvgEps),
                    "close" => x.Close.CompareTo(y.Close),
                    "cash" => x.AvgCash.CompareTo(y.AvgCash),
                    "estdiv" => Nullable.Compare(x.EstDividend, y.EstDividend),
                    "estret" => Nullable.Compare(x.EstReturnPct, y.EstReturnPct),
                    "payout" => Nullable.Compare(x.PayoutPct, y.PayoutPct),
                    "buy" => x.BuyPrice.CompareTo(y.BuyPrice),
                    "sell" => x.SellPrice.CompareTo(y.SellPrice),
                    "pe" => Nullable.Compare(x.Pe, y.Pe),
                    _ => x.ExpectedReturnPct.CompareTo(y.ExpectedReturnPct)
                };
                if (desc) c = -c;
                return c != 0 ? c : string.CompareOrdinal(x.StockId, y.StockId);
            }
        }
    }
}
