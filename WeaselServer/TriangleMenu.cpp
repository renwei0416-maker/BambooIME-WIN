#include "stdafx.h"
#include "TriangleMenu.h"

#include "BambooPopup.h"
#include "StatusBarTheme.h"
#include "SymbolTheme.h"

#include <BambooMenu.h>
#include <gdiplus.h>

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <fstream>
#include <string>
#include <vector>

#pragma comment(lib, "gdiplus.lib")

namespace weasel {

namespace {

const wchar_t kMenuClass[] = L"BambooIMETriangleMenu";

int MeasureMenuTextWidth(const std::wstring& text, float scale) {
  if (text.empty())
    return 0;
  HDC dc = GetDC(nullptr);
  if (!dc)
    return static_cast<int>(text.size() * 14.0f * scale);
  const int pixel_height =
      (std::max)(8, static_cast<int>(std::lround(14.0f * scale)));
  HFONT font = CreateFontW(-pixel_height, 0, 0, 0, FW_NORMAL, FALSE, FALSE,
                           FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                           CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                           DEFAULT_PITCH | FF_DONTCARE,
                           L"Microsoft YaHei UI");
  HGDIOBJ old = font ? SelectObject(dc, font) : nullptr;
  SIZE size = {0, 0};
  GetTextExtentPoint32W(dc, text.c_str(), static_cast<int>(text.size()), &size);
  if (old)
    SelectObject(dc, old);
  if (font)
    DeleteObject(font);
  ReleaseDC(nullptr, dc);
  return size.cx;
}

void PumpMessages() {
  MSG message;
  while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
    TranslateMessage(&message);
    DispatchMessageW(&message);
  }
}

std::wstring EnvString(const wchar_t* name) {
  wchar_t buffer[2048] = {0};
  const DWORD length = GetEnvironmentVariableW(
      name, buffer, static_cast<DWORD>(_countof(buffer)));
  if (length > 0 && length < _countof(buffer))
    return std::wstring(buffer, length);
  return L"";
}

void FillMenuRoundRect(Gdiplus::Graphics& graphics,
                       const Gdiplus::RectF& rect,
                       float radius,
                       COLORREF color) {
  Gdiplus::GraphicsPath path;
  bamboo_popup::AddRoundRect(path, rect, radius);
  Gdiplus::SolidBrush brush(bamboo_popup::ToColor(color));
  graphics.FillPath(&brush, &path);
}

// Draws a small monochrome icon in a 16-unit design box.  The vector shapes
// follow the label colour (including the muted disabled colour) and stay
// crisp at every status-bar DPI without shipping separate image assets.
void DrawMenuIcon(Gdiplus::Graphics& graphics,
                  TriangleMenu::MenuIcon icon,
                  const Gdiplus::RectF& box,
                  COLORREF color) {
  using namespace Gdiplus;
  if (box.Width <= 0.0f || box.Height <= 0.0f)
    return;
  const float unit = box.Width / 16.0f;
  const float stroke = (std::max)(1.0f, 1.5f * unit);
  const Color ink = bamboo_popup::ToColor(color);
  SolidBrush brush(ink);
  Pen pen(ink, stroke);
  pen.SetStartCap(LineCapRound);
  pen.SetEndCap(LineCapRound);
  pen.SetLineJoin(LineJoinRound);
  auto X = [&](float value) { return box.X + value * unit; };
  auto Y = [&](float value) { return box.Y + value * unit; };
  auto P = [&](float x, float y) { return PointF(X(x), Y(y)); };

  switch (icon) {
    case TriangleMenu::MenuIcon::Symbols: {
      // A compact 2x2 glyph sheet: the symbol panel opens a grid of choices.
      const float cell = 6.2f * unit;
      const float gap = 2.2f * unit;
      const float origin = (16.0f * unit - cell * 2.0f - gap) / 2.0f;
      for (int row = 0; row < 2; ++row) {
        for (int column = 0; column < 2; ++column) {
          FillMenuRoundRect(
              graphics,
              RectF(box.X + origin + column * (cell + gap),
                    box.Y + origin + row * (cell + gap), cell, cell),
              1.3f * unit, color);
        }
      }
      break;
    }
    case TriangleMenu::MenuIcon::Handwriting: {
      // An angled pencil silhouette, with its point toward the lower left.
      const PointF tail(X(12.2f), Y(3.2f));
      const PointF head(X(4.9f), Y(10.5f));
      const float dx0 = head.X - tail.X;
      const float dy0 = head.Y - tail.Y;
      const float length = sqrtf(dx0 * dx0 + dy0 * dy0);
      if (length > 0.0f) {
        const float dx = dx0 / length;
        const float dy = dy0 / length;
        const float nx = -dy;
        const float ny = dx;
        const float half = 1.65f * unit;
        const PointF points[] = {
            PointF(tail.X + nx * half, tail.Y + ny * half),
            PointF(head.X + nx * half, head.Y + ny * half),
            PointF(head.X + dx * 3.1f * unit, head.Y + dy * 3.1f * unit),
            PointF(head.X - nx * half, head.Y - ny * half),
            PointF(tail.X - nx * half, tail.Y - ny * half)};
        graphics.FillPolygon(&brush, points, 5);
      }
      break;
    }
    case TriangleMenu::MenuIcon::Clipboard: {
      // Clipboard board with a clip and two text strokes.
      GraphicsPath board;
      bamboo_popup::AddRoundRect(
          board, RectF(X(3.0f), Y(2.8f), 10.0f * unit, 11.3f * unit),
          1.8f * unit);
      graphics.DrawPath(&pen, &board);
      FillMenuRoundRect(
          graphics, RectF(X(5.2f), Y(1.5f), 5.6f * unit, 2.8f * unit),
          1.0f * unit, color);
      Pen line(ink, (std::max)(1.0f, 1.25f * unit));
      line.SetStartCap(LineCapRound);
      line.SetEndCap(LineCapRound);
      graphics.DrawLine(&line, P(5.6f, 7.4f), P(10.4f, 7.4f));
      graphics.DrawLine(&line, P(5.6f, 10.2f), P(9.1f, 10.2f));
      break;
    }
    case TriangleMenu::MenuIcon::Screenshot: {
      // Camera outline with a top viewfinder bump, lens and flash dot.
      const PointF bump[] = {P(4.8f, 5.2f), P(6.3f, 3.0f), P(9.7f, 3.0f),
                             P(11.2f, 5.2f)};
      graphics.FillPolygon(&brush, bump, 4);
      GraphicsPath body;
      bamboo_popup::AddRoundRect(
          body, RectF(X(1.8f), Y(4.8f), 12.4f * unit, 9.1f * unit),
          2.1f * unit);
      graphics.DrawPath(&pen, &body);
      graphics.DrawEllipse(&pen, X(5.4f), Y(6.8f), 5.2f * unit,
                           5.2f * unit);
      graphics.FillEllipse(&brush, X(12.0f), Y(6.8f), 1.5f * unit,
                           1.5f * unit);
      break;
    }
    case TriangleMenu::MenuIcon::None:
    default:
      graphics.FillEllipse(&brush, X(6.0f), Y(6.0f), 4.0f * unit,
                           4.0f * unit);
      break;
  }
}

}  // namespace

