#include "stdafx.h"
#include "StatusBar.h"
#include "StatusBarTheme.h"
#include "StatusBarGlyphs.h"

#include <WeaselUtility.h>
#include <BambooMenu.h>
#include <gdiplus.h>

#include <algorithm>
#include <cmath>
#include <cwctype>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#pragma comment(lib, "gdiplus.lib")

namespace weasel {

namespace {

const wchar_t kStatusBarClass[] = L"BambooIMEStatusBar";
// Bar and button colours live in bamboo_statusbar_theme (StatusBarTheme.h);
// the default palette keeps the fixed n16q values.
const UINT_PTR kStatusPollTimer = 1;
const UINT kStatusPollMs = 200;

std::wstring TrimCommand(const wchar_t* command) {
  if (!command)
    return L"";
  std::wstring text(command);
  size_t begin = 0;
  while (begin < text.size() && iswspace(text[begin]))
    ++begin;
  size_t end = text.size();
  while (end > begin && iswspace(text[end - 1]))
    --end;
  return text.substr(begin, end - begin);
}

std::wstring EnvString(const wchar_t* name) {
  wchar_t buffer[2048] = {0};
  const DWORD length =
      GetEnvironmentVariableW(name, buffer, static_cast<DWORD>(_countof(buffer)));
  if (length > 0 && length < _countof(buffer))
    return std::wstring(buffer, length);
  return L"";
}

int ClampInt(int value, int low, int high) {
  if (high < low)
    high = low;
  if (value < low)
    return low;
  if (value > high)
    return high;
  return value;
}

Gdiplus::Color ToColor(COLORREF value, BYTE alpha = 255) {
  return Gdiplus::Color(alpha, GetRValue(value), GetGValue(value),
                        GetBValue(value));
}

bool CapsLockIsOn() {
  // Deterministic demo/screenshot hook; the real server leaves this unset and
  // follows the system Caps Lock state.
  const std::wstring forced = EnvString(L"BAMBOOIME_STATUSBAR_CAPS");
  if (!forced.empty())
    return forced == L"1" || _wcsicmp(forced.c_str(), L"on") == 0;
  return (GetKeyState(VK_CAPITAL) & 0x0001) != 0;
}

std::vector<std::wstring> LoadHiddenButtons(const std::wstring& path) {
  std::vector<std::wstring> hidden;
  // Ask the profile API to reread a file another process may just have saved.
  WritePrivateProfileStringW(nullptr, nullptr, nullptr, path.c_str());
  wchar_t buffer[2048] = {0};
  GetPrivateProfileStringW(L"statusbar", L"hidden", L"", buffer,
                           static_cast<DWORD>(_countof(buffer)), path.c_str());
  std::wstring current;
  const std::wstring text(buffer);
  auto push = [&]() {
    size_t begin = 0;
    while (begin < current.size() && iswspace(current[begin]))
      ++begin;
    size_t end = current.size();
    while (end > begin && iswspace(current[end - 1]))
      --end;
    if (end > begin) {
      std::wstring id = current.substr(begin, end - begin);
      for (wchar_t& ch : id)
        ch = static_cast<wchar_t>(towlower(ch));
      if (std::find(hidden.begin(), hidden.end(), id) == hidden.end())
        hidden.push_back(std::move(id));
    }
    current.clear();
  };
  for (wchar_t ch : text) {
    if (ch == L',' || ch == L';' || ch == L'\r' || ch == L'\n')
      push();
    else
      current.push_back(ch);
  }
  push();
  return hidden;
}

bool LoadBarEnabled(const std::wstring& path) {
  // The settings center stores enabled=0 when “关闭状态显示条” is checked.
  // Any missing, empty or unrecognised value keeps the historical enabled
  // default.  Flush the profile cache so the poll timer sees another process's
  // save immediately.
  WritePrivateProfileStringW(nullptr, nullptr, nullptr, path.c_str());
  wchar_t buffer[32] = {0};
  GetPrivateProfileStringW(L"statusbar", L"enabled", L"1", buffer,
                           static_cast<DWORD>(_countof(buffer)), path.c_str());
  std::wstring value(buffer);
  size_t begin = 0;
  while (begin < value.size() && iswspace(value[begin]))
    ++begin;
  size_t end = value.size();
  while (end > begin && iswspace(value[end - 1]))
    --end;
  value = value.substr(begin, end - begin);
  for (wchar_t& ch : value)
    ch = static_cast<wchar_t>(towlower(ch));
  return !(value == L"0" || value == L"false" || value == L"off" ||
           value == L"no");
}

void AddRoundRect(Gdiplus::GraphicsPath& path, const Gdiplus::RectF& rect,
                  float radius) {
  using namespace Gdiplus;
  if (radius <= 0.0f) {
    path.AddRectangle(rect);
    return;
  }
  const float d = radius * 2.0f;
  if (d > rect.Width || d > rect.Height)
    return;
  path.AddArc(rect.X, rect.Y, d, d, 180.0f, 90.0f);
  path.AddArc(rect.GetRight() - d, rect.Y, d, d, 270.0f, 90.0f);
  path.AddArc(rect.GetRight() - d, rect.GetBottom() - d, d, d, 0.0f, 90.0f);
  path.AddArc(rect.X, rect.GetBottom() - d, d, d, 90.0f, 90.0f);
  path.CloseFigure();
}

void FillRoundRect(Gdiplus::Graphics& graphics, const RECT& rect, float radius,
                   COLORREF color) {
  using namespace Gdiplus;
  GraphicsPath path;
  AddRoundRect(path, RectF(static_cast<REAL>(rect.left),
                           static_cast<REAL>(rect.top),
                           static_cast<REAL>(rect.right - rect.left),
                           static_cast<REAL>(rect.bottom - rect.top)),
               radius);
  SolidBrush brush(ToColor(color));
  graphics.FillPath(&brush, &path);
}

// A compact eight-tooth cog.  Kept vector-based so it stays crisp at every DPI
// without depending on an icon font being installed.
void DrawGear(Gdiplus::Graphics& graphics, const RECT& rect, COLORREF color) {
  using namespace Gdiplus;
  const float cx = (rect.left + rect.right) * 0.5f;
  const float cy = (rect.top + rect.bottom) * 0.5f;
  const float unit = (rect.bottom - rect.top) / 16.0f;
  // Slightly smaller than the first draft: 80% of the original radii.
  const float tooth_outer = 6.9f * unit * 0.8f;
  const float tooth_root = 5.0f * unit * 0.8f;
  const float hole = 2.15f * unit * 0.8f;
  const float pi = 3.14159265358979323846f;
  const float deg = pi / 180.0f;
  constexpr int kTeeth = 8;
  PointF points[kTeeth * 4];
  int count = 0;
  for (int i = 0; i < kTeeth; ++i) {
    const float center = (-90.0f + i * (360.0f / kTeeth)) * deg;
    const float root_span = 16.0f * deg;
    const float outer_span = 8.5f * deg;
    const float angles[4] = {center - root_span, center - outer_span,
                             center + outer_span, center + root_span};
    const float radii[4] = {tooth_root, tooth_outer, tooth_outer, tooth_root};
    for (int j = 0; j < 4; ++j) {
      points[count++] =
          PointF(cx + cosf(angles[j]) * radii[j],
                 cy + sinf(angles[j]) * radii[j]);
    }
  }
  GraphicsPath path(FillModeAlternate);
  path.AddPolygon(points, count);
  path.AddEllipse(cx - hole, cy - hole, hole * 2.0f, hole * 2.0f);
  SolidBrush brush(ToColor(color));
  graphics.FillPath(&brush, &path);
}

// A compact microphone mirroring the Android status bar glyph: rounded capsule
// body, U-shaped cradle, short stem and a horizontal base.  Like DrawGear this
// is built from primitives in units of the slot height, so it scales with DPI.
void DrawMicrophone(Gdiplus::Graphics& graphics, const RECT& rect,
                    COLORREF color) {
  using namespace Gdiplus;
  const float cx = (rect.left + rect.right) * 0.5f;
  const float cy = (rect.top + rect.bottom) * 0.5f;
  // Shrunk by one fifth: every length below is expressed in this 80% unit.
  const float unit = (rect.bottom - rect.top) / 16.0f * 0.8f;

  SolidBrush brush(ToColor(color));
  GraphicsPath body;
  AddRoundRect(body,
               RectF(cx - 2.5f * unit, cy - 5.9f * unit, 5.0f * unit,
                     8.2f * unit),
               2.5f * unit);
  graphics.FillPath(&brush, &body);

  Pen pen(ToColor(color), 1.35f * unit);
  pen.SetStartCap(LineCapRound);
  pen.SetEndCap(LineCapRound);
  const float cradle = 4.0f * unit;
  const float cradle_top = cy - 1.3f * unit;
  graphics.DrawArc(&pen, cx - cradle, cradle_top - cradle, cradle * 2.0f,
                   cradle * 2.0f, 0.0f, 180.0f);
  const float cradle_bottom = cradle_top + cradle;
  graphics.DrawLine(&pen, cx, cradle_bottom, cx, cy + 5.3f * unit);
  graphics.DrawLine(&pen, cx - 2.5f * unit, cy + 5.3f * unit,
                    cx + 2.5f * unit, cy + 5.3f * unit);
}

// Upward-pointing triangle that opens the BambooIME symbol panel.  Built
// in units of the slot height like the other status-bar icons.
void DrawTriangle(Gdiplus::Graphics& graphics, const RECT& rect,
                  COLORREF color) {
  using namespace Gdiplus;
  const float cx = (rect.left + rect.right) * 0.5f;
  const float cy = (rect.top + rect.bottom) * 0.5f;
  const float unit = (rect.bottom - rect.top) / 16.0f;
  const float half_w = 3.7f * unit;
  const float half_h = 2.6f * unit;
  PointF points[3] = {PointF(cx - half_w, cy + half_h * 0.7f),
                      PointF(cx + half_w, cy + half_h * 0.7f),
                      PointF(cx, cy - half_h * 1.3f)};
  SolidBrush brush(ToColor(color));
  graphics.FillPolygon(&brush, points, 3);
}

// ---- n46: icon-font outlines used by the text slots ------------------------
// 「中/英/A」「半/全」「。，/, .」 are no longer painted with a text font.  Their
// shapes are the outlines of the Android build's bundled Community Material
// Design Icons font (extracted into StatusBarGlyphs.h) and are filled as
// polygons here, so the same artwork is used on both platforms and stays
// crisp at every DPI without an installed icon font.

const statusbar_glyphs::Glyph& StatusGlyph(StatusBarIcon icon) {
  using namespace statusbar_glyphs;
  switch (icon) {
    case StatusBarIcon::LatinLetters:
      return AlphabetLatin();
    case StatusBarIcon::LetterA:
      return FormatTextVariant();
    case StatusBarIcon::MoonHalf:
      return MoonFirstQuarter();
    case StatusBarIcon::MoonFull:
      return MoonFull();
    case StatusBarIcon::PunctChinese:
      return CircleOutline();
    case StatusBarIcon::PunctAscii:
      return Comma();
    case StatusBarIcon::Ideogram:
    default:
      return IdeogramCjkVariant();
  }
}

float GlyphWidth(const statusbar_glyphs::Glyph& glyph, float em) {
  return (glyph.xmax - glyph.xmin) * em / statusbar_glyphs::kUnitsPerEm;
}

float GlyphHeight(const statusbar_glyphs::Glyph& glyph, float em) {
  return (glyph.ymax - glyph.ymin) * em / statusbar_glyphs::kUnitsPerEm;
}

// Fills one glyph centred on (center_x, center_y).  `em` is the font size in
// pixels the glyph had in the icon font, so the ink keeps its designed size.
void FillGlyph(Gdiplus::Graphics& graphics,
               const statusbar_glyphs::Glyph& glyph, float center_x,
               float center_y, float em, COLORREF color) {
  using namespace Gdiplus;
  if (glyph.contour_count <= 0 || em <= 0.0f)
    return;
  const float scale = em / statusbar_glyphs::kUnitsPerEm;
  const float mid_x = (glyph.xmin + glyph.xmax) * 0.5f;
  const float mid_y = (glyph.ymin + glyph.ymax) * 0.5f;
  GraphicsPath path(FillModeWinding);
  int offset = 0;
  for (int contour = 0; contour < glyph.contour_count; ++contour) {
    const int count = glyph.contour_sizes[contour];
    if (count >= 3) {
      std::vector<PointF> points;
      points.reserve(static_cast<size_t>(count));
      for (int i = 0; i < count; ++i) {
        const int at = (offset + i) * 2;
        points.push_back(
            PointF(center_x + (glyph.xy[at] - mid_x) * scale,
                   center_y - (glyph.xy[at + 1] - mid_y) * scale));
      }
      path.AddPolygon(points.data(), count);
    }
    offset += count;
  }
  SolidBrush brush(ToColor(color));
  graphics.FillPath(&brush, &path);
}

void DrawGlyphIcon(Gdiplus::Graphics& graphics, const RECT& rect,
                   StatusBarIcon icon, float em, COLORREF color) {
  const float cx = (rect.left + rect.right) * 0.5f;
  const float cy = (rect.top + rect.bottom) * 0.5f;
  const statusbar_glyphs::Glyph& glyph = StatusGlyph(icon);
  FillGlyph(graphics, glyph, cx, cy, em, color);
}

// Two-glyph punctuation icons: 。， is a hollow ring + comma (both centred in
// the slot); , . is the comma with the dot sitting on its baseline.
void DrawPunctuationIcon(Gdiplus::Graphics& graphics, const RECT& rect,
                         bool ascii, float em, COLORREF color) {
  using namespace statusbar_glyphs;
  const float cx = (rect.left + rect.right) * 0.5f;
  const float cy = (rect.top + rect.bottom) * 0.5f;
  if (ascii) {
    const Glyph& comma = Comma();
    const Glyph& dot = Record();
    const float lw = GlyphWidth(comma, em);
    const float lh = GlyphHeight(comma, em);
    const float rw = GlyphWidth(dot, em);
    const float rh = GlyphHeight(dot, em);
    const float gap = em * 0.10f;
    const float left = cx - (lw + gap + rw) * 0.5f;
    const float top = cy - lh * 0.5f;
    FillGlyph(graphics, comma, left + lw * 0.5f, cy, em, color);
    // The period is aligned to the comma's baseline, not to its centre.
    const float dot_center =
        top + (std::min)((std::max)(lh * 0.74f, rh * 0.5f), lh - rh * 0.5f);
    FillGlyph(graphics, dot, left + lw + gap + rw * 0.5f, dot_center, em,
              color);
    return;
  }
  const Glyph& ring = CircleOutline();
  const Glyph& comma = Comma();
  const float lw = GlyphWidth(ring, em);
  const float rw = GlyphWidth(comma, em);
  const float gap = em * 0.08f;
  const float left = cx - (lw + gap + rw) * 0.5f;
  FillGlyph(graphics, ring, left + lw * 0.5f, cy, em, color);
  FillGlyph(graphics, comma, left + lw + gap + rw * 0.5f, cy, em, color);
}

void PumpMessages() {
  MSG message;
  while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
    if (message.message == WM_QUIT) {
      PostQuitMessage(static_cast<int>(message.wParam));
      return;
    }
    TranslateMessage(&message);
    DispatchMessageW(&message);
  }
}

}  // namespace

