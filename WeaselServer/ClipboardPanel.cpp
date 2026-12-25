#include "stdafx.h"
#include "ClipboardPanel.h"

#include "BambooPopup.h"
#include "ClipboardImageCodec.h"
#include "../bamboo/libwebp/include/webp/encode.h"
#include "ClipboardSearchHost.h"
#include "StatusBarTheme.h"

#include <BambooMenu.h>
#include <WeaselUtility.h>
#include <gdiplus.h>
#include <windowsx.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <ctime>
#include <cwctype>
#include <fstream>
#include <string>
#include <utility>
#include <vector>

#pragma comment(lib, "gdiplus.lib")

namespace weasel {

using Gdiplus::REAL;

const UINT ClipboardPanel::WM_CLIPBOARD_DISMISS;
const UINT ClipboardPanel::WM_CLIPBOARD_KEY;
const UINT ClipboardPanel::WM_CLIPBOARD_FOREGROUND;
const UINT_PTR ClipboardPanel::kThemeTimer;
const UINT ClipboardPanel::kThemePollMs;

ClipboardPanel* ClipboardPanel::s_hook_owner = nullptr;
HHOOK ClipboardPanel::s_key_hook = nullptr;
HWINEVENTHOOK ClipboardPanel::s_foreground_hook = nullptr;

namespace {

constexpr wchar_t kWindowClass[] = L"BambooIMEClipboardPanel";
constexpr int kLogicalWidth = 620;
constexpr int kLogicalHeight = 600;
constexpr int kMargin = 14;
constexpr int kHeaderHeight = 36;
constexpr int kFilterTop = 60;
constexpr int kFilterHeight = 30;
constexpr int kFooterHeight = 30;
constexpr int kRowHeight = 62;
constexpr int kRowGap = 6;
constexpr int kMaxQueryChars = 80;
// BambooIME n20: clipboard image capture limits and row thumbnail size.
constexpr size_t kMaxImageFileBytes = 20u * 1024u * 1024u;
constexpr int kMaxImagesPerCopy = 10;
constexpr int kThumbnailSide = 52;

COLORREF MixColor(COLORREF a, COLORREF b, double t) {
  auto channel = [t](int x, int y) {
    return static_cast<int>(std::lround(x + (y - x) * t));
  };
  return RGB(channel(GetRValue(a), GetRValue(b)),
             channel(GetGValue(a), GetGValue(b)),
             channel(GetBValue(a), GetBValue(b)));
}

bool InsideRect(const RECT& rect, POINT p) {
  return p.x >= rect.left && p.x < rect.right && p.y >= rect.top &&
         p.y < rect.bottom;
}

std::wstring EnvString(const wchar_t* name) {
  const DWORD needed = GetEnvironmentVariableW(name, nullptr, 0);
  if (!needed)
    return std::wstring();
  std::wstring value(needed, L'\0');
  const DWORD written = GetEnvironmentVariableW(name, &value[0], needed);
  value.resize(written);
  return value;
}

bool HasEnv(const wchar_t* name) {
  wchar_t value[2] = {0};
  return GetEnvironmentVariableW(name, value, _countof(value)) != 0;
}

void DrawTextIn(Gdiplus::Graphics& g,
                const std::wstring& text,
                const RECT& rect,
                float size,
                int style,
                COLORREF color,
                BYTE alpha = 255,
                bool center_horizontal = false,
                const wchar_t* family = L"Microsoft YaHei UI") {
  if (text.empty() || rect.right <= rect.left || rect.bottom <= rect.top)
    return;
  Gdiplus::Font font(family, size, style, Gdiplus::UnitPixel);
  if (font.GetLastStatus() != Gdiplus::Ok)
    return;
  Gdiplus::StringFormat format;
  format.SetTrimming(Gdiplus::StringTrimmingEllipsisCharacter);
  format.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
  format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
  if (center_horizontal)
    format.SetAlignment(Gdiplus::StringAlignmentCenter);
  Gdiplus::RectF layout(static_cast<REAL>(rect.left), static_cast<REAL>(rect.top),
                        static_cast<REAL>(rect.right - rect.left),
                        static_cast<REAL>(rect.bottom - rect.top));
  Gdiplus::SolidBrush brush(bamboo_popup::ToColor(color, alpha));
  g.DrawString(text.c_str(), static_cast<INT>(text.size()), &font, layout,
               &format, &brush);
}

std::wstring FormatEntryTime(long long timestamp) {
  const time_t raw = static_cast<time_t>(timestamp);
  struct tm local = {};
  localtime_s(&local, &raw);
  const time_t now = time(nullptr);
  struct tm today = {};
  localtime_s(&today, &now);
  wchar_t buffer[64] = {0};
  if (local.tm_year == today.tm_year && local.tm_yday == today.tm_yday) {
    swprintf_s(buffer, L"%02d:%02d", local.tm_hour, local.tm_min);
  } else if (local.tm_year == today.tm_year) {
    swprintf_s(buffer, L"%02d-%02d %02d:%02d", local.tm_mon + 1,
               local.tm_mday, local.tm_hour, local.tm_min);
  } else {
    swprintf_s(buffer, L"%04d-%02d-%02d", local.tm_year + 1900,
               local.tm_mon + 1, local.tm_mday);
  }
  return std::wstring(buffer);
}

int EncoderClsid(const wchar_t* mime, CLSID* clsid) {
  UINT count = 0;
  UINT bytes = 0;
  Gdiplus::GetImageEncodersSize(&count, &bytes);
  if (bytes == 0)
    return -1;
  std::vector<BYTE> buffer(bytes);
  Gdiplus::ImageCodecInfo* info =
      reinterpret_cast<Gdiplus::ImageCodecInfo*>(buffer.data());
  Gdiplus::GetImageEncoders(count, bytes, info);
  for (UINT i = 0; i < count; ++i) {
    if (wcscmp(info[i].MimeType, mime) == 0) {
      *clsid = info[i].Clsid;
      return static_cast<int>(i);
    }
  }
  return -1;
}

bool SaveBitmapToPng(HBITMAP bitmap, const std::wstring& path) {
  Gdiplus::Bitmap image(bitmap, nullptr);
  if (image.GetLastStatus() != Gdiplus::Ok)
    return false;
  CLSID clsid;
  if (EncoderClsid(L"image/png", &clsid) < 0)
    return false;
  return image.Save(path.c_str(), &clsid, nullptr) == Gdiplus::Ok;
}

// BambooIME n20: clipboard image decoding (PNG/JPEG/GIF/BMP/TIFF/ICO via GDI+
// and WebP via the bundled libwebp) lives in ClipboardImageCodec.cpp.

std::wstring UpperAscii(std::wstring text) {
  for (wchar_t& ch : text)
    ch = static_cast<wchar_t>(std::towupper(ch));
  return text;
}

// "clip-123-4.webp" -> "WEBP" for the meta line of image rows.
std::wstring ImageLabelFromFile(const std::wstring& file) {
  const size_t dot = file.rfind(L'.');
  if (dot == std::wstring::npos || dot + 1 >= file.size())
    return std::wstring();
  return UpperAscii(file.substr(dot + 1));
}

// BambooIME n19: pasted text is typed straight into the focused control with
// Unicode SendInput instead of going through the clipboard.  This keeps the
// user's clipboard untouched (the history entry stays in the list) and works
// for any character, including text that IMEs cannot compose.  Surrogate
// pairs are simply sent as their two UTF-16 code units.
bool SendUnicodeText(const std::wstring& text) {
  if (text.empty())
    return false;
  constexpr size_t kBatch = 32;
  std::vector<INPUT> inputs;
  inputs.reserve(2 * kBatch);
  for (size_t i = 0; i < text.size(); i += kBatch) {
    inputs.clear();
    const size_t end = (std::min)(i + kBatch, text.size());
    for (size_t j = i; j < end; ++j) {
      INPUT down = {};
      down.type = INPUT_KEYBOARD;
      down.ki.wVk = 0;
      down.ki.wScan = static_cast<WORD>(text[j]);
      down.ki.dwFlags = KEYEVENTF_UNICODE;
      down.ki.time = 0;
      down.ki.dwExtraInfo = 0;
      INPUT up = down;
      up.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
      inputs.push_back(down);
      inputs.push_back(up);
    }
    const UINT sent = SendInput(static_cast<UINT>(inputs.size()),
                                inputs.data(), sizeof(INPUT));
    if (sent != inputs.size())
      return false;
  }
  return true;
}

bool SetClipboardImageFile(HWND owner, const std::wstring& path) {
  HBITMAP bitmap = nullptr;
  // BambooIME n20: decode through the shared codec so WebP (and any other
  // captured format) can be pasted as CF_DIB as well.
  if (!DecodeImageFileToBitmap(path, 0, &bitmap, nullptr, nullptr) || !bitmap)
    return false;
  BITMAP bm = {};
  if (!GetObjectW(bitmap, sizeof(bm), &bm)) {
    DeleteObject(bitmap);
    return false;
  }
  const int width = bm.bmWidth;
  const int height = bm.bmHeight;
  if (width <= 0 || height <= 0) {
    DeleteObject(bitmap);
    return false;
  }
  BITMAPINFO info = {};
  info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
  info.bmiHeader.biWidth = width;
  info.bmiHeader.biHeight = height;  // bottom-up DIB
  info.bmiHeader.biPlanes = 1;
  info.bmiHeader.biBitCount = 32;
  info.bmiHeader.biCompression = BI_RGB;
  const DWORD pixel_bytes = static_cast<DWORD>(width) * height * 4;
  HGLOBAL memory =
      GlobalAlloc(GMEM_MOVEABLE, sizeof(BITMAPINFOHEADER) + pixel_bytes);
  if (!memory) {
    DeleteObject(bitmap);
    return false;
  }
  BYTE* locked = static_cast<BYTE*>(GlobalLock(memory));
  if (!locked) {
    GlobalFree(memory);
    DeleteObject(bitmap);
    return false;
  }
  memcpy(locked, &info.bmiHeader, sizeof(BITMAPINFOHEADER));
  HDC dc = GetDC(nullptr);
  int lines = 0;
  if (dc) {
    lines = GetDIBits(dc, bitmap, 0, static_cast<UINT>(height),
                      locked + sizeof(BITMAPINFOHEADER), &info, DIB_RGB_COLORS);
    ReleaseDC(nullptr, dc);
  }
  GlobalUnlock(memory);
  DeleteObject(bitmap);
  if (lines != height) {
    GlobalFree(memory);
    return false;
  }
  bool ok = false;
  for (int attempt = 0; attempt < 6; ++attempt) {
    if (!OpenClipboard(owner)) {
      Sleep(15);
      continue;
    }
    EmptyClipboard();
    if (SetClipboardData(CF_DIB, memory)) {
      ok = true;
      CloseClipboard();
      break;
    }
    CloseClipboard();
    break;
  }
  if (!ok)
    GlobalFree(memory);
  return ok;
}

void SendCtrlV() {
  INPUT inputs[4] = {};
  inputs[0].type = INPUT_KEYBOARD;
  inputs[0].ki.wVk = VK_CONTROL;
  inputs[1].type = INPUT_KEYBOARD;
  inputs[1].ki.wVk = 'V';
  inputs[2].type = INPUT_KEYBOARD;
  inputs[2].ki.wVk = 'V';
  inputs[2].ki.dwFlags = KEYEVENTF_KEYUP;
  inputs[3].type = INPUT_KEYBOARD;
  inputs[3].ki.wVk = VK_CONTROL;
  inputs[3].ki.dwFlags = KEYEVENTF_KEYUP;
  SendInput(4, inputs, sizeof(INPUT));
}

struct TestLog {
  std::vector<std::wstring> lines;
  int checks = 0;
  int failures = 0;

