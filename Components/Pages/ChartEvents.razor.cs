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
        private long? _editingId;         // 正在修改的事件 (null = 新增)

        protected override Task OnInitializedAsync() => ReloadAsync();

        private async Task ReloadAsync()
        {
            try { Events = (await Repository.GetAllAsync()).ToList(); }
            catch (Exception ex) { Message = $"讀取事件失敗: {ex.Message}"; }
        }

        // 新增，或 (編輯中) 儲存修改
        public async Task SaveAsync()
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
                var entity = new ChartEventEntity
                {
                    Id = _editingId ?? 0,
                    EventDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Title = title,
                    Note = note.Length == 0 ? null : note,
                    StockId = stockId.Length == 0 ? null : stockId
                };
                if (_editingId != null)
                {
                    if (!await Repository.UpdateAsync(entity)) { Message = "找不到要修改的事件 (可能已被刪除)。"; _editingId = null; await ReloadAsync(); return; }
                    _editingId = null;
                    NewTitle = NewNote = NewStockId = string.Empty;   // 修改完成：表單清空，日期回到今天
                    NewDate = DateTime.Today.ToString("yyyy-MM-dd");
                }
                else
                {
                    await Repository.AddAsync(entity);
                    NewTitle = NewNote = string.Empty;   // 日期與股票代號保留，方便連續輸入同一天的事件
                }
                Message = string.Empty;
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

        // 編輯：把這筆事件帶回上方表單，按「儲存修改」才會寫入
        private void StartEdit(ChartEventEntity e)
        {
            _editingId = e.Id;
            _confirmDeleteId = null;
            NewDate = e.EventDate;
            NewTitle = e.Title;
            NewNote = e.Note ?? string.Empty;
            NewStockId = e.StockId ?? string.Empty;
            Message = string.Empty;
        }

        private void CancelEdit()
        {
            _editingId = null;
            NewTitle = NewNote = NewStockId = string.Empty;
            NewDate = DateTime.Today.ToString("yyyy-MM-dd");
        }

        private void AskDelete(long id) => _confirmDeleteId = id;

        private void CancelDelete() => _confirmDeleteId = null;

        private async Task DeleteAsync(long id)
        {
            IsBusy = true;
            try
            {
                await Repository.DeleteAsync(id);
                if (_editingId == id) CancelEdit();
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
