using System;
using System.IO;
using System.Linq;
using System.Text;

namespace GpuClocksmith.Monitoring
{
    /// <summary>Writes every sample to a CSV file that opens straight in Excel.</summary>
    internal sealed class CsvLogger : IDisposable
    {
        private StreamWriter? writer;

        public string? FilePath { get; private set; }
        public string? Error { get; private set; }
        public bool IsOpen => writer != null;

        public void Open(string folder)
        {
            Close();
            Error = null;
            try
            {
                Directory.CreateDirectory(folder);
                FilePath = Path.Combine(folder, $"GPU-Clocksmith_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.csv");
                writer = new StreamWriter(FilePath, false, new UTF8Encoding(true)) { AutoFlush = false };
                writer.WriteLine("Time," + string.Join(",", Metrics.All.Select(m => Quote($"{m.Name} ({m.Unit})"))) + ",Limited by,Game");
                writer.Flush();
            }
            catch (Exception ex)
            {
                Error = "Couldn't start the log: " + ex.Message;
                writer = null;
                FilePath = null;
            }
        }

        public void Write(Sample s)
        {
            if (writer == null) return;
            try
            {
                var sb = new StringBuilder();
                sb.Append(s.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                foreach (var m in Metrics.All)
                {
                    sb.Append(',');
                    var v = m.Get(s);
                    if (v.HasValue) sb.Append(m.Format(v));
                }
                sb.Append(',').Append(Quote(s.Gpu != null ? string.Join(" + ", s.Gpu.Limits) : ""));
                sb.Append(',').Append(Quote(s.Frames?.ProcessName ?? ""));
                writer.WriteLine(sb.ToString());
                writer.Flush();
            }
            catch (Exception ex)
            {
                Error = "Logging stopped: " + ex.Message;
                Close();
            }
        }

        private static string Quote(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";

        public void Close()
        {
            try { writer?.Dispose(); } catch { /* disk gone */ }
            writer = null;
        }

        public void Dispose() => Close();
    }
}
