using System.Globalization;
using Microsoft.AspNetCore.Components;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Components.Pages
{
    /// <summary>/chart-events：管理圖表上的事件標記 (新增、刪除)</summary>
    public partial class ChartEvents : ComponentBase
    {
        [Inject] private IChartEventRepository Repository { get; set; } = default!;

        public List<ChartEventEntity> Events { get; private set; } = new();
        public string NewDate { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
        public string NewTitle { get; set; } = string.Empty;
        public string NewStockId { get; set; } = string.Empty;
        public string NewNote { get; set; } = string.Empty;
        public string Message { get; private set; } = string.Empty;
        public bool IsBusy { get; private set; }
        private long? _confirmDeleteId;   // 按過一次「刪除」，等待確認的事件

        protected override Task OnInitializedAsync() => ReloadAsync();

        private async Task ReloadAsync()
        {
            try { Events = (await Repository.GetAllAsync()).ToList(); }
            catch (Exception ex) { Message = $"讀取事件失敗: {ex.Message}"; }
        }

        public async Task AddAsync()
        {
            // 日期用 yyyy-MM-dd 字串存 (專案規定格式不可改)
            if (!DateTime.TryParseExact(NewDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                Message = "請選擇有效的日期。";
                return;
            }
            string title = NewTitle.Trim();
            if (title.Length == 0)
            {
                Message = "請輸入標題。";
                return;
            }

            IsBusy = true;
            try
            {
                string stockId = NewStockId.Trim().ToUpperInvariant();
                string note = NewNote.Trim();
                await Repository.AddAsync(new ChartEventEntity
                {
                    EventDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Title = title,
                    Note = note.Length == 0 ? null : note,
                    StockId = stockId.Length == 0 ? null : stockId
                });
                Message = string.Empty;
                NewTitle = NewNote = string.Empty;   // 日期與股票代號保留，方便連續輸入同一天的事件
                await ReloadAsync();
            }
            catch (Exception ex)
            {
                Message = $"新增失敗: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void AskDelete(long id) => _confirmDeleteId = id;

        private void CancelDelete() => _confirmDeleteId = null;

        private async Task DeleteAsync(long id)
        {
            IsBusy = true;
            try
            {
                await Repository.DeleteAsync(id);
                Message = string.Empty;
                await ReloadAsync();
            }
            catch (Exception ex)
            {
                Message = $"刪除失敗: {ex.Message}";
            }
            finally
            {
                _confirmDeleteId = null;
                IsBusy = false;
            }
        }
    }
}
