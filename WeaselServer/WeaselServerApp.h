#pragma once

#include "resource.h"
#include <resource.h>
#include <WeaselIPC.h>
#include <WeaselUI.h>
#include <RimeWithWeasel.h>
#include <WeaselUtility.h>
#include <filesystem>
#include <functional>
#include <memory>

#include "WeaselTrayIcon.h"
#include "StatusBar.h"
#include "TriangleMenu.h"
#include "SymbolPanel.h"
#include "HandwritingPanel.h"
#include "ClipboardPanel.h"
#include "PracticePanel.h"
#include "BambooNotice.h"
#include "ScreenshotOverlay.h"

namespace fs = std::filesystem;

class WeaselServerApp {
 public:
  static bool execute(const fs::path& cmd, const std::wstring& args) {
    const int show = cmd.filename().wstring() == L"WeaselDeployer.exe"
                         ? SW_HIDE
                         : SW_SHOWNORMAL;
    return (uintptr_t)ShellExecuteW(NULL, NULL, cmd.c_str(), args.c_str(), NULL,
                                    show) > 32;
  }

  static bool explore(const fs::path& path) {
    std::wstring quoted_path(L"\"" + path.wstring() + L"\"");
    return (uintptr_t)ShellExecuteW(NULL, L"explore", quoted_path.c_str(), NULL,
                                    NULL, SW_SHOWNORMAL) > 32;
  }

  static bool open(const fs::path& path) {
    return (uintptr_t)ShellExecuteW(NULL, L"open", path.c_str(), NULL, NULL,
                                    SW_SHOWNORMAL) > 32;
  }

  static bool check_update() {
    return execute(install_dir() / L"BambooSettings.exe", L"/check-update");
  }

  static fs::path install_dir() {
    WCHAR exe_path[MAX_PATH] = {0};
    GetModuleFileNameW(GetModuleHandle(NULL), exe_path, _countof(exe_path));
    return fs::path(exe_path).remove_filename();
  }

 public:
  WeaselServerApp();
  ~WeaselServerApp();
  int Run();

 protected:
  void SetupMenuHandlers();
  // Triangle button: opens the little triangle menu; the menu's "符号面板"
  // item opens the symbol panel.  Both popups are layered, never-activated
  // windows so they do not steal focus from the edit field.
  void OnTriangleClicked();
  void ShowSymbolPanel();
  void ShowHandwritingPanel();
  void ShowClipboardPanel();
  void ShowPracticePanel();
  void ShowScreenshot();
  void RefreshTriangleLabels();
  void ToggleGlossary();
  void ToggleWenquxing();
  void StartVoiceHelper();
  void StopVoiceHelper();
  void ToggleVoice();

  weasel::Server m_server;
  weasel::UI m_ui;
  WeaselTrayIcon tray_icon;
  std::unique_ptr<RimeWithWeaselHandler> m_handler;
  weasel::WeaselStatusBar status_bar;
  weasel::TriangleMenu triangle_menu;
  weasel::SymbolPanel symbol_panel;
  weasel::HandwritingPanel handwriting_panel;
  weasel::ClipboardPanel clipboard_panel;
  weasel::PracticePanel practice_panel;
  bamboo::ScreenshotOverlay screenshot_overlay;
  bool m_voice_started = false;
  BambooNotice m_notice;
};
