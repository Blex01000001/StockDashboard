using System.Globalization;
using System.Text.RegularExpressions;

namespace StockDashboard.Services
{
    /// <summary>重大訊息的共用小工具：過濾除權息公告、民國日期／時間轉換</summary>
    public static class AnnouncementFilter
    {
        // 主旨含這些字就是除權息公告 (資料庫已有 StockExRightEvent)
        private static readonly string[] ExRightKeywords = { "除權", "除息", "基準日", "配息", "配股" };
        // 單純的股利分派決議 (如「董事會決議112年度盈餘分派」)；主旨還有其他事項 (及、暨、並、、) 就不濾，避免漏掉重要資訊
        private static readonly string[] DividendKeywords = { "股利分派", "股利分配", "盈餘分派", "盈餘分配" };
        private static readonly string[] MixedMarkers = { "、", "及", "暨", "並", "與", "和", "；", ";", "，", "," };

        /// <summary>主旨是否為除權息相關的固定公告 (只濾窄範圍，寧可多留)</summary>
        public static bool IsExRightsDividend(string? subject)
        {
            if (string.IsNullOrWhiteSpace(subject)) return false;
            if (ExRightKeywords.Any(subject.Contains)) return true;
            if (!DividendKeywords.Any(subject.Contains)) return false;
            // 先拿掉股利關鍵字本身與常見的修飾 (董事會決議、年度、季別等)，剩下還有連接詞就是混合公告
            return !MixedMarkers.Any(subject.Contains);
        }

        /// <summary>民國日期 (1141215、114/12/15、114-12-15) 轉 yyyy-MM-dd；格式不符回傳 null</summary>
        public static string? ParseRocDate(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string t = text.Trim();
            var m = Regex.Match(t, @"^(\d{2,3})[/\-.](\d{1,2})[/\-.](\d{1,2})$");
            int y, mo, d;
            if (m.Success) { y = int.Parse(m.Groups[1].Value); mo = int.Parse(m.Groups[2].Value); d = int.Parse(m.Groups[3].Value); }
            else if (Regex.IsMatch(t, @"^\d{6,7}$"))
            {
                y = int.Parse(t[..^4]); mo = int.Parse(t[^4..^2]); d = int.Parse(t[^2..]);
            }
            else return null;
            try { return new DateTime(y + 1911, mo, d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        /// <summary>時間 (93015、093015、09:30:15) 轉 HH:mm:ss；格式不符回傳空字串</summary>
        public static string ParseTime(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string t = text.Trim();
            var m = Regex.Match(t, @"^(\d{1,2}):(\d{2})(?::(\d{2}))?$");
            if (m.Success) return $"{int.Parse(m.Groups[1].Value):00}:{m.Groups[2].Value}:{(m.Groups[3].Success ? m.Groups[3].Value : "00")}";
            if (Regex.IsMatch(t, @"^\d{5,6}$"))
            {
                t = t.PadLeft(6, '0');
                return $"{t[..2]}:{t[2..4]}:{t[4..]}";
            }
            return "";
        }
    }
}
