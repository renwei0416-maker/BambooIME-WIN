#include "stdafx.h"
#include <resource.h>
#include <thread>
#include <shellapi.h>
#include "WeaselTSF.h"
#include "LanguageBar.h"
#include "CandidateList.h"
#include <WeaselUtility.h>
#include "BambooMenu.h"

static const DWORD LANGBARITEMSINK_COOKIE = 0x42424242;

static void HMENU2ITfMenu(HMENU hMenu, ITfMenu* pTfMenu) {
  /* NOTE: Only limited functions are supported */
  int N = GetMenuItemCount(hMenu);
  for (int i = 0; i < N; i++) {
    MENUITEMINFO mii;
    mii.cbSize = sizeof(MENUITEMINFO);
    mii.fMask = MIIM_FTYPE | MIIM_ID | MIIM_STRING;
    mii.dwTypeData = NULL;
    if (GetMenuItemInfo(hMenu, i, TRUE, &mii)) {
      UINT id = mii.wID;
      if (mii.fType == MFT_SEPARATOR)
        pTfMenu->AddMenuItem(id, TF_LBMENUF_SEPARATOR, NULL, NULL, NULL, 0,
                             NULL);
      else if (mii.fType == MFT_STRING) {
        mii.dwTypeData = (LPWSTR)malloc(sizeof(WCHAR) * (mii.cch + 1));
        mii.cch++;
        if (GetMenuItemInfo(hMenu, i, TRUE, &mii))
          pTfMenu->AddMenuItem(id, 0, NULL, NULL, mii.dwTypeData, mii.cch,
                               NULL);
        free(mii.dwTypeData);
      }
    }
  }
}

static LPCWSTR GetWeaselRegName() {
  LPCWSTR WEASEL_REG_NAME_;
  if (is_wow64())
    WEASEL_REG_NAME_ = L"Software\\WOW6432Node\\BambooIME";
  else
    WEASEL_REG_NAME_ = L"Software\\BambooIME";

  return WEASEL_REG_NAME_;
}

static bool open(const std::wstring& path) {
  return (uintptr_t)ShellExecuteW(NULL, L"open", path.c_str(), NULL, NULL,
                                  SW_SHOWNORMAL) > 32;
}

static int GetLangBarMenuLang(LANGID langid) {
  if (langid == TEXTSERVICE_LANGID_HANS) return bamboo_menu::LangHans;
  if (langid == TEXTSERVICE_LANGID_HANT) return bamboo_menu::LangHant;
  return bamboo_menu::LangEn;
}

static bamboo_menu::MenuState MakeLangBarMenuState(
    const weasel::Status& status, bool ascii_mode, int lang) {
  bamboo_menu::MenuState state;
  state.lang = lang;
  state.ascii_mode = ascii_mode;
  state.disabled = status.disabled;
  state.schema_name = status.schema_name;
  state.schema_id = status.schema_id;
  return state;
}

// Text-only popup built from the shared command table. Used for the ITfMenu
// interface (no icons or owner-draw data) and as a fallback if the
// owner-drawn popup cannot be created.
static HMENU CreatePlainMenu(const bamboo_menu::MenuState& state) {
  HMENU menu = CreatePopupMenu();
  if (!menu) return NULL;
  const std::vector<bamboo_menu::Row> rows = bamboo_menu::BuildRows(state);
  for (const bamboo_menu::Row& row : rows) {
    if (row.kind == bamboo_menu::RowKind::Separator) {
      AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
      continue;
    }
    const bool selectable =
        row.kind == bamboo_menu::RowKind::Command && row.enabled;
    const UINT flags =
        selectable ? MF_STRING : (MF_STRING | MF_DISABLED | MF_GRAYED);
    AppendMenuW(menu, flags, selectable ? row.id : 0, row.text.c_str());
  }
  return menu;
}

