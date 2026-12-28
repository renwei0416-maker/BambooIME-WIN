#pragma once
#include <WeaselIPC.h>
#include <WeaselUI.h>
#include <BambooExtConfig.h>
#include <BambooRevert.h>
#include <BambooBase64.h>
#include <BambooMessages.h>
#include <BambooPhrase.h>
#include <map>
#include <string>
#include <mutex>
#include <memory>
#include <deque>
#include <condition_variable>
#include <thread>
#include <atomic>
#include <chrono>

#include <rime_api.h>

struct CaseInsensitiveCompare {
  bool operator()(const std::string& str1, const std::string& str2) const {
    std::string str1Lower, str2Lower;
    std::transform(str1.begin(), str1.end(), std::back_inserter(str1Lower),
                   [](char c) { return std::tolower(c); });
    std::transform(str2.begin(), str2.end(), std::back_inserter(str2Lower),
                   [](char c) { return std::tolower(c); });
    return str1Lower < str2Lower;
  }
};

typedef std::map<std::string, bool> AppOptions;
typedef std::map<std::string, AppOptions, CaseInsensitiveCompare>
    AppOptionsByAppName;

struct SessionStatus {
  SessionStatus() : style(weasel::UIStyle()), __synced(false), session_id(0) {
    RIME_STRUCT(RimeStatus, status);
  }
  weasel::UIStyle style;
  RimeStatus status;
  bool __synced;
  RimeSessionId session_id;
};
typedef std::map<DWORD, SessionStatus> SessionStatusMap;
typedef DWORD WeaselSessionId;

// BambooIME（n16b）: 后台 HTTP 请求与 handler 共享的结果状态。
// 工作线程只持有该状态的 shared_ptr，不持有 handler 指针。
// BambooIME（n16h）: 结果不再由 TSF 轮询 + 编辑会话写入（真机上 TSF 的 SetTimer
// 回调不触发，结果永远不插入、状态机卡在 Waiting）；HTTP 线程只给出 ok/error/result，
// 由 WeaselServer 的注入线程在注入前复核前台窗口后用 SendInput(KEYEVENTF_UNICODE) 写入。
struct BambooAiJob {
  std::mutex mutex;
  bool done = false;
  bool ok = false;
  std::wstring result;
  std::wstring error;      // 失败原因（由注入线程拼进「AI 失败：…」提示）
  bool send_after = false; // 写入后在末尾补一个空格
  HWND foreground = NULL;  // 触发时的前台窗口（注入前复核，变了就放弃）
};

void LoadWeaselUIStyle(RimeConfig* config,
                       weasel::UIStyle& style,
                       bool initialize = true,
                       const std::string& color_scheme = std::string());

class RimeWithWeaselHandler : public weasel::RequestHandler {
 public:
  RimeWithWeaselHandler(weasel::UI* ui);
  virtual ~RimeWithWeaselHandler();
  virtual void Initialize();
  virtual void Finalize();
  virtual DWORD FindSession(WeaselSessionId ipc_id);
  virtual DWORD AddSession(LPWSTR buffer, EatLine eat = 0);
  virtual DWORD RemoveSession(WeaselSessionId ipc_id);
  virtual BOOL ProcessKeyEvent(weasel::KeyEvent keyEvent,
                               WeaselSessionId ipc_id,
                               EatLine eat);
  virtual void CommitComposition(WeaselSessionId ipc_id);
  virtual void ClearComposition(WeaselSessionId ipc_id);
  virtual void SelectCandidateOnCurrentPage(size_t index,
                                            WeaselSessionId ipc_id);
  virtual bool HighlightCandidateOnCurrentPage(size_t index,
                                               WeaselSessionId ipc_id,
                                               EatLine eat);
  virtual bool ChangePage(bool backward, WeaselSessionId ipc_id, EatLine eat);
  virtual void FocusIn(DWORD param, WeaselSessionId ipc_id);
  virtual void FocusOut(DWORD param, WeaselSessionId ipc_id);
  virtual void UpdateInputPosition(RECT const& rc, WeaselSessionId ipc_id);
  virtual void StartMaintenance();
  virtual void EndMaintenance();
  virtual void SetOption(WeaselSessionId ipc_id,
                         const std::string& opt,
                         bool val);
  virtual void UpdateColorTheme(BOOL darkMode);

