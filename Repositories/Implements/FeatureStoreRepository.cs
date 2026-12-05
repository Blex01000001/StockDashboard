using System.Globalization;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Ml;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services.Ml;

namespace StockDashboard.Repositories.Implements
{
    public class FeatureStoreRepository : IFeatureStoreRepository
    {
        public IFeatureStoreWriter Create(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            foreach (var f in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
                if (File.Exists(f)) File.Delete(f);
            return new Writer(path);
        }

        public async Task<List<FeatureDatasetInfo>> ListAsync(string dataDir)
        {
            var list = new List<FeatureDatasetInfo>();
            if (!Directory.Exists(dataDir)) return list;
            foreach (var file in Directory.GetFiles(dataDir, "*.db").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var info = new FileInfo(file);
                    var item = new FeatureDatasetInfo { Name = Path.GetFileNameWithoutExtension(file), Path = file, SizeBytes = info.Length };
                    using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                    await connection.OpenAsync();
                    using (var cmd = connection.CreateCommand())
                    {
                        cmd.CommandText = "SELECT COUNT(*) FROM Features";
                        item.Rows = Convert.ToInt32(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                    }
                    using (var cmd = connection.CreateCommand())
                    {
                        cmd.CommandText = "SELECT key, value FROM Meta";
                        using var reader = await cmd.ExecuteReaderAsync();
                        while (await reader.ReadAsync()) item.Meta[reader.GetString(0)] = reader.GetString(1);
                    }
                    list.Add(item);
                }
                catch (SqliteException) { /* 不是特徵資料庫或寫到一半的檔案：略過 */ }
            }
            return list;
        }

        private sealed class Writer : IFeatureStoreWriter
        {
            private readonly SqliteConnection _connection;
            private SqliteTransaction? _transaction;
            private SqliteCommand? _insert;
            private readonly int _count = FeatureBuilder.Count;

            public Writer(string path)
            {
                _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
                _connection.Open();
                using (var pragma = _connection.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA journal_mode = OFF; PRAGMA synchronous = OFF;";   // 匯出失敗就整個重來，不需要保護中間狀態
                    pragma.ExecuteNonQuery();
                }
                var columns = string.Join(", ", FeatureBuilder.Names.Select(n => $"{n} REAL"));
                using var create = _connection.CreateCommand();
                create.CommandText =
                    $"CREATE TABLE Features (stock_id TEXT NOT NULL, trade_date TEXT NOT NULL, {columns}, ret_net REAL NOT NULL, win INTEGER NOT NULL, exit_date TEXT NOT NULL, is_signal INTEGER NOT NULL, pattern_key TEXT, strength REAL);" +
                    "CREATE TABLE Meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);";
                create.ExecuteNonQuery();
            }

            public Task WriteAsync(IReadOnlyList<FeatureRow> rows)
            {
                _transaction = _connection.BeginTransaction();
                _insert = _connection.CreateCommand();
                _insert.Transaction = _transaction;
                var names = string.Join(", ", FeatureBuilder.Names);
                var values = string.Join(", ", Enumerable.Range(0, _count).Select(i => $"$f{i}"));
                _insert.CommandText = $"INSERT INTO Features (stock_id, trade_date, {names}, ret_net, win, exit_date, is_signal, pattern_key, strength) VALUES ($s, $d, {values}, $r, $w, $e, $i, $p, $t)";
                var s = _insert.Parameters.Add("$s", SqliteType.Text); var d = _insert.Parameters.Add("$d", SqliteType.Text);
                var f = Enumerable.Range(0, _count).Select(i => _insert.Parameters.Add($"$f{i}", SqliteType.Real)).ToArray();
                var r = _insert.Parameters.Add("$r", SqliteType.Real); var w = _insert.Parameters.Add("$w", SqliteType.Integer);
                var e = _insert.Parameters.Add("$e", SqliteType.Text); var i2 = _insert.Parameters.Add("$i", SqliteType.Integer);
                var p = _insert.Parameters.Add("$p", SqliteType.Text); var t = _insert.Parameters.Add("$t", SqliteType.Real);
                foreach (var row in rows)
                {
                    s.Value = row.StockId; d.Value = row.TradeDate;
                    for (int k = 0; k < _count; k++) f[k].Value = double.IsNaN(row.Features[k]) ? DBNull.Value : row.Features[k];
                    r.Value = row.NetReturn; w.Value = row.NetReturn > 0 ? 1 : 0; e.Value = row.ExitDate; i2.Value = row.IsSignal ? 1 : 0;
                    p.Value = (object?)row.PatternKey ?? DBNull.Value; t.Value = (object?)row.Strength ?? DBNull.Value;
                    _insert.ExecuteNonQuery();
                }
                _transaction.Commit();
                _transaction.Dispose(); _transaction = null;
                _insert.Dispose(); _insert = null;
                return Task.CompletedTask;
            }

            public Task CompleteAsync(IReadOnlyDictionary<string, string> meta)
            {
                using (var tx = _connection.BeginTransaction())
                {
                    foreach (var (key, value) in meta)
                    {
                        using var cmd = _connection.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = "INSERT OR REPLACE INTO Meta (key, value) VALUES ($k, $v)";
                        cmd.Parameters.AddWithValue("$k", key);
                        cmd.Parameters.AddWithValue("$v", value);
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                using var index = _connection.CreateCommand();
                index.CommandText = "CREATE INDEX idx_features_date ON Features (trade_date); CREATE INDEX idx_features_stock ON Features (stock_id, trade_date);";
                index.ExecuteNonQuery();
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                _transaction?.Dispose();
                _insert?.Dispose();
                _connection.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