TriangleMenu* TriangleMenu::s_hook_owner = nullptr;
HHOOK TriangleMenu::s_mouse_hook = nullptr;
HHOOK TriangleMenu::s_key_hook = nullptr;

TriangleMenu::TriangleMenu(UI& ui) : m_ui(ui) {}

TriangleMenu::~TriangleMenu() {
  Destroy();
}

void TriangleMenu::RegisterItem(Item item) {
  if (item.id.empty() || item.label.empty())
    return;
  for (auto& existing : m_items) {
    if (existing.id == item.id) {
      existing = std::move(item);
      return;
    }
  }
  m_items.push_back(std::move(item));
}

void TriangleMenu::UnregisterItem(const std::wstring& id) {
  m_items.erase(std::remove_if(m_items.begin(), m_items.end(),
                               [&id](const Item& item) {
                                 return item.id == id;
                               }),
                m_items.end());
}

std::vector<std::wstring> TriangleMenu::ItemIds() const {
  std::vector<std::wstring> ids;
  ids.reserve(m_items.size());
  for (const auto& item : m_items)
    ids.push_back(item.id);
  return ids;
}

bool TriangleMenu::InvokeItem(const std::wstring& id) {
  for (const auto& item : m_items) {
    if (item.id != id)
      continue;
    if (!item.enabled || !item.invoke)
      return false;
    const auto callback = item.invoke;
    callback();
    return true;
  }
  return false;
}

