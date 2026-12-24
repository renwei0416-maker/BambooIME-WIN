#include "stdafx.h"
#include "WeaselTrayIcon.h"
#include <atlstr.h>
#include <WeaselUtility.h>

// nasty
#include <resource.h>

static UINT mode_icon[] = {IDI_ZH, IDI_ZH, IDI_EN, IDI_RELOAD};
static const WCHAR* mode_label[] = {NULL, /*L"中文"*/ NULL, /*L"西文"*/ NULL,
                                    L"Under maintenance"};

WeaselTrayIcon::WeaselTrayIcon(weasel::UI& ui)
    : m_style(ui.style()),
      m_status(ui.status()),
      m_mode(INITIAL),
      m_schema_zhung_icon(),
      m_schema_ascii_icon(),
      m_disabled(false) {}

static int TrayMenuLang() {
  const LANGID langid = get_language_id();
  if (langid == MAKELANGID(LANG_CHINESE, SUBLANG_CHINESE_SIMPLIFIED))
    return bamboo_menu::LangHans;
  if (langid == MAKELANGID(LANG_CHINESE, SUBLANG_CHINESE_TRADITIONAL))
    return bamboo_menu::LangHant;
  return bamboo_menu::LangEn;
}

// The tray popup comes from IDR_MENU_POPUP (CSystemTray loads it and calls us
// right before TrackPopupMenu). Its static items are replaced by the rows of
// the shared Bamboo menu model, so the tray and the language bar context menu
// show the same groups, labels, drawn icons and command ids. The menu handle
// itself stays owned by CSystemTray.
void WeaselTrayIcon::CustomizeMenu(HMENU hMenu) {
  if (!hMenu) return;
  while (GetMenuItemCount(hMenu) > 0) {
    if (!DeleteMenu(hMenu, 0, MF_BYPOSITION)) break;
  }

  bamboo_menu::MenuState state;
  state.lang = TrayMenuLang();
  state.ascii_mode = m_status.ascii_mode;
  state.disabled = m_status.disabled;
  state.schema_name = m_status.schema_name;
  state.schema_id = m_status.schema_id;

  UINT dpi = 96;
  HWND hwnd = GetForegroundWindow();
  if (hwnd) dpi = bamboo_menu::DpiForWindowCompat(hwnd);

  if (!m_menu_model) m_menu_model.reset(new bamboo_menu::MenuModel());
  if (m_menu_model->Populate(hMenu, state, dpi)) return;

  // Fallback: plain Win32 items with the same ids. Owner-draw failures must
  // never take the commands away.
  m_menu_model.reset();
  for (const bamboo_menu::Row& row : bamboo_menu::BuildRows(state)) {
    if (row.kind == bamboo_menu::RowKind::Separator) {
      AppendMenuW(hMenu, MF_SEPARATOR, 0, NULL);
      continue;
    }
    const bool selectable =
        row.kind == bamboo_menu::RowKind::Command && row.enabled;
    const UINT flags =
        selectable ? MF_STRING : (MF_STRING | MF_DISABLED | MF_GRAYED);
    AppendMenuW(hMenu, flags, selectable ? row.id : 0, row.text.c_str());
  }
}

BOOL WeaselTrayIcon::Create(HWND hTargetWnd) {
  HMODULE hModule = GetModuleHandle(NULL);
  CIcon icon;
  icon.LoadIconW(IDI_ZH);
  BOOL bRet =
      CSystemTray::Create(hModule, NULL, WM_WEASEL_TRAY_NOTIFY,
                          get_weasel_ime_name().c_str(), icon, IDR_MENU_POPUP);
  if (hTargetWnd) {
    SetTargetWnd(hTargetWnd);
  }
  if (!m_style.display_tray_icon) {
    RemoveIcon();
  } else {
    AddIcon();
  }
  return bRet;
}

void WeaselTrayIcon::RequestRefresh() {
  std::lock_guard<std::mutex> lock(m_state_mutex);
  if (!m_refresh_enabled) {
    return;
  }
  m_pending_state = WeaselTrayIconState::From(m_style, m_status);
  if (m_refresh_pending) {
    return;
  }
  m_refresh_pending = true;
  if (!::PostMessage(GetTargetWnd(), WM_WEASEL_SERVICE_NOTIFY, 0, 0)) {
    m_refresh_pending = false;
  }
}

void WeaselTrayIcon::ApplyRefresh() {
  WeaselTrayIconState state;
  {
    std::lock_guard<std::mutex> lock(m_state_mutex);
    if (!m_refresh_pending || !m_refresh_enabled) {
      return;
    }
    state = m_pending_state;
    m_refresh_pending = false;
    m_refresh_in_progress = true;
  }
  Refresh(state);
  {
    std::lock_guard<std::mutex> lock(m_state_mutex);
    m_refresh_in_progress = false;
  }
  m_state_cv.notify_all();
}

void WeaselTrayIcon::DisableRefresh() {
  std::unique_lock<std::mutex> lock(m_state_mutex);
  m_refresh_enabled = false;
  m_refresh_pending = false;
  m_state_cv.wait(lock, [this] { return !m_refresh_in_progress; });
}

void WeaselTrayIcon::Refresh(const WeaselTrayIconState& state) {
  if (!state.display_tray_icon &&
      !state.disabled)  // display notification when deploying
  {
    if (m_mode != INITIAL) {
      RemoveIcon();
      m_mode = INITIAL;
    }
    m_disabled = false;
    return;
  }
  WeaselTrayMode mode = state.disabled     ? DISABLED
                        : state.ascii_mode ? ASCII
                                           : ZHUNG;
  /* change icon, when
          1,mode changed
          2,icon changed
          3,both m_schema_zhung_icon and state.current_zhung_icon empty(for
     initialize) 4,both m_schema_ascii_icon and state.current_ascii_icon
     empty(for initialize)
  */
  if (mode != m_mode || m_schema_zhung_icon != state.current_zhung_icon ||
      (m_schema_zhung_icon.empty() && state.current_zhung_icon.empty()) ||
      m_schema_ascii_icon != state.current_ascii_icon ||
      (m_schema_ascii_icon.empty() && state.current_ascii_icon.empty())) {
    ShowIcon();
    m_mode = mode;
    m_schema_zhung_icon = state.current_zhung_icon;
    m_schema_ascii_icon = state.current_ascii_icon;
    if (mode == ASCII) {
      if (m_schema_ascii_icon.empty())
        SetIcon(mode_icon[mode]);
      else
        SetIcon(m_schema_ascii_icon.c_str());
    } else if (mode == ZHUNG) {
      if (m_schema_zhung_icon.empty())
        SetIcon(mode_icon[mode]);
      else
        SetIcon(m_schema_zhung_icon.c_str());
    } else
      SetIcon(mode_icon[mode]);

    if (mode_label[mode] && m_disabled == false) {
      CString info;
      info.LoadStringW(IDS_STR_UNDER_MAINTENANCE);
      ShowBalloon(info, get_weasel_ime_name().c_str());
      m_disabled = true;
    }
    if (m_mode != DISABLED)
      m_disabled = false;
  } else if (!Visible()) {
    ShowIcon();
  }
}
