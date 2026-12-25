#include "stdafx.h"
#include "HandwritingPanel.h"

#include "BambooPopup.h"
#include "StatusBarTheme.h"

#include <BambooMenu.h>
#include <WeaselUtility.h>
#include <gdiplus.h>
#include <windowsx.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <fstream>
#include <string>
#include <utility>
#include <vector>

#pragma comment(lib, "gdiplus.lib")

namespace weasel {

using Gdiplus::REAL;
using namespace weasel::symbol_theme_detail;

const UINT HandwritingPanel::WM_HANDWRITING_DISMISS;
const UINT HandwritingPanel::WM_HANDWRITING_ESCAPE;
const UINT_PTR HandwritingPanel::kRecognitionTimer;
const UINT_PTR HandwritingPanel::kThemeTimer;
const UINT HandwritingPanel::kThemePollMs;

HandwritingPanel* HandwritingPanel::s_hook_owner = nullptr;
HHOOK HandwritingPanel::s_key_hook = nullptr;

namespace {

constexpr wchar_t kWindowClass[] = L"BambooIMEHandwritingPanel";
constexpr int kColumns = 4;
constexpr int kMargin = 14;
constexpr int kHeaderHeight = 36;
constexpr int kFooterHeight = 22;
constexpr int kBodyGap = 10;
constexpr int kCellGap = 8;
constexpr int kDesiredCanvasHeight = 300;
constexpr int kDesiredRowHeight = 56;
constexpr int kMinRowHeight = 38;
constexpr int kMinCanvasHeight = 170;

std::wstring ModuleDirectory() {
  wchar_t path[MAX_PATH] = {0};
  const DWORD n = GetModuleFileNameW(nullptr, path, _countof(path));
  if (!n || n >= _countof(path))
    return std::wstring();
  std::wstring dir(path, n);
  const size_t slash = dir.find_last_of(L"\\/");
  return slash == std::wstring::npos ? std::wstring() : dir.substr(0, slash);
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

std::wstring JoinPath(const std::wstring& directory, const wchar_t* name) {
  if (directory.empty())
    return name;
  if (directory.back() == L'\\' || directory.back() == L'/')
    return directory + name;
  return directory + L"\\" + name;
}

bool Inside(const RECT& rect, POINT p) {
  return p.x >= rect.left && p.x < rect.right && p.y >= rect.top &&
         p.y < rect.bottom;
}

int WidthOf(const RECT& rect) {
  return rect.right - rect.left;
}

int HeightOf(const RECT& rect) {
  return rect.bottom - rect.top;
}

void DrawCenteredText(Gdiplus::Graphics& g,
                      const std::wstring& text,
                      const RECT& rect,
                      float size,
                      int style,
                      COLORREF color,
                      BYTE alpha = 255,
                      bool ellipsis = true) {
  if (text.empty() || rect.right <= rect.left || rect.bottom <= rect.top)
    return;
  Gdiplus::FontFamily families[] = {Gdiplus::FontFamily(L"Microsoft YaHei UI"),
                                    Gdiplus::FontFamily(L"Segoe UI")};
  Gdiplus::FontFamily* family = &families[0];
  for (Gdiplus::FontFamily& candidate : families) {
    if (candidate.IsAvailable()) {
      family = &candidate;
      break;
    }
  }
  Gdiplus::Font font(family, size, style, Gdiplus::UnitPixel);
  Gdiplus::StringFormat format;
  format.SetAlignment(Gdiplus::StringAlignmentCenter);
  format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
  format.SetTrimming(ellipsis ? Gdiplus::StringTrimmingEllipsisCharacter
                              : Gdiplus::StringTrimmingNone);
  Gdiplus::RectF layout(static_cast<REAL>(rect.left),
                        static_cast<REAL>(rect.top),
                        static_cast<REAL>(rect.right - rect.left),
                        static_cast<REAL>(rect.bottom - rect.top));
  Gdiplus::SolidBrush brush(bamboo_popup::ToColor(color, alpha));
  g.DrawString(text.c_str(), static_cast<INT>(text.size()), &font, layout,
               &format, &brush);
}

void DrawLeftText(Gdiplus::Graphics& g,
                  const std::wstring& text,
                  const RECT& rect,
                  float size,
                  int style,
                  COLORREF color,
                  BYTE alpha = 255) {
  if (text.empty() || rect.right <= rect.left || rect.bottom <= rect.top)
    return;
  Gdiplus::FontFamily families[] = {Gdiplus::FontFamily(L"Microsoft YaHei UI"),
                                    Gdiplus::FontFamily(L"Segoe UI")};
  Gdiplus::FontFamily* family = &families[0];
  if (!family->IsAvailable())
    family = &families[1];
  Gdiplus::Font font(family, size, style, Gdiplus::UnitPixel);
  Gdiplus::StringFormat format;
  format.SetAlignment(Gdiplus::StringAlignmentNear);
  format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
  format.SetTrimming(Gdiplus::StringTrimmingEllipsisCharacter);
  format.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
  Gdiplus::RectF layout(static_cast<REAL>(rect.left),
                        static_cast<REAL>(rect.top),
                        static_cast<REAL>(rect.right - rect.left),
                        static_cast<REAL>(rect.bottom - rect.top));
  Gdiplus::SolidBrush brush(bamboo_popup::ToColor(color, alpha));
  g.DrawString(text.c_str(), static_cast<INT>(text.size()), &font, layout,
               &format, &brush);
}

// `target` is the text window bound when the writing session started.  It must
// still be the foreground window at the instant the keystrokes are queued; a
// successful SendInput only means the events were accepted for that target.
bool InjectUnicodeText(const std::wstring& text, HWND target) {
  if (text.empty() || !target || GetForegroundWindow() != target)
    return false;
  std::vector<INPUT> input;
  input.reserve(text.size() * 2);
  for (wchar_t ch : text) {
    INPUT down;
    ZeroMemory(&down, sizeof(down));
    down.type = INPUT_KEYBOARD;
    down.ki.wScan = ch;
    down.ki.dwFlags = KEYEVENTF_UNICODE;
    input.push_back(down);
    INPUT up = down;
    up.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
    input.push_back(up);
  }
  const UINT sent =
      SendInput(static_cast<UINT>(input.size()), input.data(), sizeof(INPUT));
  return sent == input.size();
}

int EncoderClsid(const WCHAR* mime, CLSID* clsid) {
  UINT count = 0;
  UINT bytes = 0;
  Gdiplus::GetImageEncodersSize(&count, &bytes);
  if (!bytes)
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
        EnvString(L"BAMBOOIME_HANDWRITING_SELFTEST_LOG");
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
      const std::string utf8 = [&]() {
        const int size = WideCharToMultiByte(CP_UTF8, 0, report.c_str(),
                                             static_cast<int>(report.size()),
                                             nullptr, 0, nullptr, nullptr);
        std::string out(size > 0 ? size : 0, '\0');
        if (size > 0)
          WideCharToMultiByte(CP_UTF8, 0, report.c_str(),
                              static_cast<int>(report.size()), &out[0], size,
                              nullptr, nullptr);
        return out;
      }();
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

std::wstring InstallDirOrModule(const std::wstring& install_dir) {
  return install_dir.empty() ? ModuleDirectory() : install_dir;
}

}  // namespace

HandwritingPanel::HandwritingPanel(UI& ui) : m_ui(ui) {}

HandwritingPanel::~HandwritingPanel() { Destroy(); }

BOOL HandwritingPanel::Create(HWND owner, const std::wstring& install_dir) {
  if (m_hwnd)
    return TRUE;
  if (!bamboo_menu::GdiplusToken())
    return FALSE;
  m_install_dir = InstallDirOrModule(install_dir);
  HINSTANCE instance = GetModuleHandleW(nullptr);
  WNDCLASSEXW wc = {sizeof(wc)};
  if (!GetClassInfoExW(instance, kWindowClass, &wc)) {
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = &HandwritingPanel::WindowProc;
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
  SetWindowLongPtrW(m_hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(this));
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  m_scale = m_dpi / 96.0f;
  ReloadPreferences();
  m_engine_error.clear();
  m_engine.Initialize(m_install_dir, &m_engine_error);
  SyncTheme();
  return TRUE;
}

void HandwritingPanel::Destroy() {
  RemoveHooks();
  if (m_hwnd) {
    KillTimer(m_hwnd, kRecognitionTimer);
    KillTimer(m_hwnd, kThemeTimer);
    HWND hwnd = m_hwnd;
    m_hwnd = nullptr;
    DestroyWindow(hwnd);
  }
  m_engine.Release();
  m_engine_error.clear();
  m_install_dir.clear();
  m_strokes.clear();
  m_active_stroke.clear();
  m_candidates.clear();
  m_status.clear();
  m_drawing = false;
  m_recognizing = false;
  m_has_ink = false;
}

bool HandwritingPanel::IsVisible() const {
  return m_hwnd && IsWindowVisible(m_hwnd);
}

bool HandwritingPanel::EngineReady() const { return m_engine.IsReady(); }

void HandwritingPanel::ReloadPreferences() {
  const std::wstring config_dir = WeaselUserDataPath().wstring();
  m_prefs = LoadHandwritingPrefs(m_install_dir, config_dir);
  m_candidate_cols = kColumns;
  m_candidate_rows =
      (std::max)(1, (m_prefs.candidateCount + kColumns - 1) / kColumns);
}

void HandwritingPanel::ShowAt(const RECT& anchor_screen_rect) {
  if (!m_hwnd)
    return;
  m_anchor = anchor_screen_rect;
  m_dpi = bamboo_popup::DpiForRectCompat(anchor_screen_rect);
  m_scale = m_dpi / 96.0f;
  ReloadPreferences();
  if (!m_engine.IsReady()) {
    m_engine.Release();
    m_engine_error.clear();
    m_engine.Initialize(m_install_dir, &m_engine_error);
  }
  SyncTheme();
  m_strokes.clear();
  m_active_stroke.clear();
  m_candidates.clear();
  m_status.clear();
  m_drawing = false;
  m_recognizing = false;
  m_has_ink = false;
  m_hover_candidate = m_pressed_candidate = -1;
  m_hover_clear = m_pressed_clear = false;
  m_hover_close = m_pressed_close = false;
  m_tracking_mouse = false;
  // Bind the text caret's window for this writing session.  The board itself
  // never activates, so a normal open from the triangle menu leaves the
  // input application in the foreground.
  m_commit_target = GetForegroundWindow();
  PositionWindow();
  InstallHooks();
  SetTimer(m_hwnd, kThemeTimer, kThemePollMs, nullptr);
  Paint();
}

void HandwritingPanel::PositionWindow() {
  const float s = m_scale;
  const RECT work = bamboo_popup::WorkAreaForRect(m_anchor);
  const int margin = static_cast<int>(std::lround(4.f * s));
  const int gap = static_cast<int>(std::lround(6.f * s));
  const int work_w = WidthOf(work);
  const int work_h = HeightOf(work);
  const int rows_gap = (std::max)(0, m_candidate_rows - 1) * kCellGap;
  const int body = kDesiredCanvasHeight + kBodyGap +
                   m_candidate_rows * kDesiredRowHeight + rows_gap;
  int width = static_cast<int>(std::lround(608.f * s));
  int height = static_cast<int>(
      std::lround((2.f * kMargin + kHeaderHeight + 12 + body + kFooterHeight +
                   kBodyGap) *
                  s));
  width = (std::min)(width, (std::max)(200, work_w - 2 * margin));
  height = (std::min)(height, (std::max)(220, work_h - 2 * margin));
  m_width = (std::max)(280, width);
  m_height = (std::max)(300, height);
  UpdateLayout();
  int x = m_anchor.right - m_width;
  int y = m_anchor.top - gap - m_height;
  x = bamboo_popup::ClampInt(x, work.left + margin,
                             work.right - margin - m_width);
  y = bamboo_popup::ClampInt(y, work.top + margin,
                             work.bottom - margin - m_height);
  SetWindowPos(m_hwnd, HWND_TOPMOST, x, y, m_width, m_height,
               SWP_NOACTIVATE | SWP_SHOWWINDOW);
}

void HandwritingPanel::Hide() {
  if (!m_hwnd)
    return;
  KillTimer(m_hwnd, kRecognitionTimer);
  KillTimer(m_hwnd, kThemeTimer);
  RemoveHooks();
  m_drawing = false;
  m_recognizing = false;
  m_active_stroke.clear();
  m_pressed_candidate = -1;
  m_pressed_clear = false;
  m_pressed_close = false;
  m_hover_candidate = -1;
  m_hover_clear = false;
  m_hover_close = false;
  m_tracking_mouse = false;
  m_commit_target = nullptr;
  if (GetCapture() == m_hwnd)
    ReleaseCapture();
  if (IsWindowVisible(m_hwnd))
    ShowWindow(m_hwnd, SW_HIDE);
}

void HandwritingPanel::RequestDismiss() {
  if (m_hwnd)
    PostMessageW(m_hwnd, WM_HANDWRITING_DISMISS, 0, 0);
}

bool HandwritingPanel::SyncTheme() {
  using namespace bamboo_statusbar_theme;
  const ColorMode mode = LoadColorMode(ConfigFilePath());
  const Palette palette = ResolvePalette(m_ui.style(), mode);
  const unsigned long long signature = PaletteSignature(palette);
  if (signature == m_theme_signature) {
    m_theme = palette.popup;
    return false;
  }
  m_theme = palette.popup;
  m_theme_signature = signature;
  return true;
}

void HandwritingPanel::ApplyThemeAndLayout() {
  SyncTheme();
  UpdateLayout();
  if (m_hwnd)
    Paint();
}

void HandwritingPanel::UpdateLayout() {
  const float s = m_scale;
  const int pad = static_cast<int>(std::lround(kMargin * s));
  const int header_h = static_cast<int>(std::lround(kHeaderHeight * s));
  const int footer_h = static_cast<int>(std::lround(kFooterHeight * s));
  const int gap = static_cast<int>(std::lround(kCellGap * s));
  const int body_gap = static_cast<int>(std::lround(kBodyGap * s));
  m_candidate_gap = gap;
  m_candidate_cols = kColumns;
  m_header_rect = {pad, pad, m_width - pad, pad + header_h};
  const int close_w =
      (std::min)(header_h, static_cast<int>(std::lround(40.f * s)));
  const int clear_w = static_cast<int>(std::lround(68.f * s));
  m_close_rect = {m_width - pad - close_w, pad, m_width - pad, pad + header_h};
  m_clear_rect = {m_close_rect.left - gap - clear_w, pad,
                  m_close_rect.left - gap, pad + header_h};
  m_title_rect = {pad + static_cast<int>(std::lround(4.f * s)), pad,
                  m_clear_rect.left - gap, pad + header_h};
  const int footer_bottom = m_height - pad;
  m_footer_rect = {pad, footer_bottom - footer_h, m_width - pad,
                   footer_bottom};
  const int body_top = m_header_rect.bottom + static_cast<int>(std::lround(12.f * s));
  const int body_bottom = m_footer_rect.top - static_cast<int>(std::lround(8.f * s));
  const int rows = (std::max)(1, m_candidate_rows);
  const int row_gaps = (std::max)(0, rows - 1) * gap;
  int row_h = static_cast<int>(std::lround(kDesiredRowHeight * s));
  int available = body_bottom - body_top;
  const int min_canvas = static_cast<int>(std::lround(kMinCanvasHeight * s));
  if (available - rows * row_h - row_gaps < min_canvas) {
    row_h = (std::max)(
        static_cast<int>(std::lround(kMinRowHeight * s)),
        (available - min_canvas - row_gaps) / (std::max)(1, rows));
  }
  int rows_height = rows * row_h + row_gaps;
  if (rows_height > available) {
    row_h = (std::max)(24, (available - row_gaps) / (std::max)(1, rows));
    rows_height = rows * row_h + row_gaps;
  }
  const int canvas_bottom = body_bottom - rows_height - body_gap;
  m_canvas_rect = {pad, body_top, m_width - pad, canvas_bottom};
  m_candidates_rect = {pad, canvas_bottom + body_gap, m_width - pad,
                       body_bottom};
  m_candidate_cell_height = row_h;
}

bool HandwritingPanel::Paint() {
  if (!m_hwnd)
    return false;
  return bamboo_popup::PushLayered(
      m_hwnd, [this](Gdiplus::Graphics& g, int w, int h) { Draw(g, w, h); });
}

void HandwritingPanel::Draw(Gdiplus::Graphics& g, int width, int height) {
  if (width <= 0 || height <= 0)
    return;
  const float s = m_scale;
  g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
  g.SetTextRenderingHint(Gdiplus::TextRenderingHintClearTypeGridFit);
  Gdiplus::GraphicsPath body;
  bamboo_popup::AddRoundRect(
      body,
      Gdiplus::RectF(0.5f, 0.5f, static_cast<REAL>(width) - 1.f,
                     static_cast<REAL>(height) - 1.f),
      12.f * s);
  Gdiplus::SolidBrush background(bamboo_popup::ToColor(m_theme.back));
  g.FillPath(&background, &body);
  Gdiplus::Pen border(
      bamboo_popup::ToColor(Mix(m_theme.back, m_theme.sub, 0.34), 120),
      (std::max)(1.f, 1.f * s));
  g.DrawPath(&border, &body);
  DrawHeader(g);
  DrawCanvas(g);
  DrawCandidates(g);
  DrawFooter(g);
}

void HandwritingPanel::DrawHeader(Gdiplus::Graphics& g) {
  const float s = m_scale;
  DrawLeftText(g, L"手写板", m_title_rect, 18.f * s, Gdiplus::FontStyleBold,
               m_theme.text);
  DrawButton(g, m_clear_rect, L"清空", m_hover_clear, m_pressed_clear,
             !m_strokes.empty());
  DrawButton(g, m_close_rect, L"×", m_hover_close, m_pressed_close, true);
}

void HandwritingPanel::DrawButton(Gdiplus::Graphics& g,
                                  const RECT& rect,
                                  const wchar_t* label,
                                  bool hover,
                                  bool pressed,
                                  bool enabled) {
  const float s = m_scale;
  const COLORREF base =
      hover ? Mix(m_theme.key_bg, m_theme.accent, pressed ? 0.28 : 0.16)
            : m_theme.key_bg;
  bamboo_popup::FillRoundRect(g, rect, 8.f * s, base,
                              enabled ? 255 : 120);
  const wchar_t* glyph = label;
  const bool close = wcslen(label) == 1 && label[0] == 0x00D7;
  if (close) {
    const float cx = (rect.left + rect.right) * 0.5f;
    const float cy = (rect.top + rect.bottom) * 0.5f;
    const float arm = 6.f * s;
    Gdiplus::Pen pen(bamboo_popup::ToColor(m_theme.text, 230),
                     (std::max)(1.6f, 1.7f * s));
    pen.SetStartCap(Gdiplus::LineCapRound);
    pen.SetEndCap(Gdiplus::LineCapRound);
    g.DrawLine(&pen, cx - arm, cy - arm, cx + arm, cy + arm);
    g.DrawLine(&pen, cx + arm, cy - arm, cx - arm, cy + arm);
  } else {
    Gdiplus::RectF layout(
        static_cast<REAL>(rect.left + 2), static_cast<REAL>(rect.top),
        static_cast<REAL>(WidthOf(rect) - 4), static_cast<REAL>(HeightOf(rect)));
    Gdiplus::FontFamily families[] = {
        Gdiplus::FontFamily(L"Microsoft YaHei UI"),
        Gdiplus::FontFamily(L"Segoe UI")};
    Gdiplus::FontFamily* family = &families[0];
    if (!family->IsAvailable())
      family = &families[1];
    Gdiplus::Font font(family, 12.5f * s, Gdiplus::FontStyleRegular,
                       Gdiplus::UnitPixel);
    Gdiplus::StringFormat format;
    format.SetAlignment(Gdiplus::StringAlignmentCenter);
    format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
    Gdiplus::SolidBrush brush(
        bamboo_popup::ToColor(m_theme.text, enabled ? 220 : 95));
    g.DrawString(glyph, -1, &font, layout, &format, &brush);
  }
}

void HandwritingPanel::DrawCanvas(Gdiplus::Graphics& g) {
  const float s = m_scale;
  if (m_canvas_rect.right <= m_canvas_rect.left ||
      m_canvas_rect.bottom <= m_canvas_rect.top)
    return;
  Gdiplus::GraphicsPath path;
  const Gdiplus::RectF bounds(
      static_cast<REAL>(m_canvas_rect.left),
      static_cast<REAL>(m_canvas_rect.top),
      static_cast<REAL>(WidthOf(m_canvas_rect)),
      static_cast<REAL>(HeightOf(m_canvas_rect)));
  bamboo_popup::AddRoundRect(path, bounds, 10.f * s);
  Gdiplus::SolidBrush background(bamboo_popup::ToColor(
      Mix(m_theme.key_bg, m_theme.back, 0.26)));
  g.FillPath(&background, &path);
  Gdiplus::Pen outline(
      bamboo_popup::ToColor(m_theme.accent,
                            m_drawing ? static_cast<BYTE>(220)
                                      : static_cast<BYTE>(75)),
      m_drawing ? 1.6f * s : 1.f * s);
  g.DrawPath(&outline, &path);
  const Gdiplus::GraphicsState state = g.Save();
  g.SetClip(&path, Gdiplus::CombineModeIntersect);
  const COLORREF ink = m_theme.text;
  for (const auto& stroke : m_strokes) {
    if (stroke.empty())
      continue;
    if (stroke.size() == 1) {
      Gdiplus::SolidBrush brush(bamboo_popup::ToColor(ink));
      const float diameter = (std::max)(2.f, static_cast<float>(m_prefs.penWidth) * s);
      g.FillEllipse(&brush,
                    static_cast<REAL>(m_canvas_rect.left + stroke[0].x) -
                        diameter * 0.5f,
                    static_cast<REAL>(m_canvas_rect.top + stroke[0].y) -
                        diameter * 0.5f,
                    diameter, diameter);
      continue;
    }
    std::vector<Gdiplus::PointF> points;
    points.reserve(stroke.size());
    for (const auto& p : stroke) {
      points.emplace_back(m_canvas_rect.left + p.x, m_canvas_rect.top + p.y);
    }
    Gdiplus::Pen pen(bamboo_popup::ToColor(ink),
                     (std::max)(1.f, static_cast<float>(m_prefs.penWidth) * s));
    pen.SetStartCap(Gdiplus::LineCapRound);
    pen.SetEndCap(Gdiplus::LineCapRound);
    pen.SetLineJoin(Gdiplus::LineJoinRound);
    g.DrawLines(&pen, points.data(), static_cast<INT>(points.size()));
  }
  g.Restore(state);
  if (m_strokes.empty() && EngineReady()) {
    DrawCenteredText(g, L"用鼠标左键在这里手写", m_canvas_rect,
                     18.f * s, Gdiplus::FontStyleRegular, m_theme.sub, 190,
                     false);
  }
  if (EngineReady() && m_recognizing) {
    DrawCenteredText(g, L"正在识别…", m_canvas_rect, 15.f * s,
                     Gdiplus::FontStyleRegular, m_theme.accent, 210, false);
  }
}

void HandwritingPanel::DrawCandidates(Gdiplus::Graphics& g) {
  if (m_candidate_rows <= 0 || m_candidate_cols <= 0)
    return;
  const float s = m_scale;
  const int total = static_cast<int>(m_candidates.size());
  for (int i = 0; i < m_candidate_rows * m_candidate_cols && i < total; ++i) {
    const RECT rect = CandidateClientRect(static_cast<size_t>(i));
    if (rect.right <= rect.left || rect.bottom <= rect.top)
      continue;
    const bool hover = i == m_hover_candidate;
    const bool pressed = i == m_pressed_candidate;
    const RECT visible_rect = {
        (std::max)(rect.left, m_candidates_rect.left),
        (std::max)(rect.top, m_candidates_rect.top),
        (std::min)(rect.right, m_candidates_rect.right),
        (std::min)(rect.bottom, m_candidates_rect.bottom)};
    if (visible_rect.right <= visible_rect.left ||
        visible_rect.bottom <= visible_rect.top)
      continue;
    const Gdiplus::GraphicsState state = g.Save();
    Gdiplus::GraphicsPath clip;
    bamboo_popup::AddRoundRect(
        clip,
        Gdiplus::RectF(static_cast<REAL>(visible_rect.left),
                       static_cast<REAL>(visible_rect.top),
                       static_cast<REAL>(WidthOf(visible_rect)),
                       static_cast<REAL>(HeightOf(visible_rect))),
        8.f * s);
    g.SetClip(&clip, Gdiplus::CombineModeIntersect);
    const COLORREF fill =
        pressed ? Mix(m_theme.key_bg, m_theme.accent, 0.26)
                : (hover ? Mix(m_theme.key_bg, m_theme.accent, 0.14)
                         : m_theme.key_bg);
    bamboo_popup::FillRoundRect(g, rect, 8.f * s, fill);
    if (hover || pressed) {
      Gdiplus::Pen accent(bamboo_popup::ToColor(m_theme.accent, 150),
                          (std::max)(1.f, 1.f * s));
      Gdiplus::GraphicsPath frame;
      bamboo_popup::AddRoundRect(
          frame,
          Gdiplus::RectF(static_cast<REAL>(rect.left) + 0.5f,
                         static_cast<REAL>(rect.top) + 0.5f,
                         static_cast<REAL>(WidthOf(rect)) - 1.f,
                         static_cast<REAL>(HeightOf(rect)) - 1.f),
          8.f * s);
      g.DrawPath(&accent, &frame);
    }
    const std::wstring& text = m_candidates[i].text;
    const std::wstring& pinyin = m_candidates[i].pinyin;
    const bool show_pinyin = m_prefs.showPinyin && !pinyin.empty();
    RECT text_rect = rect;
    RECT pinyin_rect = {rect.left, rect.bottom, rect.right, rect.bottom};
    if (show_pinyin) {
      const int pinyin_h =
          (std::min)(static_cast<int>(std::lround(18.f * s)), HeightOf(rect) / 3);
      text_rect.bottom = rect.bottom - pinyin_h;
      pinyin_rect = {rect.left, text_rect.bottom, rect.right, rect.bottom};
    }
    DrawCenteredText(g, text, text_rect,
                     (text.size() > 1 ? 20.f : 26.f) * s,
                     Gdiplus::FontStyleRegular, m_theme.key_text);
    if (show_pinyin) {
      DrawCenteredText(g, pinyin, pinyin_rect, 11.f * s,
                       Gdiplus::FontStyleRegular, m_theme.key_sub, 225);
    }
    g.Restore(state);
  }
}

void HandwritingPanel::DrawFooter(Gdiplus::Graphics& g) {
  const float s = m_scale;
  const std::wstring status =
      !m_engine_error.empty()
          ? m_engine_error
          : (m_status.empty()
                 ? L"离线识别 · 左键书写 · 右键或 Esc 关闭"
                 : m_status);
  const COLORREF color =
      !m_engine_error.empty() ? m_theme.accent : m_theme.sub;
  DrawLeftText(g, status, m_footer_rect, 11.5f * s,
               Gdiplus::FontStyleRegular, color, 230);
}

POINT HandwritingPanel::CandidateTextCenter(size_t index) const {
  const RECT rect = CandidateClientRect(index);
  return {rect.left + WidthOf(rect) / 2, rect.top + HeightOf(rect) / 2};
}

RECT HandwritingPanel::CandidateClientRect(size_t index) const {
  if (index >= m_candidates.size() || m_candidate_rows <= 0 ||
      m_candidate_cols <= 0)
    return RECT{0, 0, 0, 0};
  const int rows = m_candidate_rows;
  const int cols = m_candidate_cols;
  if (static_cast<int>(index) >= rows * cols)
    return RECT{0, 0, 0, 0};
  const int gap = m_candidate_gap;
  const int area_w = WidthOf(m_candidates_rect);
  if (area_w <= 0 || m_candidate_cell_height <= 0)
    return RECT{0, 0, 0, 0};
  const int cell_w = (area_w - (cols - 1) * gap) / cols;
  if (cell_w <= 0)
    return RECT{0, 0, 0, 0};
  const int col = static_cast<int>(index) % cols;
  const int row = static_cast<int>(index) / cols;
  const int left = m_candidates_rect.left + col * (cell_w + gap);
  const int right = (col == cols - 1) ? m_candidates_rect.right : left + cell_w;
  const int top = m_candidates_rect.top + row * (m_candidate_cell_height + gap);
  const int bottom = top + m_candidate_cell_height;
  return RECT{left, top, right,
              (std::min)(bottom, static_cast<int>(m_candidates_rect.bottom))};
}

int HandwritingPanel::CandidateAt(POINT client) const {
  for (size_t i = 0; i < m_candidates.size(); ++i) {
    if (Inside(CandidateClientRect(i), client))
      return static_cast<int>(i);
  }
  return -1;
}

bool HandwritingPanel::InCanvas(POINT client) const { return Inside(m_canvas_rect, client); }

void HandwritingPanel::EnsureMouseLeaveTracking() {
  if (!m_hwnd || m_tracking_mouse)
    return;
  TRACKMOUSEEVENT event = {sizeof(event)};
  event.dwFlags = TME_LEAVE;
  event.hwndTrack = m_hwnd;
  if (TrackMouseEvent(&event))
    m_tracking_mouse = true;
}

void HandwritingPanel::UpdateHover(POINT client) {
  const int hover_candidate = CandidateAt(client);
  const bool hover_clear = Inside(m_clear_rect, client);
  const bool hover_close = Inside(m_close_rect, client);
  if (hover_candidate == m_hover_candidate && hover_clear == m_hover_clear &&
      hover_close == m_hover_close)
    return;
  m_hover_candidate = hover_candidate;
  m_hover_clear = hover_clear;
  m_hover_close = hover_close;
  Paint();
}

void HandwritingPanel::ClearRecognition() {
  if (m_hwnd)
    KillTimer(m_hwnd, kRecognitionTimer);
  m_recognizing = false;
  m_candidates.clear();
  m_hover_candidate = m_pressed_candidate = -1;
  m_status.clear();
  if (m_hwnd)
    Paint();
}

void HandwritingPanel::OnPointerDown(POINT client) {
  if (!m_hwnd || !InCanvas(client))
    return;
  // A new stroke on an empty board starts a new writing session: remember
  // which window is about to receive the text.  Later strokes keep the
  // binding, so switching windows before picking a candidate is refused.
  if (m_strokes.empty())
    m_commit_target = GetForegroundWindow();
  KillTimer(m_hwnd, kRecognitionTimer);
  m_recognizing = false;
  m_candidates.clear();
  m_hover_candidate = m_pressed_candidate = -1;
  m_status.clear();
  m_drawing = true;
  m_has_ink = true;
  m_active_stroke.clear();
  m_strokes.emplace_back();
  const float x = static_cast<float>(client.x - m_canvas_rect.left);
  const float y = static_cast<float>(client.y - m_canvas_rect.top);
  m_strokes.back().push_back({x, y});
  m_active_stroke.push_back({x, y});
  Paint();
}

void HandwritingPanel::OnPointerMove(POINT client) {
  if (!m_drawing || m_strokes.empty())
    return;
  const float x = static_cast<float>(client.x - m_canvas_rect.left);
  const float y = static_cast<float>(client.y - m_canvas_rect.top);
  const HandwritingPoint& previous = m_strokes.back().back();
  const float dx = x - previous.x;
  const float dy = y - previous.y;
  const float threshold = (std::max)(0.75f, 0.75f * m_scale);
  if (dx * dx + dy * dy < threshold * threshold)
    return;
  m_strokes.back().push_back({x, y});
  m_active_stroke.push_back({x, y});
  Paint();
}

void HandwritingPanel::OnPointerUp(POINT client) {
  if (!m_drawing)
    return;
  if (InCanvas(client))
    OnPointerMove(client);
  m_drawing = false;
  m_active_stroke.clear();
  m_recognizing = !m_strokes.empty();
  m_status.clear();
  if (m_hwnd)
    SetTimer(m_hwnd, kRecognitionTimer,
             static_cast<UINT>((std::max)(1, m_prefs.recognitionDelayMs)),
             nullptr);
  Paint();
}

bool HandwritingPanel::RunRecognitionNow() {
  if (m_hwnd)
    KillTimer(m_hwnd, kRecognitionTimer);
  m_recognizing = false;
  if (m_strokes.empty()) {
    m_candidates.clear();
    m_status = L"请先写一个字";
    if (m_hwnd)
      Paint();
    return false;
  }
  if (!EngineReady()) {
    m_candidates.clear();
    m_status = m_engine_error.empty() ? L"手写模型不可用" : m_engine_error;
    if (m_hwnd)
      Paint();
    return false;
  }
  m_candidates = m_engine.Recognize(m_strokes, m_prefs.candidateCount);
  if (m_candidates.empty()) {
    m_status = L"未识别到，请重试";
  } else {
    m_status = L"点击候选字上屏 · 继续写可重认";
  }
  m_hover_candidate = -1;
  if (m_hwnd)
    Paint();
  return !m_candidates.empty();
}

void HandwritingPanel::ClearBoard() {
  if (m_hwnd)
    KillTimer(m_hwnd, kRecognitionTimer);
  m_strokes.clear();
  m_active_stroke.clear();
  m_candidates.clear();
  m_status.clear();
  m_drawing = false;
  m_recognizing = false;
  m_has_ink = false;
  m_hover_candidate = m_pressed_candidate = -1;
  if (m_hwnd)
    Paint();
}

bool HandwritingPanel::CommitTargetValid() const {
  if (!m_commit_target)
    return false;
  if (m_target_probe)
    return m_target_probe(m_commit_target);
  if (GetForegroundWindow() != m_commit_target)
    return false;
  if (!IsWindow(m_commit_target) || !IsWindowVisible(m_commit_target))
    return false;
  const DWORD thread = GetWindowThreadProcessId(m_commit_target, nullptr);
  if (!thread)
    return false;
  GUITHREADINFO info = {};
  info.cbSize = sizeof(info);
  if (!GetGUIThreadInfo(thread, &info))
    return false;
  // Without a focused control the Unicode keystrokes would be queued to a
  // window that cannot accept text.
  return info.hwndFocus != nullptr;
}

bool HandwritingPanel::CommitCandidate(size_t index) {
  if (index >= m_candidates.size())
    return false;
  const std::wstring text = m_candidates[index].text;
  if (!CommitTargetValid()) {
    m_status = L"未输入：原文本框已失去焦点，请切回后重试";
    if (m_hwnd)
      Paint();
    return false;
  }
  const bool injected =
      m_injector ? m_injector(text) : InjectUnicodeText(text, m_commit_target);
  if (!injected) {
    m_status = L"输入失败，请让光标停在文本框后重试";
    if (m_hwnd)
      Paint();
    return false;
  }
  ClearBoard();
  m_status = L"已输入「" + text + L"」· 可继续手写";
  if (m_hwnd)
    Paint();
  return true;
}

void HandwritingPanel::OnThemeTick() {
  if (SyncTheme())
    Paint();
}

void HandwritingPanel::InstallHooks() {
  if (s_key_hook && s_hook_owner != this)
    return;
  s_hook_owner = this;
  if (!s_key_hook) {
    s_key_hook = SetWindowsHookExW(WH_KEYBOARD_LL,
                                   &HandwritingPanel::KeyHookProc,
                                   GetModuleHandleW(nullptr), 0);
  }
}

void HandwritingPanel::RemoveHooks() {
  if (s_key_hook) {
    UnhookWindowsHookEx(s_key_hook);
    s_key_hook = nullptr;
  }
  if (s_hook_owner == this)
    s_hook_owner = nullptr;
}

LRESULT CALLBACK HandwritingPanel::KeyHookProc(int code,
                                               WPARAM wparam,
                                               LPARAM lparam) {
  HandwritingPanel* owner = s_hook_owner;
  if (code == HC_ACTION && owner && owner->m_hwnd &&
      owner->IsVisible() && wparam == WM_KEYDOWN) {
    const KBDLLHOOKSTRUCT* info =
        reinterpret_cast<const KBDLLHOOKSTRUCT*>(lparam);
    if (info->vkCode == VK_ESCAPE) {
      PostMessageW(owner->m_hwnd, HandwritingPanel::WM_HANDWRITING_ESCAPE, 0,
                   0);
      return 1;
    }
  }
  return CallNextHookEx(nullptr, code, wparam, lparam);
}

LRESULT CALLBACK HandwritingPanel::WindowProc(HWND hwnd,
                                              UINT message,
                                              WPARAM wparam,
                                              LPARAM lparam) {
  HandwritingPanel* panel =
      reinterpret_cast<HandwritingPanel*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  if (message == WM_NCCREATE) {
    CREATESTRUCTW* create = reinterpret_cast<CREATESTRUCTW*>(lparam);
    panel = static_cast<HandwritingPanel*>(create->lpCreateParams);
    if (panel)
      panel->m_hwnd = hwnd;
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(panel));
  }
  return panel ? panel->HandleMessage(message, wparam, lparam)
               : DefWindowProcW(hwnd, message, wparam, lparam);
}

LRESULT HandwritingPanel::HandleMessage(UINT message,
                                        WPARAM wparam,
                                        LPARAM lparam) {
  switch (message) {
    case WM_MOUSEACTIVATE:
      return MA_NOACTIVATE;
    case WM_DPICHANGED:
      m_dpi = HIWORD(wparam);
      m_scale = m_dpi / 96.0f;
      PositionWindow();
      return 0;
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT paint;
      BeginPaint(m_hwnd, &paint);
      EndPaint(m_hwnd, &paint);
      Paint();
      return 0;
    }
    case WM_TIMER:
      if (wparam == kRecognitionTimer) {
        KillTimer(m_hwnd, kRecognitionTimer);
        RunRecognitionNow();
      } else if (wparam == kThemeTimer) {
        OnThemeTick();
      }
      return 0;
    case WM_HANDWRITING_DISMISS:
    case WM_HANDWRITING_ESCAPE:
      Hide();
      return 0;
    case WM_MOUSEMOVE: {
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      EnsureMouseLeaveTracking();
      UpdateHover(p);
      if (m_drawing)
        OnPointerMove(p);
      return 0;
    }
    case WM_MOUSELEAVE:
      m_tracking_mouse = false;
      m_hover_candidate = -1;
      m_hover_clear = false;
      m_hover_close = false;
      Paint();
      return 0;
    case WM_SETCURSOR: {
      if (LOWORD(lparam) == HTCLIENT) {
        POINT p = {0, 0};
        GetCursorPos(&p);
        ScreenToClient(m_hwnd, &p);
        if (InCanvas(p)) {
          SetCursor(LoadCursorW(nullptr, IDC_CROSS));
          return TRUE;
        }
      }
      break;
    }
    case WM_LBUTTONDOWN: {
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (InCanvas(p)) {
        if (GetCapture() != m_hwnd)
          SetCapture(m_hwnd);
        OnPointerDown(p);
        return 0;
      }
      m_pressed_candidate = CandidateAt(p);
      m_pressed_clear = Inside(m_clear_rect, p);
      m_pressed_close = Inside(m_close_rect, p);
      if (m_pressed_candidate >= 0 || m_pressed_clear || m_pressed_close)
        SetCapture(m_hwnd);
      Paint();
      return 0;
    }
    case WM_LBUTTONUP: {
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (m_drawing) {
        OnPointerUp(p);
        if (GetCapture() == m_hwnd)
          ReleaseCapture();
        return 0;
      }
      const int candidate = m_pressed_candidate;
      const bool clear = m_pressed_clear;
      const bool close = m_pressed_close;
      m_pressed_candidate = -1;
      m_pressed_clear = false;
      m_pressed_close = false;
      if (GetCapture() == m_hwnd)
        ReleaseCapture();
      if (close && Inside(m_close_rect, p)) {
        Hide();
        return 0;
      }
      if (clear && Inside(m_clear_rect, p)) {
        ClearBoard();
        return 0;
      }
      if (candidate >= 0 && CandidateAt(p) == candidate) {
        CommitCandidate(static_cast<size_t>(candidate));
        return 0;
      }
      UpdateHover(p);
      Paint();
      return 0;
    }
    case WM_RBUTTONUP:
      Hide();
      return 0;
    case WM_CAPTURECHANGED:
      m_pressed_candidate = -1;
      m_pressed_clear = false;
      m_pressed_close = false;
      if (m_drawing) {
        // Capture can be taken away without a button-up (for example when
        // Windows sends WM_CANCELMODE).  Finish the stroke like a pen lift
        // instead of leaving the board stuck in drawing state.
        m_drawing = false;
        m_active_stroke.clear();
        if (!m_strokes.empty()) {
          m_recognizing = true;
          m_status.clear();
          SetTimer(m_hwnd, kRecognitionTimer,
                   static_cast<UINT>((std::max)(1, m_prefs.recognitionDelayMs)),
                   nullptr);
        }
        Paint();
      }
      return 0;
    case WM_DESTROY:
      RemoveHooks();
      return 0;
    default:
      break;
  }
  return DefWindowProcW(m_hwnd, message, wparam, lparam);
}

int HandwritingPanel::RunSelfTest(const std::wstring& install_dir) {
  TestLog log;
  if (!HasEnv(L"BAMBOOIME_ROOT")) {
    log.Check(false, L"BAMBOOIME_ROOT is required for the isolated self-test");
    log.Save();
    return 1;
  }
  const std::wstring dir = InstallDirOrModule(install_dir);
  const std::wstring config_dir = WeaselUserDataPath().wstring();
  CreateDirectoryW(config_dir.c_str(), nullptr);
  const std::wstring prefs_path = JoinPath(config_dir, L"bamboo-handwriting.ini");
  const std::wstring theme_path = JoinPath(config_dir, L"bamboo-statusbar.ini");
  WritePrivateProfileStringW(L"handwriting", L"recognition_delay_ms", L"450",
                             prefs_path.c_str());
  WritePrivateProfileStringW(L"handwriting", L"candidate_count", L"6",
                             prefs_path.c_str());
  WritePrivateProfileStringW(L"handwriting", L"show_pinyin", L"0",
                             prefs_path.c_str());
  WritePrivateProfileStringW(L"handwriting", L"pen_width", L"5",
                             prefs_path.c_str());
  WritePrivateProfileStringW(L"statusbar", L"color_mode", L"default",
                             theme_path.c_str());
  UI ui;
  HandwritingPanel panel(ui);
  log.Check(panel.Create(nullptr, dir) != FALSE, L"panel window creates");
  log.Check(panel.EngineReady(), L"model and runtime initialize from install dir");
  if (!panel.EngineReady())
    log.Note(L"engine_error=" + panel.EngineError());
  RECT anchor = {700, 900, 900, 940};
  panel.ShowAt(anchor);
  log.Check(panel.IsVisible(), L"popup shows without activation requirement");
  log.Check(panel.Preferences().recognitionDelayMs == 450 &&
                panel.Preferences().candidateCount == 6 &&
                !panel.Preferences().showPinyin &&
                panel.Preferences().penWidth == 5,
            L"settings root preferences reload when opening");
  log.Check(panel.CandidateRows() == 2, L"candidate grid lays out six items in two rows");
  const RECT work = bamboo_popup::WorkAreaForRect(anchor);
  RECT window = {0};
  GetWindowRect(panel.GetHwnd(), &window);
  log.Check(window.left >= work.left && window.top >= work.top &&
                window.right <= work.right && window.bottom <= work.bottom,
            L"popup stays inside the monitor work area");
  log.Check(panel.CanvasClientRect().right > panel.CanvasClientRect().left &&
                panel.CanvasClientRect().bottom > panel.CanvasClientRect().top,
            L"canvas has a positive client rect");
  const COLORREF default_back = panel.m_theme.back;
  // The board uses the same default|follow_theme contract as the status bar.
  // follow_theme resolves colours from the active UIStyle, so exercise a light
  // application style and then a dark one without touching the real profile.
  ui.style().back_color = 0xFFF8F8F8;
  ui.style().text_color = 0xFF202020;
  WritePrivateProfileStringW(L"statusbar", L"color_mode", L"follow_theme",
                             theme_path.c_str());
  const bool light_theme_changed = panel.SyncTheme();
  const COLORREF light_back = panel.m_theme.back;
  log.Check(light_theme_changed && Luminance(light_back) > 0.6,
            L"follow_theme adopts a light application UIStyle");
  ui.style().back_color = 0xFF202020;
  ui.style().text_color = 0xFFF8F8F8;
  const bool dark_style_changed = panel.SyncTheme();
  log.Check(dark_style_changed && Luminance(panel.m_theme.back) < 0.2,
            L"follow_theme follows UIStyle changes to a dark application style");
  WritePrivateProfileStringW(L"statusbar", L"color_mode", L"default",
                             theme_path.c_str());
  log.Check(panel.SyncTheme() && panel.m_theme.back == default_back,
            L"default color mode restores the fixed dark board palette");
  const RECT canvas = panel.CanvasClientRect();
  const int base_x = canvas.left + 40;
  const int base_y = canvas.top + 120;
  const HWND foreground_at_pen_down = GetForegroundWindow();
  panel.OnPointerDown({base_x, base_y});
  panel.OnPointerMove({base_x + 40, base_y});
  panel.OnPointerMove({base_x + 110, base_y});
  panel.OnPointerUp({base_x + 150, base_y});
  log.Check(panel.Strokes().size() == 1 && panel.Strokes()[0].size() >= 3,
            L"left-button press, drag and release collect one stroke");
  log.Check(panel.CommitTarget() == foreground_at_pen_down,
            L"first pen-down binds the current foreground window as commit target");
  log.Check(panel.IsRecognizing(), L"pointer release arms recognition");
  const bool recognized = panel.RunRecognitionNow();
  log.Check(recognized && panel.Candidates().size() == 6,
            L"horizontal stroke returns the configured candidate count");
  log.Check(!panel.Candidates().empty() &&
                panel.Candidates()[0].text == L"\u4e00",
            L"recognized top candidate is yi");
  std::wstring injected;
  int injected_count = 0;
  panel.SetInjector([&](const std::wstring& text) {
    injected = text;
    ++injected_count;
    return true;
  });
  // P3 regression group: commit must only reach the window that owned the
  // text caret when the writing session started, and it must have a focused
  // control.  Refusals leave the ink and candidates in place and never say
  // the text was entered.
  const HWND captured = panel.CommitTarget();
  const HWND bound =
      captured ? captured : reinterpret_cast<HWND>(static_cast<uintptr_t>(1));
  // Real validation path (no probe): the board itself is never foreground.
  panel.SetCommitTargetForTest(panel.GetHwnd());
  log.Check(!panel.CommitCandidate(0),
            L"real foreground check refuses a target that is not foreground");
  log.Check(injected_count == 0 && panel.Candidates().size() == 6 &&
                panel.Strokes().size() == 1,
            L"refused commit injects nothing and keeps ink and candidates");
  panel.SetCommitTargetForTest(bound);
  bool target_live = true;
  panel.SetTargetProbe(
      [&](HWND target) { return target_live && target == bound; });
  target_live = false;
  log.Check(!panel.CommitCandidate(0),
            L"commit is refused when the bound window loses focus");
  log.Check(injected_count == 0 && panel.Candidates().size() == 6 &&
                panel.Strokes().size() == 1,
            L"focus loss injects nothing and keeps ink and candidates");
  log.Check(panel.Status().find(L"已输入") == std::wstring::npos &&
                !panel.Status().empty(),
            L"focus loss reports an error instead of success");
  target_live = true;
  log.Check(panel.CommitCandidate(0), L"candidate commit succeeds after focus returns");
  log.Check(injected_count == 1 && injected == L"\u4e00",
            L"candidate text reaches the injector once");
  log.Check(panel.Candidates().empty() && panel.Strokes().empty(),
            L"commit clears the board and candidate list");
  panel.OnPointerDown({base_x, base_y});
  panel.OnPointerMove({base_x + 60, base_y});
  panel.OnPointerUp({base_x + 90, base_y});
  panel.ClearBoard();
  log.Check(panel.Strokes().empty() && panel.Candidates().empty() &&
                !panel.IsDrawing() && !panel.IsRecognizing(),
            L"clear resets ink, recognition and timers");
  // Regression for the real-desktop report: the pointer felt stuck and the
  // ink only wobbled.  A low-level hook that swallows WM_MOUSEMOVE freezes
  // the coordinates Windows reports, so the canvas must be drawn through
  // ordinary window messages and mouse capture instead.  The hook may only
  // observe outside clicks for dismissal.
  const RECT stroke_canvas = panel.CanvasClientRect();
  const POINT press = {stroke_canvas.left + 30, stroke_canvas.top + 70};
  SendMessageW(panel.GetHwnd(), WM_LBUTTONDOWN, MK_LBUTTON,
               MAKELPARAM(press.x, press.y));
  const bool captured_on_down =
      panel.IsDrawing() && GetCapture() == panel.GetHwnd();
  SendMessageW(panel.GetHwnd(), WM_MOUSEMOVE, MK_LBUTTON,
               MAKELPARAM(press.x + 40, press.y));
  SendMessageW(panel.GetHwnd(), WM_MOUSEMOVE, MK_LBUTTON,
               MAKELPARAM(press.x + 95, press.y + 12));
  const bool captured_on_move =
      panel.IsDrawing() && GetCapture() == panel.GetHwnd();
  SendMessageW(panel.GetHwnd(), WM_LBUTTONUP, 0,
               MAKELPARAM(press.x + 130, press.y + 12));
  log.Check(captured_on_down,
            L"canvas press captures the mouse on the non-activating board");
  log.Check(captured_on_move && panel.Strokes().size() == 1 &&
                panel.Strokes()[0].size() >= 4,
            L"window mouse moves extend the active stroke while captured");
  log.Check(GetCapture() != panel.GetHwnd() && panel.IsRecognizing() &&
                !panel.IsDrawing(),
            L"canvas release ends capture and arms recognition");
  panel.ClearBoard();
  panel.Hide();
  log.Check(!panel.IsVisible(), L"hide removes the popup");
  panel.Destroy();
  DeleteFileW(prefs_path.c_str());
  DeleteFileW(theme_path.c_str());

  HandwritingPanel broken(ui);
  const std::wstring missing = JoinPath(config_dir, L"no-handwriting-model-here");
  CreateDirectoryW(missing.c_str(), nullptr);
  log.Check(broken.Create(nullptr, missing) != FALSE, L"error window creates");
  log.Check(!broken.EngineReady() && !broken.EngineError().empty(),
            L"missing model reports a readable engine error");
  log.Note(L"error_text=" + broken.EngineError());
  broken.Destroy();
  RemoveDirectoryW(missing.c_str());
  const int saved = log.Save();
  if (saved != 0)
    return 1;
  return log.failures == 0 ? 0 : 1;
}

int HandwritingPanel::RunSnapshot(const std::wstring& directory,
                                  const std::wstring& install_dir) {
  if (directory.empty())
    return 1;
  CreateDirectoryW(directory.c_str(), nullptr);
  const std::wstring dir = InstallDirOrModule(install_dir);
  UI ui;
  HandwritingPanel panel(ui);
  if (!panel.Create(nullptr, dir))
    return 1;
  panel.m_dpi = 96;
  panel.m_scale = 1.0f;
  panel.ReloadPreferences();
  const int rows_gap = (std::max)(0, panel.m_candidate_rows - 1) * kCellGap;
  const int body = kDesiredCanvasHeight + kBodyGap +
                   panel.m_candidate_rows * kDesiredRowHeight + rows_gap;
  panel.m_width = 608;
  panel.m_height =
      2 * kMargin + kHeaderHeight + 12 + body + kFooterHeight + kBodyGap;
  panel.UpdateLayout();
  panel.SyncTheme();
  int saved = 0;
  int failed = 0;
  auto render = [&](const wchar_t* name) {
    Gdiplus::Bitmap bitmap(panel.m_width, panel.m_height,
                           PixelFormat32bppPARGB);
    {
      Gdiplus::Graphics graphics(&bitmap);
      panel.Draw(graphics, panel.m_width, panel.m_height);
      graphics.Flush(Gdiplus::FlushIntentionSync);
    }
    CLSID clsid;
    if (EncoderClsid(L"image/png", &clsid) < 0) {
      ++failed;
      return;
    }
    const std::wstring path = JoinPath(directory, name);
    if (bitmap.Save(path.c_str(), &clsid, nullptr) == Gdiplus::Ok)
      ++saved;
    else
      ++failed;
  };
  render(L"handwriting-ready.png");
  panel.m_strokes.clear();
  panel.m_candidates.clear();
  HandwritingStroke stroke;
  for (int i = 0; i <= 28; ++i) {
    const float t = i / 28.f;
    stroke.push_back({70.f + 330.f * t,
                      150.f + 28.f * std::sin(t * 3.14159265f)});
  }
  HandwritingStroke second;
  for (int i = 0; i <= 16; ++i) {
    const float t = i / 16.f;
    second.push_back({180.f + 140.f * t, 190.f + 100.f * t});
  }
  panel.m_strokes = {stroke, second};
  panel.m_drawing = true;
  render(L"handwriting-ink.png");
  panel.m_drawing = false;
  panel.m_strokes = {{{40, 130}, {80, 130}, {130, 130}, {190, 130}}};
  panel.RunRecognitionNow();
  render(L"handwriting-candidates.png");
  panel.Destroy();

  HandwritingPanel broken(ui);
  const std::wstring missing = JoinPath(directory, L"__missing_model__");
  CreateDirectoryW(missing.c_str(), nullptr);
  if (!broken.Create(nullptr, missing))
    return 1;
  broken.m_dpi = 96;
  broken.m_scale = 1.0f;
  broken.ReloadPreferences();
  broken.m_width = 608;
  broken.m_height =
      2 * kMargin + kHeaderHeight + 12 + body + kFooterHeight + kBodyGap;
  broken.UpdateLayout();
  broken.SyncTheme();
  Gdiplus::Bitmap bitmap(broken.m_width, broken.m_height,
                         PixelFormat32bppPARGB);
  {
    Gdiplus::Graphics graphics(&bitmap);
    broken.Draw(graphics, broken.m_width, broken.m_height);
    graphics.Flush(Gdiplus::FlushIntentionSync);
  }
  CLSID clsid;
  if (EncoderClsid(L"image/png", &clsid) >= 0 &&
      bitmap.Save(JoinPath(directory, L"handwriting-error.png").c_str(), &clsid,
                  nullptr) == Gdiplus::Ok)
    ++saved;
  else
    ++failed;
  broken.Destroy();
  RemoveDirectoryW(missing.c_str());
  return failed == 0 && saved == 4 ? 0 : 1;
}

int RunBambooHandwritingCommand(const wchar_t* command) {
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
  if (_wcsicmp(verb.c_str(), L"/handwriting-engine-selftest") == 0)
    return bamboo::RunHandwritingCommand(command);
  if (_wcsicmp(verb.c_str(), L"/handwriting-selftest") == 0)
    return HandwritingPanel::RunSelfTest();
  if (_wcsicmp(verb.c_str(), L"/handwriting-snapshot") == 0)
    return HandwritingPanel::RunSnapshot(rest);
  return -1;
}

}  // namespace weasel
