using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;

namespace BambooIME
{
    /// <summary>
    /// 豆包「大模型流式语音识别」官方接口（SAUC 协议，wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_async）。
    /// 协议移植自上游 Android 的 DoubaoSpeechClient.kt（binary header + gzip JSON 帧）。
    /// </summary>
    internal sealed class DoubaoOfficialClient : IDoubaoClient
    {
        private const int ChunkBytes = 3200; // 100 ms @ 16 kHz mono s16le
        private const int ConnectTimeoutMs = 10000;
        private const int FinalWaitMs = 6000;
        private const int DraftIntervalMs = 120;

        private static readonly byte[] StartPrefix = { 0x11, 0x10, 0x11, 0x00 };
        private static readonly byte[] AudioPrefix = { 0x11, 0x20, 0x01, 0x00 };
        private static readonly byte[] FinalPrefix = { 0x11, 0x22, 0x00, 0x00 };

        private readonly string _apiKey;
        private readonly string _resourceId;
        private readonly Action<string> _onPartial;
        private readonly Action<string> _onFinal;
        private readonly Action<string> _onError;

        private readonly object _gate = new object();
        private readonly object _sendLock = new object();
        private readonly object _textLock = new object();
        private readonly Queue<byte[]> _queue = new Queue<byte[]>();
        private readonly Dictionary<string, string> _definiteParts = new Dictionary<string, string>();
        private readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);

        private ClientWebSocket _ws;
        private byte[] _carry = new byte[0];
        private string _liveDraft = "";
        private string _lastDraftText = "";
        private int _lastDraftAt;
        private int _pushedBytes;
        private int _started;
        private int _completed;
        private int _errorRaised;
        private volatile bool _finishRequested;
        private volatile bool _cancelled;
        private volatile bool _failed;

        public DoubaoOfficialClient(string apiKey, string resourceId, Action<string> onPartial, Action<string> onFinal, Action<string> onError)
        {
            _apiKey = apiKey ?? "";
            _resourceId = resourceId ?? "";
            _onPartial = onPartial;
            _onFinal = onFinal;
            _onError = onError;
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            Thread thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "DoubaoOfficial";
            thread.Start();
        }

        public void Push(byte[] pcm, int count)
        {
            if (pcm == null || count <= 0) return;
            lock (_gate)
            {
                byte[] next = new byte[_carry.Length + count];
                Buffer.BlockCopy(_carry, 0, next, 0, _carry.Length);
                Buffer.BlockCopy(pcm, 0, next, _carry.Length, count);
                _carry = next;
                _pushedBytes += count;
                while (_carry.Length >= ChunkBytes)
                {
                    byte[] chunk = new byte[ChunkBytes];
                    Buffer.BlockCopy(_carry, 0, chunk, 0, ChunkBytes);
                    _queue.Enqueue(chunk);
                    byte[] rest = new byte[_carry.Length - ChunkBytes];
                    Buffer.BlockCopy(_carry, ChunkBytes, rest, 0, rest.Length);
                    _carry = rest;
                }
                Monitor.PulseAll(_gate);
            }
        }

        public void Finish()
        {
            lock (_gate)
            {
                _finishRequested = true;
                Monitor.PulseAll(_gate);
            }
        }

        public void Cancel()
        {
            _cancelled = true;
            lock (_gate) Monitor.PulseAll(_gate);
            _done.Set();
            try { if (_ws != null) _ws.Abort(); } catch { }
        }

        public void Dispose()
        {
            Cancel();
        }

        private void Run()
        {
            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                ClientWebSocket ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("X-Api-Key", _apiKey);
                ws.Options.SetRequestHeader("X-Api-Resource-Id", _resourceId);
                ws.Options.SetRequestHeader("X-Api-Request-Id", Guid.NewGuid().ToString("D"));
                ws.Options.SetRequestHeader("X-Api-Connect-Id", Guid.NewGuid().ToString("D"));
                ws.Options.SetRequestHeader("X-Api-Sequence", "-1");
                _ws = ws;
                try
                {
                    using (CancellationTokenSource cts = new CancellationTokenSource(ConnectTimeoutMs))
                        ws.ConnectAsync(new Uri(VoiceInfo.DoubaoEndpoint), cts.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    Fail("连接豆包超时，请检查网络后重试。");
                    return;
                }
                catch (Exception ex)
                {
                    Fail("连接豆包失败：" + Describe(ex));
                    return;
                }
                if (_cancelled) return;
                if (!SendFrame(BuildFrame(StartPrefix, Encoding.UTF8.GetBytes(StartJson())))) return;

                Thread receiver = new Thread(ReceiveLoop);
                receiver.IsBackground = true;
                receiver.Name = "DoubaoOfficialRecv";
                receiver.Start();

                SendLoop();
            }
            catch (Exception ex)
            {
                Fail("豆包会话异常：" + Describe(ex));
            }
        }

