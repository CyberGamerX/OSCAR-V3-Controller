using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

// OSCAR Serial Protocol V1. Attach to an active GameObject.
// Call public methods from Unity's main thread. Only the worker accesses the open serial port.
public sealed class SerialCommunication : MonoBehaviour
{
    public const int MaxFrame = 512;
    public const int MaxSamples = 8;
    public const int MaxArguments = 16;
    private const int MaxPending = 16;
    private const int MaxQueuedFrames = 256;
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    [SerializeField] private string portName = "COM3";
    [SerializeField] private int baudRate = 115200;
    [SerializeField] private int startupDelayMs = 1500;
    [SerializeField] private int receiptTimeoutMs = 500;
    [SerializeField] private int executionTimeoutMs = 5000;
    [SerializeField] private int sendIntervalMs = 10;
    [SerializeField] private bool warnUnknownChannels = true;

    public struct Sample
    {
        public readonly string Channel;
        public readonly ulong TimestampUs;
        public readonly float Value;
        public Sample(string channel, ulong timestampUs, float value) { Channel = channel; TimestampUs = timestampUs; Value = value; }
    }

    public struct RequestContext
    {
        public readonly uint Id;
        internal readonly ulong Token;
        internal RequestContext(uint id, ulong token) { Id = id; Token = token; }
    }

    public sealed class Response
    {
        public uint Id { get; }
        public string Status { get; }
        public string[] Values { get; }
        public bool Success => Status == "Success";
        public string Error => Status == "Failure" && Values.Length > 0 ? Values[0] : null;
        internal Response(uint id, string status, string[] values) { Id = id; Status = status; Values = values; }
        public int GetInt(int index) => int.Parse(Values[index], NumberStyles.Integer, Culture);
        public ulong GetTimestamp(int index) => ulong.Parse(Values[index], NumberStyles.None, Culture);
        public float GetFloat(int index) => float.Parse(Values[index], NumberStyles.Float, Culture);
        public Sample GetSample(int index = 0) => new Sample(Values[index], GetTimestamp(index + 1), GetFloat(index + 2));
    }

    private sealed class Pending
    {
        public readonly TaskCompletionSource<Response> Completion = new TaskCompletionSource<Response>(TaskCreationOptions.RunContinuationsAsynchronously);
        public long Deadline;
        public int Timeout;
        public bool Received;
    }

    // The worker owns the port and its frame assembly. Queues are the only shared data path.
    private sealed class Session
    {
        public SerialPort Port;
        public Thread Worker;
        public volatile bool Stop;
        public volatile Exception Fault;
        public readonly ConcurrentQueue<string> Incoming = new ConcurrentQueue<string>();
        public readonly ConcurrentQueue<string> Control = new ConcurrentQueue<string>();
        public readonly ConcurrentQueue<string> Data = new ConcurrentQueue<string>();
        public int Rejected;
    }

    public bool IsConnected { get; private set; }
    public uint MissingDataPackets { get; private set; }
    public uint DroppedSamples { get; private set; }
    public int RejectedFrames { get; private set; }
    public event Action<Sample[]> OnDataReceived;
    public event Action<uint> OnRequestReceived;
    public event Action OnConnected;
    public event Action OnDisconnected;
    public event Action<string, string> OnDebugReceived;

