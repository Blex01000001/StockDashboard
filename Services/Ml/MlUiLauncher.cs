using System.Diagnostics;
using System.Net.Sockets;

namespace StockDashboard.Services.Ml
{
    /// <summary>
    /// 從 dashboard 啟動／停止 Python 訓練介面 (Streamlit)：執行 ml/start-ml-ui.bat (Windows) 或 start-ml-ui.sh，
    /// 第一次會自動建立 ml/.venv 並安裝套件。訓練介面是獨立的程式，只共用資料夾 (特徵資料庫、模型)：
    /// 用環境變數 STOCK_ML_DATA / STOCK_ML_MODELS 把 Ml:DataDir / Ml:ModelDir 傳給它。
    /// 網站關閉時一併停止它啟動的程序；已經在這個連接埠執行的 (自己手動啟動的) 只顯示為執行中，不去停止。
    /// </summary>
    public class MlUiLauncher : IDisposable
    {
        private const int MaxLogLines = 200;

        private readonly MlPaths _paths;
        private readonly object _lock = new();
        private readonly Queue<string> _log = new();
        private Process? _process;

        public MlUiLauncher(MlPaths paths) => _paths = paths;

        public string Url => $"http://localhost:{_paths.UiPort}";

        /// <summary>這個網站啟動的程序是否還在執行</summary>
        public bool OwnsRunningProcess { get { lock (_lock) return _process is { HasExited: false }; } }

        /// <summary>連接埠有人在聽 = 訓練介面已經可以使用</summary>
        public bool IsReachable()
        {
            try
            {
                using var client = new TcpClient();
                return client.ConnectAsync("127.0.0.1", _paths.UiPort).Wait(300) && client.Connected;
            }
            catch (Exception) { return false; }
        }

        public IReadOnlyList<string> LogLines { get { lock (_lock) return _log.ToList(); } }

        public (bool Ok, string Message) Start()
        {
            lock (_lock)
            {
                if (_process is { HasExited: false }) return (true, "訓練介面已在啟動中。");
                if (IsReachable()) return (true, "訓練介面已在執行（不是由這個網站啟動的）。");

                bool windows = OperatingSystem.IsWindows();
                var script = Path.Combine(_paths.AppDir, windows ? "start-ml-ui.bat" : "start-ml-ui.sh");
                if (!File.Exists(script)) return (false, $"找不到啟動腳本：{script}");

                var info = windows
                    ? new ProcessStartInfo("cmd.exe", $"/c \"\"{script}\"\"")
                    : new ProcessStartInfo("bash", $"\"{script}\"");
                info.WorkingDirectory = _paths.AppDir;
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                info.Environment["STOCK_ML_DATA"] = _paths.DataDir;
                info.Environment["STOCK_ML_MODELS"] = _paths.ModelDir;
                info.Environment["PYTHON"] = _paths.PythonPath;
                info.Environment["PORT"] = _paths.UiPort.ToString();
                info.Environment["QS_NO_PAUSE"] = "1";
                info.Environment["PYTHONIOENCODING"] = "utf-8";

                try
                {
                    Directory.CreateDirectory(_paths.DataDir);
                    Directory.CreateDirectory(_paths.ModelDir);
                    _log.Clear();
                    var process = new Process { StartInfo = info, EnableRaisingEvents = true };
                    process.OutputDataReceived += (_, e) => Append(e.Data);
                    process.ErrorDataReceived += (_, e) => Append(e.Data);
                    process.Exited += (_, _) => Append("（訓練介面程序已結束）");
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    _process = process;
                    return (true, "已啟動訓練介面；第一次需要建立 Python 環境並安裝套件，可能要數分鐘。");
                }
                catch (Exception ex)
                {
                    return (false, $"啟動失敗：{ex.Message}");
                }
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (_process is { HasExited: false } process)
                {
                    try { process.Kill(entireProcessTree: true); } catch (Exception) { /* 已結束 */ }
                }
                _process = null;
            }
        }

        private void Append(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (_lock)
            {
                _log.Enqueue(line.TrimEnd());
                while (_log.Count > MaxLogLines) _log.Dequeue();
            }
        }

        public void Dispose() => Stop();
    }
}
