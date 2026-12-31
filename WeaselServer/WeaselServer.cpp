// WeaselServer.cpp : main source file for WeaselServer.exe
//
//	WTL MessageLoop 封装了消息循环. 实现了 getmessage/dispatchmessage....

#include "stdafx.h"
#include "resource.h"
#include "WeaselService.h"
#include <WeaselIPC.h>
#include <WeaselUI.h>
#include <RimeWithWeasel.h>
#include <WeaselUtility.h>
#include <functional>
#include <ShellScalingApi.h>
#include <WinUser.h>
#include <memory>
#include <atlstr.h>
#include "StatusBar.h"
#include "SymbolPanel.h"
#include "HandwritingPanel.h"
#include "ClipboardPanel.h"
#include "PracticePanel.h"
#include "ClipboardSearchHost.h"
#include "BambooIpcSelfTest.h"
#include "ScreenshotOverlay.h"
#include <BambooStats.h>
#pragma comment(lib, "Shcore.lib")
CAppModule _Module;

int WINAPI _tWinMain(HINSTANCE hInstance,
                     HINSTANCE /*hPrevInstance*/,
                     LPTSTR lpstrCmdLine,
                     int nCmdShow) {
  LoadWeaselLogLevelFromRegistry();
  LANGID langId = get_language_id();
  SetThreadUILanguage(langId);
  SetThreadLocale(langId);

  if (!IsWindowsBlueOrLaterEx()) {
    CString info, cap;
    info.LoadStringW(IDS_STR_SYSTEM_VERSION_WARNING);
    cap.LoadStringW(IDS_STR_SYSTEM_VERSION_WARNING_CAPTION);
    MessageBoxExW(NULL, info, cap, MB_ICONERROR, langId);
    return 0;
  }
  SetProcessDpiAwareness(PROCESS_PER_MONITOR_DPI_AWARE);

  // BambooIME n19: clipboard search helper.  Must run before ImmDisableIME
  // (the helper's EDIT control relies on the user's IME) and before the
  // single-instance check (it is a short-lived child of WeaselServer.exe).
  if (const int helper = weasel::RunBambooClipboardSearchHostCommand(lpstrCmdLine);
      helper >= 0) {
    return helper;
  }

  // 防止服务进程开启输入法
  ImmDisableIME(-1);

  WCHAR user_name[20] = {0};
  DWORD size = _countof(user_name);
  GetUserName(user_name, &size);
  if (!_wcsicmp(user_name, L"SYSTEM")) {
    return 1;
  }

  HRESULT hRes = ::CoInitialize(NULL);
  // If you are running on NT 4.0 or higher you can use the following call
  // instead to make the EXE free threaded. This means that calls come in on a
  // random RPC thread.
  // HRESULT hRes = ::CoInitializeEx(NULL, COINIT_MULTITHREADED);
  ATLASSERT(SUCCEEDED(hRes));

  // this resolves ATL window thunking problem when Microsoft Layer for Unicode
  // (MSLU) is used
  ::DefWindowProc(NULL, 0, 0, 0L);

  AtlInitCommonControls(
      ICC_BAR_CLASSES);  // add flags to support other controls

  hRes = _Module.Init(NULL, hInstance);
  ATLASSERT(SUCCEEDED(hRes));

  // Preview and logic self-test modes are intentionally handled before the
  // single-instance/client redirect below: they never touch Rime, the TSF
  // session, or the user's running WeaselServer.
  const int statusbar_result =
      weasel::WeaselStatusBar::RunStatusBarCommand(lpstrCmdLine);
  if (statusbar_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return statusbar_result;
  }

  // BambooIME（n16o）: 符号面板 / 三角菜单的自测与预览模式，同样在单实例
  // 分流之前处理，不碰 Rime、TSF 会话或正在运行的 WeaselServer。
  const int bamboo_symbol_result = weasel::RunBambooSymbolCommand(lpstrCmdLine);
  if (bamboo_symbol_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return bamboo_symbol_result;
  }

  // n16t: handwriting board self-test / snapshots, also isolated from the
  // running server, Rime and the real user profile.
  const int bamboo_handwriting_result =
      weasel::RunBambooHandwritingCommand(lpstrCmdLine);
  if (bamboo_handwriting_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return bamboo_handwriting_result;
  }

  // n18: clipboard panel self-test / snapshots, likewise isolated.
  const int bamboo_clipboard_result =
      weasel::RunBambooClipboardCommand(lpstrCmdLine);
  if (bamboo_clipboard_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return bamboo_clipboard_result;
  }

  // n51: typing practice panel self-test / snapshots, isolated from the
  // running server, Rime and the real user profile.
  const int bamboo_practice_result =
      weasel::RunBambooPracticePanelCommand(lpstrCmdLine);
  if (bamboo_practice_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return bamboo_practice_result;
  }

  // n21: screenshot overlay self-test / preview, likewise isolated.
  const int bamboo_screenshot_result =
      bamboo::RunBambooScreenshotCommand(lpstrCmdLine);
  if (bamboo_screenshot_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return bamboo_screenshot_result;
  }

  // n27: local input statistics self-test, isolated from Rime and the
  // user's real data directory.
  const int bamboo_stats_result =
      weasel::bamboo::stats::RunBambooStatsCommand(lpstrCmdLine);
  if (bamboo_stats_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return bamboo_stats_result;
  }

  // n16r: isolated client/server checks own a uniquely named pipe and mutex.
  const int bamboo_ipc_result = weasel::RunBambooIpcCommand(lpstrCmdLine);
  if (bamboo_ipc_result >= 0) {
    _Module.Term();
    ::CoUninitialize();
    return bamboo_ipc_result;
  }

  if (!wcscmp(L"/userdir", lpstrCmdLine)) {
    WeaselServerApp::explore(WeaselUserDataPath());
    return 0;
  }
  if (!wcscmp(L"/weaseldir", lpstrCmdLine)) {
    WeaselServerApp::explore(WeaselServerApp::install_dir());
    return 0;
  }
  if (!wcscmp(L"/ascii", lpstrCmdLine) || !wcscmp(L"/nascii", lpstrCmdLine)) {
    weasel::Client client;
    bool ascii = !wcscmp(L"/ascii", lpstrCmdLine);
    if (client.Connect())  // try to connect to running server
    {
      if (ascii)
        client.TrayCommand(ID_WEASELTRAY_ENABLE_ASCII);
      else
        client.TrayCommand(ID_WEASELTRAY_DISABLE_ASCII);
    }
    return 0;
  }
  // n21: open the screenshot overlay in the running server (used by the
  // settings center's screenshot page / any external launcher).
  if (!_wcsicmp(lpstrCmdLine, L"/screenshot")) {
    weasel::Client client;
    if (client.Connect())
      client.TrayCommand(ID_WEASELTRAY_SCREENSHOT);
    return 0;
  }

  // command line option /q stops the running server
  bool quit = !wcscmp(L"/q", lpstrCmdLine) || !wcscmp(L"/quit", lpstrCmdLine);
  // restart if already running
  {
    weasel::Client client;
    if (client.Connect())  // try to connect to running server
    {
      client.ShutdownServer();
      if (quit)
        return 0;
      int retry = 0;
      while (client.Connect() && retry < 10) {
        client.ShutdownServer();
        retry++;
        Sleep(50);
      }
      if (retry >= 10)
        return 0;
    } else if (quit)
      return 0;
  }

  if (!wcscmp(L"/update", lpstrCmdLine)) {
    WeaselServerApp::execute(WeaselServerApp::install_dir() / L"BambooSettings.exe",
                             L"/check-update");
    return 0;
  }

  if (!IsWeaselUserDataUsable()) {
    LOG(ERROR) << "active user profile is missing or has no schema; refusing to start";
    _Module.Term();
    ::CoUninitialize();
    return 2;
  }

  int nRet = 0;
  try {
    LOG(INFO) << "constructing WeaselServerApp";
    WeaselServerApp app;
    RegisterApplicationRestart(NULL, 0);
    LOG(INFO) << "starting WeaselServerApp";
    nRet = app.Run();
    LOG(INFO) << "WeaselServerApp::Run returned: " << nRet;
  } catch (DWORD error) {
    LOG(ERROR) << "WeaselServer failed with Win32 error: " << error;
    nRet = -1;
  } catch (const std::exception& ex) {
    LOG(ERROR) << "WeaselServer failed with exception: " << ex.what();
    nRet = -1;
  } catch (...) {
    LOG(ERROR) << "WeaselServer failed with unknown exception";
    nRet = -1;
  }

  _Module.Term();
  ::CoUninitialize();

  return nRet;
}