        private void SendLoop()
        {
            while (true)
            {
                byte[] chunk = null;
                lock (_gate)
                {
                    while (!_cancelled && !_failed && _queue.Count == 0 && !_finishRequested)
                        Monitor.Wait(_gate, 50);
                    if (_cancelled || _failed) return;
                    if (_queue.Count > 0) chunk = _queue.Dequeue();
                    else if (_finishRequested) break;
                }
                if (chunk == null) break;
                if (!SendFrame(BuildFrame(AudioPrefix, chunk))) return;
            }
            if (_cancelled || _failed) return;
            if (_pushedBytes > 0)
            {
                if (!SendFrame(BuildFrame(AudioPrefix, new byte[ChunkBytes]))) return;
            }
            if (!SendFrame(BuildFrame(FinalPrefix, new byte[0]))) return;
            _done.Wait(FinalWaitMs);
            CompleteFinal();
        }

        private bool SendFrame(byte[] frame)
        {
            ClientWebSocket ws = _ws;
            if (ws == null) return false;
            lock (_sendLock)
            {
                if (ws.State != WebSocketState.Open)
                {
                    Fail("豆包连接已关闭。");
                    return false;
                }
                try
                {
                    ws.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None).GetAwaiter().GetResult();
                    return true;
                }
                catch (Exception ex)
                {
                    if (!_cancelled) Fail("发送语音数据失败：" + Describe(ex));
                    return false;
                }
            }
        }

        private void ReceiveLoop()
        {
            byte[] buffer = new byte[64 * 1024];
            MemoryStream assembled = new MemoryStream();
            while (!_cancelled && !_failed)
            {
                ClientWebSocket ws = _ws;
                if (ws == null) return;
                WebSocketReceiveResult res;
                try
                {
                    res = ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    if (!_cancelled) OnTransportClosed(Describe(ex));
                    return;
                }
                if (res.MessageType == WebSocketMessageType.Close)
                {
                    OnTransportClosed("连接被关闭");
                    return;
                }
                assembled.Write(buffer, 0, res.Count);
                if (!res.EndOfMessage) continue;
                byte[] message = assembled.ToArray();
                assembled.SetLength(0);
                if (res.MessageType == WebSocketMessageType.Text)
                    HandlePayload(Encoding.UTF8.GetString(message), false);
                else
                    HandleBinary(message);
            }
        }

        private void OnTransportClosed(string detail)
        {
            _done.Set();
            if (!_finishRequested && !_cancelled) Fail("豆包连接中断：" + detail);
        }

        private void HandleBinary(byte[] message)
        {
            if (message.Length < 4) return;
            int headerBytes = (message[0] & 0x0f) * 4;
            if (headerBytes < 4 || headerBytes > message.Length) return;
            int type = (message[1] >> 4) & 0x0f;
            int flags = message[1] & 0x0f;
            int compression = message[2] & 0x0f;
            int offset = headerBytes;
            if ((flags & 0x01) != 0)
            {
                if (message.Length < offset + 4) return;
                offset += 4;
            }
            if (type == 0x0f)
            {
                if (message.Length < offset + 8) return;
                int code = DoubaoWire.ReadInt32BE(message, offset);
                int size = DoubaoWire.ReadInt32BE(message, offset + 4);
                offset += 8;
                string raw = DecodePayload(message, offset, size, compression);
                string detail = raw;
                Dictionary<string, object> err;
                if (DoubaoJson.TryParse(raw, out err))
                {
                    string m = DoubaoJson.FirstString(err, "message");
                    if (m.Length > 0) detail = m;
                }
                Fail("豆包错误 " + code + "：" + detail.Trim());
                return;
            }
            if (type != 0x09 && type != 0x0b) return;
            if (message.Length < offset + 4) return;
            int payloadSize = DoubaoWire.ReadInt32BE(message, offset);
            offset += 4;
            if (payloadSize <= 0 || message.Length < offset + payloadSize) return;
            string payload = DecodePayload(message, offset, payloadSize, compression);
            if (string.IsNullOrWhiteSpace(payload)) return;
            bool isLast = (flags & 0x02) != 0;
            HandlePayload(payload, isLast);
        }

        private static string DecodePayload(byte[] message, int offset, int size, int compression)
        {
            if (size <= 0 || offset < 0 || offset + size > message.Length) return "";
            if (compression == 0x01)
            {
                try { return Encoding.UTF8.GetString(DoubaoWire.Gunzip(message, offset, size)); }
                catch { return ""; }
            }
            if (compression == 0x00) return Encoding.UTF8.GetString(message, offset, size);
            return "";
        }

        private void HandlePayload(string payload, bool isLast)
        {
            Dictionary<string, object> root;
            if (!DoubaoJson.TryParse(payload, out root))
            {
                if (isLast) _done.Set();
                return;
            }
            int code = JsonUtil.Int(root, "code", 0);
            if (code != 0 && code != 1000 && code != 1002)
            {
                Fail("豆包错误 " + code + "：" + JsonUtil.Str(root, "message", "语音识别失败"));
                if (isLast) _done.Set();
                return;
            }
            List<Utterance> utterances = new List<Utterance>();
            CollectUtterances(root, utterances);
            if (utterances.Count > 0)
            {
                lock (_textLock)
                {
                    string draft = "";
                    for (int i = 0; i < utterances.Count; i++)
                    {
                        Utterance u = utterances[i];
                        if (u.Definite) _definiteParts[u.Key(i)] = u.Text;
                        else draft = u.Text;
                    }
                    _liveDraft = draft;
                }
            }
            else
            {
                string text = ExtractText(root).Trim();
                if (text.Length > 0)
                {
                    lock (_textLock)
                    {
                        _definiteParts["__fallback"] = text;
                        _liveDraft = "";
                    }
                }
            }
            if (isLast)
            {
                _done.Set();
                return;
            }
            string draftText = CurrentText();
            if (draftText.Length > 0) MaybeEmitDraft(draftText);
        }

        private sealed class Utterance
        {
            public string Text;
            public bool Definite;
            public string Start;
            public string End;
            public string Key(int index)
            {
                return (Start.Length > 0 || End.Length > 0) ? Start + ":" + End : "#" + index + ":" + Text;
            }
        }

        private static void CollectUtterances(object value, List<Utterance> output)
        {
            IList list = value as IList;
            if (list != null)
            {
                foreach (object item in list) CollectUtterances(item, output);
                return;
            }
            IDictionary<string, object> obj = value as IDictionary<string, object>;
            if (obj == null) return;
            object payloadMsg;
            if (obj.TryGetValue("payload_msg", out payloadMsg) && payloadMsg != null) CollectUtterances(payloadMsg, output);
            object utterances;
            if (obj.TryGetValue("utterances", out utterances)) AppendUtterances(utterances, output);
            object result;
            if (obj.TryGetValue("result", out result) && result != null)
            {
                IList resultList = result as IList;
                if (resultList != null)
                {
                    foreach (object el in resultList)
                    {
                        IDictionary<string, object> elObj = el as IDictionary<string, object>;
                        if (elObj != null) AppendUtterancesField(elObj, output);
                    }
                }
                else
                {
                    IDictionary<string, object> elObj = result as IDictionary<string, object>;
                    if (elObj != null) AppendUtterancesField(elObj, output);
                }
            }
            object results;
            if (obj.TryGetValue("results", out results) && results != null)
            {
                IList resultsList = results as IList;
                if (resultsList != null)
                {
                    foreach (object el in resultsList)
                    {
                        IDictionary<string, object> elObj = el as IDictionary<string, object>;
                        if (elObj != null) AppendUtterancesField(elObj, output);
                    }
                }
            }
        }

        private static void AppendUtterancesField(IDictionary<string, object> obj, List<Utterance> output)
        {
            object items;
            if (obj.TryGetValue("utterances", out items)) AppendUtterances(items, output);
        }

        private static void AppendUtterances(object items, List<Utterance> output)
        {
            IList array = items as IList;
            if (array == null) return;
            foreach (object item in array)
            {
                IDictionary<string, object> obj = item as IDictionary<string, object>;
                if (obj == null) continue;
                string text = FirstString(obj, "text", "utterance").Trim();
                if (text.Length == 0) continue;
                Utterance u = new Utterance();
                u.Text = text;
                u.Definite = DoubaoJson.Bool(obj, "definite", false);
                u.Start = FirstString(obj, "start_time", "startTime", "start");
                u.End = FirstString(obj, "end_time", "endTime", "end");
                output.Add(u);
            }
        }

        private static string FirstString(IDictionary<string, object> obj, params string[] keys)
        {
            foreach (string key in keys)
            {
                object value;
                if (obj.TryGetValue(key, out value) && value != null && !(value is Dictionary<string, object>) && !(value is IList))
                {
                    string s = Convert.ToString(value);
                    if (s.Length > 0) return s;
                }
            }
            return "";
        }

        private static string ExtractText(IDictionary<string, object> obj)
        {
            if (obj == null) return "";
            object text;
            if (obj.TryGetValue("text", out text) && !(text is IList) && !(text is IDictionary<string, object>))
            {
                string s = Convert.ToString(text);
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
            object payloadMsg;
            if (obj.TryGetValue("payload_msg", out payloadMsg))
            {
                IDictionary<string, object> nested = payloadMsg as IDictionary<string, object>;
                if (nested != null) return ExtractText(nested);
            }
            return "";
        }

        private string CurrentText()
        {
            lock (_textLock)
            {
                List<string> parts = new List<string>(_definiteParts.Values);
                if (_liveDraft.Length > 0) parts.Add(_liveDraft);
                return DoubaoText.JoinParts(parts);
            }
        }

        private void MaybeEmitDraft(string text)
        {
            if (_cancelled || _failed) return;
            if (text == _lastDraftText) return;
            int now = Environment.TickCount;
            if (_lastDraftAt != 0 && unchecked(now - _lastDraftAt) < DraftIntervalMs) return;
            _lastDraftAt = now;
            _lastDraftText = text;
            try { if (_onPartial != null) _onPartial(text); } catch { }
        }

        private void CompleteFinal()
        {
            if (_cancelled || _failed) return;
            if (Interlocked.Exchange(ref _completed, 1) != 0) return;
            string text = CurrentText().Trim();
            try { if (_onFinal != null) _onFinal(text); } catch { }
        }

        private void Fail(string message)
        {
            if (_cancelled || _failed) return;
            if (Interlocked.Exchange(ref _errorRaised, 1) != 0) return;
            _failed = true;
            _done.Set();
            try { if (_onError != null) _onError(message); } catch { }
        }

        private static byte[] BuildFrame(byte[] prefix, byte[] payload)
        {
            byte[] body = DoubaoWire.Gzip(payload ?? new byte[0]);
            using (MemoryStream output = new MemoryStream(prefix.Length + 4 + body.Length))
            {
                output.Write(prefix, 0, prefix.Length);
                DoubaoWire.WriteInt32BE(output, body.Length);
                output.Write(body, 0, body.Length);
                return output.ToArray();
            }
        }

        private static string StartJson()
        {
            return "{\"user\":{\"uid\":\"bambooime\"},"
                + "\"audio\":{\"format\":\"pcm\",\"rate\":16000,\"bits\":16,\"channel\":1,\"codec\":\"raw\"},"
                + "\"request\":{\"model_name\":\"bigmodel\",\"enable_itn\":true,\"enable_punc\":true,"
                + "\"show_utterances\":true,\"result_type\":\"full\"}}";
        }

        internal static string Describe(Exception ex)
        {
            StringBuilder sb = new StringBuilder();
            Exception current = ex;
            for (int i = 0; current != null && i < 4; i++)
            {
                if (current.Message != null && current.Message.Length > 0)
                {
                    if (sb.Length > 0) sb.Append(" / ");
                    sb.Append(current.Message);
                }
                current = current.InnerException;
            }
            return sb.Length > 0 ? sb.ToString() : (ex == null ? "未知错误" : ex.GetType().Name);
        }
    }
}