// Opens the settings center on one of its pages. Keep in sync with
// BambooSettings/Program.cs: `/page N` (see Pages.cs for the page numbers).
static void OpenSettingsPage(const std::wstring& dir, int page, int lang) {
  const std::wstring exe = dir + L"\\BambooSettings.exe";
  if (dir.empty() ||
      GetFileAttributesW(exe.c_str()) == INVALID_FILE_ATTRIBUTES) {
    const std::wstring msg =
        std::wstring(bamboo_menu::Tr(lang, L"未找到设置中心：",
                                     L"找不到設定中心：",
                                     L"Settings Center not found: ")) +
        exe;
    MessageBoxW(NULL, msg.c_str(), L"BambooIME", MB_ICONERROR | MB_OK);
    return;
  }
  const std::wstring args = L"/page " + std::to_wstring(page);
  ShellExecuteW(NULL, L"open", exe.c_str(), args.c_str(), dir.c_str(),
                SW_SHOWNORMAL);
}

CLangBarItemButton::CLangBarItemButton(com_ptr<WeaselTSF> pTextService,
                                       REFGUID guid,
                                       weasel::UIStyle& style)
    : _status(0),
      _style(style),
      _current_schema_zhung_icon(),
      _current_schema_ascii_icon() {
  DllAddRef();

  _pLangBarItemSink = NULL;
  _cRef = 1;
  _pTextService = pTextService;
  _guid = guid;
  ascii_mode = false;
}

CLangBarItemButton::~CLangBarItemButton() {
  DllRelease();
}

STDMETHODIMP CLangBarItemButton::QueryInterface(REFIID riid, void** ppvObject) {
  if (ppvObject == NULL)
    return E_INVALIDARG;

  *ppvObject = NULL;
  if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfLangBarItem) ||
      IsEqualIID(riid, IID_ITfLangBarItemButton))
    *ppvObject = (ITfLangBarItemButton*)this;
  else if (IsEqualIID(riid, IID_ITfSource))
    *ppvObject = (ITfSource*)this;

  if (*ppvObject) {
    AddRef();
    return S_OK;
  }
  return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) CLangBarItemButton::AddRef() {
  return ++_cRef;
}

STDMETHODIMP_(ULONG) CLangBarItemButton::Release() {
  LONG cr = --_cRef;
  assert(_cRef >= 0);
  if (_cRef == 0)
    delete this;
  return cr;
}

STDMETHODIMP CLangBarItemButton::GetInfo(TF_LANGBARITEMINFO* pInfo) {
  pInfo->clsidService = c_clsidTextService;
  pInfo->guidItem = _guid;
  pInfo->dwStyle = TF_LBI_STYLE_BTN_BUTTON | TF_LBI_STYLE_BTN_MENU |
                   TF_LBI_STYLE_SHOWNINTRAY;
  pInfo->ulSort = 1;
  lstrcpyW(pInfo->szDescription, L"BambooIME 苍竹输入法");
  return S_OK;
}

STDMETHODIMP CLangBarItemButton::GetStatus(DWORD* pdwStatus) {
  *pdwStatus = _status;
  return S_OK;
}

STDMETHODIMP CLangBarItemButton::Show(BOOL fShow) {
  SetLangbarStatus(TF_LBI_STATUS_HIDDEN, fShow ? FALSE : TRUE);
  return S_OK;
}

static LANGID GetActiveProfileLangId() {
  CComPtr<ITfInputProcessorProfileMgr> pInputProcessorProfileMgr;
  HRESULT hr = pInputProcessorProfileMgr.CoCreateInstance(
      CLSID_TF_InputProcessorProfiles, NULL, CLSCTX_ALL);
  if (FAILED(hr))
    return MAKELANGID(LANG_CHINESE, SUBLANG_CHINESE_SIMPLIFIED);

  TF_INPUTPROCESSORPROFILE profile;
  hr = pInputProcessorProfileMgr->GetActiveProfile(GUID_TFCAT_TIP_KEYBOARD,
                                                   &profile);
  if (FAILED(hr))
    return MAKELANGID(LANG_CHINESE, SUBLANG_CHINESE_SIMPLIFIED);
  return profile.langid;
}