  void OnUpdateUI(std::function<void()> const& cb);
  // Called on the IPC worker thread whenever an input session becomes active
  // (true) or the last active session goes away (false).
  void OnActivationChanged(std::function<void(bool)> const& cb);
  // BambooIME（n16a）: 回退回执 / 提示文案 / 外部上屏记录。
  virtual void BambooRevertResult(int deleted, WeaselSessionId ipc_id);
  virtual void BambooNotice(DWORD notice, WeaselSessionId ipc_id);
  virtual void BambooRecord(LPWSTR buffer, DWORD kind);
  // BambooIME（n16b）: 光标前文本回填 / TSF 轮询 AI 结果。
  virtual void BambooAiText(LPWSTR buffer, WeaselSessionId ipc_id);
  virtual DWORD BambooAiPoll(WeaselSessionId ipc_id, std::wstring* text);
  void OnBambooNotice(std::function<void(const std::wstring&)> const& cb);

 private:
  void _Setup();
  bool _IsDeployerRunning();
  void _UpdateUI(WeaselSessionId ipc_id);
  void _SetActiveSession(WeaselSessionId ipc_id);
  void _LoadSchemaSpecificSettings(WeaselSessionId ipc_id,
                                   const std::string& schema_id);
  void _LoadAppInlinePreeditSet(WeaselSessionId ipc_id,
                                bool ignore_app_name = false);
  bool _ShowMessage(weasel::Context& ctx, weasel::Status& status);
  bool _Respond(WeaselSessionId ipc_id, EatLine eat);
  bool _TryBambooRevert(RimeSessionId session_id,
                        const weasel::KeyEvent& keyEvent);
  bool _TryBambooActionsKey(RimeSessionId session_id,
                            const weasel::KeyEvent& keyEvent);
  void _RunBambooAction(const weasel::bamboo::ExtConfig& cfg,
                        const weasel::bamboo::ActionEntry& entry);
  // BambooIME（n16f）: 服务端 SendInput 注入（不再依赖 TSF 的文本编辑会话）。
  void _ScheduleBambooBackspace(int code_points);
  void _ScheduleBambooKeys(const std::wstring& spec, unsigned gap_ms);
  // 调用方必须持有 m_bamboo_inject_mutex；首次调用时启动后台注入线程。
  bool _BambooEnsureInjectThreadLocked();
  void _BambooInjectWorker();
  void _BambooInjectStop();
  void _BambooAiDeliver(const std::shared_ptr<BambooAiJob>& job);
  // BambooIME（n16j）: 注入线程里直接读剪贴板（不再让 TSF 读）。
  void _BambooAiClipboardDeliver();
  void _BambooNotice(unsigned notice);
  void _BambooNoticeText(const std::wstring& text);
  bool _TryBambooAiKey(RimeSessionId session_id,
                       const weasel::KeyEvent& keyEvent);
  // BambooIME（n38）: 外语学习快捷码 wy;（切换并持久化 glossary.enabled）与
  // 退出码 tc;（同时退出已开启的 AI 模式与外语学习）。
  bool _TryBambooGlossaryKey(RimeSessionId session_id,
                             const weasel::KeyEvent& keyEvent);
  // BambooIME（n50）: 自定义短语。候选装饰只在响应给 TSF 前完成，原 Rime
  // 候选仍保留；输入上屏由服务器拦截按键，不依赖当前方案或 Lua。
  void _ResetBambooPhrase();
  bool _ApplyBambooPhraseCandidates(RimeContext& ctx,
                                    bool is_composing,
                                    weasel::CandidateInfo& cinfo,
                                    RimeSessionId session_id);
  bool _TryBambooPhraseKey(RimeSessionId session_id,
                           const weasel::KeyEvent& keyEvent,
                           WeaselSessionId ipc_id);
  bool _SelectBambooCandidate(size_t display_index,
                              RimeSessionId session_id);
  bool _BambooAiDispatch(RimeSessionId session_id, bool from_clipboard);
  void _BambooAiSend(RimeSessionId session_id,
                     const weasel::bamboo::AiMode& mode,
                     bool from_clipboard);
  void _BambooAiBegin(RimeSessionId session_id, const std::wstring& text,
                      const weasel::bamboo::AiMode& mode);
  void _ReadClientInfo(WeaselSessionId ipc_id, LPWSTR buffer);
  void _GetCandidateInfo(weasel::CandidateInfo& cinfo, RimeContext& ctx);
  void _GetStatus(weasel::Status& stat,
                  WeaselSessionId ipc_id,
                  weasel::Context& ctx);
  void _GetContext(weasel::Context& ctx, RimeSessionId session_id);
  void _UpdateShowNotifications(RimeConfig* config, bool initialize = false);

  void _UpdateInlinePreeditStatus(WeaselSessionId ipc_id);

