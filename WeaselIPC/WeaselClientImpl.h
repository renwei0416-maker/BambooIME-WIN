#pragma once
#include <WeaselIPC.h>
#include <PipeChannel.h>

namespace weasel {

class ClientImpl {
 public:
  ClientImpl();
  ~ClientImpl();

  bool Connect(ServerLauncher const& launcher);
  bool ConnectWithTimeout(DWORD timeout_ms, bool* pipe_busy = nullptr);
  bool ServerAlive() const;
  bool IsReady();
  void AbortConnection();
  void Disconnect();
  void ShutdownServer();
  bool StartSession();
  void EndSession();
  void StartMaintenance();
  void EndMaintenance();
  bool Echo();
  bool ProcessKeyEvent(KeyEvent const& keyEvent);
  bool CommitComposition();
  bool ClearComposition();
  bool SelectCandidateOnCurrentPage(size_t index);
  bool HighlightCandidateOnCurrentPage(size_t index);
  bool ChangePage(bool backward);
  void UpdateInputPosition(RECT const& rc);
  void FocusIn();
  void FocusOut();
  void TrayCommand(UINT menuId);
  bool GetResponseData(ResponseHandler const& handler);
  // BambooIME 扩展功能（n16a 输入回退）
  bool BambooRevertResult(int deleted);
  bool BambooNotice(DWORD notice);
  bool BambooRecord(const std::wstring& text, DWORD kind);
  // BambooIME 扩展功能（n16b AI 助手）
  bool BambooAiText(const std::wstring& text);
  DWORD BambooAiPoll(std::wstring* result);

 protected:
  void _InitializeClientInfo();
  bool _WriteClientInfo();

  LRESULT _SendMessage(WEASEL_IPC_COMMAND Msg, DWORD wParam, DWORD lParam);

  bool _Connected() const { return channel.Connected(); }
  bool _Active() const { return channel.ServerAlive() && session_id != 0; }

 private:
  UINT session_id;
  std::wstring app_name;
  bool is_ime;

  PipeChannel<PipeMessage> channel;
};

}  // namespace weasel
