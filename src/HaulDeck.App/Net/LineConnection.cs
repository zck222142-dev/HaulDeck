using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HaulDeck.Net
{
    /// <summary>A TCP connection that sends and receives one JSON message per line.</summary>
    public sealed class LineConnection : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly object _writeLock = new object();
        private int _closed;

        public LineConnection(TcpClient tcp)
        {
            _tcp = tcp;
            _tcp.NoDelay = true;
            var stream = tcp.GetStream();
            _reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            _writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        }

        public string RemoteAddress
        {
            get
            {
                try
                {
                    var ep = _tcp.Client.RemoteEndPoint as System.Net.IPEndPoint;
                    var addr = ep?.Address;
                    if (addr != null && addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
                    return addr?.ToString() ?? "";
                }
                catch { return ""; }
            }
        }

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        public bool Send(string line)
        {
            if (IsClosed) return false;
            try
            {
                lock (_writeLock) _writer.WriteLine(line);
                return true;
            }
            catch
            {
                Dispose();
                return false;
            }
        }

        public bool Send(object message) => Send(JsonSerializer.Serialize(message));

        /// <summary>Reads one line, or null on disconnect/timeout.</summary>
        public async Task<string> ReadLineAsync(TimeSpan timeout, CancellationToken ct)
        {
            if (IsClosed) return null;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                var line = await _reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line == null) Dispose();
                return line;
            }
            catch
            {
                Dispose();
                return null;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { _tcp.Close(); } catch { }
        }

        // ---------- tiny JSON helpers ----------

        public static string TypeOf(string line, out JsonDocument doc)
        {
            doc = null;
            try
            {
                doc = JsonDocument.Parse(line);
                return doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            }
            catch
            {
                doc?.Dispose();
                doc = null;
                return null;
            }
        }

        public static string Str(JsonDocument doc, string name) =>
            doc != null && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