STDMETHODIMP CLangBarItemButton::GetTooltipString(BSTR* pbstrToolTip) {
  LANGID langid = get_language_id();
  if (langid == TEXTSERVICE_LANGID_HANS) {
    *pbstrToolTip = SysAllocString(L"左键切换模式，右键打开菜单");
  } else if (langid == TEXTSERVICE_LANGID_HANT) {
    *pbstrToolTip = SysAllocString(L"左鍵切換模式，右鍵打開菜單");
  } else {
    *pbstrToolTip = SysAllocString(
        L"Left-click to switch modes\n\nRight-click for more options");
  }

  return (*pbstrToolTip == NULL) ? E_OUTOFMEMORY : S_OK;
}

void CLangBarItemButton::ToggleInputMode() {
  _pTextService->_HandleLangBarMenuSelect(
      ascii_mode ? ID_WEASELTRAY_DISABLE_ASCII : ID_WEASELTRAY_ENABLE_ASCII);
  ascii_mode = !ascii_mode;
  if (_pLangBarItemSink) {
    _pLangBarItemSink->OnUpdate(TF_LBI_STATUS | TF_LBI_ICON);
  }
}

STDMETHODIMP CLangBarItemButton::OnClick(TfLBIClick click,
                                         POINT pt,
                                         const RECT* prcArea) {
  if (click == TF_LBI_CLK_LEFT) {
    ToggleInputMode();
  } else if (click == TF_LBI_CLK_RIGHT) {
    /* Open menu */
    HWND hwnd = _pTextService->_GetFocusedContextWindow();
    if (hwnd != NULL) {
      const int lang = GetLangBarMenuLang(get_language_id());
      const bamboo_menu::MenuState state = MakeLangBarMenuState(
          _pTextService->_GetStatus(), ascii_mode, lang);
      UINT wID = 0;
      bamboo_menu::MenuModel model;
      if (model.Create(state, bamboo_menu::DpiForWindowCompat(hwnd))) {
        // Owner-drawn popup (icons, grouping). Tracked on a private helper
        // window so the foreign host window's message handling is irrelevant.
        wID = bamboo_menu::TrackOwnedPopup(model.hmenu(), pt, g_hInst);
        model.Destroy();
      } else {
        HMENU menu = CreatePlainMenu(state);
        if (menu) {
          wID = TrackPopupMenuEx(
              menu, TPM_NONOTIFY | TPM_RETURNCMD | TPM_HORPOSANIMATION, pt.x,
              pt.y, hwnd, NULL);
          DestroyMenu(menu);
        }
      }
      if (wID != 0) _pTextService->_HandleLangBarMenuSelect(wID);
    }
  }
  return S_OK;
}

STDMETHODIMP CLangBarItemButton::InitMenu(ITfMenu* pMenu) {
  // ITfMenu cannot carry icons; keep the labels/commands in sync with the
  // shared table used by the icon popup.
  const int lang = GetLangBarMenuLang(get_language_id());
  const bamboo_menu::MenuState state = MakeLangBarMenuState(
      _pTextService->_GetStatus(), ascii_mode, lang);
  HMENU popupMenu = CreatePlainMenu(state);
  if (popupMenu) {
    HMENU2ITfMenu(popupMenu, pMenu);
    DestroyMenu(popupMenu);
  }
  return S_OK;
}

STDMETHODIMP CLangBarItemButton::OnMenuSelect(UINT wID) {
  // Status/header rows are display-only and carry no command.
  if (wID == 0 || wID >= bamboo_menu::kRowHeader) return S_OK;
  _pTextService->_HandleLangBarMenuSelect(wID);
  return S_OK;
}

