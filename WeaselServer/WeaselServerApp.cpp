#include "stdafx.h"
#include "WeaselServerApp.h"
#include <filesystem>

WeaselServerApp::WeaselServerApp()
    : m_handler(std::make_unique<RimeWithWeaselHandler>(&m_ui)),
      tray_icon(m_ui),
      status_bar(m_ui) {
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
  m_handler->OnUpdateUI([this]() {
    tray_icon.RequestRefresh();
    status_bar.RequestRefresh();
  });
  m_handler->OnActivationChanged(
      [this](bool active) { status_bar.OnActivationChanged(active); });

  LOG(INFO) << "initializing Rime handler";
  m_handler->Initialize();
  LOG(INFO) << "Rime handler initialized";

  LOG(INFO) << "creating tray icon";
  if (!tray_icon.Create(m_server.GetHWnd()))
    LOG(ERROR) << "failed to create tray icon";
  else
    LOG(INFO) << "tray icon created";
  m_server.SetTrayRefreshCallback([this]() { tray_icon.ApplyRefresh(); });
  tray_icon.RequestRefresh();
  StartVoiceHelper();

  LOG(INFO) << "entering IPC message loop";
  int ret = m_server.Run();
  LOG(INFO) << "IPC message loop returned: " << ret;

  StopVoiceHelper();
  m_notice.Destroy();
  tray_icon.DisableRefresh();
  status_bar.Destroy();
  m_handler->Finalize();
  m_ui.Destroy();
  tray_icon.RemoveIcon();
  return ret;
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
}