bool TriangleMenu::IsVisible() const {
  return m_hwnd && IsWindowVisible(m_hwnd) != FALSE;
}

BOOL TriangleMenu::Create(HWND owner) {
  if (m_hwnd)
    return TRUE;
  if (!bamboo_menu::GdiplusToken())
    return FALSE;

  HINSTANCE instance = GetModuleHandleW(nullptr);
  WNDCLASSEXW existing = {sizeof(existing)};
  if (!GetClassInfoExW(instance, kMenuClass, &existing)) {
    WNDCLASSEXW window_class = {sizeof(window_class)};
    window_class.style = CS_HREDRAW | CS_VREDRAW;
    window_class.lpfnWndProc = &TriangleMenu::WindowProc;
    window_class.hInstance = instance;
    window_class.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    window_class.hbrBackground = nullptr;
    window_class.lpszClassName = kMenuClass;
    if (!RegisterClassExW(&window_class))
      return FALSE;
  }

  HWND hwnd = CreateWindowExW(
      WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
      kMenuClass, L"BambooIME 扩展菜单", WS_POPUP, 0, 0, 10, 10, owner,
      nullptr, instance, this);
  if (!hwnd)
    return FALSE;
  m_hwnd = hwnd;
  return TRUE;
}

void TriangleMenu::Destroy() {
  RemoveHooks();
  HWND hwnd = m_hwnd;
  m_hwnd = nullptr;
  if (hwnd && IsWindow(hwnd)) {
    KillTimer(hwnd, kThemeTimer);
    if (GetCapture() == hwnd)
      ReleaseCapture();
    DestroyWindow(hwnd);
  }
  m_hover = -1;
  m_pressed = -1;
}

void TriangleMenu::RequestDismiss() {
  if (m_hwnd)
    PostMessageW(m_hwnd, WM_TRIANGLE_DISMISS, 0, 0);
}

void TriangleMenu::UpdateLayout() {
  if (!m_hwnd)
    return;
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  m_scale = static_cast<float>(m_dpi) / 96.0f;
  const int item_height =
      (std::max)(1, static_cast<int>(std::lround(40.0f * m_scale)));
  const int padding =
      static_cast<int>(std::lround(6.0f * m_scale));
  int label_width = 0;
  for (const auto& item : m_items)
    label_width = (std::max)(label_width,
                             MeasureMenuTextWidth(item.label, m_scale));
  const int horizontal_padding =
      static_cast<int>(std::lround(10.0f * m_scale));
  const int hover_margin = static_cast<int>(std::lround(4.0f * m_scale));
  const int icon_size =
      (std::max)(1, static_cast<int>(std::lround(16.0f * m_scale)));
  const int icon_gap = static_cast<int>(std::lround(8.0f * m_scale));
  const int minimum_width =
      static_cast<int>(std::lround(112.0f * m_scale));
  m_width = (std::max)(
      minimum_width,
      label_width + horizontal_padding * 2 + icon_size + icon_gap +
          hover_margin * 2);
  m_height = padding * 2 + item_height * static_cast<int>(m_items.size());
}

void TriangleMenu::ShowAt(const RECT& anchor_screen_rect) {
  if (!m_hwnd || m_items.empty())
    return;
  m_anchor = anchor_screen_rect;
  UpdateLayout();
  const RECT work = bamboo_popup::WorkAreaForRect(anchor_screen_rect);
  const int margin = static_cast<int>(std::lround(4.0f * m_scale));
  const int gap = static_cast<int>(std::lround(6.0f * m_scale));
  int x = anchor_screen_rect.left +
          ((anchor_screen_rect.right - anchor_screen_rect.left) - m_width) / 2;
  int y = anchor_screen_rect.top - gap - m_height;
  if (y < work.top + margin)
    y = anchor_screen_rect.bottom + gap;  // no room above: drop below
  x = bamboo_popup::ClampInt(x, work.left + margin,
                             work.right - m_width - margin);
  y = bamboo_popup::ClampInt(y, work.top + margin,
                             work.bottom - m_height - margin);
  m_hover = -1;
  m_pressed = -1;
  m_tracking_mouse = false;
  SyncTheme();
  SetTimer(m_hwnd, kThemeTimer, kThemePollMs, nullptr);
  SetWindowPos(m_hwnd, HWND_TOPMOST, x, y, m_width, m_height,
               SWP_NOACTIVATE | SWP_SHOWWINDOW);
  Paint();
  InstallHooks();
}