STDMETHODIMP CLangBarItemButton::GetIcon(HICON* phIcon) {
  if (ascii_mode) {
    if (_style.current_ascii_icon.empty())
      *phIcon = (HICON)LoadImageW(g_hInst, MAKEINTRESOURCEW(IDI_EN), IMAGE_ICON,
                                  GetSystemMetrics(SM_CXSMICON),
                                  GetSystemMetrics(SM_CYSMICON), LR_SHARED);
    else
      *phIcon =
          (HICON)LoadImageW(NULL, _style.current_ascii_icon.c_str(), IMAGE_ICON,
                            GetSystemMetrics(SM_CXSMICON),
                            GetSystemMetrics(SM_CYSMICON), LR_LOADFROMFILE);
  } else {
    if (_style.current_zhung_icon.empty())
      *phIcon = (HICON)LoadImageW(g_hInst, MAKEINTRESOURCEW(IDI_ZH), IMAGE_ICON,
                                  GetSystemMetrics(SM_CXSMICON),
                                  GetSystemMetrics(SM_CYSMICON), LR_SHARED);
    else
      *phIcon =
          (HICON)LoadImageW(NULL, _style.current_zhung_icon.c_str(), IMAGE_ICON,
                            GetSystemMetrics(SM_CXSMICON),
                            GetSystemMetrics(SM_CYSMICON), LR_LOADFROMFILE);
  }
  return (*phIcon == NULL) ? E_FAIL : S_OK;
}

STDMETHODIMP CLangBarItemButton::GetText(BSTR* pbstrText) {
  *pbstrText = SysAllocString(L"BambooIME 苍竹输入法");
  return (*pbstrText == NULL) ? E_OUTOFMEMORY : S_OK;
}

STDMETHODIMP CLangBarItemButton::AdviseSink(REFIID riid,
                                            IUnknown* punk,
                                            DWORD* pdwCookie) {
  if (!IsEqualIID(riid, IID_ITfLangBarItemSink))
    return CONNECT_E_CANNOTCONNECT;
  if (_pLangBarItemSink != NULL)
    return CONNECT_E_ADVISELIMIT;

  if (punk->QueryInterface(IID_ITfLangBarItemSink,
                           (LPVOID*)&_pLangBarItemSink) != S_OK) {
    _pLangBarItemSink = NULL;
    return E_NOINTERFACE;
  }
  *pdwCookie = LANGBARITEMSINK_COOKIE;
  return S_OK;
}

STDMETHODIMP CLangBarItemButton::UnadviseSink(DWORD dwCookie) {
  if (dwCookie != LANGBARITEMSINK_COOKIE || _pLangBarItemSink == NULL)
    return CONNECT_E_NOCONNECTION;
  _pLangBarItemSink = NULL;
  return S_OK;
}

void CLangBarItemButton::UpdateWeaselStatus(weasel::Status stat) {
  if (stat.ascii_mode != ascii_mode) {
    ascii_mode = stat.ascii_mode;
  }
  if (_current_schema_zhung_icon != _style.current_zhung_icon) {
    _current_schema_zhung_icon = _style.current_zhung_icon;
  }
  if (_current_schema_ascii_icon != _style.current_ascii_icon) {
    _current_schema_ascii_icon = _style.current_ascii_icon;
  }
  if (_pLangBarItemSink) {
    _pLangBarItemSink->OnUpdate(TF_LBI_STATUS | TF_LBI_ICON);
  }
}

void CLangBarItemButton::SetLangbarStatus(DWORD dwStatus, BOOL fSet) {
  BOOL isChange = FALSE;

  if (fSet) {
    if (!(_status & dwStatus)) {
      _status |= dwStatus;
      isChange = TRUE;
    }
  } else {
    if (_status & dwStatus) {
      _status &= ~dwStatus;
      isChange = TRUE;
    }
  }

  if (isChange && _pLangBarItemSink) {
    _pLangBarItemSink->OnUpdate(TF_LBI_STATUS | TF_LBI_ICON);
  }

  return;
}

std::wstring WeaselTSF::_GetRootDir() {
  std::wstring dir{};
  RegGetStringValue(HKEY_LOCAL_MACHINE, GetWeaselRegName(), L"WeaselRoot", dir);
  return dir;
}

