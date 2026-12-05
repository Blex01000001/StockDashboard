namespace StockDashboard.Services.Ml
{
    /// <summary>
    /// 機器學習相關資料夾 (設定鍵 Ml:DataDir / Ml:ModelDir / Ml:AppDir，相對路徑以網站根目錄計算)：
    /// DataDir = 特徵資料庫 (.db) 輸出位置、ModelDir = 訓練完的模型 (每個模型一個資料夾：model.onnx + meta.json)、AppDir = Python 訓練介面程式 (ml/)。
    /// </summary>
    public class MlPaths
    {
        public string DataDir { get; }
        public string ModelDir { get; }
        public string AppDir { get; }
        public string PythonPath { get; }
        public int UiPort { get; }

        public MlPaths(IConfiguration config, IWebHostEnvironment env)
        {
            string Resolve(string? value, string fallback)
            {
                var path = string.IsNullOrWhiteSpace(value) ? fallback : value;
                return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(env.ContentRootPath, path));
            }
            AppDir = Resolve(config["Ml:AppDir"], "ml");
            DataDir = Resolve(config["Ml:DataDir"], Path.Combine("ml", "data"));
            ModelDir = Resolve(config["Ml:ModelDir"], Path.Combine("ml", "models"));
            PythonPath = string.IsNullOrWhiteSpace(config["Ml:PythonPath"]) ? "python" : config["Ml:PythonPath"]!;
            UiPort = int.TryParse(config["Ml:UiPort"], out int port) && port is > 0 and < 65536 ? port : 8601;
        }

        /// <summary>手動組成 (測試用)</summary>
        public MlPaths(string dataDir, string modelDir, string appDir, string pythonPath = "python", int uiPort = 8601)
        {
            DataDir = dataDir; ModelDir = modelDir; AppDir = appDir; PythonPath = pythonPath; UiPort = uiPort;
        }
    }
}