void TriangleMenu::Hide() {
  RemoveHooks();
  if (m_hwnd)
    KillTimer(m_hwnd, kThemeTimer);
  m_hover = -1;
  m_pressed = -1;
  if (m_hwnd && IsWindowVisible(m_hwnd))
    ShowWindow(m_hwnd, SW_HIDE);
}

bool TriangleMenu::Paint() {
  if (!m_hwnd)
    return false;
  return bamboo_popup::PushLayered(
      m_hwnd, [this](Gdiplus::Graphics& graphics, int width, int height) {
        Draw(graphics, width, height);
      });
}

bool TriangleMenu::SyncTheme() {
  const bamboo_statusbar_theme::ColorMode mode =
      bamboo_statusbar_theme::LoadColorMode(
          bamboo_statusbar_theme::ConfigFilePath());
  const bool follow = mode == bamboo_statusbar_theme::ColorMode::FollowTheme;
  const unsigned long long signature = bamboo_statusbar_theme::PaletteSignature(
      bamboo_statusbar_theme::ResolvePalette(m_ui.style(), mode));
  if (follow == m_follow_theme && signature == m_theme_signature)
    return false;
  m_follow_theme = follow;
  m_theme_signature = signature;
  return true;
}

void TriangleMenu::Draw(Gdiplus::Graphics& graphics, int width, int height) {
  using namespace Gdiplus;
  graphics.Clear(Color(0, 0, 0, 0));
  graphics.SetSmoothingMode(SmoothingModeAntiAlias);
  graphics.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
  graphics.SetPixelOffsetMode(PixelOffsetModeHalf);

  // The menu shares the status bar resolver: fixed n16q dark in default mode,
  // and the active theme's candidate fields in follow-theme mode.
  const SymbolTheme theme =
      bamboo_statusbar_theme::ResolvePalette(
          m_ui.style(),
          m_follow_theme ? bamboo_statusbar_theme::ColorMode::FollowTheme
                         : bamboo_statusbar_theme::ColorMode::Default)
          .popup;
  const float radius = 8.0f * m_scale;
  GraphicsPath background_path;
  bamboo_popup::AddRoundRect(
      background_path,
      RectF(0.0f, 0.0f, static_cast<REAL>(width), static_cast<REAL>(height)),
      radius);
  SolidBrush background(bamboo_popup::ToColor(theme.key_bg));
  graphics.FillPath(&background, &background_path);

  GraphicsPath border_path;
  bamboo_popup::AddRoundRect(
      border_path,
      RectF(0.5f, 0.5f, static_cast<REAL>(width) - 1.0f,
            static_cast<REAL>(height) - 1.0f),
      radius);
  Pen border(bamboo_popup::ToColor(theme.key_sub, 0x55), 1.0f);
  graphics.DrawPath(&border, &border_path);

  FontFamily yahei(L"Microsoft YaHei UI");
  FontFamily segoe(L"Segoe UI");
  FontFamily* family = &segoe;
  if (yahei.GetLastStatus() == Ok)
    family = &yahei;
  Font font(family, 14.0f * m_scale, FontStyleRegular, UnitPixel);
  StringFormat format;
  format.SetAlignment(StringAlignmentNear);
  format.SetLineAlignment(StringAlignmentCenter);
  format.SetFormatFlags(StringFormatFlagsNoWrap);
  format.SetTrimming(StringTrimmingEllipsisCharacter);

  const int padding =
      static_cast<int>(std::lround(6.0f * m_scale));
  const int item_height =
      (std::max)(1, static_cast<int>(std::lround(40.0f * m_scale)));
  const int hover_margin =
      static_cast<int>(std::lround(4.0f * m_scale));
  const int horizontal_padding =
      static_cast<int>(std::lround(10.0f * m_scale));
  const int icon_size =
      (std::max)(1, static_cast<int>(std::lround(16.0f * m_scale)));
  const int icon_gap = static_cast<int>(std::lround(8.0f * m_scale));

  for (size_t i = 0; i < m_items.size(); ++i) {
    const int top = padding + item_height * static_cast<int>(i);
    RECT row = {hover_margin, top, width - hover_margin,
                top + item_height};
    const bool hovered = static_cast<int>(i) == m_hover;
    const bool pressed = static_cast<int>(i) == m_pressed;
    if (hovered || pressed) {
      bamboo_popup::FillRoundRect(graphics, row, 6.0f * m_scale,
                                  theme.accent, pressed ? 0x55 : 0x33);
    }
    const Item& item = m_items[i];
    COLORREF text_color = item.enabled ? theme.key_text : theme.key_sub;
    const RectF icon_rect(
        static_cast<REAL>(row.left + horizontal_padding),
        static_cast<REAL>(row.top + (item_height - icon_size) / 2.0f),
        static_cast<REAL>(icon_size), static_cast<REAL>(icon_size));
    DrawMenuIcon(graphics, item.icon, icon_rect, text_color);
    const int text_left =
        row.left + horizontal_padding + icon_size + icon_gap;
    SolidBrush text_brush(bamboo_popup::ToColor(text_color));
    RectF text_rect(static_cast<REAL>(text_left),
                    static_cast<REAL>(row.top),
                    static_cast<REAL>(row.right - text_left -
                                      horizontal_padding),
                    static_cast<REAL>(row.bottom - row.top));
    graphics.DrawString(item.label.c_str(),
                        static_cast<INT>(item.label.size()), &font, text_rect,
                        &format, &text_brush);
  }
}

