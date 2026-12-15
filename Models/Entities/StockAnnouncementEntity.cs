namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 上市公司重大訊息 (對應 StockAnnouncement 表)。來源：證交所 OpenAPI t187ap04_L (每日)、公開資訊觀測站歷史重大訊息 (單檔回補)。
    /// 除權息公告已在寫入前濾掉 (見 <see cref="Services.AnnouncementFilter"/>)，資料庫有除權息資料。
    /// </summary>
    public class StockAnnouncementEntity
    {
        public string StockId { get; set; } = string.Empty;
        public string Date { get; set; } = string.Empty;       // yyyy-MM-dd，發言日期
        public string Time { get; set; } = string.Empty;       // HH:mm:ss，發言時間 (查不到時為空字串，因為是主鍵的一部分不用 null)
        public string Subject { get; set; } = string.Empty;    // 主旨
        public string? Content { get; set; }                   // 說明全文 (歷史回補查不到全文時為 null)
        public string Source { get; set; } = string.Empty;     // twse (每日 OpenAPI) 或 mops (歷史回補)
    }
}