    private readonly Dictionary<string, Action<RequestContext, string[]>> functions = new Dictionary<string, Action<RequestContext, string[]>>(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<Sample>> channels = new Dictionary<string, Action<Sample>>(StringComparer.Ordinal);
    private readonly HashSet<string> unknownChannels = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<uint, Pending> pending = new Dictionary<uint, Pending>();
    private readonly Dictionary<uint, ulong> incomingRequests = new Dictionary<uint, ulong>();
    private readonly List<uint> expired = new List<uint>(MaxPending);
    private readonly List<string> batch = new List<string>(MaxSamples);
    private Session session;
    private uint nextId = 1, nextSequence, lastSequence;
    private ulong nextToken = 1;
    private bool haveSequence;
    private long batchStarted;
    private static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    // Explicit connection, including a protocol-version handshake. Call from Play mode.
    public Task ConnectAsync() => ConnectAsync(portName);
    public async Task ConnectAsync(string name)
    {
        if (session != null) throw new InvalidOperationException("A serial connection is already open or opening.");
        if (!isActiveAndEnabled) throw new InvalidOperationException("SerialCommunication must be active.");
        var port = new SerialPort(name, baudRate, Parity.None, 8, StopBits.One) { ReadTimeout = 50, WriteTimeout = 100, DtrEnable = true, RtsEnable = false, Handshake = Handshake.None };
        try { port.Open(); } catch { port.Dispose(); throw; }
        var current = new Session { Port = port };
        session = current;
        MissingDataPackets = DroppedSamples = 0;
        RejectedFrames = 0;
        nextSequence = 0;
        haveSequence = false;
        unknownChannels.Clear();
        current.Worker = new Thread(() => SerialWorker(current)) { IsBackground = true, Name = "OSCAR Serial" };
        try
        {
            current.Worker.Start();
            // Opening some USB serial devices resets them. Allow firmware startup before Hello.
            if (startupDelayMs > 0) await Task.Delay(startupDelayMs);
            if (session != current) throw new IOException("Connection closed during startup.");
            Response hello = await SendRequest("Hello", executionTimeoutMs, new object[0]);
            if (session != current || !hello.Success || hello.Values.Length != 1 || hello.Values[0] != "1") throw new IOException("OSCAR protocol handshake failed.");
            IsConnected = true;
            OnConnected?.Invoke();
        }
        catch
        {
            if (session == current) Disconnect();
            throw;
        }
    }

    public void Disconnect()
    {
        Session old = session;
        if (old == null) return;
        session = null;
        IsConnected = false;
        old.Stop = true;
        // Read/write operations use finite timeouts; let the worker dispose its own port.
        if (old.Worker != null && old.Worker.IsAlive) old.Worker.Join(250);
        else { try { old.Port.Dispose(); } catch { } }
        foreach (Pending request in pending.Values) request.Completion.TrySetException(new IOException("Serial connection closed."));
        pending.Clear();
        incomingRequests.Clear();
        batch.Clear();
        haveSequence = false;
        OnDisconnected?.Invoke();
    }

    private void OnDisable() { Disconnect(); }
    private void OnDestroy() { Disconnect(); }
    public static string[] GetPorts() => SerialPort.GetPortNames();

    // Unknown names are still delivered through OnDataReceived; registration is optional routing.
    public void RegisterChannel(string name, Action<Sample> handler)
    {
        if (!ValidName(name)) throw new ArgumentException("Invalid channel name.");
        channels[name] = handler;
        unknownChannels.Remove(name);
    }

    public void RegisterFunction(string name, Action<RequestContext, string[]> handler)
    {
        if (!ValidName(name) || handler == null || name == "Hello") throw new ArgumentException("Invalid function registration.");
        functions[name] = handler;
    }

    public bool IsRequestActive(RequestContext request) => incomingRequests.TryGetValue(request.Id, out ulong token) && token == request.Token;

    public bool ReturnSuccess(RequestContext request, params object[] values)
    {
        if (!IsRequestActive(request) || !SendResponse(request.Id, "Success", values)) return false;
        incomingRequests.Remove(request.Id);
        return true;
    }

    public bool ReturnFailure(RequestContext request, string error, params object[] details)
    {
        if (!IsRequestActive(request) || !ValidName(error)) return false;
        object[] values = new object[details.Length + 1];
        values[0] = error;
        Array.Copy(details, 0, values, 1, details.Length);
        if (!SendResponse(request.Id, "Failure", values)) return false;
        incomingRequests.Remove(request.Id);
        return true;
    }

    // The default method treats all following values as arguments, including integer arguments.
    public Task<Response> CallFunctionAsync(string name, params object[] values) => CallFunctionWithTimeoutAsync(name, executionTimeoutMs, values);
    public Task<Response> CallFunctionWithTimeoutAsync(string name, int timeoutMs, params object[] values)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to OSCAR first.");
        return SendRequest(name, timeoutMs, values);
    }