int TriangleMenu::ItemAt(POINT client_point) const {
  if (!m_hwnd || m_items.empty())
    return -1;
  const int padding =
      static_cast<int>(std::lround(6.0f * m_scale));
  const int item_height =
      (std::max)(1, static_cast<int>(std::lround(40.0f * m_scale)));
  const int hover_margin =
      static_cast<int>(std::lround(4.0f * m_scale));
  if (client_point.x < hover_margin || client_point.x >= m_width - hover_margin)
    return -1;
  if (client_point.y < padding)
    return -1;
  const int index = (client_point.y - padding) / item_height;
  if (index < 0 || static_cast<size_t>(index) >= m_items.size())
    return -1;
  return index;
}

void TriangleMenu::InstallHooks() {
  if (!m_hwnd)
    return;
  s_hook_owner = this;
  if (!s_mouse_hook) {
    s_mouse_hook = SetWindowsHookExW(WH_MOUSE_LL, &TriangleMenu::MouseHookProc,
                                     GetModuleHandleW(nullptr), 0);
  }
  if (!s_key_hook) {
    s_key_hook = SetWindowsHookExW(WH_KEYBOARD_LL, &TriangleMenu::KeyHookProc,
                                   GetModuleHandleW(nullptr), 0);
  }
}

void TriangleMenu::RemoveHooks() {
  if (s_hook_owner != this)
    return;
  if (s_mouse_hook) {
    UnhookWindowsHookEx(s_mouse_hook);
    s_mouse_hook = nullptr;
  }
  if (s_key_hook) {
    UnhookWindowsHookEx(s_key_hook);
    s_key_hook = nullptr;
  }
  s_hook_owner = nullptr;
}

LRESULT CALLBACK TriangleMenu::MouseHookProc(int code,
                                             WPARAM wparam,
                                             LPARAM lparam) {
  if (code == HC_ACTION && s_hook_owner &&
      (wparam == WM_LBUTTONDOWN || wparam == WM_RBUTTONDOWN ||
       wparam == WM_MBUTTONDOWN)) {
    const MSLLHOOKSTRUCT* info =
        reinterpret_cast<const MSLLHOOKSTRUCT*>(lparam);
    TriangleMenu* owner = s_hook_owner;
    if (owner->m_hwnd) {
      RECT window_rect = {0};
      GetWindowRect(owner->m_hwnd, &window_rect);
      const bool inside_window = PtInRect(&window_rect, info->pt) != FALSE;
      const bool inside_anchor = PtInRect(&owner->m_anchor, info->pt) != FALSE;
      if (!inside_window && !inside_anchor)
        PostMessageW(owner->m_hwnd, WM_TRIANGLE_DISMISS, 0, 0);
    }
  }
  return CallNextHookEx(nullptr, code, wparam, lparam);
}

