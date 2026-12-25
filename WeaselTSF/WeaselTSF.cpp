#include "stdafx.h"

#include <WeaselIPCData.h>
#include <shellapi.h>
#include "WeaselTSF.h"
#include "CandidateList.h"
#include "LanguageBar.h"
#include "Compartment.h"
#include "ResponseParser.h"

static void error_message(const WCHAR* msg) {
  static DWORD next_tick = 0;
  DWORD now = GetTickCount();
  if (now > next_tick) {
    next_tick = now + 10000;  // (ms)
    MessageBox(NULL, msg, get_weasel_ime_name().c_str(), MB_ICONERROR | MB_OK);
  }
}

namespace {
constexpr UINT_PTR kServerConnectTimerId = 0xB8A1;
constexpr UINT kServerConnectIntervalMs = 200;
constexpr ULONGLONG kServerLaunchCooldownMs = 5000;
constexpr wchar_t kServerConnectWindowClass[] =
    L"BambooIME.ServerConnectionMonitor";

HINSTANCE GetBambooTsfModule() {
  HMODULE module = nullptr;
  ::GetModuleHandleExW(
      GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
          GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
      reinterpret_cast<LPCWSTR>(&GetBambooTsfModule), &module);
  return module;
}
}  // namespace

WeaselTSF::WeaselTSF() {
  _cRef = 1;

  _dwThreadMgrEventSinkCookie = TF_INVALID_COOKIE;

  _dwTextEditSinkCookie = TF_INVALID_COOKIE;
  _dwTextLayoutSinkCookie = TF_INVALID_COOKIE;
  _dwThreadFocusSinkCookie = TF_INVALID_COOKIE;
  _fTestKeyDownPending = FALSE;
  _fTestKeyUpPending = FALSE;

  _fCUASWorkaroundTested = _fCUASWorkaroundEnabled = FALSE;

  _cand = new CCandidateList(this);

  DllAddRef();
}

WeaselTSF::~WeaselTSF() {
  _StopServerConnectMonitor();
  DllRelease();
}

STDMETHODIMP WeaselTSF::QueryInterface(REFIID riid, void** ppvObject) {
  if (ppvObject == NULL)
    return E_INVALIDARG;

  *ppvObject = NULL;

  if (IsEqualIID(riid, IID_IUnknown) ||
      IsEqualIID(riid, IID_ITfTextInputProcessor))
    *ppvObject = (ITfTextInputProcessor*)this;
  else if (IsEqualIID(riid, IID_ITfTextInputProcessorEx))
    *ppvObject = (ITfTextInputProcessorEx*)this;
  else if (IsEqualIID(riid, IID_ITfThreadMgrEventSink))
    *ppvObject = (ITfThreadMgrEventSink*)this;
  else if (IsEqualIID(riid, IID_ITfTextEditSink))
    *ppvObject = (ITfTextEditSink*)this;
  else if (IsEqualIID(riid, IID_ITfTextLayoutSink))
    *ppvObject = (ITfTextLayoutSink*)this;
  else if (IsEqualIID(riid, IID_ITfKeyEventSink))
    *ppvObject = (ITfKeyEventSink*)this;
  else if (IsEqualIID(riid, IID_ITfCompositionSink))
    *ppvObject = (ITfCompositionSink*)this;
  else if (IsEqualIID(riid, IID_ITfEditSession))
    *ppvObject = (ITfEditSession*)this;
  else if (IsEqualIID(riid, IID_ITfThreadFocusSink))
    *ppvObject = (ITfThreadFocusSink*)this;
  else if (IsEqualIID(riid, IID_ITfDisplayAttributeProvider))
    *ppvObject = (ITfDisplayAttributeProvider*)this;

  if (*ppvObject) {
    AddRef();
    return S_OK;
  }
  return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) WeaselTSF::AddRef() {
  return ++_cRef;
}

STDMETHODIMP_(ULONG) WeaselTSF::Release() {
  LONG cr = --_cRef;

  assert(_cRef >= 0);

  if (_cRef == 0)
    delete this;

  return cr;
}

STDMETHODIMP WeaselTSF::Activate(ITfThreadMgr* pThreadMgr,
                                 TfClientId tfClientId) {
  return ActivateEx(pThreadMgr, tfClientId, 0U);
}

STDMETHODIMP WeaselTSF::Deactivate() {
  _StopBambooKeysTimer();
  _StopServerConnectMonitor();
  if (m_client.ServerAlive())
    m_client.EndSession();
  m_client.AbortConnection();
  _serverSessionReady = false;
  _serverForeground = false;

  _InitTextEditSink(com_ptr<ITfDocumentMgr>());

  _UninitThreadMgrEventSink();

  _UninitKeyEventSink();
  _UninitPreservedKey();

  _UninitLanguageBar();

  _UninitCompartment();

  _UninitThreadMgrEventSink();

  _pThreadMgr = NULL;

  _tfClientId = TF_CLIENTID_NULL;

  _cand->DestroyAll();

  return S_OK;
}