  RimeSessionId to_session_id(WeaselSessionId ipc_id) {
    return m_session_status_map[ipc_id].session_id;
  }
  SessionStatus& get_session_status(WeaselSessionId ipc_id) {
    return m_session_status_map[ipc_id];
  }
  SessionStatus& new_session_status(WeaselSessionId ipc_id) {
    return m_session_status_map[ipc_id] = SessionStatus();
  }

  AppOptionsByAppName m_app_options;
  weasel::UI* m_ui;  // reference
  DWORD m_active_session;
  bool m_disabled;
  std::string m_last_schema_id;
  std::string m_last_app_name;
  weasel::UIStyle m_base_style;
  std::map<std::string, bool> m_show_notifications;
  std::map<std::string, bool> m_show_notifications_base;
  std::function<void()> _UpdateUICallback;
  std::function<void(bool)> _ActivationCallback;

  static void OnNotify(void* context_object,
                       uintptr_t session_id,
                       const char* message_type,
                       const char* message_value);
  static std::string m_message_type;
  static std::string m_message_value;
  static std::string m_message_label;
  static std::string m_option_name;
  static std::mutex m_notifier_mutex;
  SessionStatusMap m_session_status_map;
  bool m_current_dark_mode;
  bool m_global_ascii_mode;
  int m_show_notifications_time;
  DWORD m_pid;

  // BambooIME（n16a）: 回退账本 + 输入回退配置 + 待下发的回退指令。
  weasel::bamboo::RevertLedger m_bamboo_ledger;
  weasel::bamboo::ExtConfigStore m_bamboo_config;
  std::function<void(const std::wstring&)> _BambooNoticeCallback;
  // BambooIME（n16f）: 后台注入线程 + 队列。m_bamboo_revert_busy 表示已接受、
  // 尚未完成的退格任务（同一时刻只允许一个，其余触发直接丢弃并记诊断日志）。
  struct BambooInjectJob {
    bool keys = false;       // true = 按键序列；false = 退格
    int count = 0;           // keys=false 时：要发的退格数
    std::wstring spec;       // keys=true 时：规范化按键序列（见 BambooKeys.h）
    unsigned gap_ms = 0;     // keys=true 时：步间间隔
    HWND foreground = NULL;  // 触发时的前台窗口（注入前复核，变了就放弃）
    int ledger_before = 0;   // 调度时的账本大小（只用于诊断日志）
  };
  std::mutex m_bamboo_ledger_mutex;  // 保护 m_bamboo_ledger（n16f 起后台线程也会访问）
  std::mutex m_bamboo_inject_mutex;
  std::condition_variable m_bamboo_inject_cv;
  std::deque<BambooInjectJob> m_bamboo_inject_queue;
  std::thread m_bamboo_inject_thread;
  bool m_bamboo_inject_started = false;
  bool m_bamboo_inject_stop = false;
  bool m_bamboo_revert_busy = false;
  // BambooIME（n16h）: AI 任务状态。m_bamboo_ai_job 受 m_bamboo_inject_mutex 保护
  // （_BambooAiBegin 写入、注入线程在发现 done 后取走并复位）；阶段改为原子量，
  // 因为注入线程完成/失败后要把它复位为 Idle。
  // BambooIME（n16g）: 快捷动作「已启用但没有任何有效条目」只记一次诊断日志。
  bool m_bamboo_actions_empty_warned = false;

  struct BambooPhraseState {
    bool active = false;
    std::wstring code;
    std::vector<weasel::bamboo::PhraseHit> hits;
    size_t injected = 0;
    size_t native = 0;
    // Original Rime candidate indexes still displayed after duplicate removal.
    std::vector<size_t> native_indices;
    int display_highlight = 0;
    int last_native_highlight = -1;
    std::wstring signature;
    bool pending_commit = false;
    std::wstring pending_text;
  };
  weasel::bamboo::PhraseStore m_bamboo_phrase_store;
  BambooPhraseState m_bamboo_phrase;

  // BambooIME（n16b）: AI 助手（armed 模式、状态机、后台 HTTP 结果）。
  std::wstring m_bamboo_ai_armed;
  std::atomic<unsigned> m_bamboo_ai_phase{weasel::bamboo::kAiPhaseIdle};
  bool m_bamboo_ai_from_clipboard = false;
  weasel::bamboo::AiMode m_bamboo_ai_mode;
  std::wstring m_bamboo_pending_ai;
  ULONGLONG m_bamboo_ai_last_tap = 0;
  std::shared_ptr<BambooAiJob> m_bamboo_ai_job;
};
