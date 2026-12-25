#include "stdafx.h"

#include "ClipboardSearchHost.h"

#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

namespace weasel {
namespace {

constexpr int kEditId = 1;

struct HostWindow {
  HWND hwnd = nullptr;
  HWND edit = nullptr;
  HWND panel = nullptr;
  COLORREF background = 0;
  COLORREF text = 0;
  COLORREF accent = 0;
  HBRUSH background_brush = nullptr;
  HPEN border_pen = nullptr;
  HFONT font = nullptr;
  WNDPROC edit_proc = nullptr;
  UINT event_message = 0;
  UINT command_message = 0;
  bool closing = false;
  int radius = 16;
  std::wstring last_text;
};

HostWindow* g_host = nullptr;

int Scale(int value, int dpi) {
  return MulDiv(value, dpi, 96);
}

std::wstring EditText(HWND edit) {
  const int length = GetWindowTextLengthW(edit);
  if (length <= 0)
    return std::wstring();
  std::wstring text(static_cast<size_t>(length) + 1, L'\0');
  const int copied = GetWindowTextW(edit, &text[0], length + 1);
  text.resize(copied > 0 ? static_cast<size_t>(copied) : 0);
  return text;
}

// Strips control characters and caps the length, mirroring the panel's own
// query sanitising so both sides agree on what the query is.
std::wstring SanitizeQuery(const std::wstring& raw) {
  std::wstring clean;
  clean.reserve(raw.size());
  for (wchar_t ch : raw) {
    if (clean.size() >= kClipboardSearchMaxChars)
      break;
    if (ch == L'\r' || ch == L'\n' || ch == L'\t')
      continue;
    if (ch < 0x20 || ch == 0x7F)
      continue;
    clean.push_back(ch);
  }
  return clean;
}

void PostEvent(HostWindow* host, UINT event) {
  if (!host || !host->panel)
    return;
  PostMessageW(host->panel, host->event_message, event,
               reinterpret_cast<LPARAM>(host->hwnd));
}

void SendText(HostWindow* host, const std::wstring& text) {
  if (!host || !host->panel)
    return;
  COPYDATASTRUCT cds = {};
  cds.dwData = kClipboardSearchCopyText;
  cds.cbData = static_cast<DWORD>((text.size() + 1) * sizeof(wchar_t));
  cds.lpData = const_cast<wchar_t*>(text.c_str());
  SendMessageW(host->panel, WM_COPYDATA, reinterpret_cast<WPARAM>(host->hwnd),
               reinterpret_cast<LPARAM>(&cds));
}

LRESULT CALLBACK HostEditProc(HWND hwnd,
                              UINT message,
                              WPARAM wparam,
                              LPARAM lparam) {
  HostWindow* host = g_host;
  if (!host || host->edit != hwnd) {
    WNDPROC proc = host && host->edit_proc ? host->edit_proc : DefWindowProcW;
    return CallWindowProcW(proc, hwnd, message, wparam, lparam);
  }
  switch (message) {
    case WM_KEYDOWN:
      if (wparam == VK_RETURN) {
        PostEvent(host, kClipboardSearchEventCommit);
        return 0;
      }
      if (wparam == VK_ESCAPE) {
        PostEvent(host, kClipboardSearchEventCancel);
        return 0;
      }
      if (wparam == VK_TAB)
        return 0;
      break;
    case WM_CHAR:
      if (wparam == L'\r' || wparam == L'\n' || wparam == L'\t' || wparam == 27)
        return 0;
      break;
    default:
      break;
  }
  return CallWindowProcW(host->edit_proc, hwnd, message, wparam, lparam);
}

LRESULT CALLBACK HostWndProc(HWND hwnd,
                             UINT message,
                             WPARAM wparam,
                             LPARAM lparam) {
  HostWindow* host = g_host;
  if (!host || host->hwnd != hwnd)
    return DefWindowProcW(hwnd, message, wparam, lparam);

  if (host->command_message != 0 && message == host->command_message) {
    if (wparam == kClipboardSearchHostFocus) {
      if (GetForegroundWindow() != hwnd)
        SetForegroundWindow(hwnd);
      if (host->edit)
        SetFocus(host->edit);
    } else if (wparam == kClipboardSearchHostQuit) {
      host->closing = true;
      HWND restore = reinterpret_cast<HWND>(lparam);
      if (restore && GetForegroundWindow() == hwnd && IsWindow(restore))
        SetForegroundWindow(restore);
      DestroyWindow(hwnd);
    }
    return 0;
  }

  switch (message) {
    case WM_COMMAND: {
      if (LOWORD(wparam) == kEditId && HIWORD(wparam) == EN_CHANGE &&
          host->edit) {
        const std::wstring clean = SanitizeQuery(EditText(host->edit));
        if (clean != host->last_text) {
          host->last_text = clean;
          SendText(host, clean);
        }
      }
      return 0;
    }
    case WM_ACTIVATE: {
      const WORD active = LOWORD(wparam);
      if (active != WA_INACTIVE) {
        if (host->edit)
          SetFocus(host->edit);
      } else if (!host->closing) {
        host->closing = true;
        PostEvent(host, kClipboardSearchEventFocusLost);
        PostMessageW(hwnd, WM_CLOSE, 0, 0);
      }
      return 0;
    }
    case WM_CTLCOLOREDIT: {
      HDC dc = reinterpret_cast<HDC>(wparam);
      SetTextColor(dc, host->text);
      SetBkColor(dc, host->background);
      return reinterpret_cast<LRESULT>(host->background_brush);
    }
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT ps = {};
      HDC dc = BeginPaint(hwnd, &ps);
      RECT rc = {};
      GetClientRect(hwnd, &rc);
      FillRect(dc, &rc, host->background_brush);
      HGDIOBJ old_pen = SelectObject(dc, host->border_pen);
      HGDIOBJ old_brush = SelectObject(dc, GetStockObject(NULL_BRUSH));
      RoundRect(dc, 0, 0, rc.right, rc.bottom, host->radius, host->radius);
      SelectObject(dc, old_brush);
      SelectObject(dc, old_pen);
      EndPaint(hwnd, &ps);
      return 0;
    }
    case WM_CLOSE:
      host->closing = true;
      DestroyWindow(hwnd);
      return 0;
    case WM_DESTROY:
      PostQuitMessage(0);
      return 0;
    default:
      break;
  }
  return DefWindowProcW(hwnd, message, wparam, lparam);
}

bool Tokenize(const std::wstring& command, std::vector<std::wstring>* out) {
  size_t i = 0;
  while (i < command.size()) {
    while (i < command.size() &&
           (command[i] == L' ' || command[i] == L'\t' || command[i] == L'\r' ||
            command[i] == L'\n'))
      ++i;
    if (i >= command.size())
      break;
    std::wstring token;
    if (command[i] == L'"') {
      ++i;
      while (i < command.size() && command[i] != L'"')
        token.push_back(command[i++]);
      if (i < command.size())
        ++i;
    } else {
      while (i < command.size() && command[i] != L' ' && command[i] != L'\t' &&
             command[i] != L'\r' && command[i] != L'\n')
        token.push_back(command[i++]);
    }
    out->push_back(token);
  }
  return !out->empty();
}

bool EqualsNoCase(const std::wstring& a, const wchar_t* b) {
  return _wcsicmp(a.c_str(), b) == 0;
}

void ReleaseGdi(HostWindow* host) {
  if (host->font) {
    DeleteObject(host->font);
    host->font = nullptr;
  }
  if (host->border_pen) {
    DeleteObject(host->border_pen);
    host->border_pen = nullptr;
  }
  if (host->background_brush) {
    DeleteObject(host->background_brush);
    host->background_brush = nullptr;
  }
}

}  // namespace

