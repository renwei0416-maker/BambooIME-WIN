#include "stdafx.h"
#include "WeaselServerApp.h"
#include <BambooStats.h>
#include <filesystem>

WeaselServerApp::WeaselServerApp()
    : m_handler(std::make_unique<RimeWithWeaselHandler>(&m_ui)),
      tray_icon(m_ui),
      status_bar(m_ui),
      triangle_menu(m_ui),
      symbol_panel(m_ui),
      handwriting_panel(m_ui),
      clipboard_panel(m_ui),
      practice_panel(m_ui),
      screenshot_overlay(m_server.GetHWnd()) {
  // m_handler.reset(new RimeWithWeaselHandler(&m_ui));
  LOG(INFO) << "WeaselServerApp constructed";
  m_server.SetRequestHandler(m_handler.get());
  status_bar.SetOptionHandler([this](const std::string& option, bool value) {
    m_handler->SetOption(0, option, value);
  });
  status_bar.SetSettingsHandler([]() {
    WeaselServerApp::execute(WeaselServerApp::install_dir() / L"BambooSettings.exe",
                             std::wstring());
  });
  status_bar.SetVoiceHandler([this]() { ToggleVoice(); });
  status_bar.SetSymbolsHandler([this]() { OnTriangleClicked(); });
  weasel::TriangleMenu::Item symbol_panel_item;
  symbol_panel_item.id = L"symbol_panel";
  symbol_panel_item.label = L"符号面板";
  symbol_panel_item.icon = weasel::TriangleMenu::MenuIcon::Symbols;
  symbol_panel_item.invoke = [this]() { ShowSymbolPanel(); };
  triangle_menu.RegisterItem(std::move(symbol_panel_item));
  weasel::TriangleMenu::Item handwriting_item;
  handwriting_item.id = L"handwriting";
  handwriting_item.label = L"手写板";
  handwriting_item.icon = weasel::TriangleMenu::MenuIcon::Handwriting;
  handwriting_item.invoke = [this]() { ShowHandwritingPanel(); };
  triangle_menu.RegisterItem(std::move(handwriting_item));
  weasel::TriangleMenu::Item clipboard_item;
  clipboard_item.id = L"clipboard";
  clipboard_item.label = L"剪贴板";
  clipboard_item.icon = weasel::TriangleMenu::MenuIcon::Clipboard;
  clipboard_item.invoke = [this]() { ShowClipboardPanel(); };
  triangle_menu.RegisterItem(std::move(clipboard_item));
  weasel::TriangleMenu::Item phrase_item;
  phrase_item.id = L"phrase";
  phrase_item.label = L"添加短语";
  phrase_item.icon = weasel::TriangleMenu::MenuIcon::Phrase;
  phrase_item.invoke = []() {
    WeaselServerApp::execute(WeaselServerApp::install_dir() / L"BambooSettings.exe",
                             L"/page 24");
  };
  triangle_menu.RegisterItem(std::move(phrase_item));
  weasel::TriangleMenu::Item practice_item;
  practice_item.id = L"practice";
  practice_item.label = L"打字练习";
  practice_item.icon = weasel::TriangleMenu::MenuIcon::Practice;
  practice_item.invoke = [this]() { ShowPracticePanel(); };
  triangle_menu.RegisterItem(std::move(practice_item));
  weasel::TriangleMenu::Item screenshot_item;
  screenshot_item.id = L"screenshot";
  screenshot_item.label = L"截图";
  screenshot_item.icon = weasel::TriangleMenu::MenuIcon::Screenshot;
  screenshot_item.invoke = [this]() { ShowScreenshot(); };
  triangle_menu.RegisterItem(std::move(screenshot_item));
  weasel::TriangleMenu::Item glossary_item;
  glossary_item.id = L"glossary";
  glossary_item.label = L"外语学习（关）";
  glossary_item.icon = weasel::TriangleMenu::MenuIcon::Glossary;
  glossary_item.invoke = [this]() { ToggleGlossary(); };
  triangle_menu.RegisterItem(std::move(glossary_item));
  weasel::TriangleMenu::Item wenquxing_item;
  wenquxing_item.id = L"wenquxing";
  wenquxing_item.label = L"文曲星（关）";
  wenquxing_item.icon = weasel::TriangleMenu::MenuIcon::Wenquxing;
  wenquxing_item.invoke = [this]() { ToggleWenquxing(); };
  triangle_menu.RegisterItem(std::move(wenquxing_item));
  SetupMenuHandlers();
}

