#pragma once
#include <WeaselIPCData.h>
#include <WeaselUtility.h>
#include <windows.h>
#include <functional>
#include <memory>
#include <KeyEvent.h>

#define WEASEL_IPC_WINDOW L"BambooIMEIPCWindow_1.0"
#define WEASEL_IPC_PIPE_NAME L"BambooIMENamedPipe"

#define WEASEL_IPC_METADATA_SIZE 1024
#define WEASEL_IPC_BUFFER_SIZE (4 * 1024)
#define WEASEL_IPC_BUFFER_LENGTH (WEASEL_IPC_BUFFER_SIZE / sizeof(WCHAR))
#define WEASEL_IPC_SHARED_MEMORY_SIZE \
  (sizeof(PipeMessage) + WEASEL_IPC_BUFFER_SIZE)
// BambooIME（n16i）：AI 读剪贴板 / 读输入框文字走同一条命名管道。PipeChannel 默认
// 64 KB（约 32760 个 WCHAR）超出部分会被静默截断；这里把消息缓冲提到 1 MB（约
// 524k 个 WCHAR）。客户端 WeaselClientImpl 与服务端 WeaselServerImpl 必须使用
// 同一个值（PipeChannel / CreateNamedPipe 的缓冲大小要一致）。
#define WEASEL_IPC_CHANNEL_BUFFER_SIZE (1024 * 1024)

enum WEASEL_IPC_COMMAND {
  WEASEL_IPC_ECHO = (WM_APP + 1),
  WEASEL_IPC_START_SESSION,
  WEASEL_IPC_END_SESSION,
  WEASEL_IPC_PROCESS_KEY_EVENT,
  WEASEL_IPC_SHUTDOWN_SERVER,
  WEASEL_IPC_FOCUS_IN,
  WEASEL_IPC_FOCUS_OUT,
  WEASEL_IPC_UPDATE_INPUT_POS,
  WEASEL_IPC_START_MAINTENANCE,
  WEASEL_IPC_END_MAINTENANCE,
  WEASEL_IPC_COMMIT_COMPOSITION,
  WEASEL_IPC_CLEAR_COMPOSITION,
  WEASEL_IPC_TRAY_COMMAND,
  WEASEL_IPC_SELECT_CANDIDATE_ON_CURRENT_PAGE,
  WEASEL_IPC_HIGHLIGHT_CANDIDATE_ON_CURRENT_PAGE,
  WEASEL_IPC_CHANGE_PAGE,
  // BambooIME 扩展功能（n16a 输入回退）：TSF 回退回执、TSF 请求提示、
  // 语音等外部上屏文字写入回退账本。
  WEASEL_IPC_BAMBOO_REVERT_RESULT,
  WEASEL_IPC_BAMBOO_NOTICE,
  WEASEL_IPC_BAMBOO_RECORD,
  // BambooIME 扩展功能（n16b AI 助手）：TSF 送光标前文本 / TSF 轮询结果。
  WEASEL_IPC_BAMBOO_AI_TEXT,
  WEASEL_IPC_BAMBOO_AI_POLL,
  // n16r: server finished Initialize and is ready to accept a new session.
  WEASEL_IPC_SERVER_READY,
  WEASEL_IPC_LAST_COMMAND
};

// WEASEL_IPC_BAMBOO_RECORD 的 wParam。
// VOICE：语音上屏（同时计入语音统计）；GLOSSARY：候选窗词条区点击上屏（只记回退账本）。
enum WEASEL_IPC_BAMBOO_RECORD_KIND {
  WEASEL_IPC_BAMBOO_RECORD_VOICE = 0,
  WEASEL_IPC_BAMBOO_RECORD_GLOSSARY = 1
};

// Posted by WeaselTrayIcon to the server window so that Shell_NotifyIcon runs
// on the server message thread instead of a pipe worker thread.
#define WM_WEASEL_SERVICE_NOTIFY (WEASEL_IPC_LAST_COMMAND + 200)