    private Task<Response> SendRequest(string name, int timeoutMs, object[] values)
    {
        if (!ValidName(name) || timeoutMs <= 0 || values == null || values.Length > MaxArguments) throw new ArgumentException("Invalid function request.");
        if (pending.Count >= MaxPending) throw new InvalidOperationException("Too many pending requests.");
        uint id;
        do { id = nextId++; } while (id == 0 || pending.ContainsKey(id));
        string frame = BuildFrame("@Q," + id.ToString(Culture) + "," + name, values);
        var request = new Pending { Deadline = Now + Math.Max(1, receiptTimeoutMs), Timeout = timeoutMs };
        pending.Add(id, request);
        if (!QueueFrame(frame, true)) { pending.Remove(id); throw new IOException("Serial transmit queue is full or closed."); }
        return request.Completion.Task;
    }

    public bool SendDebug(string message, string level = "Info")
    {
        if (!ValidName(level)) return false;
        return QueueFrame(BuildFrame("@L," + level, new object[] { message }), true);
    }

    // Optional Unity -> Arduino measurement stream, using the same batching as Arduino.
    public bool AddSample(string channel, ulong timestampUs, float value)
    {
        if (!IsConnected || !ValidName(channel) || float.IsNaN(value) || float.IsInfinity(value)) { DroppedSamples++; return false; }
        string record = channel + "," + timestampUs.ToString(Culture) + "," + value.ToString("R", Culture);
        int length = 14 + record.Length; // Reserve the largest possible sequence header and newline.
        foreach (string existing in batch) length += existing.Length + 1;
        if (batch.Count > 0 && length > MaxFrame) FlushSamples();
        if (batch.Count == 0) batchStarted = Now;
        batch.Add(record);
        return batch.Count < MaxSamples || FlushSamples();
    }

    public bool FlushSamples()
    {
        if (batch.Count == 0) return true;
        string frame = "@D," + (nextSequence++).ToString(Culture) + ";" + string.Join(";", batch) + "\n";
        bool ok = QueueFrame(frame, false);
        if (!ok) DroppedSamples += (uint)batch.Count;
        batch.Clear();
        return ok;
    }

    private bool QueueFrame(string frame, bool control)
    {
        Session current = session;
        if (current == null || current.Stop || current.Fault != null || frame == null || frame.Length > MaxFrame) return false;
        var queue = control ? current.Control : current.Data;
        if (queue.Count >= MaxQueuedFrames) return false;
        queue.Enqueue(frame);
        return true;
    }

    private bool SendResponse(uint id, string status, object[] values)
    {
        if (values == null || values.Length > MaxArguments) return false;
        return QueueFrame(BuildFrame("@R," + id.ToString(Culture) + "," + status, values), true);
    }

    // Only this thread performs serial I/O. No Unity API calls here.
    private static void SerialWorker(Session current)
    {
        byte[] input = new byte[1024];
        var frame = new StringBuilder(MaxFrame);
        bool receiving = false;
        try
        {
            while (!current.Stop)
            {
                bool didWork = false;
                int available = Math.Min(input.Length, current.Port.BytesToRead);
                if (available > 0)
                {
                    int count = 0;
                    try { count = current.Port.Read(input, 0, available); } catch (TimeoutException) { }
                    for (int i = 0; i < count; i++)
                    {
                        byte c = input[i];
                        if (c == '@') { frame.Clear(); receiving = true; }
                        if (!receiving) continue;
                        if (c == '\n')
                        {
                            if (frame.Length > 0 && frame[frame.Length - 1] == '\r') frame.Length--;
                            if (current.Incoming.Count >= MaxQueuedFrames) throw new IOException("Incoming serial queue overflow.");
                            current.Incoming.Enqueue(frame.ToString());
                            frame.Clear();
                            receiving = false;
                            continue;
                        }
                        if (frame.Length >= MaxFrame - 1 || c == 0 || c > 127) { receiving = false; Interlocked.Increment(ref current.Rejected); continue; }
                        frame.Append((char)c);
                    }
                    didWork = count > 0;
                }
                // Write whole frames in priority order. A write error ends the connection.
                for (int i = 0; i < 8 && !current.Stop; i++)
                {
                    if (!current.Control.TryDequeue(out string outgoing) && !current.Data.TryDequeue(out outgoing)) break;
                    byte[] bytes = Encoding.ASCII.GetBytes(outgoing);
                    current.Port.Write(bytes, 0, bytes.Length);
                    didWork = true;
                }
                if (!didWork) Thread.Sleep(1);
            }
        }
        catch (Exception ex) { if (!current.Stop) current.Fault = ex; }
        finally { try { current.Port.Dispose(); } catch { } }
    }