int RunBambooClipboardSearchHostCommand(const wchar_t* command) {
  if (!command || !*command)
    return -1;
  std::vector<std::wstring> tokens;
  if (!Tokenize(command, &tokens) || tokens.empty())
    return -1;
  if (!EqualsNoCase(tokens[0], L"/clipboard-search-host"))
    return -1;
  if (tokens.size() < 10)
    return 1;

  const HWND panel = reinterpret_cast<HWND>(
      static_cast<UINT_PTR>(_wcstoui64(tokens[1].c_str(), nullptr, 16)));
  const int x = _wtoi(tokens[2].c_str());
  const int y = _wtoi(tokens[3].c_str());
  const int width = _wtoi(tokens[4].c_str());
  const int height = _wtoi(tokens[5].c_str());
  int dpi = _wtoi(tokens[6].c_str());
  if (dpi < 96)
    dpi = 96;
  const COLORREF background =
      static_cast<COLORREF>(wcstoul(tokens[7].c_str(), nullptr, 16));
  const COLORREF text =
      static_cast<COLORREF>(wcstoul(tokens[8].c_str(), nullptr, 16));
  const COLORREF accent =
      static_cast<COLORREF>(wcstoul(tokens[9].c_str(), nullptr, 16));
  if (!panel || !IsWindow(panel) || width <= 0 || height <= 0)
    return 1;

  HostWindow state;
  state.panel = panel;
  state.background = background;
  state.text = text;
  state.accent = accent;
  state.event_message = ClipboardSearchEventMessage();
  state.command_message = ClipboardSearchCommandMessage();
  state.radius = Scale(16, dpi);
  state.background_brush = CreateSolidBrush(background);
  state.border_pen = CreatePen(PS_SOLID, (std::max)(1, Scale(1, dpi)), accent);
  LOGFONTW lf = {};
  lf.lfHeight = -Scale(13, dpi);
  lf.lfWeight = FW_NORMAL;
  lf.lfQuality = CLEARTYPE_QUALITY;
  wcscpy_s(lf.lfFaceName, L"Microsoft YaHei UI");
  state.font = CreateFontIndirectW(&lf);
  if (!state.background_brush || !state.border_pen || !state.font) {
    ReleaseGdi(&state);
    return 1;
  }

  const HINSTANCE instance = GetModuleHandleW(nullptr);
  WNDCLASSEXW wc = {};
  wc.cbSize = sizeof(wc);
  wc.style = CS_HREDRAW | CS_VREDRAW;
  wc.lpfnWndProc = &HostWndProc;
  wc.hInstance = instance;
  wc.hCursor = LoadCursorW(nullptr, IDC_IBEAM);
  wc.lpszClassName = kClipboardSearchHostClass;
  RegisterClassExW(&wc);

  HWND hwnd = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
                              kClipboardSearchHostClass, L"",
                              WS_POPUP | WS_CLIPCHILDREN, x, y, width, height,
                              nullptr, nullptr, instance, nullptr);
  if (!hwnd) {
    ReleaseGdi(&state);
    return 1;
  }
  state.hwnd = hwnd;
  g_host = &state;
  HRGN region =
      CreateRoundRectRgn(0, 0, width + 1, height + 1, state.radius, state.radius);
  if (region && !SetWindowRgn(hwnd, region, TRUE))
    DeleteObject(region);

  int text_height = 0;
  {
    HDC dc = GetDC(hwnd);
    HGDIOBJ old = SelectObject(dc, state.font);
    TEXTMETRICW tm = {};
    if (GetTextMetricsW(dc, &tm))
      text_height = tm.tmHeight;
    SelectObject(dc, old);
    ReleaseDC(hwnd, dc);
  }
  if (text_height <= 0)
    text_height = Scale(18, dpi);
  const int edit_height = text_height + Scale(2, dpi);
  const int edit_left = Scale(12, dpi);
  const int edit_width = width - edit_left - Scale(10, dpi);
  const int edit_top = (height - edit_height) / 2;
  HWND edit = CreateWindowExW(
      0, L"EDIT", L"",
      WS_CHILD | WS_VISIBLE | ES_LEFT | ES_AUTOHSCROLL, edit_left, edit_top,
      (std::max)(1, edit_width), edit_height, hwnd,
      reinterpret_cast<HMENU>(static_cast<INT_PTR>(kEditId)), instance,
      nullptr);
  if (!edit) {
    DestroyWindow(hwnd);
    g_host = nullptr;
    ReleaseGdi(&state);
    return 1;
  }
  state.edit = edit;
  SendMessageW(edit, EM_SETLIMITTEXT, kClipboardSearchMaxChars, 0);
  SendMessageW(edit, WM_SETFONT, reinterpret_cast<WPARAM>(state.font), FALSE);
  SendMessageW(edit, EM_SETMARGINS, EC_LEFTMARGIN | EC_RIGHTMARGIN,
               MAKELPARAM(0, 0));
  state.edit_proc = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(
      edit, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(&HostEditProc)));

  ShowWindow(hwnd, SW_SHOW);
  UpdateWindow(hwnd);
  SetForegroundWindow(hwnd);
  SetFocus(edit);

  MSG msg = {};
  while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
    TranslateMessage(&msg);
    DispatchMessageW(&msg);
  }
  g_host = nullptr;
  ReleaseGdi(&state);
  return 0;
}

}  // namespace weasel
