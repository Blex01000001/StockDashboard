using System.Text.Json;
using StockDashboard.Models.Ml;

namespace StockDashboard.Services.Ml
{
    public interface IModelCatalog
    {
        /// <summary>模型資料夾裡的全部模型 (含不能用的，Problem 說明原因)，依名稱排序</summary>
        List<ModelInfo> List();

        ModelInfo? Find(string id);
    }

    /// <summary>
    /// 讀取 ml/models 底下每個資料夾的 meta.json (Python 訓練介面匯出)。
    /// 不能用的模型：缺 model.onnx、特徵版本與目前 FeatureBuilder 不同、特徵清單有不認得的名稱。
    /// </summary>
    public class ModelCatalog : IModelCatalog
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
        private readonly MlPaths _paths;

        public ModelCatalog(MlPaths paths) => _paths = paths;

        public List<ModelInfo> List()
        {
            var list = new List<ModelInfo>();
            if (!Directory.Exists(_paths.ModelDir)) return list;
            foreach (var dir in Directory.GetDirectories(_paths.ModelDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var metaPath = Path.Combine(dir, "meta.json");
                if (!File.Exists(metaPath)) continue;
                var info = new ModelInfo { Id = Path.GetFileName(dir), Dir = dir };
                try
                {
                    info.Meta = JsonSerializer.Deserialize<ModelMeta>(File.ReadAllText(metaPath), Json) ?? new ModelMeta();
                    info.Problem = Validate(info);
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    info.Problem = $"meta.json 讀取失敗：{ex.Message}";
                }
                if (string.IsNullOrWhiteSpace(info.Meta.Name)) info.Meta.Name = info.Id;
                list.Add(info);
            }
            return list;
        }

        public ModelInfo? Find(string id) => List().FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

        private static string? Validate(ModelInfo info)
        {
            var meta = info.Meta;
            if (!File.Exists(Path.Combine(info.Dir, meta.Onnx.File))) return $"找不到 {meta.Onnx.File}";
            if (meta.FeatureVersion != FeatureBuilder.Version)
                return $"特徵版本 {meta.FeatureVersion} 與目前的 {FeatureBuilder.Version} 不同 (特徵算法改過，請用新匯出的資料重新訓練)";
            if (meta.Features.Count == 0) return "meta.json 沒有特徵清單";
            var unknown = meta.Features.FirstOrDefault(f => Array.IndexOf(FeatureBuilder.Names, f) < 0);
            if (unknown != null) return $"特徵「{unknown}」不在目前的特徵清單";
            int n = meta.Features.Count;
            if ((meta.Onnx.Fill != null && meta.Onnx.Fill.Count != n) || (meta.Onnx.Mean != null && meta.Onnx.Mean.Count != n) || (meta.Onnx.Std != null && meta.Onnx.Std.Count != n))
                return "預處理參數長度與特徵數不符";
            return null;
        }
    }
}