LRESULT CALLBACK TriangleMenu::KeyHookProc(int code,
                                           WPARAM wparam,
                                           LPARAM lparam) {
  if (code == HC_ACTION && s_hook_owner &&
      (wparam == WM_KEYDOWN || wparam == WM_SYSKEYDOWN)) {
    const KBDLLHOOKSTRUCT* info =
        reinterpret_cast<const KBDLLHOOKSTRUCT*>(lparam);
    if (info->vkCode == VK_ESCAPE) {
      PostMessageW(s_hook_owner->m_hwnd, WM_TRIANGLE_DISMISS, 0, 0);
      return 1;  // consume: Escape only closes the menu
    }
  }
  return CallNextHookEx(nullptr, code, wparam, lparam);
}

LRESULT CALLBACK TriangleMenu::WindowProc(HWND hwnd,
                                          UINT message,
                                          WPARAM wparam,
                                          LPARAM lparam) {
  TriangleMenu* self = nullptr;
  if (message == WM_NCCREATE) {
    const CREATESTRUCTW* create =
        reinterpret_cast<const CREATESTRUCTW*>(lparam);
    self = static_cast<TriangleMenu*>(create->lpCreateParams);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
    if (self)
      self->m_hwnd = hwnd;
  } else {
    self = reinterpret_cast<TriangleMenu*>(
        GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  }
  if (self) {
    if (message == WM_NCDESTROY) {
      self->RemoveHooks();
      const LRESULT result = DefWindowProcW(hwnd, message, wparam, lparam);
      self->m_hwnd = nullptr;
      SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
      return result;
    }
    return self->HandleMessage(message, wparam, lparam);
  }
  return DefWindowProcW(hwnd, message, wparam, lparam);
}

LRESULT TriangleMenu::HandleMessage(UINT message,
                                    WPARAM wparam,
                                    LPARAM lparam) {
  switch (message) {
    case WM_TRIANGLE_DISMISS:
      Hide();
      return 0;
    case WM_TIMER:
      if (wparam == kThemeTimer) {
        if (SyncTheme())
          Paint();
        return 0;
      }
      break;
    case WM_MOUSEACTIVATE:
      return MA_NOACTIVATE;
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT paint = {0};
      BeginPaint(m_hwnd, &paint);
      Paint();
      EndPaint(m_hwnd, &paint);
      return 0;
    }
    case WM_MOUSEMOVE: {
      const POINT point = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      const int hit = ItemAt(point);
      if (hit != m_hover) {
        m_hover = hit;
        Paint();
      }
      if (!m_tracking_mouse) {
        TRACKMOUSEEVENT track = {sizeof(track), TME_LEAVE, m_hwnd, 0};
        if (TrackMouseEvent(&track))
          m_tracking_mouse = true;
      }
      return 0;
    }
    case WM_MOUSELEAVE:
      m_tracking_mouse = false;
      if (m_hover != -1) {
        m_hover = -1;
        Paint();
      }
      return 0;
    case WM_LBUTTONDOWN: {
      SetCapture(m_hwnd);
      const POINT point = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      m_pressed = ItemAt(point);
      m_hover = m_pressed;
      Paint();
      return 0;
    }
    case WM_LBUTTONUP: {
      const POINT point = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      const int hit = ItemAt(point);
      const int pressed = m_pressed;
      m_pressed = -1;
      if (GetCapture() == m_hwnd)
        ReleaseCapture();
      if (hit >= 0 && hit == pressed &&
          static_cast<size_t>(hit) < m_items.size()) {
        const std::wstring id = m_items[hit].id;
        Hide();
        InvokeItem(id);
      } else {
        m_hover = hit;
        Paint();
      }
      return 0;
    }
    case WM_CAPTURECHANGED:
      if (m_pressed != -1) {
        m_pressed = -1;
        Paint();
      }
      return 0;
    default:
      break;
  }
  return DefWindowProcW(m_hwnd, message, wparam, lparam);
}

