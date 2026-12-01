using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HaulDeck.Net
{
    /// <summary>
    /// Map mirror, game PC side. Paired deck PCs connect on TCP 47804, send their pairing
    /// token, then receive JPEG frames of the chosen screen area:
    ///   [4-byte little-endian length][JPEG bytes]   (length 0 = no area chosen yet)
    /// The screen is only captured while someone is watching.
    /// </summary>
    public sealed class MapStreamServer : IDisposable
    {
        public const int Port = 47804;

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private TcpListener _listener;
        private Thread _captureThread;
        private int _viewers;
        private byte[] _latest = Array.Empty<byte>();
        private long _seq;

        public int Viewers => Volatile.Read(ref _viewers);

        public void Start()
        {
            _ = Task.Run(AcceptLoop);
            // WPF imaging wants an STA thread.
            _captureThread = new Thread(CaptureLoop) { IsBackground = true, Name = "MapCapture" };
            _captureThread.SetApartmentState(ApartmentState.STA);
            _captureThread.Start();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener?.Stop(); } catch { }
        }

        private void CaptureLoop()
        {
            var lastEmpty = DateTime.MinValue;
            while (!_cts.IsCancellationRequested)
            {
                var s = Settings.Current;
                var fps = Math.Clamp(s.MapFps, 2, 30);
                if (Viewers > 0)
                {
                    if (s.MapWidth > 10 && s.MapHeight > 10)
                    {
                        var jpg = Services.ScreenCapture.CaptureJpeg(s.MapX, s.MapY, s.MapWidth, s.MapHeight, 70, 1600);
                        if (jpg != null) { Volatile.Write(ref _latest, jpg); Interlocked.Increment(ref _seq); }
                    }
                    else if ((DateTime.UtcNow - lastEmpty).TotalSeconds > 1)
                    {
                        Volatile.Write(ref _latest, Array.Empty<byte>());   // "no area chosen"
                        Interlocked.Increment(ref _seq);
                        lastEmpty = DateTime.UtcNow;
                    }
                }
                Thread.Sleep(1000 / fps);
            }
        }

        private async Task AcceptLoop()
        {
            try
            {
                _listener = new TcpListener(IPAddress.Any, Port);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();
            }
            catch (Exception ex)
            {
                Log.Write("Map stream port unavailable: " + ex.Message);
                return;
            }

            while (!_cts.IsCancellationRequested)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch { if (_cts.IsCancellationRequested) return; continue; }
                _ = Task.Run(() => Serve(tcp));
            }
        }

        private async Task Serve(TcpClient tcp)
        {
            using (tcp)
            {
                tcp.NoDelay = true;
                var stream = tcp.GetStream();
                try
                {
                    // Hello line: {"clientId":"…","token":"…"} — only paired deck PCs get the picture.
                    string hello;
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, leaveOpen: true))
                    {
                        var readTask = reader.ReadLineAsync();
                        if (await Task.WhenAny(readTask, Task.Delay(5000)).ConfigureAwait(false) != readTask) return;
                        hello = await readTask.ConfigureAwait(false);
                    }
                    if (!Authorized(hello)) return;

                    Interlocked.Increment(ref _viewers);
                    try
                    {
                        long sent = -1;
                        var lenBuf = new byte[4];
                        while (!_cts.IsCancellationRequested && tcp.Connected)
                        {
                            var seq = Interlocked.Read(ref _seq);
                            if (seq == sent) { await Task.Delay(15).ConfigureAwait(false); continue; }
                            sent = seq;
                            var frame = Volatile.Read(ref _latest);
                            BitConverter.TryWriteBytes(lenBuf, frame.Length);
                            await stream.WriteAsync(lenBuf, 0, 4, _cts.Token).ConfigureAwait(false);
                            if (frame.Length > 0) await stream.WriteAsync(frame, 0, frame.Length, _cts.Token).ConfigureAwait(false);
                        }
                    }
                    finally { Interlocked.Decrement(ref _viewers); }
                }
                catch { /* viewer closed */ }
            }
        }

        private static bool Authorized(string hello)
        {
            try
            {
                using var doc = JsonDocument.Parse(hello ?? "");
                var id = doc.RootElement.GetProperty("clientId").GetString();
                var token = doc.RootElement.GetProperty("token").GetString();
                return Settings.Current.PairedClients.Any(p => p.ClientId == id && !string.IsNullOrEmpty(p.Token) && p.Token == token);
            }
            catch { return false; }
        }
    }

    /// <summary>Map mirror, deck PC side: connects and hands each JPEG frame to the viewer.</summary>
    public sealed class MapStreamClient : IDisposable
    {
        public event Action<byte[]> Frame;          // empty array = no area chosen on the game PC
        public event Action<string> Status;

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        public void Start(string host)
        {
            _ = Task.Run(() => Loop(host));
        }

        public void Dispose() => _cts.Cancel();

        private async Task Loop(string host)
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    Status?.Invoke("Connecting to the game PC…");
                    using var tcp = new TcpClient { NoDelay = true, ReceiveBufferSize = 1 << 20 };
                    using (var t = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                    {
                        t.CancelAfter(4000);
                        await tcp.ConnectAsync(host, MapStreamServer.Port, t.Token).ConfigureAwait(false);
                    }
                    var stream = tcp.GetStream();
                    var s = Settings.Current;
                    var hello = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { clientId = s.ClientId, token = s.PairToken }) + "\n");
                    await stream.WriteAsync(hello, 0, hello.Length, _cts.Token).ConfigureAwait(false);
                    Status?.Invoke("");

                    var lenBuf = new byte[4];
                    while (!_cts.IsCancellationRequested)
                    {
                        await ReadExactly(stream, lenBuf, 4).ConfigureAwait(false);
                        var len = BitConverter.ToInt32(lenBuf, 0);
                        if (len < 0 || len > 20_000_000) throw new IOException("bad frame");
                        var frame = new byte[len];
                        if (len > 0) await ReadExactly(stream, frame, len).ConfigureAwait(false);
                        Frame?.Invoke(frame);
                    }
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested) { return; }
                catch
                {
                    Status?.Invoke("Can't reach the game PC's map. Retrying…");
                }
                try { await Task.Delay(2000, _cts.Token).ConfigureAwait(false); } catch { return; }
            }
        }

        private async Task ReadExactly(NetworkStream stream, byte[] buffer, int count)
        {
            var read = 0;
            while (read < count)
            {
                var n = await stream.ReadAsync(buffer, read, count - read, _cts.Token).ConfigureAwait(false);
                if (n <= 0) throw new IOException("closed");
                read += n;
            }
        }
    }
}