WeaselServerApp::~WeaselServerApp() {}

int WeaselServerApp::Run() {
  LOG(INFO) << "starting IPC server window";
  if (!m_server.Start()) {
    LOG(ERROR) << "failed to start IPC server window";
    return -1;
  }
  LOG(INFO) << "IPC server window started";

  // BambooIME（n16a）: 扩展功能提示窗（自建 tooltip，不依赖托盘图标）。
  if (m_notice.Create(m_server.GetHWnd())) {
    m_server.SetBambooNoticeCallback(
        [this](const std::wstring& text) { m_notice.Show(text); });
    m_handler->OnBambooNotice(
        [this](const std::wstring& text) { m_notice.Show(text); });
    LOG(INFO) << "bamboo notice window created";
  } else {
    LOG(ERROR) << "failed to create bamboo notice window";
  }

  // Updates are delivered from the BambooIME release feed by BambooSettings.
  LOG(INFO) << "creating candidate UI";
  if (!m_ui.Create(m_server.GetHWnd())) {
    LOG(ERROR) << "failed to create candidate UI";
    return -1;
  }
  LOG(INFO) << "candidate UI created";

  LOG(INFO) << "creating input status bar";
  if (!status_bar.Create(m_server.GetHWnd()))
    LOG(ERROR) << "failed to create input status bar";
  else
    LOG(INFO) << "input status bar created";
  if (!triangle_menu.Create(m_server.GetHWnd()))
    LOG(ERROR) << "failed to create triangle menu";
  if (!symbol_panel.Create(m_server.GetHWnd()))
    LOG(ERROR) << "failed to create symbol panel";
  if (!handwriting_panel.Create(m_server.GetHWnd(), install_dir().wstring()))
    LOG(ERROR) << "failed to create handwriting panel";
  if (!clipboard_panel.Create(m_server.GetHWnd()))
    LOG(ERROR) << "failed to create clipboard panel";
  if (!practice_panel.Create(m_server.GetHWnd(), install_dir().wstring()))
    LOG(ERROR) << "failed to create practice panel";
  if (!screenshot_overlay.Create())
    LOG(ERROR) << "failed to create screenshot overlay";
  screenshot_overlay.SetBeforeCapture([this]() {
    status_bar.SetCaptureSuppressed(true);
    m_notice.Hide();
  });
  screenshot_overlay.SetOnFinished(
      [this](const bamboo::ScreenshotOutcome& outcome) {
        status_bar.SetCaptureSuppressed(false);
        if (!outcome.message.empty())
          m_notice.Show(outcome.message);
      });
  m_handler->OnUpdateUI([this]() {
    tray_icon.RequestRefresh();
    status_bar.RequestRefresh();
  });
  m_handler->OnActivationChanged([this](bool active) {
    status_bar.OnActivationChanged(active);
    if (!active) {
      // BambooIME n19: only the triangle menu closes when WeaselServer loses
      // activation.  The symbol, handwriting and clipboard boards stay open
      // until the user closes them (x / Esc / toggling their menu item).
      triangle_menu.RequestDismiss();
    }
  });

  LOG(INFO) << "initializing Rime handler";
  m_handler->Initialize();
  LOG(INFO) << "Rime handler initialized";
  if (!weasel::bamboo::stats::StartStatsServer())
    LOG(ERROR) << "failed to start local statistics pipe";

  LOG(INFO) << "creating tray icon";
  if (!tray_icon.Create(m_server.GetHWnd()))
    LOG(ERROR) << "failed to create tray icon";
  else
    LOG(INFO) << "tray icon created";
  m_server.SetTrayRefreshCallback([this]() { tray_icon.ApplyRefresh(); });
  tray_icon.RequestRefresh();
  StartVoiceHelper();

  LOG(INFO) << "entering IPC message loop";
  m_server.SetReady(true);
  int ret = m_server.Run();
  m_server.SetReady(false);
  LOG(INFO) << "IPC message loop returned: " << ret;

  StopVoiceHelper();
  weasel::bamboo::stats::StopStatsServer();
  screenshot_overlay.Destroy();
  clipboard_panel.Destroy();
  practice_panel.Destroy();
  handwriting_panel.Destroy();
  symbol_panel.Destroy();
  triangle_menu.Destroy();
  m_notice.Destroy();
  tray_icon.DisableRefresh();
  status_bar.Destroy();
  m_handler->Finalize();
  m_ui.Destroy();
  tray_icon.RemoveIcon();
  return ret;
}