STDMETHODIMP WeaselTSF::ActivateEx(ITfThreadMgr* pThreadMgr,
                                   TfClientId tfClientId,
                                   DWORD dwFlags) {
  LoadWeaselLogLevelFromRegistry();
  com_ptr<ITfDocumentMgr> pDocMgrFocus;
  _activateFlags = dwFlags;

  _pThreadMgr = pThreadMgr;
  _tfClientId = tfClientId;

  if (!_InitThreadMgrEventSink())
    goto ExitError;

  if ((_pThreadMgr->GetFocus(&pDocMgrFocus) == S_OK) &&
      (pDocMgrFocus != NULL)) {
    _InitTextEditSink(pDocMgrFocus);
  }

  if (!_InitKeyEventSink())
    goto ExitError;

  // if (!_InitDisplayAttributeGuidAtom())
  //	goto ExitError;
  //	some app might init failed because it not provide DisplayAttributeInfo,
  // like some opengl stuff
  _InitDisplayAttributeGuidAtom();

  if (!_InitPreservedKey())
    goto ExitError;

  if (!_InitLanguageBar())
    goto ExitError;

  if (!_IsKeyboardOpen())
    _SetKeyboardOpen(TRUE);

  if (!_InitCompartment())
    goto ExitError;
  if (!_InitThreadFocusSink())
    goto ExitError;

  _EnsureServerConnected();

  return S_OK;

ExitError:
  Deactivate();
  return E_FAIL;
}

STDMETHODIMP WeaselTSF::OnSetThreadFocus() {
  std::wstring _ToggleImeOnOpenClose{};
  RegGetStringValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                    L"ToggleImeOnOpenClose", _ToggleImeOnOpenClose);
  _isToOpenClose = (_ToggleImeOnOpenClose == L"yes");
  _serverForeground = true;
  if (!_EnsureServerConnected())
    return S_OK;
  m_client.FocusIn();
  m_client.ProcessKeyEvent(0);
  weasel::ResponseParser parser(NULL, NULL, &_status, NULL, &_cand->style());
  bool ok = m_client.GetResponseData(std::ref(parser));
  if (ok)
    _UpdateLanguageBar(_status);
  return S_OK;
}
STDMETHODIMP WeaselTSF::OnKillThreadFocus() {
  _serverForeground = false;
  if (m_client.ServerAlive())
    m_client.FocusOut();
  _AbortComposition();
  return S_OK;
}
BOOL WeaselTSF::_InitThreadFocusSink() {
  com_ptr<ITfSource> pSource;
  if (FAILED(_pThreadMgr->QueryInterface(&pSource)))
    return FALSE;
  if (FAILED(pSource->AdviseSink(IID_ITfThreadFocusSink,
                                 (ITfThreadFocusSink*)this,
                                 &_dwThreadFocusSinkCookie)))
    return FALSE;
  return TRUE;
}
void WeaselTSF::_UninitThreadFocusSink() {
  com_ptr<ITfSource> pSource;
  if (FAILED(_pThreadMgr->QueryInterface(&pSource)))
    return;
  if (FAILED(pSource->UnadviseSink(_dwThreadFocusSinkCookie)))
    return;
}

STDMETHODIMP WeaselTSF::OnActivated(REFCLSID clsid,
                                    REFGUID guidProfile,
                                    BOOL isActivated) {
  if (!IsEqualCLSID(clsid, c_clsidTextService)) {
    return S_OK;
  }

  if (isActivated) {
    _serverForeground = true;
    _ShowLanguageBar(TRUE);
    _UpdateLanguageBar(_status);
    if (_EnsureServerConnected())
      m_client.FocusIn();
  } else {
    _serverForeground = false;
    _DeleteCandidateList();
    _ShowLanguageBar(FALSE);
  }
  return S_OK;
}