  void Check(bool ok, const std::wstring& name) {
    ++checks;
    if (!ok)
      ++failures;
    lines.push_back((ok ? L"PASS " : L"FAIL ") + name);
  }
  void Note(const std::wstring& text) { lines.push_back(L"NOTE " + text); }
  int Save() const {
    const std::wstring path =
        EnvString(L"BAMBOOIME_CLIPBOARD_SELFTEST_LOG");
    std::wstring report;
    for (const auto& line : lines) {
      report += line;
      report += L"\r\n";
    }
    report += L"RESULT: ";
    report += (failures == 0 ? L"PASS" : L"FAIL");
    report += L" checks=" + std::to_wstring(checks) +
              L" failures=" + std::to_wstring(failures) + L"\r\n";
    if (!path.empty()) {
      const int size =
          WideCharToMultiByte(CP_UTF8, 0, report.c_str(),
                              static_cast<int>(report.size()), nullptr, 0,
                              nullptr, nullptr);
      std::string utf8(size > 0 ? size : 0, '\0');
      if (size > 0)
        WideCharToMultiByte(CP_UTF8, 0, report.c_str(),
                            static_cast<int>(report.size()), &utf8[0], size,
                            nullptr, nullptr);
      std::ofstream file(path.c_str(), std::ios::binary | std::ios::trunc);
      if (!file)
        return -1;
      file.write("\xEF\xBB\xBF", 3);
      file.write(utf8.data(), static_cast<std::streamsize>(utf8.size()));
      return file ? 0 : -1;
    }
    fputws(report.c_str(), stdout);
    return 0;
  }
};

}  // namespace

ClipboardPanel::ClipboardPanel(UI& ui) : m_ui(ui) {}

ClipboardPanel::~ClipboardPanel() { Destroy(); }

BOOL ClipboardPanel::Create(HWND owner) {
  if (m_hwnd)
    return TRUE;
  if (!bamboo_menu::GdiplusToken())
    return FALSE;
  m_owner = owner;
  HINSTANCE instance = GetModuleHandleW(nullptr);
  WNDCLASSEXW wc = {sizeof(wc)};
  if (!GetClassInfoExW(instance, kWindowClass, &wc)) {
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = &ClipboardPanel::WindowProc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = kWindowClass;
    if (!RegisterClassExW(&wc))
      return FALSE;
  }
  const DWORD ex_style = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE |
                         WS_EX_TOPMOST;
  m_hwnd = CreateWindowExW(ex_style, kWindowClass, L"", WS_POPUP, 0, 0, 10, 10,
                           owner, nullptr, instance, this);
  if (!m_hwnd)
    return FALSE;
  SetWindowLongPtrW(m_hwnd, GWLP_USERDATA,
                    reinterpret_cast<LONG_PTR>(this));
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  m_scale = m_dpi / 96.0f;
  const std::wstring config_dir = WeaselUserDataPath().wstring();
  m_history_path = bamboo::ClipboardHistoryPath(config_dir);
  m_image_dir = bamboo::ClipboardImageDir(config_dir);
  CreateDirectoryW(m_image_dir.c_str(), nullptr);
  m_prefs = bamboo::LoadClipboardPrefs(config_dir);
  m_store.SetPrefs(m_prefs);
  m_store.Load(m_history_path);
  PruneOrphanImages();
  AddClipboardFormatListener(m_hwnd);
  SyncTheme();
  RefreshView(true);
  return TRUE;
}

void ClipboardPanel::Destroy() {
  RemoveHooks();
  if (m_hwnd) {
    RemoveClipboardFormatListener(m_hwnd);
    KillTimer(m_hwnd, kThemeTimer);
    HWND hwnd = m_hwnd;
    m_hwnd = nullptr;
    DestroyWindow(hwnd);
  }
  m_owner = nullptr;
  m_selected.clear();
  m_visible_ids.clear();
  m_row_rects.clear();
  m_status.clear();
  m_hover = Target();
  m_pressed = Target();
  m_commit_target = nullptr;
  m_ignore_updates = 0;
  m_searching = false;
  m_multi_mode = false;
  m_search_host_pid = 0;
  ClearThumbnails();
}

bool ClipboardPanel::IsVisible() const {
  return m_hwnd && IsWindowVisible(m_hwnd);
}

void ClipboardPanel::ReloadPreferences() {
  const std::wstring config_dir = WeaselUserDataPath().wstring();
  m_prefs = bamboo::LoadClipboardPrefs(config_dir);
  m_store.SetPrefs(m_prefs);
}

bool ClipboardPanel::SyncTheme() {
  const auto mode = bamboo_statusbar_theme::LoadColorMode(
      bamboo_statusbar_theme::ConfigFilePath());
  const auto palette =
      bamboo_statusbar_theme::ResolvePalette(m_ui.style(), mode);
  const unsigned long long signature =
      bamboo_statusbar_theme::PaletteSignature(palette);
  if (signature == m_theme_signature)
    return false;
  m_theme_signature = signature;
  m_theme = palette.popup;
  return true;
}

void ClipboardPanel::ShowAt(const RECT& anchor_screen_rect) {
  if (!m_hwnd)
    return;
  if (m_search_host || m_search_host_process)
    EndSearchHost(false);
  m_anchor = anchor_screen_rect;
  m_dpi = bamboo_popup::DpiForRectCompat(anchor_screen_rect);
  m_scale = m_dpi / 96.0f;
  ReloadPreferences();
  SyncTheme();
  m_filter = bamboo::kClipboardFilterAll;
  m_query.clear();
  m_searching = false;
  m_multi_mode = false;
  m_selected.clear();
  m_scroll_offset = 0;
  m_status.clear();
  m_hover = Target();
  m_pressed = Target();
  m_tracking_mouse = false;
  // BambooIME n20: only remember an external (other-process) foreground
  // window as the paste target.  Own-process windows (search helper, status
  // bar) are never valid targets; the WinEvent hook keeps the latest external
  // foreground window while the panel is visible.
  m_commit_target = nullptr;
  const HWND foreground = GetForegroundWindow();
  if (foreground && IsExternalForeground(foreground))
    m_commit_target = foreground;
  RefreshView(true);
  PositionWindow();
  InstallHooks();
  SetTimer(m_hwnd, kThemeTimer, kThemePollMs, nullptr);
  Paint();
}

void ClipboardPanel::Hide() {
  if (!m_hwnd)
    return;
  if (m_search_host || m_search_host_process)
    EndSearchHost(true);
  KillTimer(m_hwnd, kThemeTimer);
  RemoveHooks();
  m_searching = false;
  m_multi_mode = false;
  m_selected.clear();
  m_status.clear();
  m_hover = Target();
  m_pressed = Target();
  m_tracking_mouse = false;
  m_commit_target = nullptr;
  ShowWindow(m_hwnd, SW_HIDE);
}

void ClipboardPanel::RequestDismiss() {
  if (m_hwnd)
    PostMessageW(m_hwnd, WM_CLIPBOARD_DISMISS, 0, 0);
}

// BambooIME n19: the search box is a tiny helper instance of WeaselServer.exe
// that overlays m_search_rect.  Because it is a real top-level window the
// search field can take keyboard focus and the user's IME can compose Chinese
// text in it.  The text comes back over WM_COPYDATA and Enter / Esc / focus
// loss are posted as registered messages.
void ClipboardPanel::RaiseSearchHost() {
  if (m_search_host && IsWindow(m_search_host)) {
    SetWindowPos(m_search_host, HWND_TOPMOST, 0, 0, 0, 0,
                 SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
  }
}

bool ClipboardPanel::BeginSearch() {
  if (!m_hwnd || !IsVisible()) {
    m_searching = true;
    return true;
  }
  if (m_search_host) {
    m_searching = true;
    RaiseSearchHost();
    return true;
  }
  m_searching = true;
  // The helper temporarily becomes the foreground window.  Keep the latest
  // external foreground window as the commit target so Enter still pastes
  // into the text field the user was last editing.
  const HWND foreground = GetForegroundWindow();
  if (foreground && IsExternalForeground(foreground))
    m_commit_target = foreground;
  POINT top_left = {m_search_rect.left, m_search_rect.top};
  POINT bottom_right = {m_search_rect.right, m_search_rect.bottom};
  ClientToScreen(m_hwnd, &top_left);
  ClientToScreen(m_hwnd, &bottom_right);
  const int width = bottom_right.x - top_left.x;
  const int height = bottom_right.y - top_left.y;
  if (width <= 0 || height <= 0) {
    m_searching = false;
    return false;
  }
  wchar_t exe[MAX_PATH] = {};
  if (!GetModuleFileNameW(nullptr, exe, MAX_PATH)) {
    m_searching = false;
    return false;
  }
  wchar_t arguments[600] = {};
  swprintf(arguments, 600,
           L"\"%s\" /clipboard-search-host %llX %d %d %d %d %u %06X %06X %06X",
           exe, static_cast<unsigned long long>(
                    reinterpret_cast<UINT_PTR>(m_hwnd)),
           static_cast<int>(top_left.x), static_cast<int>(top_left.y), width,
           height, static_cast<unsigned>(m_dpi),
           static_cast<unsigned>(m_theme.key_bg & 0xFFFFFF),
           static_cast<unsigned>(m_theme.text & 0xFFFFFF),
           static_cast<unsigned>(m_theme.accent & 0xFFFFFF));
  STARTUPINFOW startup = {};
  startup.cb = sizeof(startup);
  PROCESS_INFORMATION process = {};
  if (!CreateProcessW(exe, arguments, nullptr, nullptr, FALSE, 0, nullptr,
                      nullptr, &startup, &process)) {
    m_searching = false;
    SetStatus(L"无法打开搜索输入框");
    if (IsVisible())
      Paint();
    return false;
  }
  AllowSetForegroundWindow(process.dwProcessId);
  HWND host = nullptr;
  for (int attempt = 0; attempt < 100 && !host; ++attempt) {
    Sleep(10);
    for (HWND hwnd = FindWindowExW(nullptr, nullptr, kClipboardSearchHostClass,
                                   nullptr);
         hwnd; hwnd = FindWindowExW(nullptr, hwnd, kClipboardSearchHostClass,
                                    nullptr)) {
      DWORD pid = 0;
      GetWindowThreadProcessId(hwnd, &pid);
      if (pid == process.dwProcessId) {
        host = hwnd;
        break;
      }
    }
  }
  if (!host) {
    TerminateProcess(process.hProcess, 1);
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    m_searching = false;
    SetStatus(L"无法打开搜索输入框");
    if (IsVisible())
      Paint();
    return false;
  }
  m_search_host = host;
  m_search_host_process = process.hProcess;
  m_search_host_pid = process.dwProcessId;
  CloseHandle(process.hThread);
  HWND edit = FindWindowExW(host, nullptr, L"EDIT", nullptr);
  if (edit && !m_query.empty())
    SendMessageW(edit, WM_SETTEXT, 0,
                 reinterpret_cast<LPARAM>(m_query.c_str()));
  SetForegroundWindow(host);
  PostMessageW(host, ClipboardSearchCommandMessage(), kClipboardSearchHostFocus,
               0);
  if (IsVisible())
    Paint();
  return true;
}

void ClipboardPanel::EndSearchHost(bool restore_foreground) {
  HWND host = m_search_host;
  m_search_host = nullptr;
  if (host && IsWindow(host)) {
    DWORD_PTR result = 0;
    SendMessageTimeoutW(host, ClipboardSearchCommandMessage(),
                        kClipboardSearchHostQuit,
                        restore_foreground
                            ? reinterpret_cast<LPARAM>(m_commit_target)
                            : 0,
                        SMTO_ABORTIFHUNG | SMTO_BLOCK, 400, &result);
    if (IsWindow(host))
      PostMessageW(host, WM_CLOSE, 0, 0);
  }
  if (m_search_host_process) {
    WaitForSingleObject(m_search_host_process, 400);
    CloseHandle(m_search_host_process);
    m_search_host_process = nullptr;
  }
  m_searching = false;
  m_search_host_pid = 0;
}

void ClipboardPanel::OnSearchHostText(const std::wstring& text) {
  std::wstring clean;
  clean.reserve(text.size());
  for (wchar_t ch : text) {
    if (clean.size() >= static_cast<size_t>(kMaxQueryChars))
      break;
    if (ch == L'\r' || ch == L'\n' || ch == L'\t')
      continue;
    if (ch < 0x20 || ch == 0x7F)
      continue;
    clean.push_back(ch);
  }
  if (clean == m_query)
    return;
  m_query = clean;
  m_scroll_offset = 0;
  RefreshView(true);
  if (m_hwnd && IsVisible())
    Paint();
}

void ClipboardPanel::OnSearchHostEvent(UINT event) {
  if (event == kClipboardSearchEventCommit) {
    const unsigned int first =
        m_row_rects.empty() ? 0 : RowEntryId(0);
    if (m_search_host || m_search_host_process)
      EndSearchHost(true);
    m_searching = false;
    if (first != 0 && m_store.Find(first)) {
      ActivateEntry(first);
    } else {
      SetStatus(L"没有匹配的条目可粘贴");
      if (m_hwnd && IsVisible())
        Paint();
    }
  } else if (event == kClipboardSearchEventCancel) {
    if (m_search_host || m_search_host_process)
      EndSearchHost(true);
    m_searching = false;
    if (m_hwnd && IsVisible())
      Paint();
  } else if (event == kClipboardSearchEventFocusLost) {
    // The helper closes itself when it loses the foreground; just forget it.
    m_search_host = nullptr;
    m_search_host_pid = 0;
    if (m_search_host_process) {
      CloseHandle(m_search_host_process);
      m_search_host_process = nullptr;
    }
    m_searching = false;
    if (m_hwnd && IsVisible())
      Paint();
  }
}

void ClipboardPanel::PositionWindow() {
  if (!m_hwnd)
    return;
  const float s = m_scale;
  const RECT work = bamboo_popup::WorkAreaForRect(m_anchor);
  const int margin = static_cast<int>(std::lround(4.f * s));
  const int gap = static_cast<int>(std::lround(6.f * s));
  const int work_w = work.right - work.left;
  const int work_h = work.bottom - work.top;
  int width = static_cast<int>(std::lround(kLogicalWidth * s));
  int height = static_cast<int>(std::lround(kLogicalHeight * s));
  width = (std::min)(width, (std::max)(static_cast<int>(std::lround(280.f * s)),
                                      work_w - 2 * margin));
  height = (std::min)(height, (std::max)(static_cast<int>(std::lround(320.f * s)),
                                         work_h - 2 * margin));
  m_width = width;
  m_height = height;
  UpdateLayout();
  int x = m_anchor.right - m_width;
  x = (std::max)(static_cast<int>(work.left) + margin,
                 (std::min)(x, static_cast<int>(work.right) - margin - m_width));
  int y = m_anchor.top - gap - m_height;
  y = (std::max)(static_cast<int>(work.top) + margin,
                 (std::min)(y, static_cast<int>(work.bottom) - margin - m_height));
  SetWindowPos(m_hwnd, HWND_TOPMOST, x, y, m_width, m_height,
               SWP_NOACTIVATE | SWP_SHOWWINDOW);
}

void ClipboardPanel::UpdateLayout() {
  const float s = m_scale;
  auto S = [s](int v) { return static_cast<int>(std::lround(v * s)); };
  m_header_rect = {S(kMargin), S(kMargin), m_width - S(kMargin),
                   S(kMargin) + S(kHeaderHeight)};
  m_title_rect = {m_header_rect.left, m_header_rect.top,
                  m_header_rect.left + S(96), m_header_rect.bottom};
  m_close_rect = {m_header_rect.right - S(40), m_header_rect.top,
                  m_header_rect.right, m_header_rect.bottom};
  m_clear_rect = {m_close_rect.left - S(8) - S(64), m_header_rect.top,
                  m_close_rect.left - S(8), m_header_rect.bottom};
  m_search_rect = {m_header_rect.left + S(106), m_header_rect.top + S(1),
                   m_clear_rect.left - S(8), m_header_rect.bottom - S(1)};
  m_filters_rect = {S(kMargin), S(kFilterTop), m_width - S(kMargin),
                    S(kFilterTop) + S(kFilterHeight)};
  m_filter_rects.clear();
  int fx = m_filters_rect.left;
  for (int i = 0; i < bamboo::kClipboardFilterCount; ++i) {
    m_filter_rects.push_back({fx, m_filters_rect.top, fx + S(52),
                              m_filters_rect.bottom});
    fx += S(52) + S(6);
  }
  m_footer_rect = {S(kMargin), m_height - S(kMargin) - S(kFooterHeight),
                   m_width - S(kMargin), m_height - S(kMargin)};
  m_multi_rect = {m_footer_rect.right - S(64), m_footer_rect.top,
                  m_footer_rect.right, m_footer_rect.bottom};
  m_undo_rect = {m_multi_rect.left - S(8) - S(64), m_footer_rect.top,
                 m_multi_rect.left - S(8), m_footer_rect.bottom};
  m_list_rect = {S(kMargin), m_filters_rect.bottom + S(10),
                 m_width - S(kMargin), m_footer_rect.top - S(8)};

  int max_rows = 0;
  for (int y = m_list_rect.top; y + S(kRowHeight) <= m_list_rect.bottom;
       y += S(kRowHeight) + S(kRowGap))
    ++max_rows;
  const int overflow = (std::max)(0, static_cast<int>(m_visible_ids.size()) -
                                         max_rows);
  m_scroll_offset = (std::max)(0, (std::min)(m_scroll_offset, overflow));
  m_row_rects.clear();
  int y = m_list_rect.top;
  for (int i = m_scroll_offset;
       i < static_cast<int>(m_visible_ids.size()) &&
       y + S(kRowHeight) <= m_list_rect.bottom;
       ++i) {
    m_row_rects.push_back(
        {m_list_rect.left, y, m_list_rect.right, y + S(kRowHeight)});
    y += S(kRowHeight) + S(kRowGap);
  }
  // Drop selections whose entries vanished (deleted, undone, trimmed).
  m_selected.erase(
      std::remove_if(m_selected.begin(), m_selected.end(),
                     [this](unsigned int id) {
                       return m_store.Find(id) == nullptr;
                     }),
      m_selected.end());
}

void ClipboardPanel::RefreshView(bool reset_scroll) {
  std::vector<const ClipboardEntry*> filtered =
      m_store.Filtered(m_filter, m_query);
  m_visible_ids.clear();
  m_visible_ids.reserve(filtered.size());
  for (const ClipboardEntry* entry : filtered)
    m_visible_ids.push_back(entry->id);
  // Drop thumbnail bitmaps whose image entry no longer exists.
  for (auto it = m_thumbnails.begin(); it != m_thumbnails.end();) {
    bool referenced = false;
    for (const ClipboardEntry& entry : m_store.Entries()) {
      if (!entry.imageFile.empty() && entry.imageFile == it->first) {
        referenced = true;
        break;
      }
    }
    if (!referenced) {
      for (const ClipboardEntry& entry : m_store.UndoEntries()) {
        if (!entry.imageFile.empty() && entry.imageFile == it->first) {
          referenced = true;
          break;
        }
      }
    }
    if (referenced) {
      ++it;
    } else {
      if (it->second.bitmap)
        DeleteObject(it->second.bitmap);
      it = m_thumbnails.erase(it);
    }
  }
  if (reset_scroll)
    m_scroll_offset = 0;
  UpdateLayout();
}

void ClipboardPanel::SaveHistory() {
  if (!m_history_path.empty())
    m_store.Save(m_history_path);
}

std::wstring ClipboardPanel::ImagePath(const std::wstring& file) const {
  if (m_image_dir.empty())
    return file;
  return m_image_dir + L"\\" + file;
}

void ClipboardPanel::PruneOrphanImages() {
  if (m_image_dir.empty())
    return;
  WIN32_FIND_DATAW data = {};
  // Only prune the files the panel itself created (clip-*.png and the other
  // captured formats); never touch unrelated files in the same folder.
  HANDLE find = FindFirstFileW((m_image_dir + L"\\clip-*").c_str(), &data);
  if (find == INVALID_HANDLE_VALUE)
    return;
  do {
    if (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
      continue;
    bool referenced = false;
    for (const ClipboardEntry& entry : m_store.Entries()) {
      if (entry.imageFile == data.cFileName) {
        referenced = true;
        break;
      }
    }
    if (!referenced) {
      for (const ClipboardEntry& entry : m_store.UndoEntries()) {
        if (entry.imageFile == data.cFileName) {
          referenced = true;
          break;
        }
      }
    }
    if (!referenced)
      DeleteFileW(ImagePath(data.cFileName).c_str());
  } while (FindNextFileW(find, &data));
  FindClose(find);
}

void ClipboardPanel::SetStatus(const std::wstring& text) {
  m_status = text;
  if (m_hwnd && IsVisible())
    Paint();
}

unsigned int ClipboardPanel::RowEntryId(int row) const {
  const int index = m_scroll_offset + row;
  if (row < 0 || index < 0 || index >= static_cast<int>(m_visible_ids.size()))
    return 0;
  return m_visible_ids[index];
}

std::vector<unsigned int> ClipboardPanel::RowEntryIds() const {
  std::vector<unsigned int> ids;
  for (int i = 0; i < static_cast<int>(m_row_rects.size()); ++i)
    ids.push_back(RowEntryId(i));
  return ids;
}

std::wstring ClipboardPanel::RowPreview(int row) const {
  const ClipboardEntry* entry = m_store.Find(RowEntryId(row));
  if (!entry)
    return std::wstring();
  if (entry->kind == ClipboardKind::Image)
    return L"图片";
  return bamboo::ClipboardPreview(entry->text, entry->masked);
}

RECT ClipboardPanel::RowClientRect(int row) const {
  if (row < 0 || row >= static_cast<int>(m_row_rects.size()))
    return RECT{0, 0, 0, 0};
  return m_row_rects[row];
}

RECT ClipboardPanel::StarClientRect(int row) const {
  if (row < 0 || row >= static_cast<int>(m_row_rects.size()))
    return RECT{0, 0, 0, 0};
  const RECT& r = m_row_rects[row];
  const int size = static_cast<int>(std::lround(28 * m_scale));
  const int gap = static_cast<int>(std::lround(6 * m_scale));
  const int top = r.top + (r.bottom - r.top - size) / 2;
  return RECT{r.right - gap - 2 * size - gap, top,
              r.right - gap - 2 * size - gap + size, top + size};
}

RECT ClipboardPanel::DeleteClientRect(int row) const {
  if (row < 0 || row >= static_cast<int>(m_row_rects.size()))
    return RECT{0, 0, 0, 0};
  const RECT& r = m_row_rects[row];
  const int size = static_cast<int>(std::lround(28 * m_scale));
  const int gap = static_cast<int>(std::lround(6 * m_scale));
  const int top = r.top + (r.bottom - r.top - size) / 2;
  return RECT{r.right - gap - size, top, r.right - gap, top + size};
}

RECT ClipboardPanel::FilterClientRect(int index) const {
  if (index < 0 || index >= static_cast<int>(m_filter_rects.size()))
    return RECT{0, 0, 0, 0};
  return m_filter_rects[index];
}

bool ClipboardPanel::IsSelected(unsigned int id) const {
  return std::find(m_selected.begin(), m_selected.end(), id) !=
         m_selected.end();
}

void ClipboardPanel::SetFilter(int filter) {
  if (filter < 0 || filter >= bamboo::kClipboardFilterCount)
    return;
  m_filter = filter;
  m_status.clear();
  m_scroll_offset = 0;
  RefreshView(true);
  if (m_hwnd && IsVisible())
    Paint();
}

void ClipboardPanel::SetQuery(const std::wstring& query) {
  m_query = query;
  if (m_query.size() > kMaxQueryChars)
    m_query.resize(kMaxQueryChars);
  m_scroll_offset = 0;
  RefreshView(true);
  if (m_hwnd && IsVisible())
    Paint();
}

void ClipboardPanel::SetSearching(bool searching) {
  if (searching == m_searching) {
    if (searching)
      RaiseSearchHost();
    return;
  }
  if (searching) {
    if (m_hwnd && IsVisible()) {
      if (!BeginSearch())
        m_searching = false;
    } else {
      // Self-test / snapshot path: the panel is not on screen, so no helper
      // process is started and only the logical flag changes.
      m_searching = true;
    }
  } else {
    if (m_search_host || m_search_host_process)
      EndSearchHost(true);
    m_searching = false;
  }
  if (m_hwnd && IsVisible())
    Paint();
}

void ClipboardPanel::AppendSearchChar(wchar_t ch) {
  if (!m_searching)
    return;
  if (ch < 0x20 || ch == 0x7F)
    return;
  if (m_query.size() >= kMaxQueryChars)
    return;
  m_query.push_back(ch);
  m_scroll_offset = 0;
  RefreshView(true);
  if (m_hwnd && IsVisible())
    Paint();
}

void ClipboardPanel::BackspaceSearch() {
  if (!m_searching || m_query.empty())
    return;
  m_query.pop_back();
  m_scroll_offset = 0;
  RefreshView(true);
  if (m_hwnd && IsVisible())
    Paint();
}

bool ClipboardPanel::ToggleFavorite(unsigned int id) {
  if (!m_store.ToggleFavorite(id))
    return false;
  SaveHistory();
  RefreshView(false);
  m_status.clear();
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

bool ClipboardPanel::DeleteEntry(unsigned int id) {
  if (!m_store.Remove(id))
    return false;
  SaveHistory();
  PruneOrphanImages();
  RefreshView(false);
  m_status = L"已删除 · 可点「撤销」恢复";
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

bool ClipboardPanel::ClearAll() {
  if (!m_store.Clear()) {
    m_status = L"剪贴板历史已经是空的";
    if (m_hwnd && IsVisible())
      Paint();
    return false;
  }
  SaveHistory();
  PruneOrphanImages();
  RefreshView(true);
  m_status = L"已清空 · 可点「撤销」恢复";
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

bool ClipboardPanel::UndoLast() {
  if (!m_store.Undo()) {
    m_status = L"没有可撤销的操作";
    if (m_hwnd && IsVisible())
      Paint();
    return false;
  }
  SaveHistory();
  RefreshView(false);
  m_status = L"已撤销上一步操作";
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

void ClipboardPanel::ToggleMultiSelect() {
  m_multi_mode = !m_multi_mode;
  m_selected.clear();
  m_status.clear();
  if (m_hwnd && IsVisible())
    Paint();
}

bool ClipboardPanel::ToggleSelected(unsigned int id) {
  if (!m_multi_mode || !m_store.Find(id))
    return false;
  auto it = std::find(m_selected.begin(), m_selected.end(), id);
  if (it == m_selected.end())
    m_selected.push_back(id);
  else
    m_selected.erase(it);
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

bool ClipboardPanel::DeleteSelected() {
  if (!m_multi_mode || m_selected.empty())
    return false;
  const int removed = m_store.RemoveMany(m_selected);
  if (removed == 0)
    return false;
  m_selected.clear();
  m_multi_mode = false;
  SaveHistory();
  PruneOrphanImages();
  RefreshView(false);
  m_status = L"已删除所选条目 · 可点「撤销」恢复";
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

bool ClipboardPanel::IsExternalForeground(HWND hwnd) const {
  if (!hwnd)
    return false;
  DWORD pid = 0;
  GetWindowThreadProcessId(hwnd, &pid);
  return pid != GetCurrentProcessId();
}

void ClipboardPanel::HandleForegroundEvent(HWND hwnd) {
  if (!hwnd || !IsExternalForeground(hwnd))
    return;
  if (!IsWindowVisible(hwnd))
    return;
  // BambooIME n20: the user clicked another input field (or the search helper
  // restored one); always paste into the latest external foreground window.
  m_commit_target = hwnd;
}

void CALLBACK ClipboardPanel::ForegroundEventProc(HWINEVENTHOOK, DWORD event,
                                                 HWND hwnd, LONG id_object,
                                                 LONG, DWORD, DWORD) {
  if (event != EVENT_SYSTEM_FOREGROUND || id_object != OBJID_WINDOW || !hwnd)
    return;
  ClipboardPanel* owner = s_hook_owner;
  if (owner && owner->m_hwnd)
    PostMessageW(owner->m_hwnd, WM_CLIPBOARD_FOREGROUND,
                 reinterpret_cast<WPARAM>(hwnd), 0);
}

bool ClipboardPanel::CommitTargetValid() {
  if (m_foreground) {
    const HWND foreground = m_foreground();
    if (foreground && foreground != m_commit_target &&
        IsExternalForeground(foreground))
      m_commit_target = foreground;
  }
  if (!m_commit_target)
    return false;
  if (m_target_probe)
    return m_target_probe(m_commit_target) != FALSE;
  if (!IsWindow(m_commit_target) || !IsWindowVisible(m_commit_target))
    return false;
  // Our own windows (search helper, status bar, panel) never count as a target;
  // any other foreground window is the field the user just clicked.
  const HWND foreground = GetForegroundWindow();
  if (foreground && foreground != m_commit_target &&
      IsExternalForeground(foreground))
    return false;
  const DWORD thread = GetWindowThreadProcessId(m_commit_target, nullptr);
  if (!thread)
    return false;
  GUITHREADINFO info = {};
  info.cbSize = sizeof(info);
  if (!GetGUIThreadInfo(thread, &info))
    return false;
  return info.hwndFocus != nullptr;
}

bool ClipboardPanel::ActivateEntry(unsigned int id) {
  const ClipboardEntry* found = m_store.Find(id);
  if (!found)
    return false;
  const ClipboardEntry entry = *found;
  if (m_search_host || m_search_host_process)
    EndSearchHost(true);
  if (!CommitTargetValid()) {
    SetStatus(L"无法粘贴：目标输入框未获得焦点，请先点击要粘贴的位置");
    return false;
  }
  if (entry.kind == ClipboardKind::Image) {
    const std::wstring file = ImagePath(entry.imageFile);
    bool ok = false;
    if (m_image_paste) {
      ok = m_image_paste(file);
    } else {
      ++m_ignore_updates;
      if (SetClipboardImageFile(m_hwnd, file)) {
        SendCtrlV();
        ok = true;
      } else {
        --m_ignore_updates;
      }
    }
    if (!ok) {
      SetStatus(L"图片粘贴失败");
      return false;
    }
    SetStatus(L"已粘贴图片");
  } else {
    const std::wstring text =
        bamboo::ClipboardPasteText(entry.text, m_prefs);
    bool ok = false;
    if (m_injector) {
      ok = m_injector(text);
    } else {
      ok = SendUnicodeText(text);
    }
    if (!ok) {
      SetStatus(L"粘贴失败：无法向目标输入框输入文本");
      return false;
    }
    SetStatus(L"已粘贴到输入框");
  }
  // BambooIME n19: the panel stays open so several entries can be pasted in a
  // row; it is closed explicitly (x / Esc / right click / toggling the menu).
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

void ClipboardPanel::ScrollRows(int delta) {
  if (delta == 0)
    return;
  const int old = m_scroll_offset;
  m_scroll_offset += delta;
  UpdateLayout();
  if (m_scroll_offset == old)
    return;
  if (m_hwnd && IsVisible())
    Paint();
}

void ClipboardPanel::OnClipboardUpdate() {
  if (!m_hwnd)
    return;
  if (m_ignore_updates > 0) {
    --m_ignore_updates;
    return;
  }
  ReloadPreferences();
  if (!m_prefs.enabled)
    return;
  ClipboardCapture capture;
  std::vector<unsigned char> dib_bytes;
  // BambooIME n20: the clipboard can be briefly locked by the source app;
  // retry a few times instead of silently dropping the copy.
  bool opened = false;
  for (int attempt = 0; attempt < 8 && !opened; ++attempt) {
    opened = OpenClipboard(m_hwnd) != FALSE;
    if (!opened)
      Sleep(12);
  }
  if (!opened)
    return;
  const bool has_drop = IsClipboardFormatAvailable(CF_HDROP) != FALSE;
  if (!has_drop && IsClipboardFormatAvailable(CF_UNICODETEXT)) {
    HANDLE handle = GetClipboardData(CF_UNICODETEXT);
    if (handle) {
      const wchar_t* data = static_cast<const wchar_t*>(GlobalLock(handle));
      if (data) {
        capture.text = data;
        GlobalUnlock(handle);
      }
    }
  }
  // Registered "PNG" format: a complete PNG stream that browsers and some
  // other apps put on the clipboard. Keep the original bytes and alpha.
  const UINT png_format = RegisterClipboardFormatW(L"PNG");
  if (png_format && IsClipboardFormatAvailable(png_format)) {
    HANDLE handle = GetClipboardData(png_format);
    if (handle) {
      const SIZE_T size = GlobalSize(handle);
      if (size > 16 && size <= kMaxImageFileBytes) {
        void* data = GlobalLock(handle);
        if (data) {
          const unsigned char* bytes =
              static_cast<const unsigned char*>(data);
          if (DetectImageFormat(bytes, size) == ClipboardImageFormat::Png)
            capture.png_bytes.assign(bytes, bytes + size);
          GlobalUnlock(handle);
        }
      }
    }
  }
  // CF_DIB is preferred over CF_DIBV5 because it is the more compatible
  // representation; both are full DIBs (BITMAPINFOHEADER + palette + bits).
  if (capture.png_bytes.empty()) {
    HANDLE dib = GetClipboardData(CF_DIB);
    if (!dib)
      dib = GetClipboardData(CF_DIBV5);
    if (dib) {
      const SIZE_T size = GlobalSize(dib);
      if (size >= sizeof(BITMAPINFOHEADER) && size <= kMaxImageFileBytes * 4) {
        void* data = GlobalLock(dib);
        if (data) {
          const unsigned char* bytes =
              static_cast<const unsigned char*>(data);
          dib_bytes.assign(bytes, bytes + size);
          GlobalUnlock(dib);
        }
      }
    }
  }
  if (capture.png_bytes.empty() && dib_bytes.empty() &&
      IsClipboardFormatAvailable(CF_BITMAP)) {
    HANDLE handle = GetClipboardData(CF_BITMAP);
    if (handle)
      capture.bitmap = static_cast<HBITMAP>(
          CopyImage(handle, IMAGE_BITMAP, 0, 0, LR_COPYRETURNORG));
  }
  if (has_drop) {
    HDROP drop = static_cast<HDROP>(GetClipboardData(CF_HDROP));
    if (drop) {
      const UINT count = DragQueryFileW(drop, 0xFFFFFFFFu, nullptr, 0);
      for (UINT i = 0; i < count && capture.files.size() < 64; ++i) {
        const UINT length = DragQueryFileW(drop, i, nullptr, 0);
        if (!length)
          continue;
        std::wstring path(length + 1, L'\0');
        const UINT copied = DragQueryFileW(drop, i, &path[0], length + 1);
        if (!copied)
          continue;
        path.resize(copied);
        capture.files.push_back(path);
      }
    }
  }
  CloseClipboard();
  // Decoding can be slow; it happens after the clipboard has been released.
  if (capture.png_bytes.empty() && capture.bitmap == nullptr &&
      !dib_bytes.empty()) {
    HBITMAP bitmap = nullptr;
    if (DecodeDibToBitmap(dib_bytes.data(), dib_bytes.size(), &bitmap, nullptr,
                          nullptr))
      capture.bitmap = bitmap;
  }
  if (capture.text.empty() && capture.png_bytes.empty() &&
      capture.bitmap == nullptr && capture.files.empty())
    return;
  IngestCapture(std::move(capture));
}

bool ClipboardPanel::IngestText(const std::wstring& text) {
  if (!m_prefs.enabled)
    return false;
  if (m_store.AddText(text) < 0)
    return false;
  SaveHistory();
  PruneOrphanImages();
  RefreshView(false);
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

bool ClipboardPanel::IngestImage(const std::wstring& image_file) {
  if (!m_prefs.enabled)
    return false;
  if (m_store.AddImage(image_file) < 0)
    return false;
  SaveHistory();
  PruneOrphanImages();
  RefreshView(false);
  if (m_hwnd && IsVisible())
    Paint();
  return true;
}

std::wstring ClipboardPanel::NextImageFile(const wchar_t* extension) {
  return L"clip-" + std::to_wstring(GetTickCount64()) + L"-" +
         std::to_wstring(++m_image_counter) + L"." + extension;
}

int ClipboardPanel::ProcessImageFiles(const std::vector<std::wstring>& paths) {
  int added = 0;
  int skipped_large = 0;
  for (const std::wstring& path : paths) {
    if (added >= kMaxImagesPerCopy) {
      SetStatus(L"一次最多保存 10 张图片，其余已忽略");
      break;
    }
    if (path.empty())
      continue;
    const DWORD attrs = GetFileAttributesW(path.c_str());
    if (attrs == INVALID_FILE_ATTRIBUTES || (attrs & FILE_ATTRIBUTE_DIRECTORY))
      continue;
    WIN32_FILE_ATTRIBUTE_DATA data = {};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data))
      continue;
    const unsigned long long size =
        (static_cast<unsigned long long>(data.nFileSizeHigh) << 32) |
        data.nFileSizeLow;
    if (size > kMaxImageFileBytes) {
      ++skipped_large;
      continue;
    }
    const ClipboardImageFormat format = DetectImageFileFormat(path);
    if (format == ClipboardImageFormat::Unknown)
      continue;
    const wchar_t* extension = ImageFormatExtension(format);
    if (!extension)
      continue;
    // Keep the original encoded bytes: PNG stays PNG, WebP stays WebP (with
    // animation intact); the preview and the paste decode it on demand.
    const std::wstring name = NextImageFile(extension);
    if (!CopyFileW(path.c_str(), ImagePath(name).c_str(), TRUE))
      continue;
    if (m_store.AddImage(name) < 0) {
      DeleteFileW(ImagePath(name).c_str());
      continue;
    }
    ++added;
  }
  if (skipped_large > 0) {
    if (added == 0)
      SetStatus(L"图片超过 20 MB，未加入剪贴板");
    else
      SetStatus(L"已保存图片，超过 20 MB 的图片已忽略");
  }
  return added;
}

void ClipboardPanel::IngestCapture(ClipboardCapture&& capture) {
  if (!m_prefs.enabled) {
    if (capture.bitmap)
      DeleteObject(capture.bitmap);
    return;
  }
  bool changed = false;
  // Text and image from the same copy are both kept (no more "text wins and
  // the image is dropped"); the image is added last so it shows on top.
  if (!capture.text.empty() && m_store.AddText(capture.text) >= 0)
    changed = true;
  if (capture.bitmap) {
    const std::wstring name = NextImageFile(L"png");
    if (SaveBitmapToPng(capture.bitmap, ImagePath(name)) &&
        m_store.AddImage(name) >= 0) {
      changed = true;
    } else {
      DeleteFileW(ImagePath(name).c_str());
    }
    DeleteObject(capture.bitmap);
    capture.bitmap = nullptr;
  } else if (!capture.png_bytes.empty()) {
    const std::wstring name = NextImageFile(L"png");
    if (WriteFileBytes(ImagePath(name), capture.png_bytes.data(),
                       capture.png_bytes.size()) &&
        m_store.AddImage(name) >= 0) {
      changed = true;
    } else {
      DeleteFileW(ImagePath(name).c_str());
    }
  }
  if (!capture.files.empty() && ProcessImageFiles(capture.files) > 0)
    changed = true;
  if (!changed)
    return;
  SaveHistory();
  PruneOrphanImages();
  RefreshView(false);
  if (m_hwnd && IsVisible())
    Paint();
}

ClipboardPanel::Thumbnail& ClipboardPanel::EnsureThumbnail(
    const std::wstring& file) {
  auto found = m_thumbnails.find(file);
  if (found != m_thumbnails.end())
    return found->second;
  Thumbnail& thumbnail = m_thumbnails[file];
  thumbnail.tried = true;
  int side = static_cast<int>(std::lround(kThumbnailSide * m_scale));
  if (side < 16)
    side = 16;
  HBITMAP bitmap = nullptr;
  int width = 0;
  int height = 0;
  if (DecodeImageFileToBitmap(ImagePath(file), side, &bitmap, &width, &height) &&
      bitmap) {
    thumbnail.bitmap = bitmap;
    thumbnail.width = width;
    thumbnail.height = height;
  }
  return thumbnail;
}

void ClipboardPanel::ClearThumbnails() {
  for (auto& item : m_thumbnails) {
    if (item.second.bitmap)
      DeleteObject(item.second.bitmap);
  }
  m_thumbnails.clear();
}

bool ClipboardPanel::ThumbnailForTest(const std::wstring& file, int* width,
                                      int* height) {
  Thumbnail& thumbnail = EnsureThumbnail(file);
  if (!thumbnail.bitmap)
    return false;
  if (width)
    *width = thumbnail.width;
  if (height)
    *height = thumbnail.height;
  return true;
}

int ClipboardPanel::IngestImageFilesForTest(
    const std::vector<std::wstring>& paths) {
  const int added = ProcessImageFiles(paths);
  if (added > 0) {
    SaveHistory();
    RefreshView(false);
  }
  return added;
}

void ClipboardPanel::EnsureMouseLeaveTracking() {
  if (m_tracking_mouse || !m_hwnd)
    return;
  TRACKMOUSEEVENT track = {};
  track.cbSize = sizeof(track);
  track.dwFlags = TME_LEAVE;
  track.hwndTrack = m_hwnd;
  if (TrackMouseEvent(&track))
    m_tracking_mouse = true;
}

void ClipboardPanel::UpdateHover(POINT client) {
  const Target target = HitTest(client);
  if (target != m_hover) {
    m_hover = target;
    Paint();
  }
}

ClipboardPanel::Target ClipboardPanel::HitTest(POINT client) const {
  if (InsideRect(m_close_rect, client))
    return {Hit::Close, -1};
  if (InsideRect(m_clear_rect, client))
    return {Hit::Clear, -1};
  if (InsideRect(m_undo_rect, client))
    return {Hit::Undo, -1};
  if (InsideRect(m_multi_rect, client))
    return {Hit::Multi, -1};
  if (InsideRect(m_search_rect, client))
    return {Hit::Search, -1};
  for (int i = 0; i < static_cast<int>(m_filter_rects.size()); ++i) {
    if (InsideRect(m_filter_rects[i], client))
      return {Hit::Filter, i};
  }
  for (int i = 0; i < static_cast<int>(m_row_rects.size()); ++i) {
    if (!InsideRect(m_row_rects[i], client))
      continue;
    if (InsideRect(StarClientRect(i), client))
      return {Hit::RowStar, i};
    if (InsideRect(DeleteClientRect(i), client))
      return {Hit::RowDelete, i};
    return {Hit::RowBody, i};
  }
  return Target();
}

void ClipboardPanel::ApplyThemeAndLayout() {
  SyncTheme();
  UpdateLayout();
  Paint();
}

void ClipboardPanel::OnThemeTick() {
  if (SyncTheme())
    Paint();
}

bool ClipboardPanel::Paint() {
  if (!m_hwnd)
    return false;
  return bamboo_popup::PushLayered(
      m_hwnd, [this](Gdiplus::Graphics& g, int w, int h) { Draw(g, w, h); });
}

void ClipboardPanel::Draw(Gdiplus::Graphics& g, int width, int height) {
  const float s = m_scale;
  g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
  g.SetTextRenderingHint(Gdiplus::TextRenderingHintAntiAliasGridFit);
  Gdiplus::GraphicsPath body;
  bamboo_popup::AddRoundRect(body,
                             Gdiplus::RectF(0.5f, 0.5f, width - 1.f, height - 1.f),
                             12.f * s);
  Gdiplus::SolidBrush back(bamboo_popup::ToColor(m_theme.back));
  g.FillPath(&back, &body);
  Gdiplus::Pen border(
      bamboo_popup::ToColor(MixColor(m_theme.back, m_theme.sub, 0.34), 120),
      (std::max)(1.f, 1.f * s));
  g.DrawPath(&border, &body);
  DrawHeader(g);
  DrawFilters(g);
  DrawRows(g);
  DrawFooter(g);
}

void ClipboardPanel::DrawButton(Gdiplus::Graphics& g,
                                const RECT& rect,
                                const wchar_t* label,
                                bool hover,
                                bool pressed,
                                bool enabled) {
  const float s = m_scale;
  COLORREF base = m_theme.key_bg;
  if (hover && enabled)
    base = MixColor(m_theme.key_bg, m_theme.accent, pressed ? 0.28 : 0.16);
  bamboo_popup::FillRoundRect(g, rect, 8.f * s, base, enabled ? 255 : 120);
  const bool symbol = wcscmp(label, L"×") == 0;
  DrawTextIn(g, label, rect, (symbol ? 17.f : 12.5f) * s,
             symbol ? 0 : Gdiplus::FontStyleRegular, m_theme.text,
             enabled ? 220 : 95, true);
}

void ClipboardPanel::DrawHeader(Gdiplus::Graphics& g) {
  const float s = m_scale;
  DrawTextIn(g, L"剪贴板", m_title_rect, 18.f * s, Gdiplus::FontStyleBold,
             m_theme.text, 240);
  RECT box = m_search_rect;
  bamboo_popup::FillRoundRect(g, box, 8.f * s, m_theme.key_bg, 255);
  if (m_searching || !m_query.empty()) {
    Gdiplus::Pen pen(bamboo_popup::ToColor(m_theme.accent, 220),
                     (std::max)(1.f, 1.2f * s));
    Gdiplus::GraphicsPath path;
    bamboo_popup::AddRoundRect(
        path,
        Gdiplus::RectF(static_cast<REAL>(box.left) + 0.5f,
                       static_cast<REAL>(box.top) + 0.5f,
                       static_cast<REAL>(box.right - box.left) - 1.f,
                       static_cast<REAL>(box.bottom - box.top) - 1.f),
                       8.f * s);
    g.DrawPath(&pen, &path);
  }
  RECT inner = box;
  inner.left += static_cast<LONG>(std::lround(12 * s));
  inner.right -= static_cast<LONG>(std::lround(10 * s));
  if (m_query.empty()) {
    DrawTextIn(g, m_searching ? L"输入关键词搜索…" : L"搜索剪贴板（点此输入）",
               inner, 12.5f * s, Gdiplus::FontStyleRegular, m_theme.sub, 200);
  } else {
    const std::wstring shown =
        m_query + (m_searching ? L"▏" : L"");
    DrawTextIn(g, shown, inner, 13.f * s, Gdiplus::FontStyleRegular,
               m_theme.text, 235);
  }
  DrawButton(g, m_clear_rect, L"清空",
             m_hover.kind == Hit::Clear, m_pressed.kind == Hit::Clear,
             !m_store.Entries().empty());
  DrawButton(g, m_close_rect, L"×", m_hover.kind == Hit::Close,
             m_pressed.kind == Hit::Close, true);
}

void ClipboardPanel::DrawFilters(Gdiplus::Graphics& g) {
  const float s = m_scale;
  for (int i = 0; i < static_cast<int>(m_filter_rects.size()); ++i) {
    const RECT& rect = m_filter_rects[i];
    const bool active = m_filter == i;
    const bool hover = m_hover.kind == Hit::Filter && m_hover.index == i;
    COLORREF base = m_theme.key_bg;
    if (active)
      base = m_theme.accent;
    else if (hover)
      base = MixColor(m_theme.key_bg, m_theme.accent, 0.16);
    bamboo_popup::FillRoundRect(g, rect, 7.f * s, base, 255);
    DrawTextIn(g, bamboo::ClipboardFilterLabel(i), rect, 12.f * s,
               active ? Gdiplus::FontStyleBold : Gdiplus::FontStyleRegular,
               active ? m_theme.back : m_theme.text, active ? 255 : 215, true);
  }
}

void ClipboardPanel::DrawRows(Gdiplus::Graphics& g) {
  const float s = m_scale;
  if (m_row_rects.empty()) {
    const bool empty = m_store.Entries().empty();
    RECT middle = m_list_rect;
    middle.top += static_cast<LONG>(std::lround(40 * s));
    middle.bottom = middle.top + static_cast<LONG>(std::lround(30 * s));
    DrawTextIn(g, empty ? L"剪贴板历史为空" : L"没有匹配的条目", middle,
               15.f * s, Gdiplus::FontStyleRegular, m_theme.sub, 230, true);
    RECT hint = {middle.left, middle.bottom + 4, middle.right,
                 middle.bottom + 4 + static_cast<LONG>(std::lround(26 * s))};
    DrawTextIn(g,
               empty ? L"复制文字或图片后会出现在这里"
                     : L"换个关键词，或切回「全部」看看",
               hint, 11.5f * s, Gdiplus::FontStyleRegular, m_theme.sub, 180,
               true);
    return;
  }
  for (int i = 0; i < static_cast<int>(m_row_rects.size()); ++i) {
    const RECT& rect = m_row_rects[i];
    const ClipboardEntry* entry = m_store.Find(RowEntryId(i));
    if (!entry)
      continue;
    const bool selected = IsSelected(entry->id);
    const bool row_hover =
        (m_hover.kind == Hit::RowBody || m_hover.kind == Hit::RowStar ||
         m_hover.kind == Hit::RowDelete) &&
        m_hover.index == i;
    COLORREF base = m_theme.key_bg;
    if (selected)
      base = MixColor(m_theme.key_bg, m_theme.accent, 0.24);
    else if (row_hover)
      base = MixColor(m_theme.key_bg, m_theme.accent, 0.10);
    bamboo_popup::FillRoundRect(g, rect, 9.f * s, base, 255);
    if (selected) {
      Gdiplus::Pen pen(bamboo_popup::ToColor(m_theme.accent, 230),
                       (std::max)(1.f, 1.3f * s));
      Gdiplus::GraphicsPath path;
      bamboo_popup::AddRoundRect(
          path,
          Gdiplus::RectF(static_cast<REAL>(rect.left) + 0.75f,
                         static_cast<REAL>(rect.top) + 0.75f,
                         static_cast<REAL>(rect.right - rect.left) - 1.5f,
                         static_cast<REAL>(rect.bottom - rect.top) - 1.5f),
                         9.f * s);
      g.DrawPath(&pen, &path);
    }
    const RECT star = StarClientRect(i);
    const RECT del = DeleteClientRect(i);
    const LONG mid = rect.top + (rect.bottom - rect.top) / 2;
    // BambooIME n20: image rows get a thumbnail; badge and text shift right.
    const bool is_image = entry->kind == ClipboardKind::Image;
    LONG badge_left = rect.left + static_cast<LONG>(std::lround(12 * s));
    if (is_image) {
      RECT placeholder = {rect.left + static_cast<LONG>(std::lround(10 * s)),
                          rect.top + static_cast<LONG>(std::lround(5 * s)),
                          rect.left + static_cast<LONG>(std::lround(62 * s)),
                          rect.bottom - static_cast<LONG>(std::lround(5 * s))};
      bamboo_popup::FillRoundRect(g, placeholder, 6.f * s, RGB(255, 255, 255),
                                  255);
      Thumbnail& image = EnsureThumbnail(entry->imageFile);
      bool drawn = false;
      if (image.bitmap) {
        Gdiplus::Bitmap bitmap(image.bitmap, nullptr);
        if (bitmap.GetLastStatus() == Gdiplus::Ok && image.width > 0 &&
            image.height > 0) {
          const float box_w = static_cast<float>(placeholder.right -
                                                 placeholder.left);
          const float box_h = static_cast<float>(placeholder.bottom -
                                                 placeholder.top);
          const float fit = (std::min)(box_w / image.width,
                                       box_h / image.height);
          const float draw_w = image.width * fit;
          const float draw_h = image.height * fit;
          const float draw_x = placeholder.left + (box_w - draw_w) / 2.f;
          const float draw_y = placeholder.top + (box_h - draw_h) / 2.f;
          Gdiplus::GraphicsState state = g.Save();
          Gdiplus::GraphicsPath clip;
          bamboo_popup::AddRoundRect(
              clip,
              Gdiplus::RectF(static_cast<REAL>(placeholder.left),
                             static_cast<REAL>(placeholder.top), box_w, box_h),
              6.f * s);
          g.SetClip(&clip);
          g.SetInterpolationMode(Gdiplus::InterpolationModeHighQualityBicubic);
          g.DrawImage(&bitmap,
                      Gdiplus::RectF(draw_x, draw_y, draw_w, draw_h));
          g.Restore(state);
          drawn = true;
        }
      }
      if (!drawn)
        DrawTextIn(g, L"图", placeholder, 12.f * s, Gdiplus::FontStyleBold,
                   m_theme.sub, 220, true);
      badge_left = rect.left + static_cast<LONG>(std::lround(70 * s));
    }
    // Kind badge.
    RECT badge = {badge_left, mid - static_cast<LONG>(std::lround(11 * s)),
                  badge_left + static_cast<LONG>(std::lround(48 * s)),
                  mid + static_cast<LONG>(std::lround(11 * s))};
    bamboo_popup::FillRoundRect(
        g, badge, 6.f * s, MixColor(m_theme.back, m_theme.accent, 0.24), 255);
    DrawTextIn(g, bamboo::ClipboardKindLabel(
                      bamboo::ClipboardDisplayKind(*entry, m_prefs)),
               badge, 11.f * s,
               Gdiplus::FontStyleBold, m_theme.accent, 255, true);
    // Main line + meta line.
    const LONG text_left = badge.right + static_cast<LONG>(std::lround(10 * s));
    const LONG text_right = star.left - static_cast<LONG>(std::lround(8 * s));
    RECT main_rect = {text_left, rect.top + static_cast<LONG>(std::lround(5 * s)),
                      text_right, mid + static_cast<LONG>(std::lround(3 * s))};
    RECT meta_rect = {text_left, mid + static_cast<LONG>(std::lround(3 * s)),
                      text_right, rect.bottom - static_cast<LONG>(std::lround(4 * s))};
    const std::wstring preview = RowPreview(i);
    DrawTextIn(g, preview, main_rect, 14.5f * s, Gdiplus::FontStyleRegular,
               m_theme.text, entry->masked ? 185 : 240);
    std::wstring meta = FormatEntryTime(entry->timestamp);
    if (is_image) {
      const std::wstring label = ImageLabelFromFile(entry->imageFile);
      meta += L" · ";
      meta += label.empty() ? std::wstring(L"图片") : label;
    }
    if (entry->masked)
      meta += L" · 内容已隐藏";
    if (entry->favorite)
      meta += L" · 已收藏";
    if (m_multi_mode && selected)
      meta += L" · 已选中";
    DrawTextIn(g, meta, meta_rect, 11.f * s, Gdiplus::FontStyleRegular,
               m_theme.sub, 215);
    // Star and delete controls.
    if (m_hover.kind == Hit::RowStar && m_hover.index == i)
      bamboo_popup::FillRoundRect(g, star, 6.f * s,
                                  MixColor(m_theme.key_bg, m_theme.accent, 0.2),
                                  255);
    if (m_hover.kind == Hit::RowDelete && m_hover.index == i)
      bamboo_popup::FillRoundRect(g, del, 6.f * s,
                                  MixColor(m_theme.key_bg, m_theme.accent, 0.2),
                                  255);
    DrawTextIn(g, entry->favorite ? L"★" : L"☆", star, 14.f * s,
               Gdiplus::FontStyleRegular,
               entry->favorite ? m_theme.accent : m_theme.sub, 235, true,
               L"Segoe UI Symbol");
    DrawTextIn(g, L"×", del, 16.f * s, Gdiplus::FontStyleRegular,
               m_hover.kind == Hit::RowDelete && m_hover.index == i
                   ? m_theme.accent
                   : m_theme.sub,
               215, true);
  }
  // Slim scroll indicator when the history overflows the visible rows.
  if (static_cast<int>(m_visible_ids.size()) >
      static_cast<int>(m_row_rects.size())) {
    const int total = static_cast<int>(m_visible_ids.size());
    const int visible = static_cast<int>(m_row_rects.size());
    const int track_h = m_list_rect.bottom - m_list_rect.top;
    const int thumb_h =
        (std::max)(static_cast<int>(std::lround(24 * s)),
                   static_cast<int>(std::lround(track_h *
                                                (visible / double(total)))));
    const int max_scroll = total - visible;
    const int top =
        m_list_rect.top +
        static_cast<int>(std::lround((track_h - thumb_h) *
                                     (max_scroll > 0
                                          ? m_scroll_offset / double(max_scroll)
                                          : 0.0)));
    RECT thumb = {m_list_rect.right - static_cast<LONG>(std::lround(4 * s)),
                  top, m_list_rect.right, top + thumb_h};
    bamboo_popup::FillRoundRect(g, thumb, 2.f * s, m_theme.sub, 120);
  }
}

void ClipboardPanel::DrawFooter(Gdiplus::Graphics& g) {
  const float s = m_scale;
  std::wstring text;
  if (!m_status.empty()) {
    text = m_status;
  } else {
    text = L"共 " + std::to_wstring(m_visible_ids.size()) + L" 条";
    if (m_filter != bamboo::kClipboardFilterAll || !m_query.empty())
      text += L" · 已筛选";
    if (m_multi_mode)
      text += L" · 已选 " + std::to_wstring(m_selected.size());
    else
      text += L" · 点击条目粘贴";
  }
  RECT text_rect = {m_footer_rect.left, m_footer_rect.top,
                    m_undo_rect.left - static_cast<LONG>(std::lround(8 * s)),
                    m_footer_rect.bottom};
  DrawTextIn(g, text, text_rect, 11.5f * s, Gdiplus::FontStyleRegular,
             m_status.empty() ? m_theme.sub : m_theme.text, 220);
  DrawButton(g, m_undo_rect, L"撤销", m_hover.kind == Hit::Undo,
             m_pressed.kind == Hit::Undo, m_store.HasUndo());
  DrawButton(g, m_multi_rect, m_multi_mode ? L"完成" : L"多选",
             m_hover.kind == Hit::Multi, m_pressed.kind == Hit::Multi, true);
}

void ClipboardPanel::InstallHooks() {
  if (s_key_hook && s_hook_owner != this)
    return;
  s_hook_owner = this;
  if (!s_key_hook) {
    s_key_hook = SetWindowsHookExW(WH_KEYBOARD_LL,
                                   &ClipboardPanel::KeyHookProc,
                                   GetModuleHandleW(nullptr), 0);
  }
  // BambooIME n20: track the latest external foreground window so a click on
  // another input field becomes the new paste target automatically.
  if (!s_foreground_hook) {
    s_foreground_hook = SetWinEventHook(
        EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, nullptr,
        &ClipboardPanel::ForegroundEventProc, 0, 0,
        WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
  }
}

void ClipboardPanel::RemoveHooks() {
  if (s_key_hook) {
    UnhookWindowsHookEx(s_key_hook);
    s_key_hook = nullptr;
  }
  if (s_foreground_hook) {
    UnhookWinEvent(s_foreground_hook);
    s_foreground_hook = nullptr;
  }
  if (s_hook_owner == this)
    s_hook_owner = nullptr;
}

LRESULT CALLBACK ClipboardPanel::KeyHookProc(int code,
                                             WPARAM wparam,
                                             LPARAM lparam) {
  ClipboardPanel* owner = s_hook_owner;
  if (code == HC_ACTION && owner && owner->m_hwnd && owner->IsVisible()) {
    const KBDLLHOOKSTRUCT* info =
        reinterpret_cast<const KBDLLHOOKSTRUCT*>(lparam);
    const bool down = wparam == WM_KEYDOWN || wparam == WM_SYSKEYDOWN;
    if (!down)
      return CallNextHookEx(nullptr, code, wparam, lparam);
    const bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
    if (owner->m_searching) {
      // BambooIME n19: while the search helper owns the keyboard the hook
      // must not touch any key.  Enter / Esc / editing are handled by the
      // helper's real EDIT control (and by the user's IME).
      return CallNextHookEx(nullptr, code, wparam, lparam);
    }
    if (info->vkCode == VK_ESCAPE) {
      PostMessageW(owner->m_hwnd, WM_CLIPBOARD_DISMISS, 0, 0);
      return 1;
    }
    if (ctrl && info->vkCode == 'F') {
      PostMessageW(owner->m_hwnd, WM_CLIPBOARD_KEY,
                   static_cast<WPARAM>(KeyMsg::ToggleSearch), 0);
      return 1;
    }
  }
  return CallNextHookEx(nullptr, code, wparam, lparam);
}

LRESULT CALLBACK ClipboardPanel::WindowProc(HWND hwnd,
                                            UINT message,
                                            WPARAM wparam,
                                            LPARAM lparam) {
  if (message == WM_NCCREATE) {
    const CREATESTRUCTW* create =
        reinterpret_cast<const CREATESTRUCTW*>(lparam);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA,
                      reinterpret_cast<LONG_PTR>(create->lpCreateParams));
    return DefWindowProcW(hwnd, message, wparam, lparam);
  }
  ClipboardPanel* self =
      reinterpret_cast<ClipboardPanel*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  if (!self)
    return DefWindowProcW(hwnd, message, wparam, lparam);
  return self->HandleMessage(message, wparam, lparam);
}

LRESULT ClipboardPanel::HandleMessage(UINT message,
                                      WPARAM wparam,
                                      LPARAM lparam) {
  const UINT search_event = ClipboardSearchEventMessage();
  if (search_event != 0 && message == search_event) {
    const HWND from = reinterpret_cast<HWND>(lparam);
    if (from && from == m_search_host)
      OnSearchHostEvent(static_cast<UINT>(wparam));
    return 0;
  }
  switch (message) {
    case WM_MOUSEACTIVATE:
      return MA_NOACTIVATE;
    case WM_DPICHANGED: {
      const UINT dpi = HIWORD(wparam);
      if (dpi)
        m_dpi = dpi;
      m_scale = m_dpi / 96.0f;
      ClearThumbnails();
      PositionWindow();
      return 0;
    }
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT paint = {};
      BeginPaint(m_hwnd, &paint);
      Paint();
      EndPaint(m_hwnd, &paint);
      return 0;
    }
    case WM_TIMER:
      if (wparam == kThemeTimer)
        OnThemeTick();
      return 0;
    case WM_CLIPBOARDUPDATE:
      OnClipboardUpdate();
      return 0;
    case WM_COPYDATA: {
      const COPYDATASTRUCT* cds =
          reinterpret_cast<const COPYDATASTRUCT*>(lparam);
      if (cds && m_search_host &&
          reinterpret_cast<HWND>(wparam) == m_search_host &&
          cds->dwData == kClipboardSearchCopyText && cds->lpData &&
          cds->cbData >= sizeof(wchar_t)) {
        std::wstring text(static_cast<const wchar_t*>(cds->lpData),
                          cds->cbData / sizeof(wchar_t));
        while (!text.empty() && text.back() == L'\0')
          text.pop_back();
        OnSearchHostText(text);
        return TRUE;
      }
      return FALSE;
    }
    case WM_CLIPBOARD_DISMISS:
      Hide();
      return 0;
    case WM_CLIPBOARD_FOREGROUND:
      HandleForegroundEvent(reinterpret_cast<HWND>(wparam));
      return 0;
    case WM_CLIPBOARD_KEY: {
      const KeyMsg kind = static_cast<KeyMsg>(wparam);
      if (kind == KeyMsg::Char) {
        AppendSearchChar(static_cast<wchar_t>(lparam));
      } else if (kind == KeyMsg::Backspace) {
        BackspaceSearch();
      } else if (kind == KeyMsg::Commit) {
        SetSearching(false);
      } else if (kind == KeyMsg::ToggleSearch) {
        SetSearching(!m_searching);
      } else if (kind == KeyMsg::Paste) {
        std::wstring text;
        if (OpenClipboard(m_hwnd)) {
          HANDLE handle = GetClipboardData(CF_UNICODETEXT);
          if (handle) {
            const wchar_t* data =
                static_cast<const wchar_t*>(GlobalLock(handle));
            if (data) {
              text = data;
              GlobalUnlock(handle);
            }
          }
          CloseClipboard();
        }
        std::wstring single;
        for (const wchar_t c : text) {
          if (c == L'\r' || c == L'\n' || c == L'\t')
            continue;
          single.push_back(c);
        }
        if (!single.empty())
          SetQuery(single);
      }
      return 0;
    }
    case WM_MOUSEMOVE: {
      EnsureMouseLeaveTracking();
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      UpdateHover(p);
      return 0;
    }
    case WM_MOUSELEAVE:
      m_tracking_mouse = false;
      if (m_hover.kind != Hit::None) {
        m_hover = Target();
        Paint();
      }
      return 0;
    case WM_LBUTTONDOWN: {
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      const Target target = HitTest(p);
      if (target.kind != Hit::None) {
        m_pressed = target;
        m_hover = target;
        Paint();
      }
      RaiseSearchHost();
      return 0;
    }
    case WM_LBUTTONUP: {
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      // BambooIME n19: no mouse capture.  ReleaseCapture() used to send
      // WM_CAPTURECHANGED synchronously and clear m_pressed before this
      // point, which is why the first click after showing did nothing.
      const Target pressed = m_pressed;
      m_pressed = Target();
      if (pressed.kind != Hit::None && pressed == HitTest(p)) {
        switch (pressed.kind) {
          case Hit::Close:
            Hide();
            break;
          case Hit::Clear:
            ClearAll();
            break;
          case Hit::Undo:
            UndoLast();
            break;
          case Hit::Multi:
            ToggleMultiSelect();
            break;
          case Hit::Search:
            SetSearching(!m_searching);
            break;
          case Hit::Filter:
            SetFilter(pressed.index);
            break;
          case Hit::RowBody:
          case Hit::RowStar:
          case Hit::RowDelete: {
            const int row = pressed.index;
            if (row < 0 || row >= static_cast<int>(m_row_rects.size()))
              break;
            const unsigned int id = RowEntryId(row);
            if (!m_store.Find(id))
              break;
            if (pressed.kind == Hit::RowStar) {
              ToggleFavorite(id);
            } else if (pressed.kind == Hit::RowDelete) {
              DeleteEntry(id);
            } else if (m_multi_mode) {
              ToggleSelected(id);
            } else {
              ActivateEntry(id);
            }
            break;
          }
          default:
            break;
        }
      } else if (m_hwnd) {
        Paint();
      }
      return 0;
    }
    case WM_RBUTTONUP:
      Hide();
      return 0;
    case WM_MOUSEWHEEL: {
      const int delta = GET_WHEEL_DELTA_WPARAM(wparam);
      if (delta != 0)
        ScrollRows(-delta / WHEEL_DELTA * 2);
      return 0;
    }
    case WM_SETCURSOR:
      if (LOWORD(lparam) == HTCLIENT) {
        SetCursor(LoadCursorW(nullptr,
                              m_hover.kind != Hit::None ? IDC_HAND : IDC_ARROW));
        return TRUE;
      }
      break;
    case WM_DESTROY:
      if (m_search_host || m_search_host_process)
        EndSearchHost(false);
      RemoveHooks();
      return 0;
    default:
      break;
  }
  return DefWindowProcW(m_hwnd, message, wparam, lparam);
}

// ---------------------------------------------------------------------------
// Preview rendering

int ClipboardPanel::RunSnapshot(const std::wstring& directory) {
  if (directory.empty())
    return 1;
  // Refuse to run against the real user profile: the panel would otherwise
  // load (and prune images beside) the live history.
  if (!HasEnv(L"BAMBOOIME_ROOT"))
    return 1;
  CreateDirectoryW(directory.c_str(), nullptr);
  // Keep the panel's own config / history files inside an isolated profile.
  SetEnvironmentVariableW(L"BAMBOOIME_ACTIVE_PROFILE", L"clipboard-snapshot");
  const std::wstring profile_dir = WeaselUserDataPath().wstring();
  CreateDirectoryW(profile_dir.c_str(), nullptr);
  UI ui;
  ClipboardPanel panel(ui);
  if (!panel.Create(nullptr))
    return 1;
  panel.m_dpi = 96;
  panel.m_scale = 1.0f;
  panel.m_width = kLogicalWidth;
  panel.m_height = kLogicalHeight;
  panel.m_filter = bamboo::kClipboardFilterAll;
  panel.m_query.clear();
  panel.m_searching = false;
  panel.m_multi_mode = false;
  panel.m_selected.clear();
  panel.m_prefs = bamboo::DefaultClipboardPrefs();
  panel.m_store = bamboo::ClipboardStore(panel.m_prefs);
  panel.m_theme = SymbolTheme();
  panel.m_theme_signature = 0;
  auto render = [&](const wchar_t* name, bool ok) -> bool {
    if (!ok)
      return false;
    Gdiplus::Bitmap bitmap(panel.m_width, panel.m_height,
                           PixelFormat32bppPARGB);
    {
      Gdiplus::Graphics graphics(&bitmap);
      panel.Draw(graphics, panel.m_width, panel.m_height);
      graphics.Flush(Gdiplus::FlushIntentionSync);
    }
    CLSID clsid;
    if (EncoderClsid(L"image/png", &clsid) < 0)
      return false;
    return bitmap.Save((directory + L"\\" + name).c_str(), &clsid, nullptr) ==
           Gdiplus::Ok;
  };
  bool ok = true;
  panel.RefreshView(true);
  ok = ok && render(L"clipboard-empty.png", true);
  // Populate a representative history.
  panel.m_store.AddText(
      L"https://github.com/BambooIME/BambooIME/blob/main/docs/README.md");
  panel.m_store.AddText(L"13800138000");
  panel.m_store.AddText(L"support@bambooime.example");
  panel.m_store.AddText(L"北京市海淀区中关村大街 1 号 3 号楼 502 室");
  panel.m_store.AddText(
      L"git commit -m \"fix: 剪贴板历史面板的首次绘制\"\r\n"
      L"git push origin main");
  panel.m_store.AddText(L"登录密码：bamboo-2026");
  const unsigned int favorite_id = 1;
  panel.m_store.ToggleFavorite(favorite_id);
  // BambooIME n20: a sample picture entry so the snapshot shows the thumbnail
  // and the image-format meta label ("· PNG" / "· JPG" / "· WEBP" ...).
  {
    Gdiplus::Bitmap sample(320, 200, PixelFormat32bppARGB);
    {
      Gdiplus::Graphics graphics(&sample);
      Gdiplus::LinearGradientBrush brush(
          Gdiplus::Point(0, 0), Gdiplus::Point(320, 200),
          Gdiplus::Color(255, 74, 156, 124),
          Gdiplus::Color(255, 28, 68, 108));
      graphics.FillRectangle(&brush, 0, 0, 320, 200);
      Gdiplus::SolidBrush sun(Gdiplus::Color(255, 255, 214, 102));
      graphics.FillEllipse(&sun, 196, 28, 88, 88);
      Gdiplus::FontFamily family(L"Microsoft YaHei UI");
      Gdiplus::Font font(&family, 26.f, Gdiplus::FontStyleBold,
                         Gdiplus::UnitPixel);
      Gdiplus::SolidBrush white(Gdiplus::Color(255, 255, 255, 255));
      graphics.DrawString(L"BambooIME", -1, &font, Gdiplus::PointF(22, 128),
                          &white);
    }
    HBITMAP preview = nullptr;
    if (sample.GetHBITMAP(Gdiplus::Color(255, 255, 255, 255), &preview) ==
            Gdiplus::Ok &&
        preview) {
      const std::wstring name = L"clip-snapshot-demo.png";
      if (SaveBitmapToPng(preview, panel.ImagePath(name)))
        panel.m_store.AddImage(name);
      DeleteObject(preview);
    }
  }
  panel.RefreshView(true);
  ok = ok && render(L"clipboard-list.png", true);
  // Search mode.
  panel.m_filter = bamboo::kClipboardFilterAll;
  panel.m_searching = true;
  panel.m_query = L"git";
  panel.RefreshView(true);
  ok = ok && render(L"clipboard-search.png", true);
  // Multi-select mode.
  panel.m_searching = false;
  panel.m_query.clear();
  panel.m_multi_mode = true;
  panel.m_selected.clear();
  panel.RefreshView(true);
  if (!panel.m_visible_ids.empty())
    panel.m_selected.push_back(panel.m_visible_ids[0]);
  if (panel.m_visible_ids.size() > 2)
    panel.m_selected.push_back(panel.m_visible_ids[2]);
  ok = ok && render(L"clipboard-select.png", true);
  // Favourites filter.
  panel.m_multi_mode = false;
  panel.m_selected.clear();
  panel.m_filter = bamboo::kClipboardFilterFavorites;
  panel.RefreshView(true);
  ok = ok && render(L"clipboard-favorites.png", true);
  panel.Destroy();
  return ok ? 0 : 1;
}

// ---------------------------------------------------------------------------
// Self-test

int ClipboardPanel::RunSelfTest() {
  TestLog log;
  if (!HasEnv(L"BAMBOOIME_ROOT")) {
    log.Check(false, L"BAMBOOIME_ROOT is required for the isolated self-test");
    log.Save();
    return 1;
  }
  const std::wstring root = EnvString(L"BAMBOOIME_ROOT");
  const std::wstring config_dir = root + L"\\selftest-clipboard";
  CreateDirectoryW(config_dir.c_str(), nullptr);
  // The panel resolves its history / image paths through the active profile;
  // point that at the isolated self-test directory for the whole run.
  SetEnvironmentVariableW(L"BAMBOOIME_ACTIVE_PROFILE", L"selftest-clipboard");
  const std::wstring config_path =
      bamboo::ClipboardConfigPath(config_dir);
  const std::wstring history_path =
      bamboo::ClipboardHistoryPath(config_dir);
  DeleteFileW(config_path.c_str());
  DeleteFileW(history_path.c_str());

  // --- settings parsing / defaults ---
  bamboo::ClipboardPrefs defaults = bamboo::LoadClipboardPrefs(config_dir);
  log.Check(defaults.enabled, L"默认开启剪贴板监听");
  log.Check(defaults.maxItems == 100, L"默认历史上限 100 条");
  log.Check(defaults.maskSensitive, L"默认隐藏敏感内容");
  log.Check(defaults.sensitiveWords == L"密码,password,口令",
            L"默认敏感关键词");
  log.Check(!defaults.singleLine, L"默认保留多行");
  log.Check(defaults.detectLinks && defaults.detectContacts &&
                defaults.detectAddress,
            L"默认开启链接/联系人/地址识别");

  {
    HANDLE file = CreateFileW(config_path.c_str(), GENERIC_WRITE, 0, nullptr,
                              CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    const char* ini =
        "[clipboard]\r\n"
        "enabled=0\r\n"
        "max_items=500\r\n"
        "mask_sensitive=0\r\n"
        "sensitive_words=secret,机密\r\n"
        "single_line=1\r\n"
        "detect_links=0\r\n"
        "detect_contacts=0\r\n"
        "detect_address=0\r\n";
    DWORD written = 0;
    if (file != INVALID_HANDLE_VALUE) {
      WriteFile(file, ini, static_cast<DWORD>(strlen(ini)), &written, nullptr);
      CloseHandle(file);
    }
  }
  bamboo::ClipboardPrefs loaded = bamboo::LoadClipboardPrefs(config_dir);
  log.Check(!loaded.enabled, L"读取 enabled=0");
  log.Check(loaded.maxItems == 500, L"读取 max_items=500");
  log.Check(!loaded.maskSensitive, L"读取 mask_sensitive=0");
  log.Check(loaded.sensitiveWords == L"secret,机密", L"读取自定义关键词");
  log.Check(loaded.singleLine, L"读取 single_line=1");
  log.Check(!loaded.detectLinks && !loaded.detectContacts &&
                !loaded.detectAddress,
            L"读取识别开关为关闭");

  bamboo::ClipboardPrefs clamped;
  clamped.maxItems = 5;
  log.Check(bamboo::NormalizeClipboardPrefs(clamped).maxItems == 20,
            L"下限钳制到 20");
  clamped.maxItems = 9999;
  log.Check(bamboo::NormalizeClipboardPrefs(clamped).maxItems == 500,
            L"上限钳制到 500");
  DeleteFileW(config_path.c_str());

  // --- classification ---
  bamboo::ClipboardPrefs prefs;
  using bamboo::ClipboardKind;
  log.Check(bamboo::ClassifyClipboardText(L"https://example.com/a?b=1", prefs) ==
                ClipboardKind::Link,
            L"识别 https 链接");
  log.Check(bamboo::ClassifyClipboardText(L"www.bambooime.example", prefs) ==
                ClipboardKind::Link,
            L"识别 www 链接");
  log.Check(bamboo::ClassifyClipboardText(L"13800138000", prefs) ==
                ClipboardKind::Phone,
            L"识别手机号");
  log.Check(bamboo::ClassifyClipboardText(L"+86 10-8888-6666", prefs) ==
                ClipboardKind::Phone,
            L"识别带分隔符的电话");
  log.Check(bamboo::ClassifyClipboardText(L"hello@example.com", prefs) ==
                ClipboardKind::Email,
            L"识别邮箱");
  log.Check(bamboo::ClassifyClipboardText(L"北京市海淀区中关村大街1号", prefs) ==
                ClipboardKind::Address,
            L"识别地址");
  log.Check(bamboo::ClassifyClipboardText(L"今天天气不错", prefs) ==
                ClipboardKind::Text,
            L"普通文本保持文本类型");
  prefs.detectLinks = false;
  log.Check(bamboo::ClassifyClipboardText(L"https://example.com", prefs) ==
                ClipboardKind::Text,
            L"关闭链接识别后链接降级为文本");
  prefs = bamboo::ClipboardPrefs();
  log.Check(bamboo::ContainsClipboardKeyword(L"我的Password是x", prefs.sensitiveWords),
            L"关键词大小写不敏感匹配");
  log.Check(!bamboo::ContainsClipboardKeyword(L"普通的一段话",
                                              prefs.sensitiveWords),
            L"普通文本不触发敏感关键词");
  log.Check(bamboo::ClipboardPreview(L"a\r\nb\tc", false) == L"a b c",
            L"预览折叠空白与换行");
  log.Check(bamboo::ClipboardPreview(L"密码123", true).find(L"密码") ==
                std::wstring::npos,
            L"敏感预览不泄露原文");
  std::wstring long_text(300, L'x');
  log.Check(bamboo::ClipboardPreview(long_text, false).size() ==
                bamboo::kClipboardPreviewChars + 1,
            L"预览过长时截断并加省略号");
  log.Check(bamboo::ClipboardPasteText(L"a\r\nb\nc\td", bamboo::ClipboardPrefs())
                == L"a\r\nb\nc\td",
            L"默认粘贴保留换行");
  bamboo::ClipboardPrefs single;
  single.singleLine = true;
  log.Check(bamboo::ClipboardPasteText(L"a\r\nb\nc\td", single) == L"a b c d",
            L"单行粘贴把换行与制表符换为空格");

  // --- store semantics ---
  bamboo::ClipboardPrefs store_prefs;
  store_prefs.maxItems = 20;
  bamboo::ClipboardStore store(store_prefs);
  log.Check(store.AddText(L"第一条") == 0, L"添加首条文本");
  store.AddText(L"https://example.com");
  log.Check(store.Entries()[0].text == L"https://example.com" &&
                store.Entries()[0].kind == ClipboardKind::Link,
            L"新条目置顶并分类为链接");
  store.AddText(L"第一条");
  log.Check(store.Entries().size() == 2 &&
                store.Entries()[0].text == L"第一条",
            L"重复文本去重并移到最前");
  log.Check(store.AddText(L"   \t\r\n ") == -1, L"纯空白文本被忽略");
  log.Check(store.AddText(L"") == -1, L"空文本被忽略");
  std::wstring huge(bamboo::kClipboardMaxTextChars + 1, L'y');
  log.Check(store.AddText(huge) == -1, L"超长文本被忽略");
  const unsigned int marked = store.Entries()[1].id;
  store.ToggleFavorite(marked);
  log.Check(store.Find(marked)->favorite, L"收藏切换");
  store.AddText(L"第二条");
  store.AddText(L"第三条");
  store.AddText(L"第四条");
  log.Check(store.Entries().size() == 5 &&
                store.Find(marked) != nullptr,
            L"收藏条目参与计数");
  for (int i = 0; i < 30; ++i)
    store.AddText(L"填充-" + std::to_wstring(i));
  log.Check(static_cast<int>(store.Entries().size()) == 20,
            L"超出上限时裁剪到 max_items");
  log.Check(store.Find(marked) != nullptr, L"裁剪时保留收藏条目");
  const unsigned int newest = store.Entries()[0].id;
  log.Check(store.Remove(newest) && store.HasUndo(), L"删除生成撤销快照");
  log.Check(store.Undo() && store.Entries()[0].id == newest,
            L"撤销恢复被删除的条目");
  log.Check(store.Clear() && store.Entries().empty(), L"清空历史");
  log.Check(store.Undo() && !store.Entries().empty(), L"撤销清空");
  log.Check(store.Save(history_path), L"历史写入磁盘");
  bamboo::ClipboardStore reloaded(store_prefs);
  log.Check(reloaded.Load(history_path), L"历史从磁盘读取");
  bool roundtrip_ok = reloaded.Entries().size() == store.Entries().size();
  for (size_t i = 0; i < store.Entries().size() && roundtrip_ok; ++i) {
    roundtrip_ok = reloaded.Entries()[i].text == store.Entries()[i].text &&
                   reloaded.Entries()[i].id == store.Entries()[i].id &&
                   reloaded.Entries()[i].kind == store.Entries()[i].kind &&
                   reloaded.Entries()[i].favorite == store.Entries()[i].favorite &&
                   reloaded.Entries()[i].masked == store.Entries()[i].masked;
  }
  log.Check(roundtrip_ok, L"历史读写往返保持一致");
  DeleteFileW(history_path.c_str());

  // --- panel capture / filtering / paste seams ---
  UI ui;
  ClipboardPanel panel(ui);
  const bool created = panel.Create(nullptr) != FALSE;
  log.Check(created, L"剪贴板面板窗口创建成功");
  if (created) {
    log.Check(panel.GetHwnd() != nullptr, L"窗口句柄有效");
    panel.m_dpi = 96;
    panel.m_scale = 1.0f;
    panel.m_width = kLogicalWidth;
    panel.m_height = kLogicalHeight;
    panel.m_prefs = bamboo::DefaultClipboardPrefs();
    panel.m_store = bamboo::ClipboardStore(panel.m_prefs);
    panel.SyncTheme();
    panel.m_filter = bamboo::kClipboardFilterAll;
    panel.m_query.clear();
    panel.m_searching = false;
    panel.m_multi_mode = false;
    panel.m_selected.clear();
    panel.RefreshView(true);
    log.Check(panel.FilteredCount() == 0, L"新面板无历史时列表为空");
    log.Check(panel.VisibleRowCount() == 0, L"无条目时不绘制行");
    panel.IngestText(L"https://example.com/doc");
    const unsigned int link_id = panel.RowEntryId(0);
    panel.IngestText(L"13800138000");
    panel.IngestText(L"hello@example.com");
    panel.IngestText(L"北京市海淀区中关村大街1号");
    panel.IngestText(L"普通文本一行");
    log.Check(panel.FilteredCount() == 5, L"捕获五条剪贴板文本");
    panel.IngestText(L"普通文本一行");
    log.Check(panel.FilteredCount() == 5, L"重复捕获不增加条目");
    log.Check(panel.Store().Entries().size() == 5, L"存储大小为 5");
    log.Check(panel.VisibleRowCount() == 5, L"可见行数为 5");
    panel.SetFilter(bamboo::kClipboardFilterLink);
    log.Check(panel.FilteredCount() == 1 && panel.RowEntryId(0) == link_id &&
                  panel.RowPreview(0).find(L"example.com") != std::wstring::npos,
            L"链接筛选只剩链接条目");
    panel.SetFilter(bamboo::kClipboardFilterPhone);
    log.Check(panel.FilteredCount() == 1, L"电话筛选");
    panel.SetFilter(bamboo::kClipboardFilterEmail);
    log.Check(panel.FilteredCount() == 1, L"邮箱筛选");
    panel.SetFilter(bamboo::kClipboardFilterAddress);
    log.Check(panel.FilteredCount() == 1, L"地址筛选");
    panel.SetFilter(bamboo::kClipboardFilterText);
    log.Check(panel.FilteredCount() == 5 &&
                  panel.RowPreview(0) == L"普通文本一行",
              L"文本筛选包含所有文本条目 + 预览文本");
    panel.SetFilter(bamboo::kClipboardFilterAll);
    log.Check(panel.FilteredCount() == 5, L"全部筛选恢复五条");
    // BambooIME n19: filters are additive labels.  A sentence that mentions a
    // link is listed by both the link filter and the text filter, while its
    // stored kind stays Text.
    panel.IngestText(L"看一下 https://example.com/doc 这个链接");
    panel.SetFilter(bamboo::kClipboardFilterLink);
    log.Check(panel.FilteredCount() == 2,
              L"链接筛选也包含含链接的句子");
    log.Check(panel.RowPreview(0).find(L"example.com") != std::wstring::npos &&
                  panel.Store().Entries()[0].kind == ClipboardKind::Text,
              L"含链接的句子仍按文本类型存储");
    panel.SetFilter(bamboo::kClipboardFilterText);
    log.Check(panel.FilteredCount() == 6, L"文本筛选包含全部文本条目");
    panel.SetFilter(bamboo::kClipboardFilterAll);
    panel.DeleteEntry(panel.RowEntryId(0));
    log.Check(panel.FilteredCount() == 5, L"移除多标签测试条目");

    // Search.
    panel.SetSearching(true);
    log.Check(panel.Searching(), L"进入搜索输入状态");
    panel.AppendSearchChar(L'g');
    panel.AppendSearchChar(L'i');
    panel.AppendSearchChar(L't');
    log.Check(panel.Query() == L"git" && panel.FilteredCount() == 0,
            L"搜索无匹配时结果为空");
    panel.BackspaceSearch();
    panel.BackspaceSearch();
    panel.BackspaceSearch();
    log.Check(panel.Query().empty() && panel.FilteredCount() == 5,
            L"退格清空搜索恢复全部");
    panel.SetQuery(L"138");
    log.Check(panel.FilteredCount() == 1, L"按数字搜索手机号");
    panel.SetQuery(L"北京市");
    log.Check(panel.FilteredCount() == 1, L"按中文搜索地址");
    panel.SetQuery(L"");
    panel.SetSearching(false);

    // Masking.
    panel.IngestText(L"我的密码是 bamboo-123");
    log.Check(panel.FilteredCount() == 6, L"捕获含敏感关键词的文本");
    log.Check(panel.RowPreview(0).find(L"bamboo-123") == std::wstring::npos,
            L"敏感条目预览被隐藏");
    std::wstring injected;
    int inject_calls = 0;
    panel.SetInjector([&](const std::wstring& text) {
      injected = text;
      ++inject_calls;
      return true;
    });
    HWND fake_target = reinterpret_cast<HWND>(static_cast<LONG_PTR>(0x1234));
    panel.SetCommitTargetForTest(fake_target);
    panel.SetTargetProbe([](HWND) { return true; });
    log.Check(panel.ActivateEntry(panel.RowEntryId(0)) && inject_calls == 1,
            L"点击敏感条目触发粘贴");
    log.Check(injected == L"我的密码是 bamboo-123",
            L"粘贴输出原始未脱敏文本");

    // A single mouse click (down then up on the same row) pastes immediately:
    // the capture change between the two must not drop the pending target.
    {
      const RECT row = panel.RowClientRect(0);
      const LPARAM point = MAKELPARAM((row.left + row.right) / 2,
                                     (row.top + row.bottom) / 2);
      const int before = inject_calls;
      panel.HandleMessage(WM_LBUTTONDOWN, 0, point);
      panel.HandleMessage(WM_LBUTTONUP, 0, point);
      log.Check(inject_calls == before + 1, L"单击条目一次即触发粘贴");
    }

    // BambooIME n20: the paste target follows the latest external foreground
    // window.  The provider seam simulates the user clicking another input box
    // while the panel stays open.
    {
      HWND fake_other = reinterpret_cast<HWND>(static_cast<LONG_PTR>(0x2345));
      HWND provider_target = fake_target;
      panel.SetForegroundProviderForTest([&]() { return provider_target; });
      panel.SetCommitTargetForTest(fake_target);
      HWND probed = nullptr;
      panel.SetTargetProbe([&](HWND hwnd) {
        probed = hwnd;
        return true;
      });
      provider_target = fake_other;
      const int before_switch = inject_calls;
      log.Check(panel.ActivateEntry(panel.RowEntryId(0)) &&
                    inject_calls == before_switch + 1,
                L"切换到新的输入框后无需重开面板即可粘贴");
      log.Check(probed == fake_other && panel.CommitTarget() == fake_other,
                L"粘贴目标跟随最新的前台输入框");
      panel.SetForegroundProviderForTest(nullptr);
      panel.SetCommitTargetForTest(fake_target);
      panel.SetTargetProbe([](HWND) { return true; });
      // Own-process windows never become the paste target.
      panel.HandleForegroundEvent(panel.m_hwnd);
      log.Check(panel.CommitTarget() == fake_target,
                L"本进程窗口不会成为粘贴目标");
      HWND tray = FindWindowW(L"Shell_TrayWnd", nullptr);
      if (tray) {
        panel.HandleForegroundEvent(tray);
        log.Check(panel.CommitTarget() == tray,
                  L"其他进程的前台窗口成为新粘贴目标");
      }
      panel.SetCommitTargetForTest(fake_target);
      panel.SetForegroundProviderForTest(nullptr);
    }

    // Focus loss refuses the paste.
    panel.SetForegroundProviderForTest([&]() { return fake_target; });
    panel.SetTargetProbe([](HWND) { return false; });
    const unsigned int text_id = panel.RowEntryId(1);
    const int before_refusal = inject_calls;
    log.Check(!panel.ActivateEntry(text_id) && inject_calls == before_refusal,
            L"目标失焦时拒绝粘贴");
    log.Check(panel.Status().find(L"未获得焦点") != std::wstring::npos,
            L"失焦给出可读状态");
    panel.SetTargetProbe([](HWND) { return true; });

    // Single-line mode transforms the pasted text.
    panel.IngestText(L"first\r\nsecond\nthird");
    panel.ReloadPreferences();
    bamboo::ClipboardPrefs one_line = panel.Preferences();
    one_line.singleLine = true;
    panel.m_prefs = one_line;
    panel.m_store.SetPrefs(one_line);
    panel.RefreshView(false);
    panel.SetCommitTargetForTest(fake_target);
    log.Check(panel.ActivateEntry(panel.RowEntryId(0)) &&
                  inject_calls == before_refusal + 1 &&
                  injected == L"first second third",
              L"单行模式粘贴把换行转成空格");
    one_line.singleLine = false;
    panel.m_prefs = one_line;
    panel.m_store.SetPrefs(one_line);
    panel.RefreshView(false);
    panel.SetForegroundProviderForTest(nullptr);

    // Favourite filter + toggle.
    log.Check(panel.ToggleFavorite(panel.RowEntryId(0)), L"收藏切换成功");
    panel.SetFilter(bamboo::kClipboardFilterFavorites);
    log.Check(panel.FilteredCount() == 1, L"收藏筛选只剩一条");
    panel.SetFilter(bamboo::kClipboardFilterAll);

    // Delete + undo.
    const int before_delete = panel.FilteredCount();
    const unsigned int delete_id = panel.RowEntryId(0);
    log.Check(panel.DeleteEntry(delete_id) &&
                  panel.FilteredCount() == before_delete - 1,
              L"删除条目后列表少一条");
    log.Check(panel.UndoLast() && panel.FilteredCount() == before_delete &&
                  panel.RowEntryId(0) == delete_id,
              L"撤销恢复删除的条目到原位置");

    // Multi-select + delete.
    panel.ToggleMultiSelect();
    log.Check(panel.MultiSelect(), L"进入多选模式");
    const unsigned int sel_a = panel.RowEntryId(0);
    const unsigned int sel_b = panel.RowEntryId(1);
    log.Check(panel.ToggleSelected(sel_a) && panel.ToggleSelected(sel_b) &&
                  panel.SelectedCount() == 2,
              L"多选两条");
    log.Check(panel.DeleteSelected() &&
                  panel.FilteredCount() == before_delete - 2 &&
                  !panel.MultiSelect(),
              L"多选删除两条并退出多选");
    log.Check(panel.UndoLast() && panel.FilteredCount() == before_delete,
              L"多选删除可一次撤销");
    panel.ToggleMultiSelect();
    panel.ToggleMultiSelect();

    // Clear + undo.
    log.Check(panel.ClearAll() && panel.FilteredCount() == 0,
              L"清空所有历史");
    log.Check(panel.UndoLast() && panel.FilteredCount() == before_delete,
              L"撤销清空");

    // Image entries (store + paste seam only; never touches the real
    // clipboard).
    const std::wstring image_dir = panel.ImageDir();
    CreateDirectoryW(image_dir.c_str(), nullptr);
    const std::wstring image_file = L"selftest-clip.png";
    {
      Gdiplus::Bitmap bitmap(96, 64, PixelFormat32bppPARGB);
      Gdiplus::Graphics graphics(&bitmap);
      graphics.Clear(Gdiplus::Color(255, 111, 174, 143));
      CLSID clsid;
      if (EncoderClsid(L"image/png", &clsid) >= 0)
        bitmap.Save((image_dir + L"\\" + image_file).c_str(), &clsid, nullptr);
    }
    panel.IngestImage(image_file);
    log.Check(panel.Store().Entries()[0].kind == ClipboardKind::Image,
            L"图片条目置顶并标记为图片");
    log.Check(panel.RowPreview(0) == L"图片", L"图片条目预览为「图片」");
    std::wstring pasted_image;
    panel.SetImagePasteSeam([&](const std::wstring& file) {
      pasted_image = file;
      return true;
    });
    panel.SetCommitTargetForTest(fake_target);
    log.Check(panel.ActivateEntry(panel.RowEntryId(0)) &&
                  pasted_image == image_dir + L"\\" + image_file,
              L"图片条目触发图片粘贴并传入正确文件路径");
    panel.SetFilter(bamboo::kClipboardFilterImage);
    log.Check(panel.FilteredCount() == 1, L"图片筛选");
    panel.SetFilter(bamboo::kClipboardFilterAll);
    panel.DeleteEntry(panel.RowEntryId(0));
    panel.UndoLast();

    // --- BambooIME n20: multi-format image capture, thumbnails, limits ---
    {
      const std::wstring fixture_dir =
          root + L"\\selftest-clipboard\\fixtures";
      CreateDirectoryW(fixture_dir.c_str(), nullptr);
      CLSID png_clsid = {}, jpg_clsid = {}, gif_clsid = {}, bmp_clsid = {},
            tif_clsid = {};
      const bool encoder_ok =
          EncoderClsid(L"image/png", &png_clsid) >= 0 &&
          EncoderClsid(L"image/jpeg", &jpg_clsid) >= 0 &&
          EncoderClsid(L"image/gif", &gif_clsid) >= 0 &&
          EncoderClsid(L"image/bmp", &bmp_clsid) >= 0 &&
          EncoderClsid(L"image/tiff", &tif_clsid) >= 0;
      const wchar_t* names[] = {L"fixture.png", L"fixture.jpg",
                                L"fixture.gif", L"fixture.bmp",
                                L"fixture.tif"};
      const CLSID* clsids[] = {&png_clsid, &jpg_clsid, &gif_clsid, &bmp_clsid,
                               &tif_clsid};
      const ClipboardImageFormat formats[] = {
          ClipboardImageFormat::Png, ClipboardImageFormat::Jpeg,
          ClipboardImageFormat::Gif, ClipboardImageFormat::Bmp,
          ClipboardImageFormat::Tiff};
      bool encoded = encoder_ok;
      std::vector<std::wstring> paths;
      if (encoder_ok) {
        for (int i = 0; i < 5; ++i) {
          Gdiplus::Bitmap bitmap(120, 80, PixelFormat32bppARGB);
          {
            Gdiplus::Graphics graphics(&bitmap);
            Gdiplus::SolidBrush back(
                Gdiplus::Color(255, 60 + i * 24, 128, 168));
            graphics.FillRectangle(&back, 0, 0, 120, 80);
            Gdiplus::SolidBrush sun(Gdiplus::Color(255, 250, 210, 90));
            graphics.FillEllipse(&sun, 30, 14, 52, 52);
          }
          const std::wstring path = fixture_dir + L"\\" + names[i];
          DeleteFileW(path.c_str());
          if (bitmap.Save(path.c_str(), clsids[i], nullptr) != Gdiplus::Ok) {
            encoded = false;
            continue;
          }
          paths.push_back(path);
        }
      }
      log.Check(encoded, L"生成 PNG/JPG/GIF/BMP/TIF 测试图片");
      bool detected = encoded;
      for (int i = 0; i < 5 && detected; ++i)
        detected =
            DetectImageFileFormat(fixture_dir + L"\\" + names[i]) == formats[i];
      log.Check(detected, L"按文件内容识别五种图片格式");

      panel.SetFilter(bamboo::kClipboardFilterImage);
      const int images_before = panel.FilteredCount();
      panel.SetFilter(bamboo::kClipboardFilterAll);
      const int before_ingest = panel.FilteredCount();
      log.Check(panel.IngestImageFilesForTest(paths) == 5 &&
                    panel.FilteredCount() == before_ingest + 5,
                L"五种格式的图片都进入剪贴板历史");
      panel.SetFilter(bamboo::kClipboardFilterImage);
      log.Check(panel.FilteredCount() == images_before + 5,
                L"图片文件出现在「图片」分类");
      bool thumbs = true;
      std::vector<std::wstring> stored_exts;
      for (int i = 0; i < 5; ++i) {
        const ClipboardEntry* entry = panel.Store().Find(panel.RowEntryId(i));
        if (!entry || entry->kind != ClipboardKind::Image) {
          thumbs = false;
          continue;
        }
        int w = 0, h = 0;
        if (!panel.ThumbnailForTest(entry->imageFile, &w, &h) || w <= 0 ||
            h <= 0)
          thumbs = false;
        const size_t dot = entry->imageFile.rfind(L'.');
        if (dot != std::wstring::npos)
          stored_exts.push_back(entry->imageFile.substr(dot + 1));
      }
      log.Check(thumbs, L"五种格式的图片都能解码并生成缩略图");
      std::sort(stored_exts.begin(), stored_exts.end());
      const std::vector<std::wstring> expected_exts = {L"bmp", L"gif", L"jpg",
                                                        L"png", L"tif"};
      log.Check(stored_exts == expected_exts, L"图片条目保留原始扩展名");

      // WebP: bundled libwebp, outside GDI+.
      {
        const int w = 64, h = 40;
        std::vector<unsigned char> rgba(static_cast<size_t>(w) * h * 4);
        for (int y = 0; y < h; ++y) {
          for (int x = 0; x < w; ++x) {
            unsigned char* p = &rgba[(static_cast<size_t>(y) * w + x) * 4];
            p[0] = static_cast<unsigned char>(x * 4);
            p[1] = static_cast<unsigned char>(y * 6);
            p[2] = 190;
            p[3] = 255;
          }
        }
        uint8_t* output = nullptr;
        const size_t out_size =
            WebPEncodeLosslessRGBA(rgba.data(), w, h, w * 4, &output);
        const std::wstring webp_path = fixture_dir + L"\\fixture.webp";
        const bool webp_saved =
            out_size > 0 && output != nullptr &&
            WriteFileBytes(webp_path, output, out_size);
        if (output)
          WebPFree(output);
        log.Check(webp_saved &&
                      DetectImageFileFormat(webp_path) ==
                          ClipboardImageFormat::Webp,
                  L"生成并识别 WebP 图片");
        const int before_webp = panel.FilteredCount();
        log.Check(panel.IngestImageFilesForTest({webp_path}) == 1 &&
                      panel.FilteredCount() == before_webp + 1,
                  L"WebP 图片进入「图片」分类");
        const ClipboardEntry* webp_entry =
            panel.Store().Find(panel.RowEntryId(0));
        int tw = 0, th = 0;
        log.Check(webp_entry &&
                      webp_entry->imageFile.find(L".webp") !=
                          std::wstring::npos &&
                      panel.ThumbnailForTest(webp_entry->imageFile, &tw, &th) &&
                      tw > 0 && th > 0,
                  L"WebP 条目生成缩略图");
      }
      // Oversized files are rejected with a readable status.
      {
        const std::wstring big_path = fixture_dir + L"\\too-big.png";
        HANDLE file = CreateFileW(big_path.c_str(), GENERIC_WRITE, 0, nullptr,
                                  CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL,
                                  nullptr);
        bool made = false;
        if (file != INVALID_HANDLE_VALUE) {
          LARGE_INTEGER size;
          size.QuadPart = 21LL * 1024 * 1024;
          made = SetFilePointerEx(file, size, nullptr, FILE_BEGIN) != FALSE &&
                 SetEndOfFile(file) != FALSE;
          CloseHandle(file);
        }
        const int before_big = panel.FilteredCount();
        log.Check(made && panel.IngestImageFilesForTest({big_path}) == 0 &&
                      panel.FilteredCount() == before_big,
                  L"超过 20 MB 的图片不加入历史");
        log.Check(panel.Status().find(L"20 MB") != std::wstring::npos,
                  L"超限图片给出状态提示");
        DeleteFileW(big_path.c_str());
      }
      // Non-image files are ignored.
      {
        const std::wstring junk_path = fixture_dir + L"\\not-an-image.txt";
        const char* junk = "not an image";
        WriteFileBytes(junk_path, junk, strlen(junk));
        const int before_junk = panel.FilteredCount();
        log.Check(panel.IngestImageFilesForTest({junk_path}) == 0 &&
                      panel.FilteredCount() == before_junk,
                  L"非图片文件不会进入图片分类");
        DeleteFileW(junk_path.c_str());
      }
      // At most 10 pictures per copy.
      {
        const std::wstring one = fixture_dir + L"\\fixture.png";
        std::vector<std::wstring> many(12, one);
        panel.m_status.clear();
        log.Check(panel.IngestImageFilesForTest(many) == 10,
                  L"一次复制最多保存 10 张图片");
        log.Check(panel.Status().find(L"10 张") != std::wstring::npos,
                  L"达到一次复制上限时给出状态提示");
      }
      panel.SetFilter(bamboo::kClipboardFilterAll);
      panel.ClearAll();
      log.Check(panel.FilteredCount() == 0, L"清空图片测试条目");
    }

    // Scroll window: add enough entries to overflow.
    for (int i = 0; i < 12; ++i)
      panel.IngestText(L"scroll-item-" + std::to_wstring(i));
    log.Check(panel.VisibleRowCount() < panel.FilteredCount(),
              L"条目超过一屏时只显示部分行");
    panel.ScrollRows(1);
    log.Check(panel.ScrollOffset() == 1, L"滚轮向下滚动一行");
    panel.ScrollRows(-1);
    log.Check(panel.ScrollOffset() == 0, L"滚轮回滚");

    // History persistence through the panel path.
    panel.IngestText(L"persist-me");
    bamboo::ClipboardStore persisted_store(panel.m_prefs);
    log.Check(persisted_store.Load(panel.HistoryPath()) &&
                  !persisted_store.Entries().empty() &&
                  persisted_store.Entries()[0].text == L"persist-me",
              L"面板写入的历史文件可被重新读取");

    // Theme switch does not break layout.
    panel.SyncTheme();
    panel.UpdateLayout();
    log.Check(panel.m_list_rect.bottom > panel.m_list_rect.top &&
                  panel.m_footer_rect.bottom <= panel.m_height,
              L"主题同步后布局保持有效");
    const std::wstring panel_history = panel.HistoryPath();
    panel.Destroy();
    DeleteFileW(panel_history.c_str());
  }

  DeleteFileW(history_path.c_str());
  log.Save();
  return log.failures == 0 ? 0 : 1;
}

int RunBambooClipboardCommand(const wchar_t* command) {
  if (!command)
    return -1;
  std::wstring text(command);
  const size_t start = text.find_first_not_of(L" \t");
  if (start == std::wstring::npos)
    return -1;
  const size_t end = text.find_last_not_of(L" \t");
  text = text.substr(start, end - start + 1);
  size_t space = text.find_first_of(L" \t");
  const std::wstring verb =
      (space == std::wstring::npos) ? text : text.substr(0, space);
  std::wstring rest =
      (space == std::wstring::npos) ? std::wstring() : text.substr(space + 1);
  const size_t r0 = rest.find_first_not_of(L" \t");
  const size_t r1 = rest.find_last_not_of(L" \t");
  rest = (r0 == std::wstring::npos) ? std::wstring()
                                    : rest.substr(r0, r1 - r0 + 1);
  if (_wcsicmp(verb.c_str(), L"/clipboard-selftest") == 0)
    return ClipboardPanel::RunSelfTest();
  if (_wcsicmp(verb.c_str(), L"/clipboard-snapshot") == 0)
    return ClipboardPanel::RunSnapshot(rest);
  return -1;
}

}  // namespace weasel