void WeaselServerApp::OnTriangleClicked() {
  if (practice_panel.IsVisible()) {
    practice_panel.Hide();
    triangle_menu.Hide();
    return;
  }
  if (clipboard_panel.IsVisible()) {
    clipboard_panel.Hide();
    triangle_menu.Hide();
    return;
  }
  if (handwriting_panel.IsVisible()) {
    handwriting_panel.Hide();
    triangle_menu.Hide();
    return;
  }
  if (symbol_panel.IsVisible()) {
    symbol_panel.Hide();
    triangle_menu.Hide();
    return;
  }
  if (triangle_menu.IsVisible()) {
    triangle_menu.Hide();
    return;
  }
  RefreshTriangleLabels();
  RECT anchor = {0, 0, 0, 0};
  if (!status_bar.GetButtonScreenRect(L"symbols", anchor)) {
    LOG(WARNING) << "symbols button is not visible on the status bar";
    return;
  }
  triangle_menu.ShowAt(anchor);
}

void WeaselServerApp::ShowSymbolPanel() {
  triangle_menu.Hide();
  handwriting_panel.Hide();
  clipboard_panel.Hide();
  practice_panel.Hide();
  if (symbol_panel.IsVisible()) {
    symbol_panel.Hide();
    return;
  }
  RECT anchor = {0, 0, 0, 0};
  if (!status_bar.GetButtonScreenRect(L"symbols", anchor)) {
    LOG(WARNING) << "symbols button is not visible on the status bar";
    return;
  }
  symbol_panel.ShowAt(anchor);
}

void WeaselServerApp::ShowHandwritingPanel() {
  triangle_menu.Hide();
  symbol_panel.Hide();
  clipboard_panel.Hide();
  practice_panel.Hide();
  if (handwriting_panel.IsVisible()) {
    handwriting_panel.Hide();
    return;
  }
  RECT anchor = {0, 0, 0, 0};
  if (!status_bar.GetButtonScreenRect(L"symbols", anchor)) {
    LOG(WARNING) << "symbols button is not visible on the status bar";
    return;
  }
  handwriting_panel.ShowAt(anchor);
}

void WeaselServerApp::ShowClipboardPanel() {
  triangle_menu.Hide();
  symbol_panel.Hide();
  handwriting_panel.Hide();
  practice_panel.Hide();
  if (clipboard_panel.IsVisible()) {
    clipboard_panel.Hide();
    return;
  }
  RECT anchor = {0, 0, 0, 0};
  if (!status_bar.GetButtonScreenRect(L"symbols", anchor)) {
    LOG(WARNING) << "symbols button is not visible on the status bar";
    return;
  }
  clipboard_panel.ShowAt(anchor);
}