int TriangleMenu::RunSelfTest() {
  std::vector<std::string> lines;
  bool ok = true;
  auto check = [&](bool condition, const std::string& name) {
    if (!condition)
      ok = false;
    lines.push_back(std::string(condition ? "PASS " : "FAIL ") + name);
  };

  UI ui;
  TriangleMenu menu(ui);
  int panel_calls = 0;
  int other_calls = 0;

  TriangleMenu::Item panel_item;
  panel_item.id = L"symbol_panel";
  panel_item.label = L"符号面板";
  panel_item.icon = TriangleMenu::MenuIcon::Symbols;
  panel_item.invoke = [&panel_calls]() { ++panel_calls; };
  menu.RegisterItem(panel_item);

  TriangleMenu::Item other_item;
  other_item.id = L"other_tool";
  other_item.label = L"其它工具";
  other_item.icon = TriangleMenu::MenuIcon::Handwriting;
  other_item.invoke = [&other_calls]() { ++other_calls; };
  menu.RegisterItem(other_item);

  TriangleMenu::Item disabled_item;
  disabled_item.id = L"disabled_tool";
  disabled_item.label = L"未启用";
  disabled_item.enabled = false;
  disabled_item.icon = TriangleMenu::MenuIcon::Clipboard;
  disabled_item.invoke = [&other_calls]() { ++other_calls; };
  menu.RegisterItem(disabled_item);

  TriangleMenu::Item capture_item;
  capture_item.id = L"screenshot";
  capture_item.label = L"截图";
  capture_item.icon = TriangleMenu::MenuIcon::Screenshot;
  capture_item.invoke = [&other_calls]() { ++other_calls; };
  menu.RegisterItem(capture_item);

  check(menu.ItemCount() == 4 && menu.m_items[0].icon ==
                                     TriangleMenu::MenuIcon::Symbols &&
            menu.m_items[1].icon ==
                TriangleMenu::MenuIcon::Handwriting &&
            menu.m_items[2].icon == TriangleMenu::MenuIcon::Clipboard &&
            menu.m_items[3].icon == TriangleMenu::MenuIcon::Screenshot,
        "all menu items carry their matching icon");
  check(menu.Create(nullptr) != FALSE, "triangle menu window created");

  const RECT anchor = {1000, 900, 1040, 936};
  menu.ShowAt(anchor);
  PumpMessages();
  check(IsWindowVisible(menu.GetHwnd()) != FALSE,
        "menu becomes visible above the anchor");
  check(menu.m_width == static_cast<int>(std::lround(112.0f * menu.m_scale)),
        "menu width is reduced by one third (168 -> 112 px)");
  check(menu.m_height ==
            static_cast<int>(std::lround(6.0f * menu.m_scale)) * 2 + 4 *
                static_cast<int>(std::lround(40.0f * menu.m_scale)),
        "menu height follows the item count");

  RECT window_rect = {0};
  GetWindowRect(menu.GetHwnd(), &window_rect);
  check(window_rect.bottom <= anchor.top,
        "menu sits above the anchor button when there is room");

  // Draw the real popup off-screen and make sure every icon slot receives
  // ink.  This catches a missing icon, a zero-sized slot or a colour that
  // blends into the current popup background.
  {
    Gdiplus::Bitmap bitmap(menu.m_width, menu.m_height,
                           PixelFormat32bppPARGB);
    Gdiplus::Graphics icon_graphics(&bitmap);
    menu.Draw(icon_graphics, menu.m_width, menu.m_height);
    const SymbolTheme theme =
        bamboo_statusbar_theme::ResolvePalette(
            ui.style(),
            menu.m_follow_theme
                ? bamboo_statusbar_theme::ColorMode::FollowTheme
                : bamboo_statusbar_theme::ColorMode::Default)
            .popup;
    const int padding =
        static_cast<int>(std::lround(6.0f * menu.m_scale));
    const int item_height =
        static_cast<int>(std::lround(40.0f * menu.m_scale));
    const int hover_margin =
        static_cast<int>(std::lround(4.0f * menu.m_scale));
    const int horizontal_padding =
        static_cast<int>(std::lround(10.0f * menu.m_scale));
    const int icon_size =
        (std::max)(1, static_cast<int>(std::lround(16.0f * menu.m_scale)));
    for (size_t i = 0; i < menu.m_items.size(); ++i) {
      const int left = hover_margin + horizontal_padding;
      const int top = padding + item_height * static_cast<int>(i) +
                      (item_height - icon_size) / 2;
      int contrasting_pixels = 0;
      for (int y = top; y < top + icon_size; ++y) {
        for (int x = left; x < left + icon_size; ++x) {
          Gdiplus::Color pixel(0, 0, 0, 0);
          bitmap.GetPixel(x, y, &pixel);
          const int difference =
              abs(static_cast<int>(pixel.GetR()) -
                  static_cast<int>(GetRValue(theme.key_bg))) +
              abs(static_cast<int>(pixel.GetG()) -
                  static_cast<int>(GetGValue(theme.key_bg))) +
              abs(static_cast<int>(pixel.GetB()) -
                  static_cast<int>(GetBValue(theme.key_bg)));
          if (difference > 24)
            ++contrasting_pixels;
        }
      }
      check(contrasting_pixels > 16,
            "row " + std::to_string(i + 1) + " paints its icon");
    }
  }

  check(menu.InvokeItem(L"symbol_panel") && panel_calls == 1,
        "registered item action can be invoked by id");
  check(!menu.InvokeItem(L"disabled_tool") && other_calls == 0,
        "disabled item ignores invocation");
  check(!menu.InvokeItem(L"missing"), "unknown item id is ignored");

  // Real click path through the window procedure.
  {
    const int item_height =
        static_cast<int>(std::lround(40.0f * menu.m_scale));
    const int padding = static_cast<int>(std::lround(6.0f * menu.m_scale));
    const POINT point = {menu.m_width / 2, padding + item_height / 2};
    SendMessageW(menu.GetHwnd(), WM_MOUSEMOVE, 0, MAKELPARAM(point.x, point.y));
    SendMessageW(menu.GetHwnd(), WM_LBUTTONDOWN, MK_LBUTTON,
                 MAKELPARAM(point.x, point.y));
    SendMessageW(menu.GetHwnd(), WM_LBUTTONUP, 0,
                 MAKELPARAM(point.x, point.y));
    PumpMessages();
    check(panel_calls == 2, "clicking the first row invokes its action");
    check(!menu.IsVisible(), "clicking an item closes the menu");
  }

  // Second row click.
  menu.ShowAt(anchor);
  PumpMessages();
  {
    const int item_height =
        static_cast<int>(std::lround(40.0f * menu.m_scale));
    const int padding = static_cast<int>(std::lround(6.0f * menu.m_scale));
    const POINT point = {menu.m_width / 2,
                         padding + item_height + item_height / 2};
    SendMessageW(menu.GetHwnd(), WM_LBUTTONDOWN, MK_LBUTTON,
                 MAKELPARAM(point.x, point.y));
    SendMessageW(menu.GetHwnd(), WM_LBUTTONUP, 0,
                 MAKELPARAM(point.x, point.y));
    PumpMessages();
    check(other_calls == 1, "clicking the second row invokes its own action");
  }

  // Escape / outside-click both funnel through the dismiss message.
  menu.ShowAt(anchor);
  PumpMessages();
  check(menu.IsVisible(), "menu can be re-shown after an item click");
  menu.RequestDismiss();
  PumpMessages();
  check(!menu.IsVisible(), "dismiss request hides the menu");
  menu.ShowAt(anchor);
  PumpMessages();
  SendMessageW(menu.GetHwnd(), WM_TRIANGLE_DISMISS, 0, 0);
  check(!menu.IsVisible(), "dismiss message hides the menu");

  // An empty registry must never show an empty popup.
  menu.UnregisterItem(L"symbol_panel");
  menu.UnregisterItem(L"other_tool");
  menu.UnregisterItem(L"disabled_tool");
  menu.UnregisterItem(L"screenshot");
  check(menu.ItemCount() == 0, "items can be unregistered");
  menu.ShowAt(anchor);
  PumpMessages();
  check(!menu.IsVisible(), "empty menu stays hidden");

  menu.Destroy();
  check(menu.GetHwnd() == nullptr, "destroy clears the window handle");

  const std::wstring log_path =
      EnvString(L"BAMBOOIME_TRIANGLEMENU_SELFTEST_LOG");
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