WeaselStatusBar::WeaselStatusBar(UI& ui) : m_ui(ui) {
  RegisterDefaults(*this);
}

WeaselStatusBar::~WeaselStatusBar() {
  Destroy();
}

void WeaselStatusBar::RegisterDefaults(WeaselStatusBar& bar) {
  // n46: the text slots are painted with vector icons (see StatusBarGlyphs.h)
  // and the former separate `caps` slot is gone.  A lit Caps Lock replaces
  // the 中/英 icon with a highlighted A, whichever input mode is active.
  // Labels are kept for accessibility and the self-test, but are not painted.
  StatusBarButton ascii;
  ascii.id = L"ascii";
  ascii.label = [](const Status& status) -> std::wstring {
    if (CapsLockIsOn())
      return L"A";
    return status.ascii_mode ? L"英" : L"中";
  };
  ascii.active = [](const Status& status) {
    return status.ascii_mode || CapsLockIsOn();
  };
  ascii.icon_for = [](const Status& status) {
    if (CapsLockIsOn())
      return StatusBarIcon::LetterA;
    return status.ascii_mode ? StatusBarIcon::LatinLetters
                             : StatusBarIcon::Ideogram;
  };
  ascii.width = 28;
  ascii.click = [&bar]() {
    const bool current = bar.m_last_status.ascii_mode;
    if (bar.m_option_callback)
      bar.m_option_callback("ascii_mode", !current);
  };
  bar.RegisterButton(std::move(ascii));

  StatusBarButton full_shape;
  full_shape.id = L"full_shape";
  full_shape.label = [](const Status& status) -> std::wstring {
    return status.full_shape ? L"全" : L"半";
  };
  full_shape.active = [](const Status& status) { return status.full_shape; };
  full_shape.icon_for = [](const Status& status) {
    return status.full_shape ? StatusBarIcon::MoonFull
                             : StatusBarIcon::MoonHalf;
  };
  full_shape.width = 28;
  full_shape.click = [&bar]() {
    const bool current = bar.m_last_status.full_shape;
    if (bar.m_option_callback)
      bar.m_option_callback("full_shape", !current);
  };
  bar.RegisterButton(std::move(full_shape));

  StatusBarButton punct;
  punct.id = L"punct";
  punct.label = [](const Status& status) -> std::wstring {
    return (status.ascii_mode || status.ascii_punct) ? L",." : L"。，";
  };
  punct.active = [](const Status& status) {
    return status.ascii_mode || status.ascii_punct;
  };
  punct.enabled = [](const Status& status) { return !status.ascii_mode; };
  punct.icon_for = [](const Status& status) {
    return (status.ascii_mode || status.ascii_punct)
               ? StatusBarIcon::PunctAscii
               : StatusBarIcon::PunctChinese;
  };
  punct.width = 28;
  punct.click = [&bar]() {
    const bool current = bar.m_last_status.ascii_punct;
    if (bar.m_option_callback)
      bar.m_option_callback("ascii_punct", !current);
  };
  bar.RegisterButton(std::move(punct));

  // BambooIME 符号面板入口：三角形按钮（与 Android 状态栏一致）。单击它
  // 打开小菜单；菜单中的“符号面板”项再打开符号面板。
  StatusBarButton symbols;
  symbols.id = L"symbols";
  symbols.icon = StatusBarIcon::Triangle;
  symbols.width = 26;
  symbols.click = [&bar]() {
    if (bar.m_symbols_callback)
      bar.m_symbols_callback();
  };
  bar.RegisterButton(std::move(symbols));

  // BambooIME 语音输入：点击开始 / 结束听写。真正的录音与识别由
  // BambooVoice.exe 负责，状态条只发一个切换信号。它和齿轮一样是矢量
  // 图标按钮；注册在 settings 之前，所以麦克风紧挨在齿轮左边，齿轮
  // 始终是最右端的按钮。
  StatusBarButton voice;
  voice.id = L"voice";
  voice.icon = StatusBarIcon::Microphone;
  voice.width = 26;
  voice.click = [&bar]() {
    if (bar.m_voice_callback)
      bar.m_voice_callback();
  };
  bar.RegisterButton(std::move(voice));

  StatusBarButton settings;
  settings.id = L"settings";
  settings.icon = StatusBarIcon::Gear;
  settings.width = 26;
  settings.click = [&bar]() {
    if (bar.m_settings_callback)
      bar.m_settings_callback();
  };
  bar.RegisterButton(std::move(settings));
}

void WeaselStatusBar::RegisterButton(StatusBarButton button) {
  if (button.id.empty())
    return;
  if (button.width <= 0)
    button.width = 34;
  m_buttons.push_back(std::move(button));
  if (m_hwnd.load()) {
    UpdateLayout();
    ClampToVisibleWorkArea();
    InvalidateRect(m_hwnd.load(), nullptr, FALSE);
  }
}

void WeaselStatusBar::UnregisterButton(const std::wstring& id) {
  auto it = std::find_if(m_buttons.begin(), m_buttons.end(),
                         [&id](const StatusBarButton& button) {
                           return button.id == id;
                         });
  if (it == m_buttons.end())
    return;
  m_buttons.erase(it);
  HWND hwnd = m_hwnd.load();
  if (hwnd) {
    UpdateLayout();
    ClampToVisibleWorkArea();
    InvalidateRect(hwnd, nullptr, FALSE);
  }
}

std::vector<WeaselStatusBar::ButtonView> WeaselStatusBar::Buttons() const {
  const Status status = m_last_status;
  std::vector<ButtonView> views;
  views.reserve(m_buttons.size());
  for (const auto& button : m_buttons) {
    ButtonView view;
    view.id = button.id;
    view.label = button.label ? button.label(status) : L"";
    view.active = button.active ? button.active(status) : false;
    view.enabled = button.enabled ? button.enabled(status) : true;
    view.visible = button.visible ? button.visible(status) : true;
    view.visible =
        view.visible &&
        m_bar_enabled &&
        std::find(m_hidden.begin(), m_hidden.end(), button.id) == m_hidden.end();
    view.icon = button.icon_for ? button.icon_for(status) : button.icon;
    views.push_back(std::move(view));
  }
  return views;
}

bool WeaselStatusBar::InvokeButton(const std::wstring& id) {
  for (const auto& view : Buttons()) {
    if (view.id != id)
      continue;
    if (!view.visible || !view.enabled)
      return false;
    for (const auto& button : m_buttons) {
      if (button.id == id) {
        const auto click = button.click;
        if (!click)
          return false;
        click();
        return true;
      }
    }
  }
  return false;
}

