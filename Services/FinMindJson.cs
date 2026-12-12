using System.Globalization;
using System.Text.Json;

namespace StockDashboard.Services
{
    /// <summary>FinMind 回應欄位的容錯讀取 (欄位可能是數字、字串或缺少)。</summary>
    public static class FinMindJson
    {
        public static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public static long? Long(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out long l) ? l : (long)Math.Round(v.GetDouble());
            return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long p) ? p : null;
        }

        public static double? Double(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : null;
        }
    }
}
