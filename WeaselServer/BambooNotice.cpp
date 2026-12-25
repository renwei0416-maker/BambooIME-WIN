#include "stdafx.h"
#include "BambooNotice.h"
#include <commctrl.h>
#include <windowsx.h>

static const wchar_t kBambooNoticeClass[] = L"BambooIMENoticeWindow";

BambooNotice::BambooNotice() {}

BambooNotice::~BambooNotice() {
  Destroy();
}

bool BambooNotice::Create(HWND owner) {
  if (_hwnd)
    return true;
  _hinst = GetModuleHandleW(NULL);
  if (!_classRegistered) {
    WNDCLASSEXW wc;
    ZeroMemory(&wc, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = &BambooNotice::_WndProc;
    wc.hInstance = _hinst;
    wc.lpszClassName = kBambooNoticeClass;
    if (!RegisterClassExW(&wc)) {
      // 可能同进程已注册过（同类的另一个实例）。
      if (GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
        return false;
    }
    _classRegistered = true;
  }
  _hwnd = CreateWindowExW(0, kBambooNoticeClass, L"", WS_POPUP, 0, 0, 0, 0,
                          owner, NULL, _hinst, this);
  if (!_hwnd)
    return false;
  _tooltip = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, TOOLTIPS_CLASSW,
                             NULL, WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX,
                             CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT,
                             CW_USEDEFAULT, _hwnd, NULL, _hinst, NULL);
  if (!_tooltip) {
    DestroyWindow(_hwnd);
    _hwnd = NULL;
    return false;
  }
  SendMessageW(_tooltip, TTM_SETMAXTIPWIDTH, 0, 420);
  TOOLINFOW ti;
  ZeroMemory(&ti, sizeof(ti));
  ti.cbSize = sizeof(ti);
  ti.uFlags = TTF_TRACK | TTF_IDISHWND;
  ti.hwnd = _hwnd;
  ti.uId = reinterpret_cast<UINT_PTR>(_hwnd);
  ti.lpszText = const_cast<LPWSTR>(L"");
  if (!SendMessageW(_tooltip, TTM_ADDTOOLW, 0, reinterpret_cast<LPARAM>(&ti))) {
    DestroyWindow(_tooltip);
    _tooltip = NULL;
    DestroyWindow(_hwnd);
    _hwnd = NULL;
    return false;
  }
  return true;
}

void BambooNotice::Destroy() {
  if (_tooltip) {
    DestroyWindow(_tooltip);
    _tooltip = NULL;
  }
  if (_hwnd) {
    DestroyWindow(_hwnd);
    _hwnd = NULL;
  }
}

void BambooNotice::Show(const std::wstring& text) {
  if (!_hwnd || text.empty())
    return;
  std::wstring* copy = new std::wstring(text);
  if (!PostMessageW(_hwnd, WM_BAMBOO_NOTICE_SHOW, 0,
                    reinterpret_cast<LPARAM>(copy))) {
    delete copy;
  }
}

void BambooNotice::Hide() {
  if (!_hwnd)
    return;
  PostMessageW(_hwnd, WM_BAMBOO_NOTICE_HIDE, 0, 0);
}

LRESULT CALLBACK BambooNotice::_WndProc(HWND hwnd,
                                        UINT msg,
                                        WPARAM wParam,
                                        LPARAM lParam) {
  BambooNotice* self = NULL;
  if (msg == WM_NCCREATE) {
    CREATESTRUCTW* cs = reinterpret_cast<CREATESTRUCTW*>(lParam);
    self = static_cast<BambooNotice*>(cs->lpCreateParams);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
    self->_hwnd = hwnd;
  } else {
    self = reinterpret_cast<BambooNotice*>(
        GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  }
  if (self)
    return self->_OnMessage(hwnd, msg, wParam, lParam);
  return DefWindowProcW(hwnd, msg, wParam, lParam);
}

LRESULT BambooNotice::_OnMessage(HWND hwnd,
                                 UINT msg,
                                 WPARAM wParam,
                                 LPARAM lParam) {
  switch (msg) {
    case WM_BAMBOO_NOTICE_SHOW: {
      std::wstring* text = reinterpret_cast<std::wstring*>(lParam);
      if (text) {
        _ShowNow(*text);
        delete text;
      }
      return 0;
    }
    case WM_BAMBOO_NOTICE_HIDE:
      KillTimer(hwnd, kHideTimerId);
      _HideNow();
      return 0;
    case WM_TIMER:
      if (wParam == kHideTimerId) {
        KillTimer(hwnd, kHideTimerId);
        _HideNow();
      }
      return 0;
    case WM_DESTROY:
      KillTimer(hwnd, kHideTimerId);
      if (_tooltip) {
        DestroyWindow(_tooltip);
        _tooltip = NULL;
      }
      _hwnd = NULL;
      return 0;
    default:
      break;
  }
  return DefWindowProcW(hwnd, msg, wParam, lParam);
}

void BambooNotice::_ShowNow(const std::wstring& text) {
  if (!_tooltip)
    return;
  _text = text;

  TOOLINFOW ti;
  ZeroMemory(&ti, sizeof(ti));
  ti.cbSize = sizeof(ti);
  ti.uFlags = TTF_TRACK | TTF_IDISHWND;
  ti.hwnd = _hwnd;
  ti.uId = reinterpret_cast<UINT_PTR>(_hwnd);
  ti.lpszText = &_text[0];
  SendMessageW(_tooltip, TTM_UPDATETIPTEXTW, 0, reinterpret_cast<LPARAM>(&ti));

  // 位置：鼠标附近；limit 在显示器工作区内。
  POINT pt;
  GetCursorPos(&pt);
  MONITORINFO mi;
  mi.cbSize = sizeof(mi);
  if (GetMonitorInfoW(MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST), &mi)) {
    const RECT& rc = mi.rcWork;
    if (pt.x + 30 > rc.right)
      pt.x = rc.right - 30;
    if (pt.y + 60 > rc.bottom)
      pt.y = rc.bottom - 60;
    if (pt.x < rc.left)
      pt.x = rc.left;
    if (pt.y < rc.top)
      pt.y = rc.top;
  }
  SendMessageW(_tooltip, TTM_TRACKPOSITION, 0,
               MAKELPARAM(pt.x + 14, pt.y + 22));
  SendMessageW(_tooltip, TTM_TRACKACTIVATE, TRUE,
               reinterpret_cast<LPARAM>(&ti));
  SetTimer(_hwnd, kHideTimerId, kShowMilliseconds, NULL);
}

void BambooNotice::_HideNow() {
  if (!_tooltip)
    return;
  TOOLINFOW ti;
  ZeroMemory(&ti, sizeof(ti));
  ti.cbSize = sizeof(ti);
  ti.hwnd = _hwnd;
  ti.uId = reinterpret_cast<UINT_PTR>(_hwnd);
  SendMessageW(_tooltip, TTM_TRACKACTIVATE, FALSE,
               reinterpret_cast<LPARAM>(&ti));
  _text.clear();
}
