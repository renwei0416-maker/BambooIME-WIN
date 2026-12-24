using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// Background voice-input host: global hotkey / status bar / tray trigger,
    /// microphone capture, streaming sherpa-onnx recognition and text injection.
    /// </summary>
    internal sealed class VoiceHost : Form
    {
        public const string WindowTitle = "BambooIME Voice Host";
        public const int WmToggle = 0x8000 + 1;
        public const int WmQuit = 0x8000 + 2;
        private const int WmHotkey = 0x0312;
        private const int WmCaptureFailed = 0x8000 + 3;
        private const int WmModelReady = 0x8000 + 4;
        private const int WmModelFailed = 0x8000 + 5;
        private const int WmShutdown = 0x8000 + 6;
        private const int WmOnlinePartial = 0x8000 + 7;
        private const int WmOnlineFinal = 0x8000 + 8;
        private const int WmOnlineError = 0x8000 + 9;
        private const int WmStopRequested = 0x8000 + 10;
        private const int HotkeyId = 0x4256;
        private const int FeedBlockSamples = 1600; // 100 ms

        private enum HostState { Idle, Loading, Listening, Finalizing }

        private volatile HostState _state = HostState.Idle;
        private readonly bool _startDictationOnReady;
        private VoicePanel _panel;
        private AudioCapture _capture;
        private bool _captureStarted;
        private string _captureError;
        private SherpaSession _session;
        private string _loadedModelDir;
        private int _loadedSensitivity = -1;
        private string _loadError;
        private VoiceSettings _settings = VoiceSettings.Defaults();

        private readonly MemoryStream _pcm = new MemoryStream();
        private readonly object _pcmLock = new object();
        private readonly List<float> _pending = new List<float>();
        private bool _speechStarted;
        private double _peakRms;
        private int _feedDropped;
        private string _partial = "";
        private long _lastTextPollMs;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private readonly System.Windows.Forms.Timer _tick = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer _settingsTimer = new System.Windows.Forms.Timer();
        private bool _hotkeyRegistered;
        private string _registeredHotkey = "";
        private DateTime _settingsStamp = DateTime.MinValue;
        private bool _initialized;
        private bool _quitting;
        // n15b：豆包在线会话
        private IDoubaoClient _online;
        private int _onlineGeneration;
        private string _onlineEngine = "";
        private volatile string _onlinePartial = "";
        private volatile string _onlineError = "";
        private volatile string _onlineFinalText = "";
        // n15b：直接上屏（边识别边把已稳定的前缀键入当前窗口）
        private bool _directMode;
        private string _committed = "";
        private string _lastDirectPartial = "";
        private bool _directInjectFailed;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public VoiceHost(bool startDictation)
        {
            _startDictationOnReady = startDictation;
            Text = WindowTitle;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(1, 1);
            _tick.Interval = 30;
            _tick.Tick += OnTick;
            _settingsTimer.Interval = 2000;
            _settingsTimer.Tick += OnSettingsTimerTick;
            _panel = new VoicePanel();
            _panel.StopRequested += delegate { Post(WmStopRequested); };
            _capture = new AudioCapture();
            _capture.Data += OnCaptureData;
            _capture.Failed += OnCaptureFailed;
        }

        // Never show the message-only window; Application.Run still pumps its messages.
        protected override void SetVisibleCore(bool value)
        {
            if (!_initialized)
            {
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke(new Action(InitializeHost));
        }

        private void InitializeHost()
        {
            if (_initialized || _quitting) return;
            _initialized = true;
            _settingsStamp = CurrentSettingsStamp();
            RefreshHotkey();
            _settingsTimer.Start();
            Log("voice host started (auto-dictate=" + _startDictationOnReady + ")");
            if (_startDictationOnReady) Toggle();
        }

        protected override void WndProc(ref Message m)
        {
            int msg = m.Msg;
            if (msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
            {
                Toggle();
                return;
            }
            if (msg == WmToggle)
            {
                Toggle();
                return;
            }
            if (msg == WmQuit)
            {
                Shutdown();
                return;
            }
            if (msg == WmCaptureFailed)
            {
                HandleCaptureFailure();
                return;
            }
            if (msg == WmModelReady)
            {
                HandleModelReady();
                return;
            }
            if (msg == WmModelFailed)
            {
                HandleModelFailed();
                return;
            }
            if (msg == WmShutdown)
            {
                Shutdown();
                return;
            }
            if (msg == WmOnlinePartial)
            {
                HandleOnlinePartial();
                return;
            }
            if (msg == WmOnlineFinal)
            {
                HandleOnlineFinal();
                return;
            }
            if (msg == WmOnlineError)
            {
                HandleOnlineError();
                return;
            }
            if (msg == WmStopRequested)
            {
                StopDictation();
                return;
            }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------ hotkey / settings

        private static DateTime CurrentSettingsStamp()
        {
            try
            {
                return File.Exists(VoicePaths.SettingsPath) ? File.GetLastWriteTimeUtc(VoicePaths.SettingsPath) : DateTime.MinValue;
            }
            catch { return DateTime.MinValue; }
        }

        private void OnSettingsTimerTick(object sender, EventArgs e)
        {
            if (_quitting) return;
            DateTime stamp = CurrentSettingsStamp();
            if (stamp == _settingsStamp) return;
            _settingsStamp = stamp;
            RefreshHotkey();
        }

        private void RefreshHotkey()
        {
            VoiceSettings s = VoiceSettings.Load();
            string wanted = s.HotkeyEnabled ? s.Hotkey : "";
            UnregisterCurrentHotkey();
            _registeredHotkey = wanted;
            if (wanted.Length == 0) return;
            HotkeySpec spec;
            if (!VoiceHotkeys.TryParse(wanted, out spec))
            {
                Log("hotkey ignored (unparseable): " + wanted);
                return;
            }
            uint mods = 0x4000; // MOD_NOREPEAT
            if ((spec.Modifiers & HotkeyModifiers.Alt) != 0) mods |= 0x0001;
            if ((spec.Modifiers & HotkeyModifiers.Ctrl) != 0) mods |= 0x0002;
            if ((spec.Modifiers & HotkeyModifiers.Shift) != 0) mods |= 0x0004;
            if ((spec.Modifiers & HotkeyModifiers.Win) != 0) mods |= 0x0008;
            if (RegisterHotKey(Handle, HotkeyId, mods, (uint)spec.VirtualKey))
            {
                _hotkeyRegistered = true;
                Log("hotkey registered: " + wanted);
            }
            else
            {
                _hotkeyRegistered = false;
                Log("hotkey registration failed: " + wanted + " (Win32 " + Marshal.GetLastWin32Error() + ")");
            }
        }

        private void UnregisterCurrentHotkey()
        {
            if (_hotkeyRegistered)
            {
                UnregisterHotKey(Handle, HotkeyId);
                _hotkeyRegistered = false;
            }
        }

        // ------------------------------------------------------------------ trigger

        private void Toggle()
        {
            if (_quitting) return;
            if (_state == HostState.Listening)
            {
                StopDictation();
                return;
            }
            if (_state != HostState.Idle) return; // model is still loading or finishing
            _settings = VoiceSettings.Load();
            _settings.Normalize();
            _directMode = _settings.CommitMode == VoiceInfo.CommitDirect;
            _committed = "";
            _lastDirectPartial = "";
            _directInjectFailed = false;
            if (_settings.Engine == VoiceInfo.EngineDoubaoOfficial || _settings.Engine == VoiceInfo.EngineDoubaoFree)
            {
                BeginOnlineListening();
                return;
            }
            if (!VoiceModels.IsInstalled())
            {
                _panel.ShowNotice("尚未安装离线语音模型", "已打开 设置中心 → 扩展功能 → 语音输入，请先下载 480ms 离线模型。", true, 3600);
                OpenVoiceSettings();
                return;
            }
            string modelDir = VoicePaths.ModelDir;
            if (SessionLoaded(modelDir))
            {
                BeginListening();
                return;
            }
            _state = HostState.Loading;
            _panel.ShowLoading();
            LoadSessionAsync(modelDir, _settings.Sensitivity);
        }

        /// <summary>停止当前录音：离线走 sherpa 尾包收尾，在线走 Finish 并等最终结果。</summary>
        private void StopDictation()
        {
            if (_state != HostState.Listening) return;
            if (_online != null) StopOnline();
            else StopListening();
        }

        // ------------------------------------------------------------------ 豆包在线引擎

        private void BeginOnlineListening()
        {
            string engine = _settings.Engine;
            string apiKey = "";
            if (engine == VoiceInfo.EngineDoubaoOfficial)
            {
                apiKey = VoiceSecrets.Unprotect(_settings.DoubaoApiKeyProtected).Trim();
                if (apiKey.Length == 0)
                {
                    _panel.ShowNotice("尚未填写豆包 API Key", "已打开 设置中心 → 扩展功能 → 语音输入，请在「豆包在线 · 官方 API」里填写并保存 API Key。", true, 3600);
                    OpenVoiceSettings();
                    return;
                }
            }
            _pcm.SetLength(0);
            _pending.Clear();
            _partial = "";
            _captureError = null;
            _onlinePartial = "";
            _onlineError = "";
            _onlineFinalText = "";
            _state = HostState.Listening;
            if (!_captureStarted)
            {
                _captureStarted = true;
                bool ok = false;
                try { ok = _capture.Start(); }
                catch (Exception ex) { _captureError = Describe(ex); Log("capture start exception: " + _captureError); }
                if (!ok)
                {
                    _captureStarted = false;
                    _state = HostState.Idle;
                    _panel.ShowNotice("无法打开麦克风", _captureError ?? "没有可用的录音设备，或被其它程序占用。", true, 3000);
                    return;
                }
            }
            int gen = ++_onlineGeneration;
            Action<string> onPartial = delegate(string text)
            {
                if (gen != _onlineGeneration) return;
                _onlinePartial = text ?? "";
                Post(WmOnlinePartial);
            };
            Action<string> onFinal = delegate(string text)
            {
                if (gen != _onlineGeneration) return;
                _onlineFinalText = text ?? "";
                Post(WmOnlineFinal);
            };
            Action<string> onError = delegate(string message)
            {
                if (gen != _onlineGeneration) return;
                _onlineError = message ?? "";
                Post(WmOnlineError);
            };
            IDoubaoClient client = engine == VoiceInfo.EngineDoubaoFree
                ? (IDoubaoClient)new DoubaoFreeClient(onPartial, onFinal, onError)
                : new DoubaoOfficialClient(apiKey, _settings.DoubaoResourceId, onPartial, onFinal, onError);
            _online = client;
            _onlineEngine = engine;
            client.Start();
            _panel.ShowListening("");
            if (_directMode) _panel.ShowDirectProgress(0);
            _tick.Start();
            Log("listening engine=" + engine + " commit=" + (_directMode ? "direct" : "panel"));
        }

        private void StopOnline()
        {
            if (_state != HostState.Listening || _online == null) return;
            _panel.ShowFinalizing(_directMode ? "" : _partial);
            StopCapture();
            IDoubaoClient client = _online;
            byte[] chunk = null;
            lock (_pcmLock)
            {
                if (_pcm.Length > 0)
                {
                    chunk = _pcm.ToArray();
                    _pcm.SetLength(0);
                }
            }
            if (chunk != null)
            {
                try { client.Push(chunk, chunk.Length); }
                catch (Exception ex) { Log("online push failed: " + Describe(ex)); }
            }
            _state = HostState.Finalizing;
            _tick.Stop();
            try { client.Finish(); }
            catch (Exception ex) { Log("online finish failed: " + Describe(ex)); }
            Log("online finishing engine=" + _onlineEngine);
        }

        private void DrainOnlineAudio()
        {
            byte[] chunk;
            lock (_pcmLock)
            {
                if (_pcm.Length == 0) return;
                chunk = _pcm.ToArray();
                _pcm.SetLength(0);
            }
            IDoubaoClient client = _online;
            if (client == null || chunk.Length == 0) return;
            try { client.Push(chunk, chunk.Length); }
            catch (Exception ex) { Log("online push failed: " + Describe(ex)); }
        }

        private void HandleOnlinePartial()
        {
            if (_state != HostState.Listening || _online == null) return;
            string text = VoiceText.NormalizeCjkSpacing(_onlinePartial);
            if (text.Length == 0) return;
            _partial = text;
            if (_directMode)
            {
                // n15c：直接上屏时悬浮框只显示进度，不再重复铺一遍已写进目标窗口的全文。
                UpdateDirectCommit(text, false);
                _panel.ShowDirectProgress(_committed.Length);
            }
            else
            {
                _panel.ShowPartial(text);
            }
        }

        private void HandleOnlineFinal()
        {
            if (_online == null) return;
            if (_state != HostState.Finalizing && _state != HostState.Listening) return;
            string text = VoiceText.NormalizeCjkSpacing(_onlineFinalText);
            FinishOnlineSession();
            Log("online finished engine=" + _onlineEngine + " chars=" + text.Length);
            if (text.Length == 0)
            {
                if (_directMode && _committed.Length > 0)
                {
                    ReportCommitted(_committed, _committed.Length);
                    _panel.ShowNotice("已直接上屏 " + _committed.Length + " 字", "", false, 1200);
                }
                else
                    _panel.ShowNotice("没有识别到内容", "请靠近麦克风、放慢语速再试一次。", true, 2000);
                return;
            }
            ShowCommitResult(text);
        }

        private void HandleOnlineError()
        {
            if (_online == null) return;
            if (_state != HostState.Finalizing && _state != HostState.Listening) return;
            string message = _onlineError ?? "";
            Log("online error: " + message);
            FinishOnlineSession();
            _panel.ShowNotice("豆包在线语音不可用", message.Length > 0 ? message : "请稍后重试。", true, 3600);
        }

        private void FinishOnlineSession()
        {
            _tick.Stop();
            StopCapture();
            IDoubaoClient client = _online;
            _online = null;
            _onlineGeneration++;
            if (client != null)
            {
                try { client.Cancel(); } catch { }
                try { client.Dispose(); } catch { }
            }
            _state = HostState.Idle;
        }

        // ------------------------------------------------------------------ 上屏（整段 / 直接）

        /// <summary>
        /// 直接上屏：键入「上一轮与这一轮 partial 的公共前缀（留 2 字余量）」，final 时补齐剩余。
        /// n15c：游标按「已经键入的字数」前进。引擎改写已经上屏的字时不回删、也不再停住，
        /// 游标之后的新文本继续键入（旧实现在这里永久 return，长句停在三十四个字左右）。
        /// </summary>
        private void UpdateDirectCommit(string text, bool isFinal)
        {
            if (!_directMode || _directInjectFailed) return;
            text = text ?? "";
            if (text.Length == 0) return;
            string stable;
            if (isFinal)
            {
                stable = text;
            }
            else
            {
                stable = DirectCommit.StablePrefix(_lastDirectPartial, text);
                _lastDirectPartial = text;
            }
            bool rewritten;
            string delta = DirectCommit.Delta(_committed, stable, out rewritten);
            if (delta.Length == 0)
            {
                if (isFinal) Log("direct final: no new stable text");
                return;
            }
            if (rewritten)
                Log("direct: engine revised typed text, continuing from cursor (committed=" + _committed.Length + " stable=" + stable.Length + ")");
            int sent = 0;
            try { sent = TextInjector.Send(delta); }
            catch (Exception ex) { Log("direct inject exception: " + Describe(ex)); }
            if (sent == delta.Length)
            {
                _committed = stable;
            }
            else
            {
                _directInjectFailed = true;
                _committed += delta.Substring(0, Math.Max(0, Math.Min(sent, delta.Length)));
                Log("direct inject failed: sent=" + sent + "/" + delta.Length);
            }
        }

        private void ShowCommitResult(string text)
        {
            string normalized = text ?? "";
            if (_directMode)
            {
                UpdateDirectCommit(normalized, true);
                // Whatever was actually typed (even a partial tail) is now part
                // of the document, so let the revert ledger know about it.
                ReportCommitted(_committed, _committed.Length);
                if (_directInjectFailed)
                {
                    _panel.ShowNotice("无法完成直接上屏", "可能处于安全桌面，或目标窗口不接受模拟键入。", true, 2800);
                    return;
                }
                if (_committed.Length > 0)
                    _panel.ShowNotice("已直接上屏 " + _committed.Length + " 字", "", false, 1200);
                else
                    _panel.ShowNotice("没有识别到内容", "请靠近麦克风、放慢语速再试一次。", true, 2000);
                return;
            }
            int sent = 0;
            try { sent = TextInjector.Send(normalized); }
            catch (Exception ex) { Log("inject exception: " + Describe(ex)); }
            if (sent > 0)
            {
                ReportCommitted(normalized, sent);
                _panel.ShowNotice("已输入 " + sent + " 字", normalized, false, 1200);
            }
            else _panel.ShowNotice("无法输入到当前窗口", "可能处于安全桌面，或目标窗口不接受模拟键入。", true, 2800);
        }

        /// <summary>
        /// Mirrors the characters that were really injected into the revert
        /// ledger owned by the core server. The voice host never reports text
        /// that failed to reach the window, and never throws from here.
        /// </summary>
        private void ReportCommitted(string typed, int sent)
        {
            try
            {
                if (string.IsNullOrEmpty(typed) || sent <= 0) return;
                string normalized = typed.Replace("\r\n", "\n").Replace('\r', '\n');
                int count = Math.Min(sent, normalized.Length);
                if (count <= 0) return;
                BambooLedgerReporter.Record(normalized.Substring(0, count));
            }
            catch (Exception ex) { Log("ledger report exception: " + Describe(ex)); }
        }

        private bool SessionLoaded(string modelDir)
        {
            return _session != null && _loadedSensitivity == _settings.Sensitivity
                && string.Equals(_loadedModelDir, modelDir, StringComparison.OrdinalIgnoreCase);
        }

        private void LoadSessionAsync(string modelDir, int sensitivity)
        {
            if (_session == null) _session = new SherpaSession();
            SherpaSession session = _session;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    session.Open(modelDir, sensitivity, VoiceInfo.NumThreads);
                    _loadedModelDir = modelDir;
                    _loadedSensitivity = sensitivity;
                    _loadError = null;
                    Post(WmModelReady);
                    Log("model loaded: " + modelDir + " sensitivity=" + sensitivity);
                }
                catch (Exception ex)
                {
                    _loadError = Describe(ex);
                    Post(WmModelFailed);
                }
            });
        }

        private void HandleModelReady()
        {
            if (_quitting) return;
            if (_state != HostState.Loading) return;
            if (SessionLoaded(VoicePaths.ModelDir))
            {
                BeginListening();
            }
            else
            {
                _state = HostState.Idle;
                _panel.ShowNotice("语音引擎未就绪", "请重试。", true, 1800);
            }
        }

        private void HandleModelFailed()
        {
            if (_quitting) return;
            if (_state != HostState.Loading) return;
            _state = HostState.Idle;
            _loadedSensitivity = -1;
            _loadedModelDir = null;
            Log("model load failed: " + _loadError);
            _panel.ShowNotice("无法加载离线语音模型", _loadError ?? "请重新下载模型。", true, 3600);
        }

        // ------------------------------------------------------------------ capture

        private void BeginListening()
        {
            _pcm.SetLength(0);
            _pending.Clear();
            _speechStarted = false;
            _peakRms = 0;
            _feedDropped = 0;
            _partial = "";
            _lastTextPollMs = 0;
            _captureError = null;
            try
            {
                _session.Reset();
            }
            catch (Exception ex)
            {
                Log("stream reset failed: " + Describe(ex));
            }
            _state = HostState.Listening;
            if (!_captureStarted)
            {
                _captureStarted = true;
                bool ok = false;
                try { ok = _capture.Start(); }
                catch (Exception ex) { _captureError = Describe(ex); Log("capture start exception: " + _captureError); }
                if (!ok)
                {
                    _captureStarted = false;
                    _state = HostState.Idle;
                    _panel.ShowNotice("无法打开麦克风", _captureError ?? "没有可用的录音设备，或被其它程序占用。", true, 3000);
                    return;
                }
            }
            _panel.ShowListening("");
            if (_directMode) _panel.ShowDirectProgress(0);
            _tick.Start();
            Log("listening");
        }

        private void OnCaptureData(byte[] data, int count)
        {
            if (_state != HostState.Listening) return;
            lock (_pcmLock)
            {
                _pcm.Write(data, 0, count);
            }
        }

        private void OnCaptureFailed(string message)
        {
            _captureError = message;
            Post(WmCaptureFailed);
        }

        private void HandleCaptureFailure()
        {
            if (_state != HostState.Listening) return;
            StopCapture();
            _tick.Stop();
            _pending.Clear();
            if (_online != null) FinishOnlineSession();
            _state = HostState.Idle;
            Log("capture failed: " + _captureError);
            _panel.ShowNotice("麦克风不可用", _captureError ?? "录音过程中断。", true, 3000);
        }

        private void DrainAudio(bool allowTrailing)
        {
            byte[] chunk;
            lock (_pcmLock)
            {
                if (_pcm.Length == 0) return;
                chunk = _pcm.ToArray();
                _pcm.SetLength(0);
            }
            if (chunk.Length >= 2) _pending.AddRange(VoiceAudio.Pcm16ToFloat(chunk, 0, chunk.Length - (chunk.Length % 2)));
            int usable = (_pending.Count / FeedBlockSamples) * FeedBlockSamples;
            if (usable == 0) return;
            float[] block = _pending.GetRange(0, usable).ToArray();
            _pending.RemoveRange(0, usable);
            FeedBlock(block);
        }

        private void FeedBlock(float[] block)
        {
            double rms = VoiceAudio.Rms(block);
            if (rms > _peakRms) _peakRms = rms;
            if (!_speechStarted && rms < VoiceInfo.NoiseThreshold)
            {
                _feedDropped += block.Length;
                return;
            }
            _speechStarted = true;
            try
            {
                _session.Accept(block, block.Length);
            }
            catch (Exception ex)
            {
                Log("accept failed: " + Describe(ex));
            }
        }

        private void DecodeAvailable(int loops)
        {
            try
            {
                for (int i = 0; i < loops && _session.IsReady(); i++) _session.Decode();
            }
            catch (Exception ex)
            {
                Log("decode failed: " + Describe(ex));
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_state != HostState.Listening) { _tick.Stop(); return; }
            if (_online != null)
            {
                DrainOnlineAudio();
                return;
            }
            DrainAudio(false);
            DecodeAvailable(VoiceInfo.MaxDecodeLoopsPerChunk);
            long now = _clock.ElapsedMilliseconds;
            if (now - _lastTextPollMs >= 90)
            {
                _lastTextPollMs = now;
                string text = VoiceText.NormalizeCjkSpacing(SafeGetText());
                if (text != _partial)
                {
                    _partial = text;
                    if (_directMode)
                    {
                        UpdateDirectCommit(text, false);
                        _panel.ShowDirectProgress(_committed.Length);
                    }
                    else
                    {
                        _panel.ShowPartial(text);
                    }
                }
            }
        }

        private string SafeGetText()
        {
            try { return _session == null ? "" : _session.GetText(); }
            catch { return ""; }
        }

        private void StopCapture()
        {
            if (_capture == null || !_captureStarted) return;
            _captureStarted = false;
            try { _capture.Stop(); }
            catch (Exception ex) { Log("capture stop: " + Describe(ex)); }
        }

        private void StopListening()
        {
            if (_state != HostState.Listening) return;
            _panel.ShowFinalizing(_directMode ? "" : _partial);
            StopCapture(); // keep state Listening while the capture thread joins so no tail audio is dropped
            _state = HostState.Finalizing;
            _tick.Stop();
            DrainAudio(true);
            float[] rest = _pending.ToArray();
            _pending.Clear();
            if (_speechStarted && rest.Length > 0) FeedBlock(rest);

            if (!_speechStarted)
            {
                _state = HostState.Idle;
                Log("finished: no speech");
                _panel.ShowNotice("没有检测到语音", "请靠近麦克风再试一次。", true, 1800);
                return;
            }

            float[] tail = new float[VoiceInfo.ChunkSamples];
            int tailChunks = (VoiceInfo.TailFlushMs + VoiceInfo.ChunkMs - 1) / VoiceInfo.ChunkMs;
            for (int t = 0; t < tailChunks; t++)
            {
                // 480 ms of silence per chunk; the last character needs a full extra chunk to settle.
                _session.Accept(tail, tail.Length);
                DecodeAvailable(VoiceInfo.MaxDecodeLoopsPerChunk);
            }
            _session.InputFinished();
            DecodeAvailable(VoiceInfo.MaxDecodeLoopsPerChunk);
            Stopwatch wait = Stopwatch.StartNew();
            int guard = 0;
            try
            {
                while (wait.ElapsedMilliseconds < VoiceInfo.MaxFinalWaitMs && guard < VoiceInfo.MaxFinalDecodeLoops && _session.IsReady())
                {
                    _session.Decode();
                    guard++;
                }
            }
            catch (Exception ex) { Log("final decode failed: " + Describe(ex)); }
            string text = VoiceText.NormalizeCjkSpacing(SafeGetText());
            _state = HostState.Idle;
            Log("finished: chars=" + text.Length + " peakRms=" + _peakRms.ToString("0.000") + " droppedSamples=" + _feedDropped + " commit=" + (_directMode ? "direct" : "panel"));
            if (text.Length == 0 && !(_directMode && _committed.Length > 0))
            {
                _panel.ShowNotice("没有识别到内容", "请靠近麦克风、放慢语速再试一次。", true, 2000);
                return;
            }
            ShowCommitResult(text);
        }

        // ------------------------------------------------------------------ misc

        private void Post(int message)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed && !_quitting) PostMessage(Handle, message, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        private void OpenVoiceSettings()
        {
            try
            {
                string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BambooSettings.exe");
                if (!File.Exists(exe)) return;
                ProcessStartInfo psi = new ProcessStartInfo(exe, "/page 13");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex) { Log("open settings failed: " + Describe(ex)); }
        }

        private void Shutdown()
        {
            if (_quitting) return;
            _quitting = true;
            _settingsTimer.Stop();
            _tick.Stop();
            UnregisterCurrentHotkey();
            StopCapture();
            if (_online != null)
            {
                try { _online.Cancel(); } catch { }
                try { _online.Dispose(); } catch { }
                _online = null;
                _onlineGeneration++;
            }
            try { if (_session != null) _session.Dispose(); } catch { }
            try { if (_panel != null) _panel.Dispose(); } catch { }
            Log("voice host stopped");
            Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tick.Dispose();
                _settingsTimer.Dispose();
                if (_capture != null) _capture.Dispose();
                if (_panel != null) _panel.Dispose();
            }
            base.Dispose(disposing);
        }

        private static string Describe(Exception ex)
        {
            if (ex == null) return "";
            return ex.GetType().Name + ": " + ex.Message;
        }

        public static void Log(string line)
        {
            try
            {
                string dir = VoicePaths.LogsDir;
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "voice.log");
                try
                {
                    FileInfo info = new FileInfo(file);
                    if (info.Exists && info.Length > 512 * 1024)
                    {
                        string old = file + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(file, old);
                    }
                }
                catch { }
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public static bool SendToRunning(string mode)
        {
            IntPtr hwnd = IntPtr.Zero;
            for (int i = 0; i < 20 && hwnd == IntPtr.Zero; i++)
            {
                hwnd = FindWindow(null, WindowTitle);
                if (hwnd == IntPtr.Zero) Thread.Sleep(100);
            }
            if (hwnd == IntPtr.Zero) return false;
            int msg = mode == "/quit" ? WmQuit : WmToggle;
            return PostMessage(hwnd, msg, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
    }
}