BOOL WeaselStatusBar::Create(HWND owner) {
  if (m_hwnd.load())
    return TRUE;
  if (!bamboo_menu::GdiplusToken())
    return FALSE;

  HINSTANCE instance = GetModuleHandleW(nullptr);
  WNDCLASSEXW existing = {sizeof(existing)};
  if (!GetClassInfoExW(instance, kStatusBarClass, &existing)) {
    WNDCLASSEXW window_class = {sizeof(window_class)};
    window_class.style = CS_HREDRAW | CS_VREDRAW;
    window_class.lpfnWndProc = &WeaselStatusBar::WindowProc;
    window_class.hInstance = instance;
    window_class.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    window_class.hbrBackground = nullptr;
    window_class.lpszClassName = kStatusBarClass;
    if (!RegisterClassExW(&window_class))
      return FALSE;
  }

  HWND hwnd = CreateWindowExW(
      WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
      kStatusBarClass, L"BambooIME 状态条", WS_POPUP, 0, 0, 10, 10, owner,
      nullptr, instance, this);
  if (!hwnd)
    return FALSE;
  // WM_NCCREATE stores the handle already; keep the contract explicit too.
  m_hwnd.store(hwnd);
  m_hidden = LoadHiddenButtons(PositionFilePath());
  m_bar_enabled = LoadBarEnabled(PositionFilePath());
  m_caps_on = CapsLockIsOn();
  {
    const bamboo_statusbar_theme::ColorMode mode =
        bamboo_statusbar_theme::LoadColorMode(PositionFilePath());
    m_follow_theme = mode == bamboo_statusbar_theme::ColorMode::FollowTheme;
    m_theme_signature = bamboo_statusbar_theme::PaletteSignature(
        bamboo_statusbar_theme::ResolvePalette(m_ui.style(), mode));
  }

  UpdateLayout();

  POINT position = {0, 0};
  bool saved = LoadPosition(position);
  if (!saved) {
    RECT work = {0, 0, GetSystemMetrics(SM_CXSCREEN),
                 GetSystemMetrics(SM_CYSCREEN)};
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &work, 0);
    const int margin = static_cast<int>(std::lround(12.0f * m_scale));
    position.x = work.right - m_width - margin;
    position.y = work.bottom - m_height - margin;
  }
  RECT rect = {position.x, position.y, position.x + m_width,
               position.y + m_height};
  HMONITOR monitor = MonitorFromRect(&rect, MONITOR_DEFAULTTONEAREST);
  MONITORINFO info = {sizeof(info)};
  if (monitor && GetMonitorInfoW(monitor, &info)) {
    const RECT& work = info.rcWork;
    position.x =
        ClampInt(position.x, work.left, work.right - m_width);
    position.y =
        ClampInt(position.y, work.top, work.bottom - m_height);
  }

  SetWindowPos(hwnd, HWND_TOPMOST, position.x, position.y, m_width, m_height,
               SWP_NOACTIVATE);
  // Push the first per-pixel-alpha surface before the bar is first shown.
  UpdateLayered();
  SetTimer(hwnd, kStatusPollTimer, kStatusPollMs, nullptr);
  return TRUE;
}

void WeaselStatusBar::Destroy() {
  HWND hwnd = m_hwnd.load();
  if (hwnd && IsWindow(hwnd)) {
    if (GetCapture() == hwnd)
      ReleaseCapture();
    m_tracking_mouse = false;
    m_dragging = false;
    m_pressed_button = -1;
    m_hover_button = -1;
    m_hwnd.store(nullptr);
    DestroyWindow(hwnd);
  } else {
    m_hwnd.store(nullptr);
  }
}

void WeaselStatusBar::RequestRefresh() {
  Status status = m_ui.status();
  {
    std::lock_guard<std::mutex> lock(m_state_mutex);
    m_pending.status = status;
    m_pending.valid = true;
  }
  HWND hwnd = m_hwnd.load();
  if (hwnd)
    PostMessageW(hwnd, WM_STATUS_REFRESH, 0, 0);
}

void WeaselStatusBar::OnActivationChanged(bool active) {
  {
    std::lock_guard<std::mutex> lock(m_state_mutex);
    m_pending_active = active;
  }
  HWND hwnd = m_hwnd.load();
  if (hwnd)
    PostMessageW(hwnd, WM_STATUS_REFRESH, 0, 0);
}

void WeaselStatusBar::SetCaptureSuppressed(bool suppressed) {
  m_capture_suppressed.store(suppressed);
  HWND hwnd = m_hwnd.load();
  if (hwnd)
    SendMessageW(hwnd, WM_STATUS_REFRESH, 0, 0);
}

