using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using StockDashboard.Models.Ml;

namespace StockDashboard.Services.Ml
{
    /// <summary>
    /// 用 ONNX Runtime 替一批特徵打分 (模型「淨報酬 &gt; 0」的機率)。
    /// 輸入是 FeatureBuilder 算出的完整特徵向量，這裡依 meta.json 的特徵清單挑出欄位、依 onnx.fill / mean / std 做缺值填補與標準化，
    /// 做法與 Python 端 (ml/stockml/exporter.py onnx_predict) 完全一致。
    /// </summary>
    public interface IModelScorer
    {
        ModelInfo Model { get; }

        /// <summary>每一列是 <see cref="FeatureBuilder.Compute"/> 的完整特徵向量；回傳每列的分數 (0 ~ 1)</summary>
        double[] Score(IReadOnlyList<double[]> rows);
    }

    public sealed class OnnxModelScorer : IModelScorer, IDisposable
    {
        private const int BatchSize = 50_000;

        private readonly InferenceSession _session;
        private readonly OnnxMeta _onnx;
        private readonly int[] _columns;

        public ModelInfo Model { get; }

        public OnnxModelScorer(ModelInfo model)
        {
            Model = model;
            _onnx = model.Meta.Onnx;
            _columns = model.Meta.Features.Select(f => Array.IndexOf(FeatureBuilder.Names, f)).ToArray();
            if (_columns.Any(c => c < 0)) throw new InvalidOperationException("模型的特徵清單含有不認得的特徵。");
            _session = new InferenceSession(Path.Combine(model.Dir, _onnx.File));
        }

        public double[] Score(IReadOnlyList<double[]> rows)
        {
            var scores = new double[rows.Count];
            for (int start = 0; start < rows.Count; start += BatchSize)
            {
                int count = Math.Min(BatchSize, rows.Count - start);
                var batch = new DenseTensor<float>(new[] { count, _columns.Length });
                for (int r = 0; r < count; r++)
                {
                    var row = rows[start + r];
                    for (int c = 0; c < _columns.Length; c++) batch[r, c] = Prepare(row[_columns[c]], c);
                }
                using var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_onnx.Input, batch) }, new[] { _onnx.Output });
                var output = results.First().AsTensor<float>();
                int width = output.Dimensions.Length == 2 ? output.Dimensions[1] : 1;
                int column = width > 1 ? Math.Clamp(_onnx.OutputIndex, 0, width - 1) : 0;
                for (int r = 0; r < count; r++) scores[start + r] = width > 1 ? output[r, column] : output.Dimensions.Length == 2 ? output[r, 0] : output[r];
            }
            return scores;
        }

        private float Prepare(double value, int column)
        {
            if (double.IsNaN(value) && _onnx.Fill != null) value = _onnx.Fill[column];
            if (_onnx.Mean != null && _onnx.Std != null) value = (value - _onnx.Mean[column]) / _onnx.Std[column];
            return (float)value;
        }

        public void Dispose() => _session.Dispose();
    }

    /// <summary>快取已載入的 ONNX 模型 (同一個模型回測多次不用重載；模型檔改過就重載)</summary>
    public interface IModelScorerProvider
    {
        IModelScorer Get(ModelInfo model);
    }

    public class ModelScorerProvider : IModelScorerProvider
    {
        private readonly Dictionary<string, (DateTime Stamp, OnnxModelScorer Scorer)> _cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();

        public IModelScorer Get(ModelInfo model)
        {
            var file = Path.Combine(model.Dir, model.Meta.Onnx.File);
            var stamp = File.GetLastWriteTimeUtc(file);
            var metaStamp = File.GetLastWriteTimeUtc(Path.Combine(model.Dir, "meta.json"));
            var key = model.Dir;
            var version = stamp > metaStamp ? stamp : metaStamp;
            lock (_lock)
            {
                if (_cache.TryGetValue(key, out var hit) && hit.Stamp == version) return hit.Scorer;
                if (_cache.TryGetValue(key, out var old)) old.Scorer.Dispose();
                var scorer = new OnnxModelScorer(model);
                _cache[key] = (version, scorer);
                return scorer;
            }
        }
    }
}
