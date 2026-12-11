using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace OpenAxis.SolidWorks.Protocol
{
    /// <summary>
    /// OpenAxis protocol client (OpenAxis 1.0). Owns a WebSocket connection to the Rotatrix
    /// host, frames MessagePack messages, runs the handshake, keeps the connection alive with
    /// heartbeats, and reconnects with backoff. It is transport + framing only: it raises an
    /// event per inbound message and exposes typed send helpers. All navigation logic lives in
    /// <c>NavigationSession</c>.
    ///
    /// Threading: events fire on a background receive thread. Consumers that touch the
    /// SOLIDWORKS API MUST marshal to the SOLIDWORKS main thread themselves. Sends are safe to
    /// call from any thread — they are queued and drained by a single sender task.
    /// </summary>
    internal sealed class OpenAxisClient : IDisposable
    {
        public const string ProtoVersion = "openaxis/1.0";

        // Default native endpoint (SPEC "Transport").
        private readonly string _url;
        private readonly string _clientName;

        private CancellationTokenSource _cts;
        private Task _runLoop;
        private ClientWebSocket _ws;
        private readonly BlockingCollection<byte[]> _sendQueue = new BlockingCollection<byte[]>(new ConcurrentQueue<byte[]>());
        private volatile bool _running;
        private volatile bool _accepted;
        private long _rpcId;

        public OpenAxisClient(string clientName, string url = "ws://127.0.0.1:6607")
        {
            _clientName = clientName;
            _url = url;
        }

        // ---- Events (raised on background thread) --------------------------

        public event Action Connected;
        public event Action Disconnected;
        public event Action<IDictionary<string, object>> Request;
        public event Action<IDictionary<string, object>> Response;
        public event Action<long> MotionStart;
        public event Action<long> MotionEnd;
        public event Action<IDictionary<string, object>> CameraPose;
        public event Action<IDictionary<string, object>> CameraPivot;
        public event Action<int> Buttons;
        public event Action<string> Log;

        // ---- Lifecycle ------------------------------------------------------

        public void Start()
        {
            if (_running) return;
            if (_runLoop != null && !_runLoop.IsCompleted) { _runLoop.Wait(2000); if (!_runLoop.IsCompleted) { Log?.Invoke("Previous connection is shutting down; toggle enable again shortly."); return; } }
            _cts?.Dispose();
            _running = true;
            _cts = new CancellationTokenSource();
            _runLoop = Task.Run(() => RunAsync(_cts.Token));
        }

        public void Stop()
        {
            _running = false;
            _accepted = false;
            _cts?.Cancel();
            try { _ws?.Abort(); } catch { }
        }

        public void Dispose()
        {
            Stop();
            try { _runLoop?.Wait(1000); } catch { }
            _sendQueue.Dispose();
            _cts?.Dispose();
        }

        // ---- Reconnecting run loop -----------------------------------------

        private async Task RunAsync(CancellationToken ct)
        {
            int backoffMs = 500;
            while (!ct.IsCancellationRequested && _running)
            {
                try
                {
                    _ws = new ClientWebSocket();
                    _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
                    Log?.Invoke($"Connecting to {_url} ...");
                    await _ws.ConnectAsync(new Uri(_url), ct).ConfigureAwait(false);

                    backoffMs = 500;
                    Log?.Invoke("Connected.");

                    // Handshake: hello first.
                    while (_sendQueue.TryTake(out _)) { }
                    SendHello();

                    // Per-connection token so the sender/heartbeat tasks stop on disconnect
                    // (not just on Stop) and never accumulate across reconnects.
                    using (var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        var connToken = connCts.Token;
                        var sender = Task.Run(() => SenderLoop(connToken), connToken);
                        var heartbeat = Task.Run(() => HeartbeatLoop(connToken), connToken);
                        try { await ReceiveLoop(connToken).ConfigureAwait(false); }
                        finally {
                            _accepted = false;
                            connCts.Cancel();
                            try { _ws.Abort(); } catch { }
                            await Task.WhenAll(sender, heartbeat).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log?.Invoke("Connection error: " + ex.Message);
                }
                finally
                {
                    _accepted = false;
                    Disconnected?.Invoke();
                    try { _ws?.Dispose(); } catch { }
                    _ws = null;
                }

                if (ct.IsCancellationRequested || !_running) break;

                // Drain any queued-but-unsent frames from the dead connection.
                while (_sendQueue.TryTake(out _)) { }

                await DelaySafe(backoffMs, ct).ConfigureAwait(false);
                backoffMs = Math.Min(backoffMs * 2, 5000);
            }
        }

        private async Task ReceiveLoop(CancellationToken ct)
        {
            var buffer = new byte[64 * 1024];
            using (var ms = new System.IO.MemoryStream())
            {
                while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
                {
                    ms.SetLength(0);
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            // End the connection; the reconnect loop owns cleanup.
                            return;
                        }
                        if (ms.Length + result.Count > 4 * 1024 * 1024) throw new InvalidOperationException("Oversized OpenAxis frame");
                        if (result.MessageType != WebSocketMessageType.Binary) throw new InvalidOperationException("Expected a binary frame");
                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    if (ms.Length == 0) continue;
                    try
                    {
                        Dispatch(ms.ToArray());
                    }
                    catch (Exception ex)
                    {
                        Log?.Invoke("Failed to handle message: " + ex.Message);
                    }
                }
            }
        }

        private async Task SenderLoop(CancellationToken ct)
        {
            try
            {
                foreach (var frame in _sendQueue.GetConsumingEnumerable(ct))
                {
                    if (_ws == null || _ws.State != WebSocketState.Open) continue;
                    await _ws.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log?.Invoke("Send error: " + ex.Message); try { _ws?.Abort(); } catch { } }
        }

        private async Task HeartbeatLoop(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                    // Cheap and harmless during motion; required during idle (server drops after 5s).
                    Send(new Dictionary<string, object> { ["type"] = "heartbeat" });
                }
            }
            catch (OperationCanceledException) { }
        }

        private static async Task DelaySafe(int ms, CancellationToken ct)
        {
            try { await Task.Delay(ms, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
        }

        // ---- Inbound dispatch ----------------------------------------------

        private void Dispatch(byte[] data)
        {
            if (!(MsgPack.Decode(data) is Dictionary<string, object> m)) return;
            string type = Msg.Type(m);
            switch (type)
            {
                case "hello_ack":
                    if (Msg.Str(m, "proto") != ProtoVersion) { _ws.Abort(); break; }
                    if (!_accepted) { _accepted = true; Log?.Invoke("OpenAxis 1.0 handshake accepted."); Connected?.Invoke(); }
                    break;
                case "error": Log?.Invoke("Server error: " + Msg.Str(m, "code") + " " + Msg.Str(m, "message")); break;
                case "request": if (_accepted) Request?.Invoke(m); break;
                case "response": if (_accepted) Response?.Invoke(m); break;
                case "motion_start": if (_accepted) MotionStart?.Invoke(Msg.Int(m, "gesture_id", -1)); break;
                case "motion_end": if (_accepted) MotionEnd?.Invoke(Msg.Int(m, "gesture_id", -1)); break;
                case "navigation.state": Log?.Invoke("Navigation state received for gesture "+Msg.Int(m,"gesture_id",-1)); break;
                case "camera.pose": if (_accepted) CameraPose?.Invoke(m); break;
                case "camera.pivot": if (_accepted) CameraPivot?.Invoke(m); break;
                case "buttons": if (_accepted) Buttons?.Invoke((int)Msg.Int(m, "buttons")); break;
                default: break;
            }
        }

        // ---- Outbound send helpers -----------------------------------------

        public void Send(IDictionary<string, object> message)
        {
            if (!_running || (!_accepted && Msg.Type(message) != "hello")) return;
            try { _sendQueue.Add(MsgPack.Encode(message)); }
            catch (InvalidOperationException) { /* queue completed */ }
        }

        public void SendHello() => Send(new Dictionary<string, object>
        {
            ["type"] = "hello",
            ["proto"] = ProtoVersion,
            ["client_name"] = _clientName,
            ["client_version"] = OpenAxisAddin.Version,
            ["target"] = new Dictionary<string, object> { ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ["app"] = "SLDWORKS" },
        });

        public void SendTags(IEnumerable<string> tags) => Send(new Dictionary<string, object>
        {
            ["type"] = "tags",
            ["tags"] = new List<object>(AsObjects(tags)),
        });

        public void SendCapabilities(params string[] caps) => Send(new Dictionary<string, object>
        {
            ["type"] = "capabilities",
            ["capabilities"] = new List<object>(caps),
        });

        public long SendCommand(string name)
        {
            if (!_accepted) return -1;
            long id = Interlocked.Increment(ref _rpcId);
            Send(new Dictionary<string, object> {
                ["type"] = "request", ["id"] = id, ["method"] = "command.execute",
                ["params"] = new Dictionary<string, object> { ["name"] = name }
            });
            return id;
        }

        private static IEnumerable<object> AsObjects(IEnumerable<string> items)
        {
            foreach (var s in items) yield return s;
        }

        private static List<object> ToList(double[] v)
        {
            var l = new List<object>(v.Length);
            foreach (var x in v) l.Add(x);
            return l;
        }
    }
}