    // Decode and dispatch on the main thread; graph/UI listeners never run on the worker.
    private void Update()
    {
        Session current = session;
        if (current == null) return;
        RejectedFrames += Interlocked.Exchange(ref current.Rejected, 0);
        for (int i = 0; i < MaxQueuedFrames && current.Incoming.TryDequeue(out string frame); i++)
        {
            if (session != current) return;
            try { ParseFrame(frame); }
            catch (Exception ex) { UnityEngine.Debug.LogException(ex); }
        }
        if (session != current) return;
        if (current.Fault != null) { UnityEngine.Debug.LogError("[OSCAR] " + current.Fault.Message); Disconnect(); return; }
        long now = Now;
        expired.Clear();
        foreach (var entry in pending) if (now >= entry.Value.Deadline) expired.Add(entry.Key);
        foreach (uint id in expired)
        {
            Pending request = pending[id];
            pending.Remove(id);
            request.Completion.TrySetException(new TimeoutException(request.Received ? "OSCAR execution timeout." : "OSCAR receipt timeout."));
        }
        if (batch.Count > 0 && now - batchStarted >= sendIntervalMs) FlushSamples();
    }

    private void ParseFrame(string frame)
    {
        if (frame.Length < 4 || frame[0] != '@' || frame[2] != ',') { Reject(frame); return; }
        char type = frame[1];
        string payload = frame.Substring(3);
        if (type == 'D')
        {
            if (!IsConnected) return;
            string[] records = payload.Split(';');
            if (records.Length < 2 || records.Length > MaxSamples + 1 || !uint.TryParse(records[0], NumberStyles.None, Culture, out uint sequence)) { Reject(frame); return; }
            var samples = new Sample[records.Length - 1];
            for (int i = 1; i < records.Length; i++)
            {
                string[] parts = records[i].Split(',');
                if (parts.Length != 3 || !TryDecode(parts[0], out string channel) || !ValidName(channel) || !ulong.TryParse(parts[1], NumberStyles.None, Culture, out ulong timestamp) || !float.TryParse(parts[2], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, Culture, out float value) || float.IsNaN(value) || float.IsInfinity(value)) { Reject(frame); return; }
                samples[i - 1] = new Sample(channel, timestamp, value);
            }
            uint gap = unchecked(sequence - lastSequence - 1);
            if (haveSequence && gap != 0 && gap < 0x80000000u) { MissingDataPackets += gap; UnityEngine.Debug.LogWarning("[OSCAR] Missing data packets: " + gap); }
            lastSequence = sequence;
            haveSequence = true;
            foreach (Sample sample in samples)
            {
                if (channels.TryGetValue(sample.Channel, out Action<Sample> handler)) handler?.Invoke(sample);
                else if (warnUnknownChannels && unknownChannels.Count < 128 && unknownChannels.Add(sample.Channel)) UnityEngine.Debug.LogWarning("[OSCAR] Unregistered channel: " + sample.Channel);
            }
            OnDataReceived?.Invoke(samples);
            return;
        }
        string[] fields = payload.Split(',');
        if (fields.Length < 2 || fields.Length > MaxArguments + 2) { Reject(frame); return; }
        for (int i = 0; i < fields.Length; i++) { if (!TryDecode(fields[i], out string decoded)) { Reject(frame); return; } fields[i] = decoded; }
        if (type == 'L')
        {
            if (fields.Length != 2 || !ValidName(fields[0])) { Reject(frame); return; }
            string message = "[OSCAR] " + fields[1];
            if (fields[0] == "Error") UnityEngine.Debug.LogError(message);
            else if (fields[0] == "Warning") UnityEngine.Debug.LogWarning(message);
            else UnityEngine.Debug.Log(message);
            OnDebugReceived?.Invoke(fields[0], fields[1]);
            return;
        }
        if (!uint.TryParse(fields[0], NumberStyles.None, Culture, out uint id) || id == 0 || !ValidName(fields[1])) { Reject(frame); return; }
        string[] values = new string[fields.Length - 2];
        Array.Copy(fields, 2, values, 0, values.Length);
        if (type == 'R')
        {
            string status = fields[1];
            if ((status != "Received" && status != "Success" && status != "Failure") || (status == "Received" && values.Length != 0) || (status == "Failure" && (values.Length == 0 || !ValidName(values[0])))) { Reject(frame); return; }
            if (!pending.TryGetValue(id, out Pending request)) return; // Late or unrelated response.
            if (status == "Received")
            {
                if (request.Received) return;
                request.Received = true;
                request.Deadline = Now + request.Timeout;
                OnRequestReceived?.Invoke(id);
            }
            else { pending.Remove(id); request.Completion.TrySetResult(new Response(id, status, values)); }
            return;
        }
        if (type != 'Q') { Reject(frame); return; }
        if (incomingRequests.ContainsKey(id)) return;
        if (fields[1] == "Hello") { if (values.Length != 0) SendResponse(id, "Failure", new object[] { "InvalidArgument" }); else { SendResponse(id, "Received", new object[0]); SendResponse(id, "Success", new object[] { 1 }); } return; }
        if (!IsConnected) { SendResponse(id, "Failure", new object[] { "NotConnected" }); return; }
        if (!functions.TryGetValue(fields[1], out Action<RequestContext, string[]> function))
        {
            UnityEngine.Debug.LogWarning("[OSCAR] Unknown remote function: " + fields[1]);
            SendResponse(id, "Failure", new object[] { "UnknownFunction" });
            return;
        }
        if (incomingRequests.Count >= MaxPending) { SendResponse(id, "Failure", new object[] { "Busy" }); return; }
        if (!SendResponse(id, "Received", new object[0])) return;
        ulong token = nextToken++;
        if (token == 0) token = nextToken++;
        incomingRequests.Add(id, token);
        var context = new RequestContext(id, token);
        try { function(context, values); }
        catch (Exception ex) { UnityEngine.Debug.LogException(ex); ReturnFailure(context, "HandlerException"); }
    }

