using StockDashboard.Services;

namespace StockDashboard.Models.Ml
{
    /// <summary>訓練樣本的取法：型態訊號日 (只取手寫多頭型態成立的日子) / 全部交易日 (每隔 Stride 天取一天)</summary>
    public enum SampleMode { SignalDays, AllDays }

    /// <summary>特徵匯出設定 (股票範圍、日期範圍、型態都來自 ScanRequest，與回測頁的訊號設定一致)</summary>
    public class FeatureExportOptions
    {
        public string DatasetName { get; set; } = "features";
        public ScanRequest Scan { get; set; } = default!;
        public SampleMode Mode { get; set; } = SampleMode.AllDays;

        /// <summary>全部交易日模式：每隔幾個交易日取一天 (1 = 每天都取；樣本太多時調大)</summary>
        public int Stride { get; set; } = 3;

        /// <summary>標籤：訊號隔天開盤進場、持有 N 個交易日後收盤賣出的淨報酬是否為正 (與回測的「持有滿 N 日」同一套算法與成本)</summary>
        public int HoldDays { get; set; } = 10;
        public double FeeDiscount { get; set; } = 0.2;
    }

    /// <summary>特徵資料庫的一列 (一檔股票的一個交易日)</summary>
    public class FeatureRow
    {
        public string StockId { get; set; } = string.Empty;
        public string TradeDate { get; set; } = string.Empty;
        public double[] Features { get; set; } = Array.Empty<double>();

        /// <summary>標籤：這筆交易的淨報酬 % 與出場日 (訓練端切分時間時用來避免標籤重疊)</summary>
        public double NetReturn { get; set; }
        public string ExitDate { get; set; } = string.Empty;

        /// <summary>型態訊號日模式：當天最強的多頭型態與強度 (全部交易日模式為 false / null；不是模型輸入，只供分析)</summary>
        public bool IsSignal { get; set; }
        public string? PatternKey { get; set; }
        public double? Strength { get; set; }
    }

    public class FeatureExportResult
    {
        public string Path { get; set; } = string.Empty;
        public int Rows { get; set; }
        public int Stocks { get; set; }
        public int StocksWithoutData { get; set; }
        public double WinRate { get; set; }
        public string? FirstDate { get; set; }
        public string? LastDate { get; set; }
    }

    /// <summary>特徵資料集摘要 (資料夾裡的一個 .db 檔)</summary>
    public class FeatureDatasetInfo
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public int Rows { get; set; }
        public Dictionary<string, string> Meta { get; set; } = new();
    }

    /// <summary>
    /// 模型資料夾裡的 meta.json (Python 訓練介面匯出；回測頁依它檢查特徵版本、決定門檻與訓練期)。
    /// 欄位名稱用 snake_case (JsonPropertyName)，與 Python 端寫出的一致。
    /// </summary>
    public class ModelMeta
    {
        [System.Text.Json.Serialization.JsonPropertyName("schema")] public int Schema { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonPropertyName("created")] public string Created { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonPropertyName("model_type")] public string ModelType { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonPropertyName("feature_version")] public int FeatureVersion { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("features")] public List<string> Features { get; set; } = new();
        [System.Text.Json.Serialization.JsonPropertyName("hold_days")] public int HoldDays { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("fee_discount")] public double FeeDiscount { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("adjusted")] public bool Adjusted { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("sample_mode")] public string SampleMode { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonPropertyName("train_start")] public string? TrainStart { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("train_end")] public string? TrainEnd { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("valid_end")] public string? ValidEnd { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("threshold")] public double Threshold { get; set; } = 0.5;
        [System.Text.Json.Serialization.JsonPropertyName("metrics")] public Dictionary<string, double> Metrics { get; set; } = new();
        [System.Text.Json.Serialization.JsonPropertyName("onnx")] public OnnxMeta Onnx { get; set; } = new();
    }

    /// <summary>ONNX 輸入輸出約定。預處理 (標準化、缺值填補) 寫在這裡，換成 MLP 等模型時 C# 端不用改。</summary>
    public class OnnxMeta
    {
        [System.Text.Json.Serialization.JsonPropertyName("file")] public string File { get; set; } = "model.onnx";
        [System.Text.Json.Serialization.JsonPropertyName("input")] public string Input { get; set; } = "features";
        [System.Text.Json.Serialization.JsonPropertyName("output")] public string Output { get; set; } = "probabilities";

        /// <summary>輸出是 [N, 2] 的機率時取第幾欄 (預設 1 = 「淨報酬 &gt; 0」的機率)；輸出為 [N] 或 [N, 1] 時忽略</summary>
        [System.Text.Json.Serialization.JsonPropertyName("output_index")] public int OutputIndex { get; set; } = 1;

        /// <summary>fill：缺值 (NaN) 填補值 (長度 = 特徵數，null = 不填，交給模型自己處理)；mean / std：標準化 (null = 不做)</summary>
        [System.Text.Json.Serialization.JsonPropertyName("fill")] public List<double>? Fill { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("mean")] public List<double>? Mean { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("std")] public List<double>? Std { get; set; }
    }

    /// <summary>回測可選的模型 (ml/models 底下的一個資料夾)</summary>
    public class ModelInfo
    {
        public string Id { get; set; } = string.Empty;       // 資料夾名稱
        public string Dir { get; set; } = string.Empty;
        public ModelMeta Meta { get; set; } = new();
        public string? Problem { get; set; }                 // 不能使用的原因 (特徵版本不符、檔案缺少…)；null = 可用
        public bool Usable => Problem == null;
    }
}