void WeaselTSF::_HandleLangBarMenuSelect(UINT wID) {
  std::wstring dir{};
  switch (wID) {
    case ID_WEASELTRAY_SETTINGS:
      // Settings must be reachable even when the input service is stopped. Do
      // not wait for WeaselServer when the user opens it from the language bar.
      RegGetStringValue(HKEY_LOCAL_MACHINE, GetWeaselRegName(), L"WeaselRoot",
                        dir);
      OpenSettingsPage(dir, 0, GetLangBarMenuLang(get_language_id()));
      break;
    case ID_WEASELTRAY_TOGGLE_INPUT_MODE:
      if (_pLangBarButton) _pLangBarButton->ToggleInputMode();
      break;
    case ID_WEASELTRAY_VOICE: {
      // TSF has no server handle: ask the voice helper directly (single
      // instance; /toggle is forwarded through its named pipe). Fall back to
      // the voice page of the settings center when the helper is missing.
      RegGetStringValue(HKEY_LOCAL_MACHINE, GetWeaselRegName(), L"WeaselRoot",
                        dir);
      const std::wstring exe = dir + L"\\BambooVoice.exe";
      if (!dir.empty() && fs::exists(exe)) {
        ShellExecuteW(NULL, L"open", exe.c_str(), L"/toggle", dir.c_str(),
                      SW_HIDE);
        break;
      }
      OpenSettingsPage(dir, 13, GetLangBarMenuLang(get_language_id()));
      break;
    }
    case ID_WEASELTRAY_SETTINGS_PAGE_SCHEMES:
    case ID_WEASELTRAY_SETTINGS_PAGE_TOOLS:
    case ID_WEASELTRAY_SETTINGS_PAGE_THEME:
    case ID_WEASELTRAY_SETTINGS_PAGE_CANDIDATE:
    case ID_WEASELTRAY_ABOUT: {
      // Page numbers follow BambooSettings/Pages.cs (Program.cs accepts
      // `/page N`, 0..8): 1 scheme management, 3 theme, 4 appearance &
      // candidates, 7 updates & about, 8 scheme tools.
      int page = 1;
      if (wID == ID_WEASELTRAY_SETTINGS_PAGE_THEME)
        page = 3;
      else if (wID == ID_WEASELTRAY_SETTINGS_PAGE_CANDIDATE)
        page = 4;
      else if (wID == ID_WEASELTRAY_SETTINGS_PAGE_TOOLS ||
               wID == ID_WEASELTRAY_ABOUT) {
        page = 8;
      }
      if (wID == ID_WEASELTRAY_ABOUT) page = 7;
      RegGetStringValue(HKEY_LOCAL_MACHINE, GetWeaselRegName(), L"WeaselRoot",
                        dir);
      OpenSettingsPage(dir, page, GetLangBarMenuLang(get_language_id()));
      break;
    }
    case ID_WEASELTRAY_RERUN_SERVICE:
    case ID_WEASELTRAY_INSTALLDIR:
      if (RegGetStringValue(HKEY_LOCAL_MACHINE, GetWeaselRegName(),
                            L"WeaselRoot", dir) == ERROR_SUCCESS) {
        if (wID == ID_WEASELTRAY_RERUN_SERVICE) {
          std::thread th([dir]() {
            ShellExecuteW(NULL, L"open", (dir + L"\\start_service.bat").c_str(),
                          NULL, dir.c_str(), SW_HIDE);
          });
          th.detach();
        } else
          open(dir);
      }
      break;
    case ID_WEASELTRAY_USERCONFIG:
      {
        // Keep the TSF DLL free of a link dependency on RimeWithWeasel:
        // resolve the active BambooIME profile from our own registry key.
        std::wstring root, active;
        const WCHAR KEY[] = L"Software\\BambooIME";
        if (RegGetStringValue(HKEY_CURRENT_USER, KEY, L"BambooRoot", root) ==
                ERROR_SUCCESS &&
            !root.empty()) {
          if (RegGetStringValue(HKEY_CURRENT_USER, KEY,
                                L"BambooActiveProfile", active) !=
                  ERROR_SUCCESS ||
              active.empty() || active == L"." || active == L".." ||
              active.find_first_of(L"\\/:") != std::wstring::npos)
            active = L"wanxiang-base";
          dir = root + L"\\" + active;
        } else {
          WCHAR path[MAX_PATH] = {0};
          ExpandEnvironmentStringsW(L"%AppData%\\BambooIME\\wanxiang-base",
                                    path, _countof(path));
          dir = path;
        }
      }
      if (!dir.empty() && fs::exists(dir))
        open(dir);
      else
        MessageBoxW(NULL, (L"Not found: " + dir).c_str(), L"BambooIME",
                    MB_ICONERROR | MB_OK);
      break;
    case ID_WEASELTRAY_LOGDIR:
      open(WeaselLogPath().wstring());
      break;
    case ID_WEASELTRAY_WIKI:
      open(L"https://github.com/renwei0416-maker/BambooIME#readme");
      break;
    case ID_WEASELTRAY_FORUM:
      open(L"https://github.com/renwei0416-maker/BambooIME/issues");
      break;
    default:
      m_client.TrayCommand(wID);
      break;
  }
}