void WeaselServerApp::ShowPracticePanel() {
  triangle_menu.Hide();
  symbol_panel.Hide();
  handwriting_panel.Hide();
  clipboard_panel.Hide();
  if (practice_panel.IsVisible()) {
    practice_panel.Hide();
    return;
  }
  practice_panel.ShowAt();
}

void WeaselServerApp::ShowScreenshot() {
  if (screenshot_overlay.IsVisible())
    return;
  triangle_menu.Hide();
  symbol_panel.Hide();
  handwriting_panel.Hide();
  clipboard_panel.Hide();
  practice_panel.Hide();
  std::wstring error;
  if (!screenshot_overlay.StartAfter(120, &error)) {
    status_bar.SetCaptureSuppressed(false);
    if (!error.empty())
      m_notice.Show(error);
  }
}

void WeaselServerApp::RefreshTriangleLabels() {
  weasel::bamboo::ExtConfigStore store;
  const weasel::bamboo::ExtConfig& config = store.Get();
  triangle_menu.SetItemLabel(
      L"glossary", config.glossary.enabled ? L"外语学习（开）" : L"外语学习（关）");
  triangle_menu.SetItemLabel(
      L"wenquxing",
      config.wenquxing.enabled ? L"文曲星（开）" : L"文曲星（关）");
}

void WeaselServerApp::ToggleGlossary() {
  weasel::bamboo::ExtConfigStore store;
  const weasel::bamboo::ExtConfig& config = store.Get();
  const bool enabled = config.glossary.enabled;
  const bool wenquxingEnabled = config.wenquxing.enabled;
  const bool next = !enabled;
  bool saved = weasel::bamboo::WriteGlossaryEnabled(next);
  if (saved && next && wenquxingEnabled)
    saved = weasel::bamboo::WriteWenquxingEnabled(false);
  if (saved) {
    m_notice.Show(weasel::bamboo::NoticeText(
        next ? weasel::bamboo::kNoticeGlossaryOn
             : weasel::bamboo::kNoticeGlossaryOff));
  } else {
    m_notice.Show(weasel::bamboo::NoticeText(
        weasel::bamboo::kNoticeGlossarySaveFailed));
  }
}

void WeaselServerApp::ToggleWenquxing() {
  weasel::bamboo::ExtConfigStore store;
  const weasel::bamboo::ExtConfig& config = store.Get();
  const bool enabled = config.wenquxing.enabled;
  const bool glossaryEnabled = config.glossary.enabled;
  const bool next = !enabled;
  bool saved = weasel::bamboo::WriteWenquxingEnabled(next);
  if (saved && next && glossaryEnabled)
    saved = weasel::bamboo::WriteGlossaryEnabled(false);
  if (saved) {
    m_notice.Show(weasel::bamboo::NoticeText(
        next ? weasel::bamboo::kNoticeWenquxingOn
             : weasel::bamboo::kNoticeWenquxingOff));
  } else {
    m_notice.Show(weasel::bamboo::NoticeText(
        weasel::bamboo::kNoticeWenquxingSaveFailed));
  }
}

// BambooVoice.exe owns microphone capture, offline recognition and text
// insertion.  It keeps one hidden instance alive while WeaselServer runs;
// `/toggle` just wakes that instance (the helper itself brings up the
// settings page when the offline model is not installed yet).
void WeaselServerApp::StartVoiceHelper() {
  const fs::path exe = install_dir() / L"BambooVoice.exe";
  std::error_code ec;
  if (!fs::exists(exe, ec)) {
    LOG(INFO) << "BambooVoice.exe is not installed; voice input disabled";
    return;
  }
  m_voice_started = execute(exe, L"/autostart");
  LOG(INFO) << "BambooVoice autostart: " << (m_voice_started ? "ok" : "failed");
}

void WeaselServerApp::StopVoiceHelper() {
  if (!m_voice_started)
    return;
  execute(install_dir() / L"BambooVoice.exe", L"/quit");
  m_voice_started = false;
}