namespace weasel {
struct PipeMessage {
  WEASEL_IPC_COMMAND Msg;
  DWORD wParam;
  DWORD lParam;
};

struct IPCMetadata {
  enum { WINDOW_CLASS_LENGTH = 64 };
  UINT32 server_hwnd;
  WCHAR server_window_class[WINDOW_CLASS_LENGTH];
};

// 處理請求之物件
struct RequestHandler {
  using EatLine = std::function<bool(std::wstring&)>;
  RequestHandler() {}
  virtual ~RequestHandler() {}
  virtual void Initialize() {}
  virtual void Finalize() {}
  virtual DWORD FindSession(DWORD session_id) { return 0; }
  virtual DWORD AddSession(LPWSTR buffer, EatLine eat = 0) { return 0; }
  virtual DWORD RemoveSession(DWORD session_id) { return 0; }
  virtual BOOL ProcessKeyEvent(KeyEvent keyEvent,
                               DWORD session_id,
                               EatLine eat) {
    return FALSE;
  }
  virtual void CommitComposition(DWORD session_id) {}
  virtual void ClearComposition(DWORD session_id) {}
  virtual void SelectCandidateOnCurrentPage(size_t index, DWORD session_id) {}
  virtual bool HighlightCandidateOnCurrentPage(size_t index,
                                               DWORD session_id,
                                               EatLine eat) {
    return false;
  }
  virtual bool ChangePage(bool backward, DWORD session_id, EatLine eat) {
    return false;
  }
  virtual void FocusIn(DWORD param, DWORD session_id) {}
  virtual void FocusOut(DWORD param, DWORD session_id) {}
  virtual void UpdateInputPosition(RECT const& rc, DWORD session_id) {}
  virtual void StartMaintenance() {}
  virtual void EndMaintenance() {}
  virtual void SetOption(DWORD session_id, const std::string& opt, bool val) {}
  virtual void UpdateColorTheme(BOOL darkMode) {}
  // BambooIME 扩展功能（n16a）。deleted 为实际删除的码点数；-1 表示账本已失效。
  virtual void BambooRevertResult(int deleted, DWORD session_id) {}
  virtual void BambooNotice(DWORD notice, DWORD session_id) {}
  // buffer 是管道请求正文（UTF-16、\0 结尾）：需要写入回退账本的已上屏文字。
  // kind 为 WEASEL_IPC_BAMBOO_RECORD_KIND。
  virtual void BambooRecord(LPWSTR buffer, DWORD kind) {}
  // BambooIME 扩展功能（n16b AI 助手）。
  // buffer 是 TSF 读到的「光标前文本（有选区时为选中文本）」，UTF-16、\0 结尾。
  virtual void BambooAiText(LPWSTR buffer, DWORD session_id) {}
  // TSF 轮询：返回 BambooAiPollCode；kAiPollResult 时 *text 为要上屏的结果。
  virtual DWORD BambooAiPoll(DWORD session_id, std::wstring* text) { return 0; }
};

// 處理server端回應之物件
typedef std::function<bool(LPWSTR buffer, DWORD length)> ResponseHandler;

// 事件處理函數
typedef std::function<bool()> CommandHandler;

// 啟動服務進程之物件
typedef CommandHandler ServerLauncher;

// IPC實現類聲明

class ClientImpl;
class ServerImpl;

// IPC接口類

class Client {
 public:
  Client();
  virtual ~Client();

