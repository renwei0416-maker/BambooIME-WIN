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
    /// 豆包「免 Key」语音识别（实验通道）。复刻豆包输入法自身的语音链路，不需要用户填 Key：
    /// 设备注册（log-klink）→ WSS（frontier-audio-ime-ws）→ 手写 protobuf 帧
    /// StartTask → TaskStarted → StartSession → SessionStarted → TaskRequest(audio)… →
    /// LAST 空包 + FinishSession → SessionFinished。协议移植自上游 Android 的 DoubaoFreeSpeechClient.kt。
    /// 这是非官方、逆向出的通道，失败只报错，不偷偷回落到官方接口。
    /// </summary>
    internal sealed class DoubaoFreeClient : IDoubaoClient
    {
        private const string AppKey = "OrnqKvSSrs";
        private const int SampleRate = 16000;
        private const int FrameBytes = 640; // 20 ms @ 16 kHz mono s16le
        private const int LeadFrames = 10;  // 开口先垫 200 ms 静音
        // n15c：握手（设备注册 + WS 连接 + StartTask/StartSession 往返）期间录音就已经开始。
        // 安卓版先握手成功再开始录音，预缓冲只兜底；Windows 版边录边等握手，旧实现 700 帧
        // （14 秒）封顶后静默丢帧，握手慢于 14 秒时后面的语音就再也识别不出来了。
        // 这里把等待握手的队列放宽到 10 分钟音频（19.2 MB），并统计丢弃帧数而不是静默吞掉。
        private const int MaxQueuedSeconds = 600;
        private const int MaxQueuedFrames = MaxQueuedSeconds * (SampleRate * 2 / FrameBytes); // 50 帧/秒 → 30000 帧
        private const long OkStatus = 20000000L;
        private const long SilenceStatus = 20000003L;
        private const long EmptyAudioStatus = 45000002L;
        private const int FirstKind = 1;
        private const int MiddleKind = 3;
        private const int LastKind = 9;
        private const int ConnectTimeoutMs = 8000;
        private const int RegisterTimeoutMs = 10000;
        private const int FinalWaitMs = 5000;
        private const int ReadyTimeoutMs = 12000;
        private const int DraftIntervalMs = 120;

        private sealed class PhoneProfile
        {
            public string Brand;
            public string Model;
            public string OsVersion;
            public string OsApi;
            public string Build;
            public string Resolution;
            public string Dpi;

            public PhoneProfile(string brand, string model, string osVersion, string osApi, string build, string resolution, string dpi)
            {
                Brand = brand; Model = model; OsVersion = osVersion; OsApi = osApi;
                Build = build; Resolution = resolution; Dpi = dpi;
            }

            public string Encode()
            {
                return Brand + "|" + Model + "|" + OsVersion + "|" + OsApi + "|" + Build + "|" + Resolution + "|" + Dpi;
            }

            public static PhoneProfile Decode(string raw)
            {
                if (string.IsNullOrEmpty(raw)) return null;
                string[] parts = raw.Split('|');
                if (parts.Length != 7) return null;
                return new PhoneProfile(parts[0], parts[1], parts[2], parts[3], parts[4], parts[5], parts[6]);
            }
        }

        private static readonly PhoneProfile[] Phones =
        {
            new PhoneProfile("google", "Pixel 7 Pro", "16", "36", "BP2A.250605.031.A2", "1080*2340", "420"),
            new PhoneProfile("google", "Pixel 8", "15", "35", "AP4A.250205.002", "1080*2400", "420"),
            new PhoneProfile("samsung", "SM-S9180", "14", "34", "UP1A.231005.007", "1080*2316", "450"),
            new PhoneProfile("Xiaomi", "23127PN0CC", "14", "34", "UKQ1.230804.001", "1200*2670", "440"),
            new PhoneProfile("vivo", "V2309A", "14", "34", "UP1A.231005.007", "1260*2800", "480"),
        };

        private sealed class PbMessage
        {
            public readonly Dictionary<int, long> Varints = new Dictionary<int, long>();
            public readonly Dictionary<int, byte[]> Bytes = new Dictionary<int, byte[]>();
        }

        private readonly Action<string> _onPartial;
        private readonly Action<string> _onFinal;
        private readonly Action<string> _onError;

        private readonly object _gate = new object();
        private readonly object _sendLock = new object();
        private readonly object _textLock = new object();
        private readonly Queue<byte[]> _queue = new Queue<byte[]>();
        private readonly SortedDictionary<int, string> _doneSegments = new SortedDictionary<int, string>();
        private readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);

        private ClientWebSocket _ws;
        private string _rid = "";
        private string _did = "";
        private long _baseSec;
        private int _framesSent;
        private byte[] _carry = new byte[0];
        private string _liveDraft = "";
        private string _lastText = "";
        private string _lastDraftText = "";
        private int _lastDraftAt;
        private bool _oldFormatSeen;
        private bool _ready;
        private volatile bool _finishRequested;
        private volatile bool _cancelled;
        private volatile bool _failed;
        private int _started;
        private int _completed;
        private int _errorRaised;
        private int _droppedFrames;
        private int _finishQueuedFrames;

        public DoubaoFreeClient(Action<string> onPartial, Action<string> onFinal, Action<string> onError)
        {
            _onPartial = onPartial;
            _onFinal = onFinal;
            _onError = onError;
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            Thread thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "DoubaoFree";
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
                while (_carry.Length >= FrameBytes)
                {
                    if (_queue.Count < MaxQueuedFrames)
                    {
                        byte[] frame = new byte[FrameBytes];
                        Buffer.BlockCopy(_carry, 0, frame, 0, FrameBytes);
                        _queue.Enqueue(frame);
                    }
                    else
                    {
                        _droppedFrames++;
                    }
                    byte[] rest = new byte[_carry.Length - FrameBytes];
                    Buffer.BlockCopy(_carry, FrameBytes, rest, 0, rest.Length);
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
                _finishQueuedFrames = _queue.Count;
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>诊断/测试用：仍在等待发送的音频帧数（每帧 20 ms）。</summary>
        public int QueuedFrames { get { lock (_gate) return _queue.Count; } }

        /// <summary>诊断/测试用：队列达到上限后丢弃的帧数（正常握手延迟下应为 0）。</summary>
        public int DroppedFrames { get { lock (_gate) return _droppedFrames; } }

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

        // ---------------------------------------------------------------- 会话

        private void Run()
        {
            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

                string did = "";
                PhoneProfile phone = null;
                if (!TryLoadCachedDevice(out did, out phone))
                {
                    string regError = "";
                    if (!RegisterDevice(out did, out phone, out regError))
                    {
                        Fail("豆包设备注册失败：" + regError);
                        return;
                    }
                    SaveDeviceCache(did, phone);
                }
                if (_cancelled) return;
                _did = did;

                string url = VoiceInfo.DoubaoFreeWsUrl + "?aid=401734&device_id=" + Uri.EscapeDataString(did);
                ClientWebSocket ws = new ClientWebSocket();
                try { ws.Options.SetRequestHeader("User-Agent", UserAgent(phone)); } catch { }
                try { ws.Options.SetRequestHeader("proto-version", "v2"); } catch { }
                try { ws.Options.SetRequestHeader("x-custom-keepalive", "true"); } catch { }
                _ws = ws;
                try
                {
                    using (CancellationTokenSource cts = new CancellationTokenSource(ConnectTimeoutMs))
                        ws.ConnectAsync(new Uri(url), cts.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    Fail("连接豆包超时，请检查网络后重试。");
                    return;
                }
                catch (Exception ex)
                {
                    Fail("连接豆包失败：" + DoubaoOfficialClient.Describe(ex));
                    return;
                }
                if (_cancelled) return;

                _rid = Guid.NewGuid().ToString("D");
                _baseSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _framesSent = 0;

                if (!SendFrame(RequestPb(AppKey, "StartTask", null, null, _rid, 0))) return;

                Thread receiver = new Thread(ReceiveLoop);
                receiver.IsBackground = true;
                receiver.Name = "DoubaoFreeRecv";
                receiver.Start();

                SendLoop();
            }
            catch (Exception ex)
            {
                Fail("豆包会话异常：" + DoubaoOfficialClient.Describe(ex));
            }
        }

        private void SendLoop()
        {
            lock (_gate)
            {
                while (!_cancelled && !_failed && !_ready) Monitor.Wait(_gate, 50);
            }
            if (_cancelled || _failed) return;

            byte[] silence = new byte[FrameBytes];
            for (int i = 0; i < LeadFrames; i++)
            {
                if (!SendAudioFrame(silence, 0)) return;
            }

            while (true)
            {
                byte[] frame = null;
                lock (_gate)
                {
                    while (!_cancelled && !_failed && _queue.Count == 0 && !_finishRequested) Monitor.Wait(_gate, 50);
                    if (_cancelled || _failed) return;
                    if (_queue.Count > 0) frame = _queue.Dequeue();
                    else if (_finishRequested) break;
                }
                if (frame == null) break;
                if (!SendAudioFrame(frame, 0)) return;
            }
            if (_cancelled || _failed) return;

            byte[] tail = null;
            lock (_gate)
            {
                if (_carry.Length > 0)
                {
                    tail = new byte[FrameBytes];
                    Buffer.BlockCopy(_carry, 0, tail, 0, Math.Min(_carry.Length, FrameBytes));
                    _carry = new byte[0];
                }
            }
            if (tail != null && !SendAudioFrame(tail, 0)) return;
            if (!SendAudioFrame(null, LastKind)) return;
            if (!SendFrame(RequestPb(AppKey, "FinishSession", null, null, _rid, 0))) return;
            // n15c：停止时如果还有积压音频（握手慢的时候录音已经开始了），要留出足够时间让
            // 服务端把积压的音频全部识别完、补发最终结果，不能 5 秒一到就把半截 text 当 final。
            int backlogMs;
            lock (_gate) backlogMs = Math.Min(30000, _finishQueuedFrames * 20);
            _done.Wait(FinalWaitMs + backlogMs);
            CompleteFinal();
        }

        private bool SendAudioFrame(byte[] chunk, int kind)
        {
            int actualKind = kind != 0 ? kind : (_framesSent == 0 ? FirstKind : MiddleKind);
            string meta = "{\"extra\":{},\"timestamp_ms\":" + FrameTimestamp(_framesSent) + "}";
            byte[] pb = RequestPb("", "TaskRequest", Encoding.UTF8.GetBytes(meta), chunk, _rid, actualKind);
            if (!SendFrame(pb)) return false;
            _framesSent++;
            return true;
        }

        private string FrameTimestamp(int index)
        {
            long offsetMs = index * 20L;
            long sec = _baseSec + offsetMs / 1000;
            long rem = offsetMs % 1000;
            return sec.ToString() + rem.ToString("000");
        }

        private bool SendFrame(byte[] data)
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
                    ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, CancellationToken.None).GetAwaiter().GetResult();
                    return true;
                }
                catch (Exception ex)
                {
                    if (!_cancelled) Fail("发送语音数据失败：" + DoubaoOfficialClient.Describe(ex));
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
                    if (!_cancelled) OnTransportClosed(DoubaoOfficialClient.Describe(ex));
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
                if (res.MessageType == WebSocketMessageType.Binary) HandleMessage(message);
            }
        }

        private void OnTransportClosed(string detail)
        {
            _done.Set();
            if (_cancelled || _failed) return;
            string recovered = CurrentText().Trim();
            if (recovered.Length > 0)
            {
                CompleteFinal();
                return;
            }
            Fail(_finishRequested ? ("豆包没有返回识别结果（" + detail + "）") : ("豆包连接断了（" + detail + "）"));
        }

        private void HandleMessage(byte[] data)
        {
            PbMessage msg = ParsePb(data);
            if (msg == null) return;
            string respRid = Text(msg, 8);
            if (respRid.Length > 0 && _rid.Length > 0 && respRid != _rid) return;

            string eventName = Text(msg, 4);
            long status;
            if (!msg.Varints.TryGetValue(5, out status)) status = 0;
            string message = Text(msg, 6);
            string result = Text(msg, 7);

            if (eventName.EndsWith("Failed") || (status != 0 && status != OkStatus && eventName.Length > 0))
            {
                if (status != SilenceStatus && status != EmptyAudioStatus) ClearDeviceCache();
                Fail(("豆包 " + eventName + "：" + message).Trim());
                _done.Set();
                return;
            }
            if (result.Length > 0) AbsorbResult(result, eventName == "SessionFinished");

            if (eventName == "TaskStarted")
            {
                string payload = "{\"audio_info\":{\"channel\":1,\"format\":\"pcm\",\"sample_rate\":" + SampleRate + "},"
                    + "\"enable_punctuation\":true,\"enable_speech_rejection\":true,"
                    + "\"extra\":{\"app_name\":\"oime\",\"cell_compress_rate\":8,\"did\":\"" + JsonEscape(_did) + "\","
                    + "\"enable_asr_threepass\":false,\"enable_asr_twopass\":true,\"input_mode\":\"stream\"}}";
                SendFrame(RequestPb(AppKey, "StartSession", Encoding.UTF8.GetBytes(payload), null, _rid, 0));
            }
            else if (eventName == "SessionStarted")
            {
                lock (_gate)
                {
                    _ready = true;
                    Monitor.PulseAll(_gate);
                }
            }
            else if (eventName == "SessionFinished")
            {
                _done.Set();
            }
        }

        private void AbsorbResult(string result, bool isFinal)
        {
            Dictionary<string, object> root;
            if (!DoubaoJson.TryParse(result, out root)) return;
            object resultsObj;
            if (!root.TryGetValue("results", out resultsObj) || resultsObj == null) return;
            IList results = resultsObj as IList;
            if (results == null || results.Count == 0) return;

            bool hasIndex = false;
            foreach (object item in results)
            {
                IDictionary<string, object> r = item as IDictionary<string, object>;
                if (r == null) continue;
                object idx;
                if (r.TryGetValue("index", out idx) && idx != null)
                {
                    hasIndex = true;
                    break;
                }
            }

            if (!hasIndex)
            {
                IDictionary<string, object> first = results[0] as IDictionary<string, object>;
                string whole = first != null ? FieldText(first, "text") : "";
                if (whole.Length == 0) return;
                lock (_textLock) _lastText = whole;
                if (!isFinal) MaybeEmitDraft(whole);
                return;
            }

            _oldFormatSeen = true;
            string current = "";
            int currentIdx = -1;
            foreach (object item in results)
            {
                IDictionary<string, object> r = item as IDictionary<string, object>;
                if (r == null) continue;
                string text = FieldText(r, "text");
                if (text.Length == 0) continue;
                object extraObj;
                IDictionary<string, object> extra = null;
                if (r.TryGetValue("extra", out extraObj)) extra = extraObj as IDictionary<string, object>;
                bool nonstream = extra != null && DoubaoJson.Bool(extra, "nonstream_result", false);
                bool interim = DoubaoJson.Bool(r, "is_interim", true);
                bool vad = DoubaoJson.Bool(r, "is_vad_finished", false);
                bool definite = nonstream || (!interim && vad);
                int idx = -1;
                object idxObj;
                if (r.TryGetValue("index", out idxObj) && idxObj != null)
                {
                    try { idx = Convert.ToInt32(idxObj); }
                    catch { idx = -1; }
                }
                if (definite)
                {
                    lock (_textLock) _doneSegments[idx >= 0 ? idx : (_doneSegments.Count + 1)] = text;
                }
                else
                {
                    current = text;
                    currentIdx = idx;
                }
            }
            lock (_textLock) _liveDraft = current;
            if (!isFinal)
            {
                string draft = BuildOldFormatText(currentIdx);
                if (draft.Length > 0) MaybeEmitDraft(draft);
            }
        }

        private string BuildOldFormatText(int currentIdx)
        {
            lock (_textLock)
            {
                List<string> parts = new List<string>();
                foreach (KeyValuePair<int, string> kv in _doneSegments)
                {
                    if (currentIdx < 0 || kv.Key != currentIdx)
                    {
                        if (!string.IsNullOrEmpty(kv.Value)) parts.Add(kv.Value);
                    }
                }
                if (_liveDraft.Length > 0) parts.Add(_liveDraft);
                return string.Concat(parts);
            }
        }

        private string CurrentText()
        {
            lock (_textLock)
            {
                if (_oldFormatSeen) return BuildOldFormatText(-1);
                return _lastText ?? "";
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
            lock (_gate) Monitor.PulseAll(_gate);
            _done.Set();
            try { if (_onError != null) _onError(message); } catch { }
        }

        // ---------------------------------------------------------------- 设备注册

        private static bool TryLoadCachedDevice(out string did, out PhoneProfile phone)
        {
            did = "";
            phone = null;
            try
            {
                if (!File.Exists(VoicePaths.DeviceCachePath)) return false;
                Dictionary<string, object> obj = JsonUtil.Parse(File.ReadAllText(VoicePaths.DeviceCachePath, Encoding.UTF8));
                string cachedDid = JsonUtil.Str(obj, "device_id", "").Trim();
                PhoneProfile cachedPhone = PhoneProfile.Decode(JsonUtil.Str(obj, "profile", "").Trim());
                if (cachedDid.Length == 0 || cachedPhone == null) return false;
                did = cachedDid;
                phone = cachedPhone;
                return true;
            }
            catch { return false; }
        }

        private static void SaveDeviceCache(string did, PhoneProfile phone)
        {
            try
            {
                Directory.CreateDirectory(VoicePaths.VoiceDir);
                Dictionary<string, object> obj = new Dictionary<string, object>();
                obj["device_id"] = did;
                obj["profile"] = phone.Encode();
                File.WriteAllText(VoicePaths.DeviceCachePath, JsonUtil.Serialize(obj), new UTF8Encoding(false));
            }
            catch { }
        }

        private static void ClearDeviceCache()
        {
            try { if (File.Exists(VoicePaths.DeviceCachePath)) File.Delete(VoicePaths.DeviceCachePath); }
            catch { }
        }

        private static string JsonEscape(string value)
        {
            if (value == null) return "";
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
        }

        private static string UrlEncode(string value)
        {
            return Uri.EscapeDataString(value ?? "");
        }

        private static string UserAgent(PhoneProfile phone)
        {
            return "com.bytedance.android.doubaoime/100406010 (Linux; U; Android " + phone.OsVersion
                + "; en_US; " + phone.Model + "; Build/" + phone.Build
                + "; Cronet/TTNetVersion:94cf429a 2025-11-17 QuicVersion:1f89f732 2025-05-08)";
        }

        private static bool RegisterDevice(out string did, out PhoneProfile phone, out string error)
        {
            did = "";
            phone = null;
            error = "";
            try
            {
                Random random = new Random();
                phone = Phones[random.Next(Phones.Length)];
                long sec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                string genTime = sec.ToString() + "000";
                string ua = UserAgent(phone);
                string cdid = Guid.NewGuid().ToString("D");
                string openudid = Guid.NewGuid().ToString("N").Substring(0, 16);
                string clientudid = Guid.NewGuid().ToString("D");

                List<KeyValuePair<string, string>> basePairs = new List<KeyValuePair<string, string>>();
                basePairs.Add(new KeyValuePair<string, string>("aid", "401734"));
                basePairs.Add(new KeyValuePair<string, string>("app_name", "oime"));
                basePairs.Add(new KeyValuePair<string, string>("channel", "official"));
                basePairs.Add(new KeyValuePair<string, string>("version_code", "100406010"));
                basePairs.Add(new KeyValuePair<string, string>("version_name", "1.4.6"));
                basePairs.Add(new KeyValuePair<string, string>("manifest_version_code", "100406010"));
                basePairs.Add(new KeyValuePair<string, string>("update_version_code", "100406010"));
                basePairs.Add(new KeyValuePair<string, string>("package", "com.bytedance.android.doubaoime"));
                basePairs.Add(new KeyValuePair<string, string>("device_platform", "android"));
                basePairs.Add(new KeyValuePair<string, string>("os", "android"));
                basePairs.Add(new KeyValuePair<string, string>("os_api", phone.OsApi));
                basePairs.Add(new KeyValuePair<string, string>("os_version", phone.OsVersion));
                basePairs.Add(new KeyValuePair<string, string>("device_type", phone.Model));
                basePairs.Add(new KeyValuePair<string, string>("device_brand", phone.Brand));
                basePairs.Add(new KeyValuePair<string, string>("device_model", phone.Model));
                basePairs.Add(new KeyValuePair<string, string>("resolution", phone.Resolution));
                basePairs.Add(new KeyValuePair<string, string>("dpi", phone.Dpi));
                basePairs.Add(new KeyValuePair<string, string>("language", "zh"));
                basePairs.Add(new KeyValuePair<string, string>("timezone", "8"));
                basePairs.Add(new KeyValuePair<string, string>("access", "wifi"));
                basePairs.Add(new KeyValuePair<string, string>("rom", phone.Build));
                basePairs.Add(new KeyValuePair<string, string>("rom_version", phone.Build));

                StringBuilder query = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in basePairs)
                {
                    query.Append(kv.Key).Append('=').Append(UrlEncode(kv.Value)).Append('&');
                }
                query.Append("ssmix=a&_rticket=").Append(genTime);
                query.Append("&cdid=").Append(cdid);
                query.Append("&ac=wifi");

                // 除这四个整数外其余字段都必须是字符串，否则服务端回 device_id=0。
                List<KeyValuePair<string, string>> header = new List<KeyValuePair<string, string>>(basePairs);
                header.Add(new KeyValuePair<string, string>("device_id", "0"));
                header.Add(new KeyValuePair<string, string>("install_id", "0"));
                header.Add(new KeyValuePair<string, string>("cdid", cdid));
                header.Add(new KeyValuePair<string, string>("openudid", openudid));
                header.Add(new KeyValuePair<string, string>("clientudid", clientudid));
                header.Add(new KeyValuePair<string, string>("region", "CN"));
                header.Add(new KeyValuePair<string, string>("tz_name", "Asia/Shanghai"));
                header.Add(new KeyValuePair<string, string>("tz_offset", "28800"));
                header.Add(new KeyValuePair<string, string>("sim_region", "cn"));
                header.Add(new KeyValuePair<string, string>("carrier_region", "cn"));
                header.Add(new KeyValuePair<string, string>("cpu_abi", "arm64-v8a"));
                header.Add(new KeyValuePair<string, string>("build_serial", "unknown"));
                header.Add(new KeyValuePair<string, string>("not_request_sender", "0"));
                header.Add(new KeyValuePair<string, string>("sig_hash", ""));
                header.Add(new KeyValuePair<string, string>("google_aid", ""));
                header.Add(new KeyValuePair<string, string>("mc", ""));
                header.Add(new KeyValuePair<string, string>("serial_number", ""));

                string headerJson = BuildHeaderJson(header);
                string body = "{\"magic_tag\":\"ss_app_log\",\"header\":" + headerJson + ",\"_gen_time\":" + genTime + "}";
                string url = VoiceInfo.DoubaoFreeRegisterUrl + "?" + query.ToString();

                string text = HttpPostJson(url, body, ua, out error);
                if (text == null) return false;

                Dictionary<string, object> obj;
                if (!DoubaoJson.TryParse(text, out obj))
                {
                    error = "注册返回无法解析";
                    return false;
                }
                string cached = JsonUtil.Str(obj, "device_id_str", "").Trim();
                if (cached.Length == 0)
                {
                    object rawId;
                    if (obj.TryGetValue("device_id", out rawId) && rawId != null) cached = Convert.ToString(rawId).Trim();
                }
                if (cached.Length == 0 || cached == "0")
                {
                    error = "设备注册被拒绝";
                    return false;
                }
                did = cached;
                return true;
            }
            catch (Exception ex)
            {
                error = DoubaoOfficialClient.Describe(ex);
                return false;
            }
        }

        private static string BuildHeaderJson(List<KeyValuePair<string, string>> header)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('{');
            for (int i = 0; i < header.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(header[i].Key).Append("\":");
                bool isInt = header[i].Key == "device_id" || header[i].Key == "install_id"
                    || header[i].Key == "tz_offset" || header[i].Key == "not_request_sender";
                if (isInt) sb.Append(header[i].Value);
                else sb.Append('"').Append(JsonEscape(header[i].Value)).Append('"');
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static string HttpPostJson(string url, string body, string userAgent, out string error)
        {
            error = "";
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json; charset=utf-8";
            request.UserAgent = userAgent;
            request.Timeout = RegisterTimeoutMs;
            request.ReadWriteTimeout = RegisterTimeoutMs;
            byte[] payload = Encoding.UTF8.GetBytes(body);
            request.ContentLength = payload.Length;
            try
            {
                using (Stream stream = request.GetRequestStream()) stream.Write(payload, 0, payload.Length);
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream responseStream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(responseStream, Encoding.UTF8))
                {
                    string text = reader.ReadToEnd();
                    if ((int)response.StatusCode != 200)
                    {
                        error = "HTTP " + (int)response.StatusCode;
                        return null;
                    }
                    return text;
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse response = wex.Response as HttpWebResponse;
                string detail = "";
                if (response != null)
                {
                    detail = "HTTP " + (int)response.StatusCode;
                    try
                    {
                        using (Stream s = response.GetResponseStream())
                        using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                        {
                            string snippet = r.ReadToEnd();
                            if (snippet.Length > 160) snippet = snippet.Substring(0, 160);
                            if (snippet.Length > 0) detail += " " + snippet;
                        }
                    }
                    catch { }
                }
                error = DoubaoOfficialClient.Describe(wex) + (detail.Length > 0 ? " [" + detail + "]" : "");
                return null;
            }
            catch (Exception ex)
            {
                error = DoubaoOfficialClient.Describe(ex);
                return null;
            }
        }

        // ---------------------------------------------------------------- protobuf

        private static byte[] Varint(long value)
        {
            using (MemoryStream output = new MemoryStream())
            {
                ulong n = (ulong)value;
                while (n >= 128)
                {
                    output.WriteByte((byte)((n % 128) | 0x80));
                    n /= 128;
                }
                output.WriteByte((byte)n);
                return output.ToArray();
            }
        }

        private static byte[] PbStr(int field, byte[] value)
        {
            byte[] key = Varint((long)field * 8 + 2);
            byte[] len = Varint(value.Length);
            byte[] result = new byte[key.Length + len.Length + value.Length];
            Buffer.BlockCopy(key, 0, result, 0, key.Length);
            Buffer.BlockCopy(len, 0, result, key.Length, len.Length);
            Buffer.BlockCopy(value, 0, result, key.Length + len.Length, value.Length);
            return result;
        }

        private static byte[] PbVarint(int field, long value)
        {
            byte[] key = Varint((long)field * 8);
            byte[] val = Varint(value);
            byte[] result = new byte[key.Length + val.Length];
            Buffer.BlockCopy(key, 0, result, 0, key.Length);
            Buffer.BlockCopy(val, 0, result, key.Length, val.Length);
            return result;
        }

        private static byte[] RequestPb(string token, string method, byte[] payload, byte[] audio, string rid, int frame)
        {
            using (MemoryStream output = new MemoryStream())
            {
                if (!string.IsNullOrEmpty(token))
                {
                    byte[] tokenField = PbStr(2, Encoding.UTF8.GetBytes(token));
                    output.Write(tokenField, 0, tokenField.Length);
                }
                byte[] asr = Encoding.UTF8.GetBytes("ASR");
                byte[] asrField = PbStr(3, asr);
                output.Write(asrField, 0, asrField.Length);
                byte[] methodField = PbStr(5, Encoding.UTF8.GetBytes(method ?? ""));
                output.Write(methodField, 0, methodField.Length);
                if (payload != null && payload.Length > 0)
                {
                    byte[] f = PbStr(6, payload);
                    output.Write(f, 0, f.Length);
                }
                if (audio != null && audio.Length > 0)
                {
                    byte[] f = PbStr(7, audio);
                    output.Write(f, 0, f.Length);
                }
                byte[] ridField = PbStr(8, Encoding.UTF8.GetBytes(rid ?? ""));
                output.Write(ridField, 0, ridField.Length);
                if (frame != 0)
                {
                    byte[] f = PbVarint(9, (long)frame);
                    output.Write(f, 0, f.Length);
                }
                return output.ToArray();
            }
        }

        private static bool ReadVarint(byte[] data, ref int index, out long value)
        {
            value = 0;
            int shift = 0;
            int i = index;
            while (i < data.Length)
            {
                byte b = data[i];
                i++;
                value |= (long)(b & 0x7f) << shift;
                if (b < 128)
                {
                    index = i;
                    return true;
                }
                shift += 7;
                if (shift > 56) return false;
            }
            return false;
        }

        private static PbMessage ParsePb(byte[] data)
        {
            PbMessage msg = new PbMessage();
            int i = 0;
            while (i < data.Length)
            {
                long key;
                if (!ReadVarint(data, ref i, out key)) return null;
                int field = (int)(key >> 3);
                int wire = (int)(key & 7);
                if (wire == 0)
                {
                    long v;
                    if (!ReadVarint(data, ref i, out v)) return null;
                    msg.Varints[field] = v;
                }
                else if (wire == 2)
                {
                    long len;
                    if (!ReadVarint(data, ref i, out len)) return null;
                    int end = (int)Math.Min((long)data.Length, (long)i + len);
                    if (end < i) return null;
                    byte[] chunk = new byte[end - i];
                    Buffer.BlockCopy(data, i, chunk, 0, chunk.Length);
                    msg.Bytes[field] = chunk;
                    i = end;
                }
                else if (wire == 5) i += 4;
                else if (wire == 1) i += 8;
                else return msg;
            }
            return msg;
        }

        private static string Text(PbMessage msg, int field)
        {
            byte[] data;
            if (!msg.Bytes.TryGetValue(field, out data) || data == null) return "";
            return Encoding.UTF8.GetString(data);
        }

        private static string FieldText(IDictionary<string, object> obj, string key)
        {
            object value;
            if (obj == null || !obj.TryGetValue(key, out value) || value == null) return "";
            string s = value as string;
            if (s != null) return s;
            if (value is IDictionary<string, object> || value is IList) return "";
            return Convert.ToString(value);
        }
    }
}
