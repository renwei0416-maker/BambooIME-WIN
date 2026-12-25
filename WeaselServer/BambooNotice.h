#pragma once
#include <windows.h>
#include <string>

// BambooIME（n16a 输入回退）: 轻量提示气泡。
// 不依赖托盘图标（weasel.yaml 默认 display_tray_icon=false），
// 所以用一个隐藏窗口 + tooltip（TTF_TRACK）在光标（鼠标）附近显示一条提示，
// 约 1.8 秒后自动收起，不抢焦点、不拦截输入。
//
// 线程：Show() 可能在 IPC 工作线程里被调用，内部只 PostMessage 到提示窗
// 自己的消息线程（WeaselServer 消息循环），所有 Win32 窗口调用都在那里做。
class BambooNotice {
 public:
  BambooNotice();
  ~BambooNotice();

  // 在 owner（WeaselServer 主窗口）所属的线程/消息循环里创建隐藏窗口。
  bool Create(HWND owner);
  void Destroy();
  // 线程安全：请求显示一条提示。
  void Show(const std::wstring& text);
  // 线程安全：立即收起当前提示（截图前调用，避免提示气泡入镜）。
  void Hide();

 private:
  static LRESULT CALLBACK _WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);
  LRESULT _OnMessage(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);
  void _ShowNow(const std::wstring& text);
  void _HideNow();

  static const UINT WM_BAMBOO_NOTICE_SHOW = WM_APP + 77;
  static const UINT WM_BAMBOO_NOTICE_HIDE = WM_APP + 78;
  static const UINT_PTR kHideTimerId = 1;
  static const UINT kShowMilliseconds = 1800;

  HWND _hwnd = NULL;
  HWND _tooltip = NULL;
  HINSTANCE _hinst = NULL;
  bool _classRegistered = false;
  std::wstring _text;
};