void WeaselStatusBar::ApplyRefresh() {
  Snapshot snapshot;
  bool active = false;
  {
    std::lock_guard<std::mutex> lock(m_state_mutex);
    snapshot = m_pending;
    active = m_pending_active;
  }
  HWND hwnd = m_hwnd.load();
  if (!hwnd || !IsWindow(hwnd))
    return;

  std::vector<std::wstring> hidden = LoadHiddenButtons(PositionFilePath());
  const bool hidden_changed = hidden != m_hidden;
  if (hidden_changed)
    m_hidden = std::move(hidden);
  const bool enabled = LoadBarEnabled(PositionFilePath());
  const bool enabled_changed = enabled != m_bar_enabled;
  if (enabled_changed)
    m_bar_enabled = enabled;
  // The settings page saves the hidden button list and the colour mode in the
  // same file; resolve both here so one refresh updates visibility and colours.
  const bamboo_statusbar_theme::ColorMode mode =
      bamboo_statusbar_theme::LoadColorMode(PositionFilePath());
  const bool follow = mode == bamboo_statusbar_theme::ColorMode::FollowTheme;
  const unsigned long long signature = bamboo_statusbar_theme::PaletteSignature(
      bamboo_statusbar_theme::ResolvePalette(m_ui.style(), mode));
  const bool palette_changed =
      follow != m_follow_theme || signature != m_theme_signature;
  if (palette_changed) {
    m_follow_theme = follow;
    m_theme_signature = signature;
  }
  const bool changed = hidden_changed || enabled_changed || palette_changed ||
                       !m_last_valid ||
                       !snapshot.valid || !(snapshot.status == m_last_status);
  if (snapshot.valid) {
    m_last_status = snapshot.status;
    m_last_valid = true;
  }
  m_last_active = active;
  if (changed)
    UpdateLayout();

  const bool show = m_bar_enabled && active && m_last_valid &&
                    !m_last_status.disabled &&
                    !m_slot_rects.empty() && !m_capture_suppressed.load();
  if (show) {
    if (!IsWindowVisible(hwnd)) {
      ShowWindow(hwnd, SW_SHOWNOACTIVATE);
      SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                   SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
    InvalidateRect(hwnd, nullptr, FALSE);
  } else {
    if (IsWindowVisible(hwnd))
      ShowWindow(hwnd, SW_HIDE);
    m_hover_button = -1;
    m_pressed_button = -1;
    m_dragging = false;
    if (GetCapture() == hwnd)
      ReleaseCapture();
  }
}

void WeaselStatusBar::UpdateLayout() {
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return;
  const UINT previous_dpi = m_dpi;
  m_dpi = bamboo_menu::DpiForWindowCompat(hwnd);
  if (!m_dpi)
    m_dpi = 96;
  m_scale = static_cast<float>(m_dpi) / 96.0f;
  const bool dpi_changed = previous_dpi != m_dpi;

  // n46: the bar is one third narrower and one fifth lower than the n16q
  // layout; the outer padding and the per-button widths were tightened too.
  const int gap = (std::max)(1, static_cast<int>(std::lround(1.0f * m_scale)));
  const int padding =
      (std::max)(1, static_cast<int>(std::lround(3.0f * m_scale)));
  const int height =
      (std::max)(24, static_cast<int>(std::lround(29.0f * m_scale)));

  m_slot_rects.clear();
  m_slot_buttons.clear();
  int x = padding;
  for (size_t i = 0; i < m_buttons.size(); ++i) {
    const auto& button = m_buttons[i];
    if (std::find(m_hidden.begin(), m_hidden.end(), button.id) !=
        m_hidden.end())
      continue;
    if (button.visible && !button.visible(m_last_status))
      continue;
    const int width =
        (std::max)(padding * 2,
                   static_cast<int>(std::lround(button.width * m_scale)));
    RECT slot = {x, padding, x + width, height - padding};
    m_slot_rects.push_back(slot);
    m_slot_buttons.push_back(i);
    x += width + gap;
  }
  const int new_width =
      (std::max)(height, m_slot_rects.empty()
                             ? padding * 2
                             : static_cast<int>(m_slot_rects.back().right) + padding);
  const int new_height = height;

  RECT current = {0};
  GetWindowRect(hwnd, &current);
  const bool size_changed =
      new_width != (current.right - current.left) ||
      new_height != (current.bottom - current.top);
  m_width = new_width;
  m_height = new_height;
  if (size_changed || dpi_changed) {
    SetWindowPos(hwnd, nullptr, 0, 0, m_width, m_height,
                 SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
  }
}

void WeaselStatusBar::ClampToVisibleWorkArea() {
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return;
  RECT rect = {0};
  GetWindowRect(hwnd, &rect);
  MoveWindowClamped(rect.left, rect.top);
}

void WeaselStatusBar::MoveWindowClamped(int x, int y) {
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return;
  RECT rect = {x, y, x + m_width, y + m_height};
  HMONITOR monitor = MonitorFromRect(&rect, MONITOR_DEFAULTTONEAREST);
  MONITORINFO info = {sizeof(info)};
  if (monitor && GetMonitorInfoW(monitor, &info)) {
    const RECT& work = info.rcWork;
    x = ClampInt(x, work.left, work.right - m_width);
    y = ClampInt(y, work.top, work.bottom - m_height);
  }
  SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0,
               SWP_NOSIZE | SWP_NOACTIVATE);
}

std::wstring WeaselStatusBar::PositionFilePath() const {
  return (WeaselUserDataPath() / L"bamboo-statusbar.ini").wstring();
}

bool WeaselStatusBar::LoadPosition(POINT& position) const {
  if (EnvString(L"BAMBOOIME_STATUSBAR_DEFAULT") == L"1")
    return false;
  const std::wstring path = PositionFilePath();
  wchar_t x_text[64] = {0};
  wchar_t y_text[64] = {0};
  GetPrivateProfileStringW(L"statusbar", L"x", L"", x_text,
                           static_cast<DWORD>(_countof(x_text)), path.c_str());
  GetPrivateProfileStringW(L"statusbar", L"y", L"", y_text,
                           static_cast<DWORD>(_countof(y_text)), path.c_str());
  if (!x_text[0] || !y_text[0])
    return false;
  wchar_t* x_end = nullptr;
  wchar_t* y_end = nullptr;
  const long x = wcstol(x_text, &x_end, 10);
  const long y = wcstol(y_text, &y_end, 10);
  if (x_end == x_text || y_end == y_text || *x_end || *y_end)
    return false;
  position.x = static_cast<int>(x);
  position.y = static_cast<int>(y);
  return true;
}

void WeaselStatusBar::SavePosition() {
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return;
  RECT rect = {0};
  GetWindowRect(hwnd, &rect);
  const std::wstring path = PositionFilePath();
  std::error_code error;
  const std::filesystem::path file(path);
  if (file.has_parent_path())
    std::filesystem::create_directories(file.parent_path(), error);
  const std::wstring x = std::to_wstring(rect.left);
  const std::wstring y = std::to_wstring(rect.top);
  WritePrivateProfileStringW(L"statusbar", L"x", x.c_str(), path.c_str());
  WritePrivateProfileStringW(L"statusbar", L"y", y.c_str(), path.c_str());
}

int WeaselStatusBar::SlotAt(POINT client_point) const {
  for (size_t i = 0; i < m_slot_rects.size(); ++i) {
    if (PtInRect(&m_slot_rects[i], client_point))
      return static_cast<int>(m_slot_buttons[i]);
  }
  return -1;
}

int WeaselStatusBar::SlotForButton(size_t button_index) const {
  for (size_t i = 0; i < m_slot_buttons.size(); ++i) {
    if (m_slot_buttons[i] == button_index)
      return static_cast<int>(i);
  }
  return -1;
}

bool WeaselStatusBar::GetButtonScreenRect(const std::wstring& id,
                                          RECT& out) const {
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return false;
  for (size_t i = 0; i < m_buttons.size(); ++i) {
    if (m_buttons[i].id != id)
      continue;
    const int slot = SlotForButton(i);
    if (slot < 0 || slot >= static_cast<int>(m_slot_rects.size()))
      return false;
    RECT rect = m_slot_rects[static_cast<size_t>(slot)];
    MapWindowPoints(hwnd, nullptr, reinterpret_cast<POINT*>(&rect), 2);
    out = rect;
    return true;
  }
  return false;
}

void WeaselStatusBar::EnsureMouseLeaveTracking() {
  if (m_tracking_mouse)
    return;
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return;
  TRACKMOUSEEVENT event = {sizeof(event), TME_LEAVE, hwnd, 0};
  if (TrackMouseEvent(&event))
    m_tracking_mouse = true;
}

void WeaselStatusBar::Draw(Gdiplus::Graphics& graphics, int width, int height) {
  using namespace Gdiplus;
  // Resolve from the effective runtime style on every paint so theme switches
  // and colour mode changes are reflected without extra wiring.
  const bamboo_statusbar_theme::Palette palette =
      bamboo_statusbar_theme::ResolvePalette(
          m_ui.style(),
          m_follow_theme ? bamboo_statusbar_theme::ColorMode::FollowTheme
                         : bamboo_statusbar_theme::ColorMode::Default);
  // Transparent canvas: the rounded bar and small rounded highlights are
  // alpha-antialiased into this surface, so no hard 1-bit region is needed.
  graphics.Clear(Color(0, 0, 0, 0));
  graphics.SetSmoothingMode(SmoothingModeAntiAlias);
  graphics.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
  graphics.SetPixelOffsetMode(PixelOffsetModeHalf);

  GraphicsPath bar_path;
  AddRoundRect(bar_path,
               RectF(0.0f, 0.0f, static_cast<REAL>(width),
                     static_cast<REAL>(height)),
               height * 0.5f);
  SolidBrush background(ToColor(palette.background));
  graphics.FillPath(&background, &bar_path);

  GraphicsPath border_path;
  AddRoundRect(border_path,
               RectF(0.5f, 0.5f, static_cast<REAL>(width) - 1.0f,
                     static_cast<REAL>(height) - 1.0f),
               (height - 1.0f) * 0.5f);
  Pen border_pen(ToColor(palette.border), 1.0f);
  graphics.DrawPath(&border_pen, &border_path);

  FontFamily yahei(L"Microsoft YaHei UI");
  FontFamily segoe(L"Segoe UI");
  FontFamily* family = &segoe;
  if (yahei.GetLastStatus() == Ok)
    family = &yahei;
  Font font(family, 14.0f * m_scale, FontStyleRegular, UnitPixel);

  StringFormat format;
  format.SetAlignment(StringAlignmentCenter);
  format.SetLineAlignment(StringAlignmentCenter);
  format.SetFormatFlags(StringFormatFlagsNoWrap);
  format.SetTrimming(StringTrimmingNone);

  const int inset_x =
      (std::max)(1, static_cast<int>(std::lround(2.0f * m_scale)));
  const int inset_y =
      (std::max)(1, static_cast<int>(std::lround(1.0f * m_scale)));

  for (size_t slot = 0; slot < m_slot_rects.size(); ++slot) {
    const RECT& rect = m_slot_rects[slot];
    const size_t button_index = m_slot_buttons[slot];
    if (button_index >= m_buttons.size())
      continue;
    const StatusBarButton& button = m_buttons[button_index];
    const bool active = button.active ? button.active(m_last_status) : false;
    const bool enabled = button.enabled ? button.enabled(m_last_status) : true;
    const bool hovered = static_cast<int>(button_index) == m_hover_button;
    const bool pressed = static_cast<int>(button_index) == m_pressed_button;

    if (active || hovered || pressed) {
      COLORREF fill = palette.hover;
      if (active) {
        fill = hovered ? palette.active_hover : palette.active;
        if (pressed)
          fill = palette.active_pressed;
      } else if (pressed) {
        fill = palette.pressed;
      }
      RECT pill = rect;
      pill.left += inset_x;
      pill.right -= inset_x;
      pill.top += inset_y;
      pill.bottom -= inset_y;
      if (pill.right - pill.left >= 4 && pill.bottom - pill.top >= 4) {
        const float radius =
            (std::min)(6.0f * m_scale, (pill.bottom - pill.top) * 0.5f);
        FillRoundRect(graphics, pill, radius, fill);
      }
    }

    COLORREF foreground = palette.text;
    if (!enabled)
      foreground = palette.text_disabled;
    else if (active)
      foreground = palette.text_active;

    const StatusBarIcon icon =
        button.icon_for ? button.icon_for(m_last_status) : button.icon;
    if (icon == StatusBarIcon::Gear) {
      DrawGear(graphics, rect, foreground);
    } else if (icon == StatusBarIcon::Microphone) {
      DrawMicrophone(graphics, rect, foreground);
    } else if (icon == StatusBarIcon::Triangle) {
      DrawTriangle(graphics, rect, foreground);
    } else if (icon == StatusBarIcon::Ideogram ||
               icon == StatusBarIcon::LatinLetters) {
      DrawGlyphIcon(graphics, rect, icon,
                    (icon == StatusBarIcon::Ideogram ? 20.0f : 22.0f) * m_scale,
                    foreground);
    } else if (icon == StatusBarIcon::LetterA) {
      DrawGlyphIcon(graphics, rect, icon, 22.0f * m_scale, foreground);
    } else if (icon == StatusBarIcon::MoonHalf ||
               icon == StatusBarIcon::MoonFull) {
      DrawGlyphIcon(graphics, rect, icon,
                    (icon == StatusBarIcon::MoonHalf ? 18.0f : 17.0f) * m_scale,
                    foreground);
    } else if (icon == StatusBarIcon::PunctChinese ||
               icon == StatusBarIcon::PunctAscii) {
      DrawPunctuationIcon(graphics, rect,
                          icon == StatusBarIcon::PunctAscii,
                          15.0f * m_scale, foreground);
    } else if (button.label) {
      const std::wstring label = button.label(m_last_status);
      RectF text_rect(static_cast<REAL>(rect.left),
                      static_cast<REAL>(rect.top),
                      static_cast<REAL>(rect.right - rect.left),
                      static_cast<REAL>(rect.bottom - rect.top));
      SolidBrush text_brush(ToColor(foreground));
      graphics.DrawString(label.c_str(), static_cast<INT>(label.size()), &font,
                           text_rect, &format, &text_brush);
    }
  }
}

bool WeaselStatusBar::UpdateLayered() {
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return false;
  RECT client = {0};
  GetClientRect(hwnd, &client);
  const int width = client.right - client.left;
  const int height = client.bottom - client.top;
  if (width <= 0 || height <= 0)
    return false;

  HDC screen = GetDC(nullptr);
  HDC memory = screen ? CreateCompatibleDC(screen) : nullptr;
  BITMAPINFO info = {0};
  info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
  info.bmiHeader.biWidth = width;
  info.bmiHeader.biHeight = -height;  // top-down
  info.bmiHeader.biPlanes = 1;
  info.bmiHeader.biBitCount = 32;
  info.bmiHeader.biCompression = BI_RGB;
  void* bits = nullptr;
  HBITMAP dib =
      memory ? CreateDIBSection(memory, &info, DIB_RGB_COLORS, &bits, nullptr, 0)
             : nullptr;
  bool updated = false;
  if (screen && memory && dib && bits) {
    HGDIOBJ old = SelectObject(memory, dib);
    {
      // Wrap the DIB bits as a premultiplied-ARGB GDI+ bitmap.  Drawing via
      // Graphics(HDC) does not give us reliable alpha; a PARGB Bitmap does.
      Gdiplus::Bitmap bitmap(
          width, height, width * 4, PixelFormat32bppPARGB,
          static_cast<BYTE*>(bits));
      Gdiplus::Graphics graphics(&bitmap);
      Draw(graphics, width, height);
      graphics.Flush(Gdiplus::FlushIntentionSync);
    }
    RECT window_rect = {0, 0, 0, 0};
    GetWindowRect(hwnd, &window_rect);
    POINT destination = {window_rect.left, window_rect.top};
    POINT source = {0, 0};
    SIZE size = {width, height};
    BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
    updated = UpdateLayeredWindow(hwnd, screen, &destination, &size, memory,
                                  &source, 0, &blend, ULW_ALPHA) != FALSE;
    SelectObject(memory, old);
  }
  if (dib)
    DeleteObject(dib);
  if (memory)
    DeleteDC(memory);
  if (screen)
    ReleaseDC(nullptr, screen);
  return updated;
}

void WeaselStatusBar::Paint(HDC hdc) {
  RECT client = {0};
  HWND hwnd = m_hwnd.load();
  if (!hwnd)
    return;
  GetClientRect(hwnd, &client);
  const int width = client.right - client.left;
  const int height = client.bottom - client.top;
  if (width <= 0 || height <= 0)
    return;

  HDC memory = CreateCompatibleDC(hdc);
  HBITMAP bitmap = memory ? CreateCompatibleBitmap(hdc, width, height) : nullptr;
  if (!memory || !bitmap) {
    if (bitmap)
      DeleteObject(bitmap);
    if (memory)
      DeleteDC(memory);
    return;
  }
  HGDIOBJ old_bitmap = SelectObject(memory, bitmap);
  {
    Gdiplus::Graphics graphics(memory);
    Draw(graphics, width, height);
  }
  BitBlt(hdc, 0, 0, width, height, memory, 0, 0, SRCCOPY);
  SelectObject(memory, old_bitmap);
  DeleteObject(bitmap);
  DeleteDC(memory);
}

LRESULT CALLBACK WeaselStatusBar::WindowProc(HWND hwnd,
                                             UINT message,
                                             WPARAM wparam,
                                             LPARAM lparam) {
  WeaselStatusBar* self = nullptr;
  if (message == WM_NCCREATE) {
    const CREATESTRUCTW* create =
        reinterpret_cast<const CREATESTRUCTW*>(lparam);
    self = static_cast<WeaselStatusBar*>(create->lpCreateParams);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
    if (self)
      self->m_hwnd.store(hwnd);
  } else {
    self = reinterpret_cast<WeaselStatusBar*>(
        GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  }
  if (self) {
    if (message == WM_NCDESTROY) {
      const LRESULT result = DefWindowProcW(hwnd, message, wparam, lparam);
      self->m_hwnd.store(nullptr);
      SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
      return result;
    }
    const LRESULT result = self->HandleMessage(message, wparam, lparam);
    return result;
  }
  return DefWindowProcW(hwnd, message, wparam, lparam);
}

LRESULT WeaselStatusBar::HandleMessage(UINT message,
                                       WPARAM wparam,
                                       LPARAM lparam) {
  HWND hwnd = m_hwnd.load();
  switch (message) {
    case WM_STATUS_REFRESH:
      ApplyRefresh();
      return 0;
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT paint = {0};
      HDC dc = BeginPaint(hwnd, &paint);
      if (dc) {
        if (!UpdateLayered())
          Paint(dc);
        EndPaint(hwnd, &paint);
      }
      return 0;
    }
    case WM_TIMER:
      if (wparam == kStatusPollTimer) {
        bool dirty = false;
        const bool caps = CapsLockIsOn();
        if (caps != m_caps_on) {
          m_caps_on = caps;
          dirty = true;
        }
        {
          // Poll the colour mode and the resolved palette signature.  In
          // follow mode a theme switch or a status bar settings save repaints
          // the bar; in default mode the palette stays fixed.
          const bamboo_statusbar_theme::ColorMode mode =
              bamboo_statusbar_theme::LoadColorMode(PositionFilePath());
          const bool follow =
              mode == bamboo_statusbar_theme::ColorMode::FollowTheme;
          const unsigned long long signature =
              bamboo_statusbar_theme::PaletteSignature(
                  bamboo_statusbar_theme::ResolvePalette(m_ui.style(), mode));
          if (follow != m_follow_theme || signature != m_theme_signature) {
            m_follow_theme = follow;
            m_theme_signature = signature;
            dirty = true;
          }
        }
        const std::vector<std::wstring> hidden =
            LoadHiddenButtons(PositionFilePath());
        const bool bar_enabled = LoadBarEnabled(PositionFilePath());
        if (hidden != m_hidden || bar_enabled != m_bar_enabled) {
          // Reread inside ApplyRefresh so visibility also follows the new
          // slot list or master switch (hiding every button disables the bar).
          ApplyRefresh();
        } else if (dirty) {
          InvalidateRect(hwnd, nullptr, FALSE);
        }
        return 0;
      }
      break;
    case WM_PRINTCLIENT:
      if ((wparam & PRF_CLIENT) && lparam)
        Paint(reinterpret_cast<HDC>(lparam));
      return 0;
    case WM_PRINT:
      if (lparam) {
        HDC dc = reinterpret_cast<HDC>(lparam);
        if (wparam & PRF_ERASEBKGND) {
          RECT rect = {0};
          GetClientRect(hwnd, &rect);
          const bamboo_statusbar_theme::Palette palette =
              bamboo_statusbar_theme::ResolvePalette(
                  m_ui.style(),
                  m_follow_theme
                      ? bamboo_statusbar_theme::ColorMode::FollowTheme
                      : bamboo_statusbar_theme::ColorMode::Default);
          HBRUSH brush = CreateSolidBrush(palette.background);
          FillRect(dc, &rect, brush);
          DeleteObject(brush);
        }
        if (wparam & PRF_CLIENT)
          Paint(dc);
      }
      return 0;
    case WM_MOUSEACTIVATE:
      return MA_NOACTIVATE;
    case WM_MOUSEMOVE: {
      POINT client = {static_cast<short>(LOWORD(lparam)),
                      static_cast<short>(HIWORD(lparam))};
      if (GetCapture() == hwnd) {
        if (!m_dragging && m_pressed_button >= 0) {
          POINT cursor = client;
          ClientToScreen(hwnd, &cursor);
          const int dx = abs(cursor.x - m_drag_down.x);
          const int dy = abs(cursor.y - m_drag_down.y);
          const int threshold =
              (std::max)(4, static_cast<int>(std::lround(4.0f * m_scale)));
          if (dx >= threshold || dy >= threshold) {
            m_dragging = true;
            m_hover_button = -1;
          }
        }
        if (!m_dragging)
          return 0;
        POINT cursor = client;
        ClientToScreen(hwnd, &cursor);
        const int target_x =
            m_drag_origin.x + (cursor.x - m_drag_down.x);
        const int target_y =
            m_drag_origin.y + (cursor.y - m_drag_down.y);
        MoveWindowClamped(target_x, target_y);
        return 0;
      }
      const int hit = SlotAt(client);
      if (hit != m_hover_button) {
        m_hover_button = hit;
        InvalidateRect(hwnd, nullptr, FALSE);
      }
      EnsureMouseLeaveTracking();
      return 0;
    }
    case WM_MOUSELEAVE:
      m_tracking_mouse = false;
      if (m_hover_button != -1) {
        m_hover_button = -1;
        InvalidateRect(hwnd, nullptr, FALSE);
      }
      return 0;
    case WM_LBUTTONDOWN: {
      if (GetCapture() == hwnd)
        return 0;
      POINT client = {static_cast<short>(LOWORD(lparam)),
                      static_cast<short>(HIWORD(lparam))};
      POINT screen = client;
      ClientToScreen(hwnd, &screen);
      m_drag_down = screen;
      m_drag_origin.x = 0;
      m_drag_origin.y = 0;
      RECT window_rect = {0};
      GetWindowRect(hwnd, &window_rect);
      m_drag_origin.x = window_rect.left;
      m_drag_origin.y = window_rect.top;
      m_pressed_button = SlotAt(client);
      m_hover_button = m_pressed_button;
      m_dragging = false;
      SetCapture(hwnd);
      InvalidateRect(hwnd, nullptr, FALSE);
      return 0;
    }
    case WM_LBUTTONUP: {
      POINT client = {static_cast<short>(LOWORD(lparam)),
                      static_cast<short>(HIWORD(lparam))};
      const bool was_dragging = m_dragging;
      const int pressed = m_pressed_button;
      const int released_over = SlotAt(client);
      m_dragging = false;
      m_pressed_button = -1;
      if (GetCapture() == hwnd)
        ReleaseCapture();
      if (was_dragging) {
        SavePosition();
      } else if (pressed >= 0 && pressed == released_over &&
                 pressed < static_cast<int>(m_buttons.size())) {
        const StatusBarButton& button = m_buttons[pressed];
        const bool visible =
            !button.visible || button.visible(m_last_status);
        const bool enabled =
            !button.enabled || button.enabled(m_last_status);
        if (visible && enabled && button.click)
          button.click();
      }
      m_hover_button = released_over;
      InvalidateRect(hwnd, nullptr, FALSE);
      return 0;
    }
    case WM_CAPTURECHANGED:
      m_dragging = false;
      m_pressed_button = -1;
      InvalidateRect(hwnd, nullptr, FALSE);
      return 0;
    case WM_DPICHANGED:
      m_dpi = HIWORD(wparam);
      UpdateLayout();
      ClampToVisibleWorkArea();
      InvalidateRect(hwnd, nullptr, FALSE);
      return 0;
    case WM_DISPLAYCHANGE:
    case WM_SETTINGCHANGE:
      ClampToVisibleWorkArea();
      InvalidateRect(hwnd, nullptr, FALSE);
      return 0;
    case WM_DESTROY:
      KillTimer(hwnd, kStatusPollTimer);
      m_hwnd.store(nullptr);
      return 0;
    default:
      return DefWindowProcW(hwnd, message, wparam, lparam);
  }
}

int WeaselStatusBar::RunStatusBarCommand(const wchar_t* command) {
  const std::wstring normalized = TrimCommand(command);
  if (_wcsicmp(normalized.c_str(), L"/statusbar-demo") == 0)
    return RunDemo();
  if (_wcsicmp(normalized.c_str(), L"/statusbar-selftest") == 0)
    return RunSelfTest();
  return -1;
}

int WeaselStatusBar::RunDemo() {
  UI ui;
  Status& status = ui.status();
  status.schema_name = L"万象拼音";
  status.schema_id = L"wanxiang";
  const std::wstring state = EnvString(L"BAMBOOIME_STATUSBAR_DEMO_STATE");
  if (state == L"en") {
    status.ascii_mode = true;
  } else if (state == L"full") {
    status.full_shape = true;
  } else if (state == L"punct") {
    status.ascii_punct = true;
  } else if (state == L"all") {
    status.ascii_mode = true;
    status.ascii_punct = true;
    status.full_shape = true;
  }
  status.disabled = false;

  WeaselStatusBar bar(ui);
  const std::wstring log_path = EnvString(L"BAMBOOIME_STATUSBAR_DEMO_LOG");
  auto log = [&log_path](const std::string& line) {
    if (log_path.empty())
      return;
    std::ofstream out(log_path, std::ios::binary | std::ios::app);
    if (out)
      out << line << "\n";
  };
  bar.SetOptionHandler([&ui, &bar, &log](const std::string& option,
                                        bool value) {
    Status& current = ui.status();
    if (option == "ascii_mode")
      current.ascii_mode = value;
    else if (option == "full_shape")
      current.full_shape = value;
    else if (option == "ascii_punct")
      current.ascii_punct = value;
    log(option + "=" + (value ? "1" : "0"));
    bar.RequestRefresh();
  });
  bar.SetSettingsHandler([&log]() { log("settings"); });

  if (!bar.Create(nullptr))
    return 1;
  bar.RequestRefresh();
  bar.OnActivationChanged(true);

  DWORD duration = 10000;
  const std::wstring duration_text =
      EnvString(L"BAMBOOIME_STATUSBAR_DEMO_MS");
  if (!duration_text.empty()) {
    const long parsed = wcstol(duration_text.c_str(), nullptr, 10);
    if (parsed > 0 && parsed < 600000)
      duration = static_cast<DWORD>(parsed);
  }
  const ULONGLONG deadline = GetTickCount64() + duration;
  MSG message;
  while (GetTickCount64() < deadline) {
    while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
      if (message.message == WM_QUIT) {
        bar.Destroy();
        return static_cast<int>(message.wParam);
      }
      TranslateMessage(&message);
      DispatchMessageW(&message);
    }
    Sleep(10);
  }
  bar.Destroy();
  return 0;
}