void WeaselServerApp::ToggleVoice() {
  const fs::path exe = install_dir() / L"BambooVoice.exe";
  std::error_code ec;
  if (fs::exists(exe, ec) && execute(exe, L"/toggle"))
    return;
  // Helper missing: at least take the user to the page that explains how to
  // install the offline model.
  execute(install_dir() / L"BambooSettings.exe", L"/page 13");
}

void WeaselServerApp::SetupMenuHandlers() {
  std::filesystem::path dir = install_dir();
  m_server.AddMenuHandler(ID_WEASELTRAY_QUIT,
                          [this] { return m_server.Stop() == 0; });
  m_server.AddMenuHandler(ID_WEASELTRAY_DEPLOY,
                          std::bind(execute, dir / L"WeaselDeployer.exe",
                                    std::wstring(L"/deploy")));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_SETTINGS,
      std::bind(execute, dir / L"BambooSettings.exe", std::wstring()));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_DICT_MANAGEMENT,
      std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring(L"/dict")));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_SYNC,
      std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring(L"/sync")));
  m_server.AddMenuHandler(ID_WEASELTRAY_WIKI,
                          std::bind(open, L"https://github.com/renwei0416-maker/BambooIME#readme"));
  m_server.AddMenuHandler(ID_WEASELTRAY_HOMEPAGE,
                          std::bind(open, L"https://github.com/renwei0416-maker/BambooIME"));
  m_server.AddMenuHandler(ID_WEASELTRAY_FORUM,
                          std::bind(open, L"https://github.com/renwei0416-maker/BambooIME/issues"));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_CHECKUPDATE,
      std::bind(execute, dir / L"BambooSettings.exe",
                std::wstring(L"/check-update")));
  m_server.AddMenuHandler(ID_WEASELTRAY_INSTALLDIR, std::bind(explore, dir));
  m_server.AddMenuHandler(ID_WEASELTRAY_USERCONFIG,
                          std::bind(explore, WeaselUserDataPath()));
  m_server.AddMenuHandler(ID_WEASELTRAY_LOGDIR,
                          std::bind(explore, WeaselLogPath()));
  // Input mode toggle from the tray. Same option the language bar and the
  // Shift/Control shortcuts drive: SetOption(0, ...) updates the active
  // session (and all sessions when global ascii mode is on), then pushes a
  // fresh UI status so both the tray tooltip/icon and the language bar follow.
  m_server.AddMenuHandler(ID_WEASELTRAY_TOGGLE_INPUT_MODE, [this] {
    const bool ascii = m_ui.status().ascii_mode;
    m_handler->SetOption(0, "ascii_mode", !ascii);
    return true;
  });
  // BambooSettings accepts `/page N` (0..8, see Program.cs / Pages.cs):
  // 1 scheme management, 3 theme, 4 appearance & candidates,
  // 7 updates & about, 8 scheme tools.
  m_server.AddMenuHandler(
      ID_WEASELTRAY_SETTINGS_PAGE_SCHEMES,
      std::bind(execute, dir / L"BambooSettings.exe", std::wstring(L"/page 1")));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_SETTINGS_PAGE_TOOLS,
      std::bind(execute, dir / L"BambooSettings.exe", std::wstring(L"/page 8")));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_SETTINGS_PAGE_THEME,
      std::bind(execute, dir / L"BambooSettings.exe", std::wstring(L"/page 3")));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_SETTINGS_PAGE_CANDIDATE,
      std::bind(execute, dir / L"BambooSettings.exe", std::wstring(L"/page 4")));
  m_server.AddMenuHandler(
      ID_WEASELTRAY_ABOUT,
      std::bind(execute, dir / L"BambooSettings.exe", std::wstring(L"/page 7")));
  m_server.AddMenuHandler(ID_WEASELTRAY_VOICE, [this] {
    ToggleVoice();
    return true;
  });
  m_server.AddMenuHandler(ID_WEASELTRAY_SCREENSHOT, [this] {
    ShowScreenshot();
    return true;
  });
}