void WeaselTSF::_InitServerConnectMonitor() {
  if (_serverConnectWnd)
    return;
  HINSTANCE instance = GetBambooTsfModule();
  if (!instance)
    return;

  WNDCLASSEXW wc{};
  wc.cbSize = sizeof(wc);
  wc.lpfnWndProc = &WeaselTSF::_ServerConnectWndProc;
  wc.hInstance = instance;
  wc.lpszClassName = kServerConnectWindowClass;
  if (!::RegisterClassExW(&wc) &&
      ::GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
    return;

  _serverConnectWnd =
      ::CreateWindowExW(0, kServerConnectWindowClass, L"", 0, 0, 0, 0, 0,
                        HWND_MESSAGE, nullptr, instance, this);
}

void WeaselTSF::_StartServerConnectTimer() {
  _InitServerConnectMonitor();
  if (!_serverConnectWnd || _serverConnectTimerActive)
    return;
  _serverConnectTimerActive =
      ::SetTimer(_serverConnectWnd, kServerConnectTimerId,
                 kServerConnectIntervalMs, nullptr) != 0;
}

void WeaselTSF::_StopServerConnectMonitor() {
  if (_serverConnectWnd) {
    HWND hwnd = _serverConnectWnd;
    _serverConnectWnd = nullptr;
    if (_serverConnectTimerActive)
      ::KillTimer(hwnd, kServerConnectTimerId);
    _serverConnectTimerActive = false;
    ::SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
    ::DestroyWindow(hwnd);
  }
  _ReleaseServerLaunchGuard();
}

void WeaselTSF::_ReleaseServerLaunchGuard() {
  if (_serverLaunchGuard) {
    ::CloseHandle(_serverLaunchGuard);
    _serverLaunchGuard = nullptr;
  }
  _serverLaunchTick = 0;
}

LRESULT CALLBACK WeaselTSF::_ServerConnectWndProc(HWND hwnd,
                                                  UINT uMsg,
                                                  WPARAM wParam,
                                                  LPARAM lParam) {
  if (uMsg == WM_NCCREATE) {
    auto* create = reinterpret_cast<CREATESTRUCTW*>(lParam);
    ::SetWindowLongPtrW(
        hwnd, GWLP_USERDATA,
        reinterpret_cast<LONG_PTR>(create ? create->lpCreateParams : nullptr));
    return TRUE;
  }

  auto* self =
      reinterpret_cast<WeaselTSF*>(::GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  if (self && uMsg == WM_TIMER && wParam == kServerConnectTimerId) {
    self->_OnServerConnectTick();
    return 0;
  }
  return ::DefWindowProcW(hwnd, uMsg, wParam, lParam);
}

void WeaselTSF::_OnServerConnectTick() {
  if (!_pThreadMgr)
    return;

  if (_serverSessionReady) {
    if (m_client.Echo())
      return;
    _serverSessionReady = false;
  }

  if (!m_client.ServerAlive()) {
    m_client.AbortConnection();
    bool pipe_busy = false;
    if (!m_client.ConnectWithTimeout(0, &pipe_busy)) {
      // A live server with all pipe instances occupied is already running:
      // keep the short retry timer instead of launching another server (which
      // would restart the running instance).
      if (pipe_busy)
        return;
      const ULONGLONG now = ::GetTickCount64();
      if (_serverLaunchGuard &&
          now - _serverLaunchTick >= kServerLaunchCooldownMs) {
        _ReleaseServerLaunchGuard();
      }
      if (!_serverLaunchGuard) {
        const std::wstring launchName =
            L"Local\\BambooIME-TsfLaunch-" + getUsername();
        HANDLE guard = ::CreateMutexW(nullptr, FALSE, launchName.c_str());
        if (guard) {
          if (::GetLastError() == ERROR_ALREADY_EXISTS) {
            ::CloseHandle(guard);
          } else {
            _serverLaunchGuard = guard;
            _serverLaunchTick = now;
            const std::wstring dir = _GetRootDir();
            if (!dir.empty()) {
              const std::wstring server = dir + L"\\WeaselServer.exe";
              ::ShellExecuteW(nullptr, L"open", server.c_str(), nullptr,
                              dir.c_str(), SW_HIDE);
            }
          }
        }
      }
      return;
    }
  }

  if (!m_client.IsReady())
    return;
  if (!m_client.StartSession())
    return;

  _serverSessionReady = true;
  if (_serverConnectTimerActive && _serverConnectWnd) {
    ::KillTimer(_serverConnectWnd, kServerConnectTimerId);
    _serverConnectTimerActive = false;
  }
  _ReleaseServerLaunchGuard();

  weasel::ResponseParser parser(NULL, NULL, &_status, NULL, &_cand->style());
  if (m_client.GetResponseData(std::ref(parser)))
    _UpdateLanguageBar(_status);
  if (_serverForeground) {
    m_client.FocusIn();
    if (!m_client.ServerAlive()) {
      _serverSessionReady = false;
      _StartServerConnectTimer();
    }
  }
}

bool WeaselTSF::_EnsureServerConnected() {
  if (_serverSessionReady && m_client.Echo())
    return true;
  _serverSessionReady = false;
  _StartServerConnectTimer();
  _OnServerConnectTick();
  return _serverSessionReady;
}