    private void Reject(string frame)
    {
        RejectedFrames++;
        // Avoid flooding the Console if an incompatible device is connected.
        if (RejectedFrames <= 10) UnityEngine.Debug.LogWarning("[OSCAR] Invalid packet: " + frame);
    }

    private static bool ValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
        foreach (char c in name) if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-')) return false;
        return true;
    }

    // Convert typed arguments using invariant culture. Escaping applies to strings and numbers alike.
    private static string BuildFrame(string prefix, object[] values)
    {
        var frame = new StringBuilder(prefix);
        foreach (object value in values)
        {
            string text;
            if (value is string s) text = s;
            else if (value is bool b) text = b ? "1" : "0";
            else if (value is float f && !float.IsNaN(f) && !float.IsInfinity(f)) text = f.ToString("R", Culture);
            else if (value is double d && !double.IsNaN(d) && !double.IsInfinity(d)) text = d.ToString("R", Culture);
            else if (value is byte || value is sbyte || value is short || value is ushort || value is int || value is uint || value is long || value is ulong || value is decimal) text = Convert.ToString(value, Culture);
            else return null;
            if (text.IndexOf('\0') >= 0) return null;
            frame.Append(',');
            foreach (byte c in Utf8.GetBytes(text))
            {
                if (c < 32 || c > 126 || c == '%' || c == '@' || c == ',' || c == ';') frame.Append('%').Append(c.ToString("X2", Culture));
                else frame.Append((char)c);
                if (frame.Length >= MaxFrame) return null;
            }
        }
        frame.Append('\n');
        return frame.Length <= MaxFrame ? frame.ToString() : null;
    }

    private static bool TryDecode(string encoded, out string decoded)
    {
        decoded = null;
        byte[] bytes = new byte[encoded.Length];
        int count = 0;
        for (int i = 0; i < encoded.Length; i++)
        {
            char c = encoded[i];
            if (c == '%')
            {
                if (i + 2 >= encoded.Length || !byte.TryParse(encoded.Substring(i + 1, 2), NumberStyles.AllowHexSpecifier, Culture, out byte b) || b == 0) return false;
                bytes[count++] = b;
                i += 2;
            }
            else { if (c < 32 || c > 126 || c == ';' || c == '@') return false; bytes[count++] = (byte)c; }
        }
        try { decoded = Utf8.GetString(bytes, 0, count); return true; } catch (DecoderFallbackException) { return false; }
    }
}