  // 连接到服务，必要时启动服务进程
  bool Connect(ServerLauncher launcher = 0);
  // 只等待当前忙碌的管道实例，不存在时立即失败。*pipe_busy 为 true 表示
  // 已找到服务管道但所有实例忙碌，调用方应重试而不是再启动一个服务。
  bool ConnectWithTimeout(DWORD timeout_ms, bool* pipe_busy = nullptr);
  // 非阻塞地检查已有管道连接是否仍然有效
  bool ServerAlive() const;
  // 查询服务是否已完成初始化
  bool IsReady();
  // 丢弃本地连接，不发送 EndSession
  void AbortConnection();
  // 断开连接
  void Disconnect();
  // 终止服务
  void ShutdownServer();
  // 發起會話
  bool StartSession();
  // 結束會話
  void EndSession();
  // 進入維護模式
  void StartMaintenance();
  // 退出維護模式
  void EndMaintenance();
  // 测试连接
  bool Echo();
  // 请求服务处理按键消息
  bool ProcessKeyEvent(KeyEvent const& keyEvent);
  // 上屏正在編輯的文字
  bool CommitComposition();
  // 清除正在編輯的文字
  bool ClearComposition();
  // 选择当前页面编号为index的候选
  bool SelectCandidateOnCurrentPage(size_t index);
  // 高亮当前页面编号为index的候选
  bool HighlightCandidateOnCurrentPage(size_t index);
  // 翻页，backward = true 向前翻，false向后翻
  bool ChangePage(bool backward);
  // 更新输入位置
  void UpdateInputPosition(RECT const& rc);
  // 输入窗口获得焦点
  void FocusIn();
  // 输入窗口失去焦点
  void FocusOut();
  // 托盤菜單
  void TrayCommand(UINT menuId);
  // 读取server返回的数据
  bool GetResponseData(ResponseHandler handler);
  // BambooIME 扩展功能（n16a 输入回退）
  bool BambooRevertResult(int deleted);
  bool BambooNotice(DWORD notice);
  // 把已上屏文字写入服务端回退账本；kind 为 WEASEL_IPC_BAMBOO_RECORD_KIND。
  bool BambooRecord(const std::wstring& text, DWORD kind);
  // BambooIME 扩展功能（n16b AI 助手）：把光标前文本交给服务端取「最后一句」。
  bool BambooAiText(const std::wstring& text);
  // 轮询 AI 结果：kAiPollIdle / kAiPollWait / kAiPollResult（*result 有效）。
  DWORD BambooAiPoll(std::wstring* result);

 private:
  ClientImpl* m_pImpl;
};

class Server {
 public:
  Server();
  virtual ~Server();

  // 初始化服务
  HWND Start();
  // 结束服务
  int Stop();
  // 消息循环
  int Run();
  void SetReady(bool ready);

  void SetRequestHandler(RequestHandler* pHandler);
  void AddMenuHandler(UINT uID, CommandHandler handler);
  HWND GetHWnd();

  // Callback invoked on the server message thread when a tray icon refresh is
  // requested from a pipe worker thread.
  void SetTrayRefreshCallback(std::function<void()> callback);
  // BambooIME（n16a）: 显示一条扩展功能提示（服务端自建提示窗，不依赖托盘
  // 图标是否存在；实现线程安全，可在 pipe worker 线程调用）。
  void SetBambooNoticeCallback(std::function<void(const std::wstring&)> callback);

 private:
  ServerImpl* m_pImpl;
};

inline std::wstring GetPipeName() {
  // Isolated IPC self-tests select a session-local pipe name so they can never
  // reach the user's running BambooIME/Weasel server.
  wchar_t test_pipe[80] = {0};
  DWORD test_pipe_len = ::GetEnvironmentVariableW(
      L"BAMBOOIME_IPC_TEST_PIPE", test_pipe, _countof(test_pipe));
  if (test_pipe_len > 0 && test_pipe_len < _countof(test_pipe) &&
      test_pipe[0] != L'\\' && !::wcschr(test_pipe, L'\\') &&
      !::wcschr(test_pipe, L'/')) {
    return std::wstring(L"\\\\.\\pipe\\") + getUsername() +
           L"\\BambooIME-Test-" + test_pipe;
  }
  std::wstring pipe_name;
  pipe_name += L"\\\\.\\pipe\\";
  pipe_name += getUsername();
  pipe_name += L"\\";
  pipe_name += WEASEL_IPC_PIPE_NAME;
  return pipe_name;
}
}  // namespace weasel