int WeaselStatusBar::RunSelfTest() {
  // This command temporarily edits color_mode/hidden/enabled in the status-bar
  // ini and lets the poll timer repaint.  Never run those writes against a real
  // user profile: callers must opt into an isolated data root first.
  wchar_t isolated_root[2] = {0};
  if (GetEnvironmentVariableW(L"BAMBOOIME_ROOT", isolated_root,
                              _countof(isolated_root)) == 0) {
    const std::wstring log_path =
        EnvString(L"BAMBOOIME_STATUSBAR_SELFTEST_LOG");
    if (!log_path.empty()) {
      std::ofstream out(log_path, std::ios::binary | std::ios::trunc);
      if (out) {
        out << "FAILED BAMBOOIME_ROOT is required; refusing to modify the real "
               "user profile\nFAILED\n";
      }
    }
    return 1;
  }

  std::vector<std::string> lines;
  bool ok = true;
  auto check = [&](bool condition, const std::string& name) {
    if (!condition)
      ok = false;
    lines.push_back(std::string(condition ? "PASS " : "FAIL ") + name);
  };

  // The pixel assertions below describe the fixed dark palette.  Force the
  // documented default mode for the deterministic run and restore the saved
  // mode when the run finishes.
  const std::wstring bar_config_path = bamboo_statusbar_theme::ConfigFilePath();
  wchar_t saved_color_mode[64] = {0};
  GetPrivateProfileStringW(
      L"statusbar", L"color_mode", L"", saved_color_mode,
      static_cast<DWORD>(_countof(saved_color_mode)), bar_config_path.c_str());
  WritePrivateProfileStringW(L"statusbar", L"color_mode", L"default",
                             bar_config_path.c_str());
  WritePrivateProfileStringW(nullptr, nullptr, nullptr,
                             bar_config_path.c_str());

  UI ui;
  WeaselStatusBar bar(ui);
  int settings_calls = 0;
  int voice_calls = 0;
  int symbols_calls = 0;
  std::string last_option;
  bool last_value = false;
  bool option_called = false;
  bar.SetOptionHandler([&](const std::string& option, bool value) {
    last_option = option;
    last_value = value;
    option_called = true;
    Status& status = ui.status();
    if (option == "ascii_mode")
      status.ascii_mode = value;
    else if (option == "full_shape")
      status.full_shape = value;
    else if (option == "ascii_punct")
      status.ascii_punct = value;
    bar.RequestRefresh();
  });
  bar.SetSettingsHandler([&]() { ++settings_calls; });
  bar.SetVoiceHandler([&]() { ++voice_calls; });
  bar.SetSymbolsHandler([&]() { ++symbols_calls; });

  check(bar.ButtonCount() == 6, "six default buttons registered");
  check(bar.Create(nullptr) != FALSE, "status bar window created");
  bar.RequestRefresh();
  bar.OnActivationChanged(true);
  PumpMessages();

  auto labels = [&bar]() {
    std::vector<std::wstring> result;
    for (const auto& button : bar.Buttons())
      result.push_back(button.label);
    return result;
  };
  auto find_view = [&bar](const std::wstring& id,
                          WeaselStatusBar::ButtonView& out) {
    for (const auto& button : bar.Buttons()) {
      if (button.id == id) {
        out = button;
        return true;
      }
    }
    return false;
  };

  // n46: Caps Lock now lights the 中/英 slot itself with an A.  Pin the
  // documented override so the run does not depend on the machine's real Caps
  // Lock state; the process environment is restored before returning.
  wchar_t saved_caps_env[16] = {0};
  const DWORD saved_caps_len =
      GetEnvironmentVariableW(L"BAMBOOIME_STATUSBAR_CAPS", saved_caps_env,
                              static_cast<DWORD>(_countof(saved_caps_env)));
  auto set_caps_override = [](const wchar_t* value) {
    SetEnvironmentVariableW(L"BAMBOOIME_STATUSBAR_CAPS", value);
  };
  set_caps_override(L"0");
  bar.RequestRefresh();
  PumpMessages();

  {
    const auto values = labels();
    check(values.size() == 6 && values[0] == L"中" && values[1] == L"半" &&
              values[2] == L"。，" && values[3].empty() &&
              values[4].empty() && values[5].empty(),
          "default labels are 中/半/。，/triangle/mic/gear");
    WeaselStatusBar::ButtonView ascii_view;
    check(find_view(L"ascii", ascii_view) &&
              ascii_view.icon == StatusBarIcon::Ideogram &&
              ascii_view.active == false,
          "Chinese mode paints the 文 ideogram without highlight");
    WeaselStatusBar::ButtonView half_view;
    check(find_view(L"full_shape", half_view) &&
              half_view.icon == StatusBarIcon::MoonHalf &&
              half_view.active == false,
          "half-width mode paints the half moon");
    WeaselStatusBar::ButtonView punct_view;
    check(find_view(L"punct", punct_view) &&
              punct_view.icon == StatusBarIcon::PunctChinese &&
              punct_view.label == L"。，" && punct_view.enabled &&
              punct_view.active == false,
          "Chinese punctuation paints the hollow ring + comma");
    check(!find_view(L"caps", ascii_view) && bar.ButtonCount() == 6,
          "the standalone caps slot is gone");
    WeaselStatusBar::ButtonView voice_view;
    WeaselStatusBar::ButtonView settings_view;
    check(find_view(L"voice", voice_view) &&
              voice_view.icon == StatusBarIcon::Microphone &&
              voice_view.enabled && !voice_view.active,
          "voice is an enabled microphone icon button");
    check(find_view(L"settings", settings_view) &&
              settings_view.icon == StatusBarIcon::Gear,
          "settings is a gear icon button");
    WeaselStatusBar::ButtonView symbols_view;
    check(find_view(L"symbols", symbols_view) &&
              symbols_view.icon == StatusBarIcon::Triangle &&
              symbols_view.label.empty() && symbols_view.enabled,
          "symbols is an enabled triangle icon button");
  }
  check(IsWindowVisible(bar.GetHwnd()) != FALSE,
        "visible after activation with a fresh status");
  {
    const auto ordered = bar.Buttons();
    const bool triangle_at_3 =
        ordered.size() == 6 && ordered[3].id == L"symbols" &&
        ordered[3].icon == StatusBarIcon::Triangle;
    const bool mic_at_4 =
        ordered.size() == 6 && ordered[4].id == L"voice" &&
        ordered[4].icon == StatusBarIcon::Microphone;
    const bool gear_at_5 =
        ordered.size() == 6 && ordered[5].id == L"settings" &&
        ordered[5].icon == StatusBarIcon::Gear;
    check(triangle_at_3 && mic_at_4 && gear_at_5,
          "triangle, microphone and gear are registered in that order");
    check(bar.m_slot_buttons.size() == 6 &&
              bar.m_buttons[bar.m_slot_buttons.back()].id == L"settings" &&
              bar.m_buttons[bar.m_slot_buttons[bar.m_slot_buttons.size() - 2]]
                      .id == L"voice" &&
              bar.m_buttons[bar.m_slot_buttons[bar.m_slot_buttons.size() - 3]]
                      .id == L"symbols",
          "gear rightmost, microphone left of it, triangle left of the microphone");
  }

  // ---- n46: Caps Lock turns the 中/英 slot into a highlighted A -------------
  {
    set_caps_override(L"1");
    bar.RequestRefresh();
    PumpMessages();
    const auto values = labels();
    check(values.size() == 6 && values[0] == L"A" && values[1] == L"半" &&
              values[2] == L"。，",
          "Caps Lock replaces only the first label with A");
    WeaselStatusBar::ButtonView ascii_view;
    check(find_view(L"ascii", ascii_view) &&
              ascii_view.icon == StatusBarIcon::LetterA && ascii_view.active,
          "Caps Lock paints a highlighted A in the 中/英 slot");
    bar.RequestRefresh();
    PumpMessages();
    ui.status().ascii_mode = true;
    bar.RequestRefresh();
    PumpMessages();
    WeaselStatusBar::ButtonView english_caps;
    check(find_view(L"ascii", english_caps) &&
              english_caps.icon == StatusBarIcon::LetterA &&
              english_caps.label == L"A" && english_caps.active,
          "Caps Lock keeps the A lit in English mode too");
    set_caps_override(L"0");
    bar.RequestRefresh();
    PumpMessages();
    WeaselStatusBar::ButtonView english;
    check(find_view(L"ascii", english) &&
              english.icon == StatusBarIcon::LatinLetters &&
              english.label == L"英" && english.active,
          "without Caps Lock English mode paints the ab icon highlighted");
    ui.status().ascii_mode = false;
    bar.RequestRefresh();
    PumpMessages();
    WeaselStatusBar::ButtonView chinese;
    check(find_view(L"ascii", chinese) &&
              chinese.icon == StatusBarIcon::Ideogram &&
              chinese.label == L"中" && !chinese.active,
          "clearing Caps Lock restores the 文 icon in Chinese mode");
  }

  // ---- n46 visual contract: one third narrower, one fifth lower ------------
  {
    const int gap =
        (std::max)(1, static_cast<int>(std::lround(1.0f * bar.m_scale)));
    bool gaps_ok = bar.m_slot_rects.size() == 6;
    for (size_t i = 1; i < bar.m_slot_rects.size(); ++i) {
      if (bar.m_slot_rects[i].left - bar.m_slot_rects[i - 1].right != gap)
        gaps_ok = false;
    }
    check(gaps_ok, "adjacent buttons are separated by the 1 px gap");
    if (bar.m_dpi == 96) {
      check(bar.m_width == 173,
            "status bar width is 173 px at 96 DPI (was 262)");
      check(bar.m_height == 29,
            "status bar height is 29 px at 96 DPI (was 36)");
      check(bar.m_slot_rects.size() == 6 &&
                bar.m_slot_rects[0].right - bar.m_slot_rects[0].left == 28 &&
                bar.m_slot_rects[1].right - bar.m_slot_rects[1].left == 28 &&
                bar.m_slot_rects[2].right - bar.m_slot_rects[2].left == 28 &&
                bar.m_slot_rects[3].right - bar.m_slot_rects[3].left == 26 &&
                bar.m_slot_rects[4].right - bar.m_slot_rects[4].left == 26 &&
                bar.m_slot_rects[5].right - bar.m_slot_rects[5].left == 26,
            "text slots are 28 px and icon-only slots 26 px at 96 DPI");
    }
  }

  // Render the bar off-screen and inspect pixels: the triangle must point up
  // and the microphone glyph must be drawn at 80%.
  {
    using namespace Gdiplus;
    Bitmap bitmap(bar.m_width, bar.m_height, PixelFormat32bppPARGB);
    Graphics graphics(&bitmap);
    bar.Draw(graphics, bar.m_width, bar.m_height);
    graphics.Flush(FlushIntentionSync);
    auto brightness = [&](int x, int y) {
      Color c;
      if (bitmap.GetPixel(x, y, &c) != Ok)
        return 0;
      return static_cast<int>(c.GetR()) + c.GetG() + c.GetB();
    };
    {
      const RECT& tri = bar.m_slot_rects[3];
      const float u = (tri.bottom - tri.top) / 16.0f;
      const int cx = (tri.left + tri.right) / 2;
      const int cy = (tri.top + tri.bottom) / 2;
      // Inside an upward triangle: the top apex and the lower-left corner.
      const int apex = brightness(cx, cy - static_cast<int>(2.0f * u));
      const int low_left = brightness(cx - 1, cy);
      // Outside an upward triangle (would be lit by a downward one).
      const int below = brightness(cx, cy + static_cast<int>(2.6f * u));
      const int upper_left = brightness(cx - static_cast<int>(2.5f * u),
                                        cy - static_cast<int>(2.2f * u));
      check(apex > 300 && low_left > 300 && below < 300 && upper_left < 300,
            "symbols triangle points up");
    }
    {
      const RECT& mic = bar.m_slot_rects[4];
      const float u = (mic.bottom - mic.top) / 16.0f;
      int top = mic.bottom, bottom = mic.top;
      for (int y = mic.top; y < mic.bottom; ++y) {
        for (int x = mic.left; x < mic.right; ++x) {
          if (brightness(x, y) > 300) {
            top = (std::min)(top, y);
            bottom = (std::max)(bottom, y);
          }
        }
      }
      const float height = static_cast<float>(bottom - top + 1);
      // The pre-n16q glyph spanned 5.9u above and 5.3u below the centre plus a
      // 1.35u pen = 12.55u.  At 80% that is ~10.04u.
      check(height >= 9.0f * u && height <= 11.2f * u,
            "microphone glyph is 80% of its previous size");
    }
  }

  // Exercise the real hit-testing/click path by sending button messages to
  // the hidden test window. The active ascii button is the first slot.
  {
    const auto& slot = bar.m_slot_rects[0];
    const POINT point = {(slot.left + slot.right) / 2,
                         (slot.top + slot.bottom) / 2};
    const LPARAM coordinates = MAKELPARAM(point.x, point.y);
    SendMessageW(bar.GetHwnd(), WM_LBUTTONDOWN, MK_LBUTTON, coordinates);
    SendMessageW(bar.GetHwnd(), WM_LBUTTONUP, 0, coordinates);
    PumpMessages();
    check(option_called && last_option == "ascii_mode" && last_value,
          "mouse click on 中 toggles ascii_mode on");
    check(ui.status().ascii_mode, "ascii_mode applied to the UI status");
    WeaselStatusBar::ButtonView ascii;
    check(find_view(L"ascii", ascii) && ascii.label == L"英" &&
              ascii.active,
          "ascii button shows 英 highlighted");
    {
      using namespace Gdiplus;
      // sample the plain active state: a lingering hover would paint the
      // lighter "active hover" green instead of the base highlight
      bar.m_hover_button = -1;
      bar.m_pressed_button = -1;
      Bitmap bitmap(bar.m_width, bar.m_height, PixelFormat32bppPARGB);
      Graphics graphics(&bitmap);
      bar.Draw(graphics, bar.m_width, bar.m_height);
      graphics.Flush(FlushIntentionSync);
      const RECT& slot_rect = bar.m_slot_rects[0];
      const int inset_x =
          (std::max)(1, static_cast<int>(std::lround(2.0f * bar.m_scale)));
      Color c;
      bitmap.GetPixel(slot_rect.left + inset_x + 2,
                      (slot_rect.top + slot_rect.bottom) / 2, &c);
      check(c.GetR() == 76 && c.GetG() == 175 && c.GetB() == 80,
            "active highlight is tender green RGB(76, 175, 80)");
    }
    WeaselStatusBar::ButtonView punct;
    check(find_view(L"punct", punct) && punct.label == L",." &&
              !punct.enabled && punct.active,
          "punctuation follows English mode and is disabled while ascii");
    check(!bar.InvokeButton(L"punct"),
          "disabled punctuation button ignores clicks");
  }

  check(bar.InvokeButton(L"full_shape"), "full_shape button can be invoked");
  PumpMessages();
  check(ui.status().full_shape, "full_shape applied to the UI status");
  {
    WeaselStatusBar::ButtonView full;
    check(find_view(L"full_shape", full) && full.label == L"全" &&
              full.active,
          "full_shape button shows 全 highlighted");
  }

  check(bar.InvokeButton(L"ascii"), "ascii button can be invoked from code");
  PumpMessages();
  check(!ui.status().ascii_mode, "ascii toggled back off");
  check(bar.InvokeButton(L"punct"),
        "punctuation button is enabled again in Chinese mode");
  PumpMessages();
  check(ui.status().ascii_punct, "ascii_punct toggled on");
  {
    WeaselStatusBar::ButtonView punct;
    check(find_view(L"punct", punct) && punct.label == L",." &&
              punct.active && punct.enabled,
          "Chinese mode with ascii_punct shows highlighted ,.");
  }
  check(bar.InvokeButton(L"punct"), "punctuation button toggles off");
  PumpMessages();
  check(!ui.status().ascii_punct, "ascii_punct toggled off");
  check(bar.InvokeButton(L"settings") && settings_calls == 1,
        "gear invokes the settings handler");
  check(bar.InvokeButton(L"voice") && voice_calls == 1,
        "microphone invokes the voice toggle handler");
  check(bar.InvokeButton(L"symbols") && symbols_calls == 1,
        "triangle invokes the symbols handler");

  bar.OnActivationChanged(false);
  PumpMessages();
  check(IsWindowVisible(bar.GetHwnd()) == FALSE,
        "hidden as soon as the input session loses focus");
  bar.OnActivationChanged(true);
  PumpMessages();
  check(IsWindowVisible(bar.GetHwnd()) != FALSE,
        "visible again after focus returns");
  ui.status().disabled = true;
  bar.RequestRefresh();
  PumpMessages();
  check(IsWindowVisible(bar.GetHwnd()) == FALSE,
        "hidden while the IME is in maintenance mode");
  ui.status().disabled = false;
  bar.RequestRefresh();
  PumpMessages();
  check(IsWindowVisible(bar.GetHwnd()) != FALSE,
        "visible after maintenance mode ends");

  bar.UnregisterButton(L"full_shape");
  check(bar.ButtonCount() == 5, "button unregister removes an existing button");
  {
    bool found_removed = false;
    for (const auto& button : bar.Buttons())
      found_removed = found_removed || button.id == L"full_shape";
    check(!found_removed, "removed button is gone from the rendered registry");
  }
  int extra_calls = 0;
  StatusBarButton extra;
  extra.id = L"extra";
  extra.label = [](const Status&) -> std::wstring { return L"增"; };
  extra.click = [&extra_calls]() { ++extra_calls; };
  bar.RegisterButton(std::move(extra));
  check(bar.ButtonCount() == 6 && bar.InvokeButton(L"extra") &&
            extra_calls == 1,
        "new button can be registered and invoked");
  bar.UnregisterButton(L"extra");
  check(bar.ButtonCount() == 5, "registered extra button can be removed");

  // End-to-end settings contract: another process writes [statusbar] hidden
  // in the shared ini.  The timer must reread it, drop the slot, ignore its
  // click, hide the bar when nothing remains, and bring it back on restore.
  {
    const std::wstring path = bar.PositionFilePath();
    wchar_t original[2048] = {0};
    GetPrivateProfileStringW(L"statusbar", L"hidden", L"", original,
                             static_cast<DWORD>(_countof(original)),
                             path.c_str());
    auto save_hidden = [&path](const wchar_t* value) {
      WritePrivateProfileStringW(L"statusbar", L"hidden", value, path.c_str());
      WritePrivateProfileStringW(nullptr, nullptr, nullptr, path.c_str());
    };
    save_hidden(L"ascii");
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    WeaselStatusBar::ButtonView ascii_view;
    // full_shape was unregistered above, so five buttons remain in the
    // registry; hiding ascii leaves four slots (punct, triangle, voice,
    // settings).
    check(find_view(L"ascii", ascii_view) && !ascii_view.visible &&
              bar.m_slot_rects.size() == 4 && !bar.InvokeButton(L"ascii"),
          "hidden ascii button leaves the layout and ignores clicks");

    save_hidden(L"ascii,full_shape,punct,symbols,voice,settings");
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    check(bar.m_slot_rects.empty() && !IsWindowVisible(bar.GetHwnd()),
          "hiding every button hides the whole status bar");

    save_hidden(original[0] ? original : nullptr);
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    check(bar.m_slot_rects.size() == 5 && IsWindowVisible(bar.GetHwnd()),
          "restoring hidden config restores slots and visibility");

    // n26: the master “关闭状态显示条” switch lives beside the per-button list.
    wchar_t original_enabled[32] = {0};
    GetPrivateProfileStringW(L"statusbar", L"enabled", L"", original_enabled,
                             static_cast<DWORD>(_countof(original_enabled)),
                             path.c_str());
    auto save_enabled = [&path](const wchar_t* value) {
      WritePrivateProfileStringW(L"statusbar", L"enabled", value, path.c_str());
      WritePrivateProfileStringW(nullptr, nullptr, nullptr, path.c_str());
    };
    save_enabled(L"0");
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    {
      WeaselStatusBar::ButtonView ascii_view;
      check(!bar.m_bar_enabled && !IsWindowVisible(bar.GetHwnd()) &&
                bar.m_slot_rects.size() == 5 &&
                find_view(L"ascii", ascii_view) && !ascii_view.visible &&
                !bar.InvokeButton(L"ascii") && settings_calls == 1,
            "enabled=0 hides the whole status bar, keeps its button layout and ignores clicks");
    }
    save_enabled(L"1");
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    check(bar.m_bar_enabled && IsWindowVisible(bar.GetHwnd()) &&
              bar.m_slot_rects.size() == 5 &&
              bar.InvokeButton(L"settings") && settings_calls == 2,
          "enabled=1 restores the status bar and its retained button layout");
    save_enabled(original_enabled[0] ? original_enabled : nullptr);
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
  }

  // ---- palette mode contract and live refresh -------------------------------
  {
    using namespace bamboo_statusbar_theme;
    const Palette fixed = DefaultPalette();
    check(fixed.background == RGB(35, 35, 39) &&
              fixed.border == RGB(72, 72, 79) &&
              fixed.hover == RGB(58, 58, 64) &&
              fixed.pressed == RGB(75, 75, 82) &&
              fixed.active == RGB(76, 175, 80) &&
              fixed.active_hover == RGB(102, 187, 106) &&
              fixed.active_pressed == RGB(56, 142, 60) &&
              fixed.text == RGB(232, 232, 236) &&
              fixed.text_active == RGB(255, 255, 255) &&
              fixed.text_disabled == RGB(126, 126, 134) &&
              fixed.popup.back == RGB(35, 35, 39) &&
              fixed.popup.key_bg == RGB(47, 47, 53) &&
              fixed.popup.text == RGB(255, 255, 255) &&
              fixed.popup.key_text == RGB(255, 255, 255) &&
              fixed.popup.sub == RGB(166, 166, 174) &&
              fixed.popup.key_sub == RGB(166, 166, 174) &&
              fixed.popup.accent == RGB(76, 175, 80),
          "default palette equals the fixed n16q dark appearance");

    UIStyle dark;
    dark.back_color = 0xff1c1818;              // RGB(24, 24, 28)
    dark.candidate_text_color = 0xfff0f0f0;    // RGB(240, 240, 240)
    dark.candidate_back_color = 0xff303030;    // RGB(48, 48, 48)
    dark.hilited_candidate_back_color = 0xff5080d0;  // RGB(208, 128, 80)
    dark.hilited_candidate_text_color = 0xff102030;  // RGB(48, 32, 16)
    dark.hilited_back_color = 0xff00ff00;
    dark.hilited_text_color = 0xffff0000;
    const Palette d = FollowThemePalette(dark);
    check(d.background == RGB(24, 24, 28) && d.text == RGB(240, 240, 240) &&
              d.active == RGB(208, 128, 80) &&
              d.text_active == RGB(48, 32, 16) &&
              d.popup.key_bg == RGB(48, 48, 48) &&
              d.popup.back == d.background && d.popup.text == d.text,
          "follow palette maps candidate background, text and highlight fields");
    check(d.border != d.background && d.hover != d.background &&
              d.pressed != d.hover && d.active_hover != d.active &&
              d.active_pressed != d.active &&
              Contrast(d.background, d.text) >= 4.5 &&
              Contrast(d.hover, d.text) >= 4.5 &&
              Contrast(d.pressed, d.text) >= 4.5 &&
              Contrast(d.active, d.text_active) >= 4.5 &&
              Contrast(d.active_hover, d.text_active) >= 4.5 &&
              Contrast(d.active_pressed, d.text_active) >= 4.5 &&
              Contrast(d.popup.key_bg, d.popup.key_text) >= 4.5 &&
              Contrast(d.popup.back, d.popup.sub) >= 3.0 &&
              Contrast(d.popup.key_bg, d.popup.key_sub) >= 3.0 &&
              Contrast(d.popup.back, d.popup.accent) >= 4.5 &&
              Contrast(d.popup.key_bg, d.popup.accent) >= 4.5,
          "follow palette derives interaction states and keeps readable contrast");
    const COLORREF light_state =
        StateFill(RGB(255, 255, 255), RGB(0, 0, 0), 0.12, 4.5);
    const COLORREF accent_fallback =
        AccentOn(RGB(255, 255, 255), RGB(255, 255, 255), RGB(224, 224, 224),
                 4.5);
    check(light_state == RGB(224, 224, 224) &&
              Contrast(RGB(255, 255, 255), accent_fallback) >= 4.5 &&
              Contrast(RGB(224, 224, 224), accent_fallback) >= 4.5,
          "derived state and accent fallbacks stay readable on their surfaces");
    const COLORREF opposing_accent =
        AccentOn(RGB(128, 128, 128), RGB(255, 255, 255), RGB(0, 0, 0), 4.5);
    check(Contrast(RGB(255, 255, 255), opposing_accent) >= 4.5 &&
              Contrast(RGB(0, 0, 0), opposing_accent) >= 4.5,
          "accent fallback stays readable on opposing popup surfaces");
    check(ResolvePalette(dark, ColorMode::Default) == fixed &&
              FollowThemePalette(dark) == d &&
              PaletteSignature(FollowThemePalette(dark)) ==
                  PaletteSignature(d),
          "default mode ignores the active theme and palette signature is stable");
    check(LoadColorMode(std::wstring()) == ColorMode::Default &&
              ParseColorMode(L"follow_theme") == ColorMode::FollowTheme &&
              ParseColorMode(L" FOLLOW-THEME ") == ColorMode::FollowTheme &&
              ParseColorMode(L"theme") == ColorMode::FollowTheme &&
              ParseColorMode(L"default") == ColorMode::Default &&
              ParseColorMode(L"") == ColorMode::Default &&
              ParseColorMode(L"unknown") == ColorMode::Default,
          "color_mode parser accepts follow_theme and defaults to the fixed style");

    UIStyle light;
    light.back_color = 0xfffafafa;            // RGB(250, 250, 250)
    light.candidate_text_color = 0xff1c1c1c;  // RGB(28, 28, 28)
    light.hilited_candidate_back_color = 0xffe8b0a0;  // RGB(160, 176, 232)
    light.hilited_candidate_text_color = 0xff101010;  // RGB(16, 16, 16)
    const Palette l = FollowThemePalette(light);
    check(l.background == RGB(250, 250, 250) && l.text == RGB(28, 28, 28) &&
              Luminance(l.background) > 0.8 && Luminance(l.text) < 0.05 &&
              l.popup.key_bg != l.popup.back &&
              Contrast(l.background, l.text) >= 4.5 &&
              Contrast(l.active, l.text_active) >= 4.5 &&
              Contrast(l.popup.back, l.popup.sub) >= 3.0 &&
              Contrast(l.popup.key_bg, l.popup.key_sub) >= 3.0,
          "follow palette supports light themes with derived surfaces");

    UIStyle transparent;
    transparent.back_color = 0x00ffffff;      // fully transparent background
    transparent.text_color = 0xffffffff;      // opaque white candidates text
    const Palette t = FollowThemePalette(transparent);
    check(t.background == RGB(24, 24, 28) &&
              t.background != RGB(255, 255, 255) &&
              t.text == RGB(255, 255, 255) &&
              Contrast(t.background, t.text) >= 4.5 &&
              Contrast(t.popup.key_bg, t.popup.key_text) >= 4.5,
          "transparent background falls back to an opaque readable surface");

    UIStyle low;
    low.back_color = 0xffffffff;              // white
    low.candidate_text_color = 0x00f0f0f0;    // transparent text field
    low.hilited_candidate_back_color = 0x00ffffff;
    low.comment_text_color = 0x00ffffff;
    const Palette w = FollowThemePalette(low);
    check(w.background == RGB(255, 255, 255) && w.text == RGB(0, 0, 0) &&
              Contrast(w.background, w.text) >= 4.5 &&
              Contrast(w.active, w.text_active) >= 4.5 &&
              Contrast(w.popup.back, w.popup.sub) >= 3.0 &&
              Contrast(w.popup.key_bg, w.popup.key_sub) >= 3.0 &&
              w.active != w.background,
          "missing colours on a light theme fall back to readable dark text");

    UIStyle weak;
    weak.back_color = 0xffd2d2d2;              // RGB(210, 210, 210)
    weak.candidate_text_color = 0xffc8c8c8;    // RGB(200, 200, 200)
    weak.hilited_candidate_back_color = 0xffd0d0d0;
    weak.hilited_candidate_text_color = 0xffd0d0d0;
    const Palette p = FollowThemePalette(weak);
    check(Contrast(p.background, p.text) >= 4.5 &&
              Contrast(p.active, p.text_active) >= 4.5 &&
              Contrast(p.active, p.background) >= 1.25,
          "low-contrast opaque colours are corrected against the surface");

    UIStyle split_surfaces;
    split_surfaces.back_color = 0xff000000;            // opaque black
    split_surfaces.candidate_back_color = 0xffffffff;  // opaque white
    split_surfaces.candidate_text_color = 0xffffffff;  // opaque white
    split_surfaces.comment_text_color = 0xffffffff;    // opaque white
    const Palette split = FollowThemePalette(split_surfaces);
    check(split.popup.key_bg == RGB(255, 255, 255) &&
              Contrast(split.popup.back, split.popup.sub) >= 3.0 &&
              Contrast(split.popup.key_bg, split.popup.key_sub) >= 3.0 &&
              split.popup.key_sub != split.popup.sub,
          "secondary text remains readable on both popup surfaces");

    const std::wstring config_path = bar.PositionFilePath();
    auto save_mode = [&config_path](const wchar_t* value) {
      WritePrivateProfileStringW(L"statusbar", L"color_mode", value,
                                 config_path.c_str());
      WritePrivateProfileStringW(nullptr, nullptr, nullptr,
                                 config_path.c_str());
    };
    auto sample_bar = [&bar]() {
      using namespace Gdiplus;
      bar.m_hover_button = -1;
      bar.m_pressed_button = -1;
      Bitmap bitmap(bar.m_width, bar.m_height, PixelFormat32bppPARGB);
      Graphics graphics(&bitmap);
      bar.Draw(graphics, bar.m_width, bar.m_height);
      graphics.Flush(FlushIntentionSync);
      const RECT& slot = bar.m_slot_rects[0];
      const int inset_x =
          (std::max)(1, static_cast<int>(std::lround(2.0f * bar.m_scale)));
      Color c;
      bitmap.GetPixel(slot.left + inset_x + 2,
                      (slot.top + slot.bottom) / 2, &c);
      return c;
    };
    const UIStyle original_style = ui.style();

    save_mode(L"follow_theme");
    ui.style() = dark;
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    {
      const Gdiplus::Color c = sample_bar();
      check(bar.m_follow_theme &&
                bar.m_theme_signature ==
                    PaletteSignature(FollowThemePalette(ui.style())),
            "status bar poll reloads follow mode and tracks a dark theme");
      check(c.GetR() == 24 && c.GetG() == 24 && c.GetB() == 28,
            "follow mode paints the status bar with the theme background");
    }

    ui.style() = light;
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    {
      const Gdiplus::Color c = sample_bar();
      check(bar.m_follow_theme &&
                bar.m_theme_signature ==
                    PaletteSignature(FollowThemePalette(ui.style())),
            "status bar poll tracks a light theme while following");
      check(c.GetR() == 250 && c.GetG() == 250 && c.GetB() == 250,
            "follow mode paints the status bar with the light theme background");
    }

    save_mode(L"default");
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
    {
      const Gdiplus::Color c = sample_bar();
      check(!bar.m_follow_theme &&
                bar.m_theme_signature == PaletteSignature(DefaultPalette()),
            "status bar poll returns to the fixed palette in default mode");
      check(c.GetR() == 35 && c.GetG() == 35 && c.GetB() == 39,
            "default mode paints the fixed RGB(35, 35, 39) background");
    }

    save_mode(saved_color_mode[0] ? saved_color_mode : nullptr);
    ui.style() = original_style;
    SendMessageW(bar.GetHwnd(), WM_TIMER, kStatusPollTimer, 0);
    PumpMessages();
  }
  if (saved_caps_len > 0)
    SetEnvironmentVariableW(L"BAMBOOIME_STATUSBAR_CAPS", saved_caps_env);
  else
    SetEnvironmentVariableW(L"BAMBOOIME_STATUSBAR_CAPS", nullptr);
  bar.Destroy();
  check(bar.GetHwnd() == nullptr, "destroy clears the window handle");

  const std::wstring log_path =
      EnvString(L"BAMBOOIME_STATUSBAR_SELFTEST_LOG");
  if (!log_path.empty()) {
    std::ofstream out(log_path, std::ios::binary | std::ios::trunc);
    if (out) {
      for (const auto& line : lines)
        out << line << "\n";
      out << (ok ? "ALL PASS" : "FAILED") << "\n";
    }
  }
  return ok ? 0 : 1;
}

}  // namespace weasel