HWND WeaselTSF::_GetFocusedContextWindow() {
  HWND hwnd = NULL;
  ITfDocumentMgr* pDocMgr;
  if (_pThreadMgr->GetFocus(&pDocMgr) == S_OK && pDocMgr != NULL) {
    ITfContext* pContext;
    if (pDocMgr->GetTop(&pContext) == S_OK && pContext != NULL) {
      ITfContextView* pContextView;
      if (pContext->GetActiveView(&pContextView) == S_OK &&
          pContextView != NULL) {
        pContextView->GetWnd(&hwnd);
        pContextView->Release();
      }
      pContext->Release();
    }
    pDocMgr->Release();
  }

  if (hwnd == NULL) {
    HWND hwndForeground = GetForegroundWindow();
    if (GetWindowThreadProcessId(hwndForeground, NULL) == GetCurrentThreadId())
      hwnd = hwndForeground;
  }

  return hwnd;
}

BOOL WeaselTSF::_InitLanguageBar() {
  com_ptr<ITfLangBarItemMgr> pLangBarItemMgr;
  BOOL fRet = FALSE;

  if (_pThreadMgr->QueryInterface(&pLangBarItemMgr) != S_OK)
    return FALSE;

  if ((_pLangBarButton = new CLangBarItemButton(this, GUID_LBI_INPUTMODE,
                                                _cand->style())) == NULL)
    return FALSE;

  if (pLangBarItemMgr->AddItem(_pLangBarButton) != S_OK) {
    _pLangBarButton = NULL;
    return FALSE;
  }

  _pLangBarButton->Show(TRUE);
  fRet = TRUE;

  return fRet;
}

void WeaselTSF::_UninitLanguageBar() {
  com_ptr<ITfLangBarItemMgr> pLangBarItemMgr;

  if (_pLangBarButton == NULL)
    return;

  if (_pThreadMgr->QueryInterface(&pLangBarItemMgr) == S_OK) {
    pLangBarItemMgr->RemoveItem(_pLangBarButton);
  }

  _pLangBarButton = NULL;
}

void WeaselTSF::_UpdateLanguageBar(weasel::Status stat) {
  if (!_pLangBarButton)
    return;
  DWORD flags;
  _GetCompartmentDWORD(flags, GUID_COMPARTMENT_KEYBOARD_INPUTMODE_CONVERSION);
  if (stat.ascii_mode)
    flags &= (~TF_CONVERSIONMODE_NATIVE);
  else
    flags |= TF_CONVERSIONMODE_NATIVE;
  if (stat.full_shape)
    flags |= TF_CONVERSIONMODE_FULLSHAPE;
  else
    flags &= (~TF_CONVERSIONMODE_FULLSHAPE);
  _SetCompartmentDWORD(flags, GUID_COMPARTMENT_KEYBOARD_INPUTMODE_CONVERSION);

  _pLangBarButton->UpdateWeaselStatus(stat);
}

void WeaselTSF::_ShowLanguageBar(BOOL show) {
  if (!_pLangBarButton)
    return;
  _pLangBarButton->Show(show);
}

void WeaselTSF::_EnableLanguageBar(BOOL enable) {
  if (!_pLangBarButton)
    return;
  _pLangBarButton->SetLangbarStatus(TF_LBI_STATUS_DISABLED, !enable);
}
