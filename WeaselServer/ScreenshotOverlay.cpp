#include "stdafx.h"
#include "ScreenshotOverlay.h"

#include "ClipboardImageCodec.h"

#include <algorithm>
#include <BambooMenu.h>
#include <WeaselUtility.h>
#include <gdiplus.h>
#include <windowsx.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#ifdef min
#undef min
#endif
#ifdef max
#undef max
#endif

#pragma comment(lib, "gdiplus.lib")

namespace bamboo {

namespace {

constexpr wchar_t kOverlayClass[] = L"BambooIMEScreenshotOverlay";
constexpr UINT_PTR kStartTimerId = 1;

std::wstring EnvString(const wchar_t* name) {
  wchar_t buffer[1024] = {0};
  const DWORD length = GetEnvironmentVariableW(name, buffer, 1024);
  if (length == 0 || length >= 1024)
    return std::wstring();
  return std::wstring(buffer, length);
}

bool HasEnv(const wchar_t* name) {
  return GetEnvironmentVariableW(name, nullptr, 0) > 0;
}

float ScaleOf(int dpi) {
  if (dpi <= 0)
    dpi = 96;
  return static_cast<float>(dpi) / 96.0f;
}

int RoundToInt(float value) {
  return static_cast<int>(value >= 0 ? value + 0.5f : value - 0.5f);
}

POINT HandlePoint(const ScreenshotBox& box, int handle) {
  POINT p = {0, 0};
  switch (handle) {
    case 0:
      p.x = box.left;
      p.y = box.top;
      break;
    case 1:
      p.x = (box.left + box.right) / 2;
      p.y = box.top;
      break;
    case 2:
      p.x = box.right;
      p.y = box.top;
      break;
    case 3:
      p.x = box.right;
      p.y = (box.top + box.bottom) / 2;
      break;
    case 4:
      p.x = box.right;
      p.y = box.bottom;
      break;
    case 5:
      p.x = (box.left + box.right) / 2;
      p.y = box.bottom;
      break;
    case 6:
      p.x = box.left;
      p.y = box.bottom;
      break;
    case 7:
      p.x = box.left;
      p.y = (box.top + box.bottom) / 2;
      break;
    default:
      break;
  }
  return p;
}

void DrawRoundedRect(Gdiplus::Graphics& graphics, const Gdiplus::RectF& rect,
                     float radius, const Gdiplus::Brush* brush,
                     const Gdiplus::Pen* pen) {
  using namespace Gdiplus;
  const float diameter = radius * 2.0f;
  if (radius <= 0.5f || rect.Width <= diameter || rect.Height <= diameter) {
    if (brush)
      graphics.FillRectangle(brush, rect);
    if (pen)
      graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
    return;
  }
  GraphicsPath path;
  path.AddArc(rect.X, rect.Y, diameter, diameter, 180.0f, 90.0f);
  path.AddArc(rect.X + rect.Width - diameter, rect.Y, diameter, diameter,
              270.0f, 90.0f);
  path.AddArc(rect.X + rect.Width - diameter,
              rect.Y + rect.Height - diameter, diameter, diameter, 0.0f,
              90.0f);
  path.AddArc(rect.X, rect.Y + rect.Height - diameter, diameter, diameter,
              90.0f, 90.0f);
  path.CloseFigure();
  if (brush)
    graphics.FillPath(brush, &path);
  if (pen)
    graphics.DrawPath(pen, &path);
}

float MeasureTextWidth(Gdiplus::Graphics& graphics,
                       const std::wstring& text,
                       const Gdiplus::Font& font) {
  using namespace Gdiplus;
  RectF bounds;
  StringFormat format;
  format.SetFormatFlags(StringFormatFlagsNoWrap |
                        StringFormatFlagsMeasureTrailingSpaces);
  graphics.MeasureString(text.c_str(), static_cast<INT>(text.size()), &font,
                         PointF(0.0f, 0.0f), &format, &bounds);
  return bounds.Width;
}

void DrawCenteredText(Gdiplus::Graphics& graphics, const std::wstring& text,
                      const Gdiplus::RectF& rect, const Gdiplus::Font& font,
                      const Gdiplus::Color& color) {
  using namespace Gdiplus;
  SolidBrush brush(color);
  StringFormat format;
  format.SetAlignment(StringAlignmentCenter);
  format.SetLineAlignment(StringAlignmentCenter);
  format.SetFormatFlags(StringFormatFlagsNoWrap);
  graphics.DrawString(text.c_str(), static_cast<INT>(text.size()), &font, rect,
                      &format, &brush);
}

void DrawNiceFrame(Gdiplus::Graphics& g, int width, int height, int dpi,
                   const ScreenshotBox& box, int hover_button,
                   int pressed_button) {
  using namespace Gdiplus;
  // Shared by the real overlay and the synthetic preview.
  const float scale = ScaleOf(dpi);
  const Gdiplus::Color accent(255, 46, 158, 91);
  const Gdiplus::Color accent_hover(255, 64, 192, 114);
  const Gdiplus::Color accent_pressed(255, 32, 124, 70);
  const Gdiplus::Color white(255, 255, 255, 255);
  const Gdiplus::Color dark_fill(255, 52, 56, 62);
  const Gdiplus::Color bar_fill(242, 28, 30, 34);

  const float border = std::max(1.5f, 2.0f * scale);
  Pen accent_pen(accent, border);
  g.DrawRectangle(&accent_pen, static_cast<REAL>(box.left),
                  static_cast<REAL>(box.top), static_cast<REAL>(box.Width()),
                  static_cast<REAL>(box.Height()));

  const float handle_size = std::max(6.0f, 8.0f * scale);
  for (int i = 0; i < 8; ++i) {
    const POINT point = HandlePoint(box, i);
    const RectF hr(static_cast<REAL>(point.x) - handle_size / 2.0f,
                   static_cast<REAL>(point.y) - handle_size / 2.0f,
                   handle_size, handle_size);
    SolidBrush fill(white);
    Pen outline(accent, 1.5f);
    DrawRoundedRect(g, hr, 1.5f, &fill, &outline);
  }

  const ScreenshotToolbar toolbar = LayoutScreenshotToolbar(box, 0, 0, width, height, dpi);
  SolidBrush bar_brush(bar_fill);
  Pen bar_pen(Color(80, 255, 255, 255), 1.0f);
  const RectF bar_rect(static_cast<REAL>(toolbar.bar.left),
                       static_cast<REAL>(toolbar.bar.top),
                       static_cast<REAL>(toolbar.bar.Width()),
                       static_cast<REAL>(toolbar.bar.Height()));
  DrawRoundedRect(g, bar_rect, 8.0f * scale, &bar_brush, &bar_pen);

  Font button_font(L"Microsoft YaHei UI", 13.0f * scale, FontStyleBold,
                   UnitPixel);
  const wchar_t* labels[3] = {L"复制", L"保存", L"取消"};
  const ScreenshotBox buttons[3] = {toolbar.copy_button, toolbar.save_button,
                                    toolbar.cancel_button};
  for (int i = 0; i < 3; ++i) {
    const bool hover = (hover_button == i + 1);
    const bool pressed = (pressed_button == i + 1);
    Color fill = (i == 0) ? accent : dark_fill;
    if (hover)
      fill = accent_hover;
    if (pressed)
      fill = accent_pressed;
    SolidBrush button_brush(fill);
    const RectF br(static_cast<REAL>(buttons[i].left),
                   static_cast<REAL>(buttons[i].top),
                   static_cast<REAL>(buttons[i].Width()),
                   static_cast<REAL>(buttons[i].Height()));
    DrawRoundedRect(g, br, 6.0f * scale, &button_brush, nullptr);
    DrawCenteredText(g, labels[i], br, button_font, white);
  }

  wchar_t size_text[64] = {0};
  swprintf_s(size_text, L"%d × %d", box.Width(), box.Height());
  Font size_font(L"Microsoft YaHei UI", 12.0f * scale, FontStyleRegular,
                 UnitPixel);
  SolidBrush label_brush(Color(235, 24, 26, 30));
  const RectF label_rect(static_cast<REAL>(toolbar.size_label.left),
                         static_cast<REAL>(toolbar.size_label.top),
                         static_cast<REAL>(toolbar.size_label.Width()),
                         static_cast<REAL>(toolbar.size_label.Height()));
  DrawRoundedRect(g, label_rect, 4.0f * scale, &label_brush, nullptr);
  DrawCenteredText(g, size_text, label_rect, size_font, white);

}

struct FrameInputs {
  int width = 0;
  int height = 0;
  int dpi = 96;
  const unsigned char* desktop = nullptr;
  const unsigned char* dim = nullptr;
  bool has_box = false;
  ScreenshotBox box;
  ScreenshotToolbar toolbar;
  int hover_button = 0;
  int pressed_button = 0;
  int drag_handle = -1;
  bool show_hint = false;
  bool draw_crosshair = false;
  POINT cursor = {-1, -1};
};

void ComposeOverlayFrame(unsigned char* buffer, const FrameInputs& in) {
  using namespace Gdiplus;
  if (!buffer || in.width <= 0 || in.height <= 0 || !in.dim || !in.desktop)
    return;
  const size_t bytes = static_cast<size_t>(in.width) * in.height * 4;
  memcpy(buffer, in.dim, bytes);
  const ScreenshotBox box = in.box;
  if (in.has_box && box.Width() > 0 && box.Height() > 0) {
    const int left = std::max(0, box.left);
    const int right = std::min(in.width, box.right);
    const int top = std::max(0, box.top);
    const int bottom = std::min(in.height, box.bottom);
    if (right > left && bottom > top) {
      const size_t row_bytes = static_cast<size_t>(right - left) * 4;
      for (int row = top; row < bottom; ++row) {
        memcpy(buffer + (static_cast<size_t>(row) * in.width + left) * 4,
               in.desktop + (static_cast<size_t>(row) * in.width + left) * 4,
               row_bytes);
      }
    }
  }

  if (!bamboo_menu::GdiplusToken())
    return;
  const float scale = ScaleOf(in.dpi);
  Bitmap bitmap(in.width, in.height, in.width * 4, PixelFormat32bppPARGB,
                buffer);
  if (bitmap.GetLastStatus() != Ok)
    return;
  Graphics g(&bitmap);
  g.SetSmoothingMode(SmoothingModeAntiAlias);
  g.SetTextRenderingHint(TextRenderingHintAntiAlias);
  g.SetCompositingMode(CompositingModeSourceOver);
  g.SetPixelOffsetMode(PixelOffsetModeHalf);

  if (in.draw_crosshair && in.cursor.x >= 0 && in.cursor.y >= 0) {
    Pen cross_pen(Color(130, 255, 255, 255), 1.0f);
    g.DrawLine(&cross_pen, in.cursor.x, 0, in.cursor.x, in.height - 1);
    g.DrawLine(&cross_pen, 0, in.cursor.y, in.width - 1, in.cursor.y);
  }

  if (in.has_box) {
    DrawNiceFrame(g, in.width, in.height, in.dpi, in.box,
                  in.hover_button, in.pressed_button);
  } else if (in.show_hint) {
    const std::wstring hint =
        L"按住鼠标左键拖动框选截图区域 · Esc 或右键取消";
    Font hint_font(L"Microsoft YaHei UI", 13.0f * scale, FontStyleRegular,
                   UnitPixel);
    const float text_width = MeasureTextWidth(g, hint, hint_font);
    const float pad_x = 16.0f * scale;
    const float pill_width = text_width + pad_x * 2.0f;
    const float pill_height = 34.0f * scale;
    const RectF pill(static_cast<REAL>((in.width - pill_width) / 2.0f),
                     14.0f * scale, pill_width, pill_height);
    SolidBrush pill_brush(Color(220, 24, 26, 30));
    DrawRoundedRect(g, pill, pill_height / 2.0f, &pill_brush, nullptr);
    DrawCenteredText(g, hint, pill, hint_font, Color(240, 255, 255, 255));
  }
}

bool WriteAll(const std::wstring& path, const void* data, size_t size) {
  std::ofstream file(path.c_str(), std::ios::binary | std::ios::trunc);
  if (!file)
    return false;
  file.write(static_cast<const char*>(data), static_cast<std::streamsize>(size));
  file.close();
  return static_cast<bool>(file);
}

bool ReadAll(const std::wstring& path, std::string* out) {
  if (!out)
    return false;
  std::ifstream file(path.c_str(), std::ios::binary);
  if (!file)
    return false;
  out->assign((std::istreambuf_iterator<char>(file)),
              std::istreambuf_iterator<char>());
  return true;
}

}  // namespace

// --- pure layout ------------------------------------------------------------

ScreenshotToolbar LayoutScreenshotToolbar(const ScreenshotBox& selection,
                                          int area_left, int area_top,
                                          int area_width, int area_height,
                                          int dpi) {
  ScreenshotToolbar toolbar;
  if (dpi <= 0)
    dpi = 96;
  const float scale = ScaleOf(dpi);
  const int gap = std::max(4, RoundToInt(8.0f * scale));
  const int pad = std::max(3, RoundToInt(6.0f * scale));
  const int button_w = std::max(40, RoundToInt(74.0f * scale));
  const int button_h = std::max(24, RoundToInt(34.0f * scale));
  const int spacing = std::max(2, RoundToInt(6.0f * scale));
  const int bar_w = button_w * 3 + spacing * 2 + pad * 2;
  const int bar_h = button_h + pad * 2;
  const int area_right = area_left + area_width;
  const int area_bottom = area_top + area_height;

  bool above = false;
  int top = selection.bottom + gap;
  if (top + bar_h > area_bottom &&
      selection.top - gap - bar_h >= area_top) {
    above = true;
    top = selection.top - gap - bar_h;
  }
  if (top + bar_h > area_bottom)
    top = area_bottom - bar_h;
  if (top < area_top)
    top = area_top;
  int left = selection.left;
  if (left + bar_w > area_right)
    left = area_right - bar_w;
  if (left < area_left)
    left = area_left;

  toolbar.above = above;
  toolbar.bar.left = left;
  toolbar.bar.top = top;
  toolbar.bar.right = left + bar_w;
  toolbar.bar.bottom = top + bar_h;

  int x = left + pad;
  const int y = top + pad;
  toolbar.copy_button = {x, y, x + button_w, y + button_h};
  x += button_w + spacing;
  toolbar.save_button = {x, y, x + button_w, y + button_h};
  x += button_w + spacing;
  toolbar.cancel_button = {x, y, x + button_w, y + button_h};

  const int label_w = std::max(40, RoundToInt(112.0f * scale));
  const int label_h = std::max(18, RoundToInt(26.0f * scale));
  int label_y = selection.top - gap - label_h;
  if (label_y < area_top)
    label_y = selection.top + gap;
  if (label_y + label_h > area_bottom)
    label_y = area_bottom - label_h;
  if (label_y < area_top)
    label_y = area_top;
  int label_x = selection.left;
  if (label_x + label_w > area_right)
    label_x = area_right - label_w;
  if (label_x < area_left)
    label_x = area_left;
  toolbar.size_label = {label_x, label_y, label_x + label_w, label_y + label_h};
  return toolbar;
}

ScreenshotHover HitTestScreenshotToolbar(const ScreenshotToolbar& toolbar,
                                         int x, int y) {
  const auto inside = [x, y](const ScreenshotBox& box) {
    return x >= box.left && x < box.right && y >= box.top && y < box.bottom;
  };
  if (inside(toolbar.copy_button))
    return ScreenshotHover::Copy;
  if (inside(toolbar.save_button))
    return ScreenshotHover::Save;
  if (inside(toolbar.cancel_button))
    return ScreenshotHover::Cancel;
  return ScreenshotHover::None;
}

// --- desktop capture --------------------------------------------------------

bool CaptureVirtualScreen(std::vector<unsigned char>* pixels, int* out_x,
                          int* out_y, int* out_width, int* out_height,
                          std::wstring* out_error) {
  if (out_error)
    out_error->clear();
  const int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
  const int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
  const int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
  const int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
  if (!pixels || width <= 0 || height <= 0) {
    if (out_error)
      *out_error = L"无法获取屏幕尺寸";
    return false;
  }
  HDC screen = GetDC(nullptr);
  if (!screen) {
    if (out_error)
      *out_error = L"无法访问屏幕设备上下文";
    return false;
  }
  HDC memory = CreateCompatibleDC(screen);
  BITMAPINFO info = {};
  info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
  info.bmiHeader.biWidth = width;
  info.bmiHeader.biHeight = -height;  // top-down
  info.bmiHeader.biPlanes = 1;
  info.bmiHeader.biBitCount = 32;
  info.bmiHeader.biCompression = BI_RGB;
  void* bits = nullptr;
  HBITMAP dib = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr,
                                 0);
  bool ok = false;
  if (memory && dib && bits) {
    HGDIOBJ old = SelectObject(memory, dib);
    ok = BitBlt(memory, 0, 0, width, height, screen, x, y,
                SRCCOPY | CAPTUREBLT) != FALSE;
    if (!ok)
      ok = BitBlt(memory, 0, 0, width, height, screen, x, y, SRCCOPY) != FALSE;
    GdiFlush();
    if (ok) {
      pixels->resize(static_cast<size_t>(width) * height * 4);
      memcpy(pixels->data(), bits, pixels->size());
      for (size_t alpha = 3; alpha < pixels->size(); alpha += 4)
        (*pixels)[alpha] = 0xFF;
      if (out_x)
        *out_x = x;
      if (out_y)
        *out_y = y;
      if (out_width)
        *out_width = width;
      if (out_height)
        *out_height = height;
    }
    SelectObject(memory, old);
  }
  if (dib)
    DeleteObject(dib);
  if (memory)
    DeleteDC(memory);
  ReleaseDC(nullptr, screen);
  if (!ok) {
    pixels->clear();
    if (out_error)
      *out_error = L"截取屏幕失败，请重试";
  }
  return ok;
}

// --- ScreenshotOverlay ------------------------------------------------------

ScreenshotOverlay::ScreenshotOverlay(HWND owner) : m_owner(owner) {}

ScreenshotOverlay::~ScreenshotOverlay() { Destroy(); }

bool ScreenshotOverlay::Create() {
  if (m_hwnd)
    return true;
  WNDCLASSEXW wc = {};
  wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW | CS_DBLCLKS;
  wc.lpfnWndProc = &ScreenshotOverlay::WindowProc;
  wc.hInstance = GetModuleHandleW(nullptr);
  wc.hCursor = LoadCursorW(nullptr, IDC_CROSS);
  wc.lpszClassName = kOverlayClass;
  if (!RegisterClassExW(&wc) &&
      GetLastError() != ERROR_CLASS_ALREADY_EXISTS) {
    return false;
  }
  m_hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
                           kOverlayClass, L"BambooIME 截图", WS_POPUP, 0, 0,
                           100, 100, m_owner, nullptr, wc.hInstance, this);
  if (!m_hwnd)
    return false;
  m_dpi = static_cast<int>(bamboo_menu::DpiForWindowCompat(m_hwnd));
  if (m_dpi <= 0)
    m_dpi = 96;
  return true;
}

void ScreenshotOverlay::Destroy() {
  if (m_hwnd) {
    if (m_start_pending) {
      KillTimer(m_hwnd, kStartTimerId);
      m_start_pending = false;
    }
    Hide();
    DestroyWindow(m_hwnd);
    m_hwnd = nullptr;
  }
}

void ScreenshotOverlay::Hide() {
  if (m_hwnd && GetCapture() == m_hwnd)
    ReleaseCapture();
  m_drag_mode = 0;
  m_drag_handle = -1;
  m_selecting = false;
  m_pressed_button = 0;
  m_hover_button = 0;
  m_cursor_inside = false;
  if (m_hwnd)
    ShowWindow(m_hwnd, SW_HIDE);
  m_visible = false;
  m_has_box = false;
  m_box = ScreenshotBox();
  m_toolbar = ScreenshotToolbar();
  std::vector<unsigned char>().swap(m_desktop);
  std::vector<unsigned char>().swap(m_dim);
  std::vector<unsigned char>().swap(m_buffer);
  if (m_dib_dc) {
    if (m_old_dib) {
      SelectObject(m_dib_dc, m_old_dib);
      m_old_dib = nullptr;
    }
  }
  if (m_dib) {
    DeleteObject(m_dib);
    m_dib = nullptr;
  }
  m_dib_bits = nullptr;
  if (m_dib_dc) {
    DeleteDC(m_dib_dc);
    m_dib_dc = nullptr;
  }
}

bool ScreenshotOverlay::Start(std::wstring* out_error) {
  if (out_error)
    out_error->clear();
  if (m_visible)
    return true;
  if (!m_hwnd && !Create()) {
    if (out_error)
      *out_error = L"无法创建截图窗口";
    return false;
  }
  if (m_before_capture)
    m_before_capture();

  std::vector<unsigned char> desktop;
  int x = 0, y = 0, width = 0, height = 0;
  std::wstring error;
  if (!CaptureVirtualScreen(&desktop, &x, &y, &width, &height, &error)) {
    if (out_error)
      *out_error = error;
    return false;
  }

  m_x = x;
  m_y = y;
  m_w = width;
  m_h = height;
  m_desktop.swap(desktop);
  const size_t bytes = static_cast<size_t>(width) * height * 4;
  m_dim.resize(bytes);
  for (size_t i = 0; i < bytes; i += 4) {
    m_dim[i] = static_cast<unsigned char>((m_desktop[i] * 140) >> 8);
    m_dim[i + 1] = static_cast<unsigned char>((m_desktop[i + 1] * 140) >> 8);
    m_dim[i + 2] = static_cast<unsigned char>((m_desktop[i + 2] * 140) >> 8);
    m_dim[i + 3] = 0xFF;
  }
  m_buffer.assign(bytes, 0);
  m_settings = LoadScreenshotSettings(WeaselUserDataPath());
  m_has_box = false;
  m_box = ScreenshotBox();
  m_drag_mode = 0;
  m_drag_handle = -1;
  m_selecting = false;
  m_hover_button = 0;
  m_pressed_button = 0;
  m_cursor = {-1, -1};
  m_cursor_inside = false;
  m_toolbar = ScreenshotToolbar();

  HDC screen = GetDC(nullptr);
  m_dib_dc = CreateCompatibleDC(screen);
  BITMAPINFO info = {};
  info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
  info.bmiHeader.biWidth = width;
  info.bmiHeader.biHeight = -height;
  info.bmiHeader.biPlanes = 1;
  info.bmiHeader.biBitCount = 32;
  info.bmiHeader.biCompression = BI_RGB;
  void* bits = nullptr;
  m_dib = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
  ReleaseDC(nullptr, screen);
  if (!m_dib_dc || !m_dib || !bits) {
    Hide();
    if (out_error)
      *out_error = L"无法创建截图缓冲";
    return false;
  }
  m_dib_bits = static_cast<unsigned char*>(bits);
  m_old_dib = SelectObject(m_dib_dc, m_dib);

  m_dpi = static_cast<int>(bamboo_menu::DpiForWindowCompat(m_hwnd));
  if (m_dpi <= 0)
    m_dpi = 96;

  m_visible = true;
  Render();
  SetWindowPos(m_hwnd, HWND_TOPMOST, m_x, m_y, m_w, m_h,
               SWP_NOACTIVATE | SWP_SHOWWINDOW);
  ShowWindow(m_hwnd, SW_SHOW);
  // Our process was activated by the user's click on the menu / shortcut, so
  // taking the foreground here is allowed; attach to the current foreground
  // thread as a fallback for shells that still refuse SetForegroundWindow.
  HWND foreground = GetForegroundWindow();
  const DWORD foreground_thread =
      foreground ? GetWindowThreadProcessId(foreground, nullptr) : 0;
  const DWORD self_thread = GetCurrentThreadId();
  const bool attached =
      foreground_thread && foreground_thread != self_thread &&
      AttachThreadInput(self_thread, foreground_thread, TRUE);
  SetForegroundWindow(m_hwnd);
  SetFocus(m_hwnd);
  if (attached)
    AttachThreadInput(self_thread, foreground_thread, FALSE);
  return true;
}

bool ScreenshotOverlay::StartAfter(int delay_ms, std::wstring* out_error) {
  if (out_error)
    out_error->clear();
  if (m_visible || m_start_pending)
    return true;
  if (!m_hwnd && !Create()) {
    if (out_error)
      *out_error = L"无法创建截图窗口";
    return false;
  }
  if (m_before_capture)
    m_before_capture();
  m_start_pending = true;
  if (!SetTimer(m_hwnd, kStartTimerId,
                static_cast<UINT>(delay_ms > 0 ? delay_ms : 1), nullptr)) {
    m_start_pending = false;
    if (out_error)
      *out_error = L"无法启动截图";
    return false;
  }
  return true;
}

void ScreenshotOverlay::Cancel() {
  if (!m_visible)
    return;
  ScreenshotOutcome outcome;
  outcome.kind = ScreenshotOutcomeKind::Cancel;
  outcome.ok = true;
  Hide();
  Finish(outcome);
}

void ScreenshotOverlay::UpdateToolbar() {
  if (m_has_box && !m_box.Empty())
    m_toolbar = LayoutScreenshotToolbar(m_box, 0, 0, m_w, m_h, m_dpi);
  else
    m_toolbar = ScreenshotToolbar();
}

void ScreenshotOverlay::Render() {
  if (!m_visible || !m_dib_dc || !m_dib_bits || m_buffer.empty())
    return;
  UpdateToolbar();
  FrameInputs in;
  in.width = m_w;
  in.height = m_h;
  in.dpi = m_dpi;
  in.desktop = m_desktop.data();
  in.dim = m_dim.data();
  in.has_box = m_has_box && !m_box.Empty();
  in.box = m_box;
  in.toolbar = m_toolbar;
  in.hover_button = m_hover_button;
  in.pressed_button = m_pressed_button;
  in.drag_handle = (m_drag_mode == 3) ? m_drag_handle : -1;
  in.show_hint = !in.has_box;
  in.cursor = m_cursor;
  in.draw_crosshair = m_cursor_inside && m_hover_button == 0 &&
                      m_pressed_button == 0;
  ComposeOverlayFrame(m_buffer.data(), in);

  memcpy(m_dib_bits, m_buffer.data(), m_buffer.size());
  POINT destination = {m_x, m_y};
  SIZE size = {m_w, m_h};
  POINT source = {0, 0};
  BLENDFUNCTION blend = {};
  blend.BlendOp = AC_SRC_OVER;
  blend.BlendFlags = 0;
  blend.SourceConstantAlpha = 255;
  blend.AlphaFormat = AC_SRC_ALPHA;
  UpdateLayeredWindow(m_hwnd, nullptr, &destination, &size, m_dib_dc, &source,
                      0, &blend, ULW_ALPHA);
}

int ScreenshotOverlay::HitTestHandles(int x, int y) const {
  if (!m_has_box || m_box.Empty())
    return -1;
  const float scale = ScaleOf(m_dpi);
  const int tolerance = std::max(5, RoundToInt(8.0f * scale));
  // corners first, then edges
  const int order[8] = {0, 2, 4, 6, 1, 3, 5, 7};
  for (int n = 0; n < 8; ++n) {
    const int i = order[n];
    const POINT p = HandlePoint(m_box, i);
    if (std::abs(x - p.x) <= tolerance && std::abs(y - p.y) <= tolerance)
      return i;
  }
  return -1;
}

bool ScreenshotOverlay::InToolbar(int x, int y) const {
  if (!m_has_box)
    return false;
  const auto inside = [x, y](const ScreenshotBox& box) {
    return x >= box.left && x < box.right && y >= box.top && y < box.bottom;
  };
  return inside(m_toolbar.bar);
}

void ScreenshotOverlay::UpdateCursor() {
  if (!m_visible)
    return;
  if (m_hover_button > 0 || m_pressed_button > 0) {
    SetCursor(LoadCursorW(nullptr, IDC_HAND));
    return;
  }
  if (m_drag_mode == 2) {
    SetCursor(LoadCursorW(nullptr, IDC_SIZEALL));
    return;
  }
  int handle = -1;
  if (m_drag_mode == 3) {
    handle = m_drag_handle;
  } else if (m_drag_mode == 0 && m_has_box && !m_box.Empty() &&
             m_cursor_inside) {
    handle = HitTestHandles(m_cursor.x, m_cursor.y);
    if (handle < 0 && m_cursor.x >= m_box.left && m_cursor.x < m_box.right &&
        m_cursor.y >= m_box.top && m_cursor.y < m_box.bottom) {
      SetCursor(LoadCursorW(nullptr, IDC_SIZEALL));
      return;
    }
  }
  if (handle >= 0) {
    switch (handle) {
      case 0:
      case 4:
        SetCursor(LoadCursorW(nullptr, IDC_SIZENWSE));
        return;
      case 2:
      case 6:
        SetCursor(LoadCursorW(nullptr, IDC_SIZENESW));
        return;
      case 1:
      case 5:
        SetCursor(LoadCursorW(nullptr, IDC_SIZENS));
        return;
      case 3:
      case 7:
        SetCursor(LoadCursorW(nullptr, IDC_SIZEWE));
        return;
      default:
        SetCursor(LoadCursorW(nullptr, IDC_SIZEALL));
        return;
    }
  }
  SetCursor(LoadCursorW(nullptr, IDC_CROSS));
}

void ScreenshotOverlay::OnMouseMove(int x, int y) {
  m_cursor.x = x;
  m_cursor.y = y;
  m_cursor_inside = x >= 0 && y >= 0 && x < m_w && y < m_h;
  if (m_drag_mode == 1) {
    m_box = ClampScreenshotBox(MakeScreenshotBox(m_drag_origin.x,
                                                 m_drag_origin.y, x, y),
                               m_w, m_h);
    m_has_box = !m_box.Empty();
  } else if (m_drag_mode == 2) {
    m_box = MoveScreenshotBox(m_drag_start_box, x - m_drag_origin.x,
                              y - m_drag_origin.y, m_w, m_h);
  } else if (m_drag_mode == 3) {
    m_box = ResizeScreenshotBox(m_drag_start_box, m_drag_handle,
                                x - m_drag_origin.x, y - m_drag_origin.y, m_w,
                                m_h);
  } else if (m_has_box && !m_box.Empty()) {
    m_hover_button =
        static_cast<int>(HitTestScreenshotToolbar(m_toolbar, x, y));
  } else {
    m_hover_button = 0;
  }
  Render();
  UpdateCursor();
}

void ScreenshotOverlay::OnLeftDown(int x, int y) {
  SetFocus(m_hwnd);
  if (m_has_box && !m_box.Empty()) {
    const int button = static_cast<int>(HitTestScreenshotToolbar(m_toolbar, x, y));
    if (button != 0) {
      m_pressed_button = button;
      m_hover_button = button;
      Render();
      return;
    }
    const bool inside = x >= m_box.left && x < m_box.right && y >= m_box.top &&
                        y < m_box.bottom;
    const int handle = inside ? HitTestHandles(x, y) : -1;
    if (handle >= 0 || inside) {
      m_drag_mode = handle >= 0 ? 3 : 2;
      m_drag_handle = handle;
      m_drag_origin = {x, y};
      m_drag_start_box = m_box;
      m_hover_button = 0;
      SetCapture(m_hwnd);
      Render();
      UpdateCursor();
      return;
    }
  }
  m_drag_mode = 1;
  m_drag_handle = -1;
  m_drag_origin = {x, y};
  m_drag_start_box = ScreenshotBox();
  m_has_box = false;
  m_box = ScreenshotBox();
  m_hover_button = 0;
  m_pressed_button = 0;
  m_selecting = true;
  SetCapture(m_hwnd);
  Render();
  UpdateCursor();
}

void ScreenshotOverlay::OnLeftUp(int x, int y) {
  if (m_pressed_button != 0) {
    const int pressed = m_pressed_button;
    m_pressed_button = 0;
    const bool over = static_cast<int>(
                         HitTestScreenshotToolbar(m_toolbar, x, y)) == pressed;
    if (over) {
      if (pressed == 1) {
        Complete(ScreenshotOutcomeKind::Copy);
        return;
      }
      if (pressed == 2) {
        Complete(ScreenshotOutcomeKind::Save);
        return;
      }
      if (pressed == 3) {
        Cancel();
        return;
      }
    }
    Render();
    UpdateCursor();
    return;
  }
  if (m_drag_mode == 1) {
    const bool valid = m_has_box && ValidScreenshotBox(m_box);
    m_drag_mode = 0;
    m_selecting = false;
    if (GetCapture() == m_hwnd)
      ReleaseCapture();
    if (!valid) {
      m_has_box = false;
      m_box = ScreenshotBox();
    }
    Render();
    UpdateCursor();
    return;
  }
  if (m_drag_mode == 2 || m_drag_mode == 3) {
    m_drag_mode = 0;
    m_drag_handle = -1;
    if (GetCapture() == m_hwnd)
      ReleaseCapture();
    Render();
    UpdateCursor();
  }
}

void ScreenshotOverlay::OnRightDown(int x, int y) {
  (void)x;
  (void)y;
  if (m_drag_mode != 0)
    return;
  if (m_has_box) {
    m_has_box = false;
    m_box = ScreenshotBox();
    m_hover_button = 0;
    m_pressed_button = 0;
    Render();
    UpdateCursor();
    return;
  }
  Cancel();
}

void ScreenshotOverlay::Nudge(int dx, int dy) {
  if (!m_has_box || m_box.Empty())
    return;
  m_box = MoveScreenshotBox(m_box, dx, dy, m_w, m_h);
  Render();
}

void ScreenshotOverlay::SelectAll() {
  m_box.left = 0;
  m_box.top = 0;
  m_box.right = m_w;
  m_box.bottom = m_h;
  m_has_box = true;
  m_hover_button = 0;
  Render();
  UpdateCursor();
}

void ScreenshotOverlay::OnKeyDown(UINT vk) {
  if (!m_visible)
    return;
  const bool shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
  const bool control = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
  const int step = shift ? 10 : 1;
  switch (vk) {
    case VK_ESCAPE:
      Cancel();
      return;
    case VK_RETURN:
      if (m_has_box && ValidScreenshotBox(m_box)) {
        Complete(m_settings.default_is_save ? ScreenshotOutcomeKind::Save
                                            : ScreenshotOutcomeKind::Copy);
      }
      return;
    case VK_LEFT:
      Nudge(-step, 0);
      return;
    case VK_RIGHT:
      Nudge(step, 0);
      return;
    case VK_UP:
      Nudge(0, -step);
      return;
    case VK_DOWN:
      Nudge(0, step);
      return;
    case VK_BACK:
    case VK_DELETE:
      if (m_has_box) {
        m_has_box = false;
        m_box = ScreenshotBox();
        m_hover_button = 0;
        m_pressed_button = 0;
        Render();
        UpdateCursor();
      }
      return;
    case 'A':
      if (control)
        SelectAll();
      return;
    case 'C':
      if (m_has_box && ValidScreenshotBox(m_box))
        Complete(ScreenshotOutcomeKind::Copy);
      return;
    case 'S':
      if (m_has_box && ValidScreenshotBox(m_box))
        Complete(ScreenshotOutcomeKind::Save);
      return;
    default:
      return;
  }
}

LRESULT CALLBACK ScreenshotOverlay::WindowProc(HWND hwnd, UINT message,
                                               WPARAM wparam, LPARAM lparam) {
  if (message == WM_NCCREATE) {
    const CREATESTRUCTW* create =
        reinterpret_cast<const CREATESTRUCTW*>(lparam);
    ScreenshotOverlay* self =
        static_cast<ScreenshotOverlay*>(create->lpCreateParams);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA,
                      reinterpret_cast<LONG_PTR>(self));
    if (self)
      self->m_hwnd = hwnd;
    return TRUE;
  }
  ScreenshotOverlay* self = reinterpret_cast<ScreenshotOverlay*>(
      GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  if (self && message != WM_NCDESTROY)
    return self->HandleMessage(message, wparam, lparam);
  const LRESULT result = DefWindowProcW(hwnd, message, wparam, lparam);
  if (message == WM_NCDESTROY) {
    if (self)
      self->m_hwnd = nullptr;
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
  }
  return result;
}

LRESULT ScreenshotOverlay::HandleMessage(UINT message, WPARAM wparam,
                                         LPARAM lparam) {
  switch (message) {
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT ps;
      BeginPaint(m_hwnd, &ps);
      EndPaint(m_hwnd, &ps);
      return 0;
    }
    case WM_MOUSEACTIVATE:
      return MA_ACTIVATE;
    case WM_SETCURSOR:
      if (LOWORD(lparam) == HTCLIENT) {
        UpdateCursor();
        return TRUE;
      }
      return DefWindowProcW(m_hwnd, message, wparam, lparam);
    case WM_MOUSEMOVE:
      if (m_visible)
        OnMouseMove(GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam));
      return 0;
    case WM_LBUTTONDOWN:
      if (m_visible)
        OnLeftDown(GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam));
      return 0;
    case WM_LBUTTONDBLCLK:
      // 首次单击只选中/进入拖动准备，第二次单击才触发「双击选区」的默认动作；
      // 只有双击点落在当前有效选区内才生效，选区外仍按重新框选处理。
      if (m_visible && m_drag_mode == 0 && m_has_box &&
          ValidScreenshotBox(m_box)) {
        const int x = GET_X_LPARAM(lparam);
        const int y = GET_Y_LPARAM(lparam);
        if (x >= m_box.left && x < m_box.right && y >= m_box.top &&
            y < m_box.bottom) {
          Complete(m_settings.default_is_save ? ScreenshotOutcomeKind::Save
                                              : ScreenshotOutcomeKind::Copy);
          return 0;
        }
      }
      if (m_visible)
        OnLeftDown(GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam));
      return 0;
    case WM_LBUTTONUP:
      if (m_visible)
        OnLeftUp(GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam));
      return 0;
    case WM_RBUTTONDOWN:
      if (m_visible)
        OnRightDown(GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam));
      return 0;
    case WM_KEYDOWN:
      OnKeyDown(static_cast<UINT>(wparam));
      return 0;
    case WM_CAPTURECHANGED:
      if (m_drag_mode != 0 || m_pressed_button != 0) {
        m_drag_mode = 0;
        m_drag_handle = -1;
        m_selecting = false;
        m_pressed_button = 0;
        if (m_visible)
          Render();
      }
      return 0;
    case WM_CLOSE:
      Cancel();
      return 0;
    case WM_TIMER:
      if (wparam == kStartTimerId) {
        KillTimer(m_hwnd, kStartTimerId);
        if (m_start_pending) {
          m_start_pending = false;
          std::wstring error;
          if (!Start(&error)) {
            ScreenshotOutcome outcome;
            outcome.kind = ScreenshotOutcomeKind::None;
            outcome.ok = false;
            outcome.message = error.empty() ? L"截图失败，请重试" : error;
            Finish(outcome);
          }
        }
        return 0;
      }
      return 0;
    case WM_DESTROY:
      return 0;
    default:
      return DefWindowProcW(m_hwnd, message, wparam, lparam);
  }
}

void ScreenshotOverlay::Finish(const ScreenshotOutcome& outcome) {
  const auto callback = m_on_finished;
  if (callback)
    callback(outcome);
}

ScreenshotOutcome ScreenshotOverlay::Complete(ScreenshotOutcomeKind kind) {
  ScreenshotOutcome outcome;
  outcome.kind = kind;
  if (!m_visible || !m_has_box)
    return outcome;
  const ScreenshotBox box = ClampScreenshotBox(m_box, m_w, m_h);
  if (!ValidScreenshotBox(box)) {
    outcome.message = L"截图区域太小，请重新框选";
    Hide();
    Finish(outcome);
    return outcome;
  }
  std::vector<unsigned char> pixels;
  std::vector<unsigned char> png;
  if (!ScreenshotCrop(m_desktop.data(), m_w, m_h, box, &pixels) ||
      !ScreenshotEncodePng(pixels.data(), box.Width(), box.Height(), &png)) {
    outcome.message = L"生成截图失败，请重试";
    Hide();
    Finish(outcome);
    return outcome;
  }
  if (kind == ScreenshotOutcomeKind::Save) {
    const std::wstring directory = ResolveScreenshotDirectory(m_settings);
    std::wstring path;
    std::wstring error;
    if (ScreenshotSavePng(directory, png, &path, &error)) {
      outcome.ok = true;
      outcome.message = L"截图已保存到 " + path;
    } else {
      outcome.message = L"保存截图失败：" + (error.empty() ? L"未知错误" : error);
    }
  } else if (kind == ScreenshotOutcomeKind::Copy) {
    std::wstring error;
    if (ScreenshotCopyToClipboard(m_hwnd, pixels.data(), box.Width(),
                                  box.Height(), png, &error)) {
      outcome.ok = true;
      outcome.message = L"已复制截图到剪贴板";
    } else {
      outcome.message = L"复制截图失败：" + (error.empty() ? L"剪贴板不可用" : error);
    }
  }
  Hide();
  Finish(outcome);
  return outcome;
}

ScreenshotOutcome ScreenshotOverlay::CompleteForTest(const ScreenshotBox& box,
                                                     ScreenshotOutcomeKind kind) {
  if (!m_visible) {
    ScreenshotOutcome none;
    none.kind = ScreenshotOutcomeKind::None;
    return none;
  }
  m_box = box;
  m_has_box = true;
  return Complete(kind);
}

// --- isolate self-test ------------------------------------------------------

namespace {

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
  int Save(const std::wstring& path_in) const {
    const std::wstring path =
        path_in.empty() ? EnvString(L"BAMBOOIME_SCREENSHOT_SELFTEST_LOG")
                        : path_in;
    std::wstring report;
    for (const auto& line : lines) {
      report += line;
      report += L"\r\n";
    }
    report += L"RESULT: ";
    report += (failures == 0 ? L"PASS" : L"FAIL");
    report += L" checks=" + std::to_wstring(checks) + L" failures=" +
              std::to_wstring(failures) + L"\r\n";
    if (!path.empty()) {
      const int size = WideCharToMultiByte(CP_UTF8, 0, report.c_str(),
                                           static_cast<int>(report.size()),
                                           nullptr, 0, nullptr, nullptr);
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

bool ReadClipboardPng(const std::vector<unsigned char>& expected) {
  const UINT format = RegisterClipboardFormatW(L"PNG");
  if (!format || !OpenClipboard(nullptr))
    return false;
  bool matches = false;
  if (HANDLE handle = GetClipboardData(format)) {
    const SIZE_T size = GlobalSize(handle);
    if (size == expected.size()) {
      const void* data = GlobalLock(handle);
      if (data) {
        matches = memcmp(data, expected.data(), size) == 0;
        GlobalUnlock(handle);
      }
    }
  }
  CloseClipboard();
  return matches;
}

bool ClipboardHasImage(int* out_width, int* out_height) {
  if (!IsClipboardFormatAvailable(CF_DIB))
    return false;
  if (!OpenClipboard(nullptr))
    return false;
  bool ok = false;
  if (HANDLE handle = GetClipboardData(CF_DIB)) {
    const size_t size = GlobalSize(handle);
    const void* data = GlobalLock(handle);
    if (data) {
      HBITMAP bitmap = nullptr;
      int width = 0;
      int height = 0;
      ok = weasel::DecodeDibToBitmap(data, size, &bitmap, &width, &height);
      if (bitmap)
        DeleteObject(bitmap);
      if (out_width)
        *out_width = width;
      if (out_height)
        *out_height = height;
      GlobalUnlock(handle);
    }
  }
  CloseClipboard();
  return ok;
}

}  // namespace

bool RunScreenshotSelfTest(const std::wstring& log_path) {
  TestLog log;
  if (!HasEnv(L"BAMBOOIME_ROOT")) {
    log.Check(false, L"BAMBOOIME_ROOT is required for the isolated self-test");
    log.Save(log_path);
    return false;
  }
  const std::wstring root = EnvString(L"BAMBOOIME_ROOT");
  const std::wstring config_dir = root + L"\\selftest-screenshot";
  CreateDirectoryW(config_dir.c_str(), nullptr);
  SetEnvironmentVariableW(L"BAMBOOIME_ACTIVE_PROFILE", L"selftest-screenshot");
  const std::wstring config_path = ScreenshotConfigPath(config_dir);
  DeleteFileW(config_path.c_str());

  // --- defaults / ini round trip ---
  ScreenshotSettings defaults = LoadScreenshotSettings(config_dir);
  log.Check(!defaults.default_is_save, L"默认动作为复制到剪贴板");
  log.Check(defaults.save_dir.empty(), L"默认保存目录为空（使用图片文件夹）");

  {
    ScreenshotSettings settings;
    settings.default_is_save = true;
    settings.save_dir = L"%USERPROFILE%\\Pictures\\BambooIME 截图";
    log.Check(SaveScreenshotSettings(config_dir, settings), L"保存 screenshot.ini");
    ScreenshotSettings loaded = LoadScreenshotSettings(config_dir);
    log.Check(loaded.default_is_save, L"读取 default_action=save");
    log.Check(loaded.save_dir == settings.save_dir, L"读取含中文与空格的 save_dir");
  }
  {
    const char* ini =
        "\xEF\xBB\xBF[Screenshot]\r\n"
        "; comment\r\n"
        "Default_Action = copy\r\n"
        "save_dir = \"D:\\shots dir\\测试\"\r\n";
    std::ofstream file(config_path.c_str(), std::ios::binary | std::ios::trunc);
    file.write(ini, static_cast<std::streamsize>(strlen(ini)));
    file.close();
    ScreenshotSettings loaded = LoadScreenshotSettings(config_dir);
    log.Check(!loaded.default_is_save, L"读取大小写不敏感的动作键并忽略注释");
    log.Check(loaded.save_dir == L"D:\\shots dir\\测试", L"解析带引号的 UTF-8 目录");
  }
  DeleteFileW(config_path.c_str());

  {
    const std::wstring fallback = DefaultScreenshotDirectory();
    log.Check(!fallback.empty(), L"默认可解析出图片文件夹");
    log.Check(ResolveScreenshotDirectory(defaults) == fallback,
              L"空目录回退到图片文件夹");
    ScreenshotSettings relative;
    relative.save_dir = L"relative\\folder";
    log.Check(ResolveScreenshotDirectory(relative) == fallback,
              L"相对路径回退到图片文件夹");
    ScreenshotSettings expanded;
    expanded.save_dir = L"%USERPROFILE%\\Pictures\\BambooIME 截图";
    wchar_t profile[1024] = {0};
    GetEnvironmentVariableW(L"USERPROFILE", profile, 1024);
    log.Check(ResolveScreenshotDirectory(expanded) ==
                  std::wstring(profile) + L"\\Pictures\\BambooIME 截图",
              L"展开环境变量并保留中文目录");
  }

  // --- filename ---
  {
    SYSTEMTIME time = {};
    time.wYear = 2026;
    time.wMonth = 12;
    time.wDay = 25;
    time.wHour = 13;
    time.wMinute = 5;
    time.wSecond = 9;
    log.Check(ScreenshotFileName(time, 1) == L"截图-20261225-130509.png",
              L"截图文件名格式");
    log.Check(ScreenshotFileName(time, 2) == L"截图-20261225-130509-2.png",
              L"重名截图追加序号");
  }

  // --- geometry ---
  {
    ScreenshotBox reversed = MakeScreenshotBox(100, 80, 20, 10);
    log.Check(reversed.left == 20 && reversed.top == 10 && reversed.right == 100 &&
                  reversed.bottom == 80,
              L"反向拖动归一化为正矩形");
    ScreenshotBox clamped = ClampScreenshotBox(MakeScreenshotBox(-50, -30, 300, 400), 200, 150);
    log.Check(clamped.left == 0 && clamped.top == 0 && clamped.right == 200 &&
                  clamped.bottom == 150,
              L"选区超出桌面时被裁剪");
    log.Check(!ValidScreenshotBox(MakeScreenshotBox(10, 10, 15, 100)),
              L"小于最小边长的选区无效");
    log.Check(ValidScreenshotBox(MakeScreenshotBox(10, 10, 18, 18)),
              L"等于最小边长的选区有效");
    ScreenshotBox moved = MoveScreenshotBox(ScreenshotBox{10, 10, 110, 60}, -50, 40, 300, 200);
    log.Check(moved.left == 0 && moved.top == 50 && moved.right == 100 &&
                  moved.bottom == 100,
              L"移动选区保持尺寸并夹在屏幕内");
    ScreenshotBox resized = ResizeScreenshotBox(ScreenshotBox{50, 50, 150, 150}, 4, 400, 400, 300, 200);
    log.Check(resized.left == 50 && resized.top == 50 && resized.right == 300 &&
                  resized.bottom == 200,
              L"拖动右下角调整大小并受屏幕限制");
    ScreenshotBox resized_nw = ResizeScreenshotBox(ScreenshotBox{50, 50, 150, 150}, 0, -20, -10, 300, 200);
    log.Check(resized_nw.left == 30 && resized_nw.top == 40 && resized_nw.right == 150 &&
                  resized_nw.bottom == 150,
              L"拖动左上角时右下角保持不动");
    ScreenshotBox resized_tiny = ResizeScreenshotBox(ScreenshotBox{50, 50, 150, 150}, 3, -500, 0, 300, 200);
    log.Check(resized_tiny.Width() == kScreenshotMinSide && resized_tiny.left == 50,
              L"调整大小不会翻转选区");
  }

  // --- crop / PNG / decode ---
  std::vector<unsigned char> sample;
  {
    const int sw = 20;
    const int sh = 10;
    sample.resize(static_cast<size_t>(sw) * sh * 4);
    for (int y = 0; y < sh; ++y) {
      for (int x = 0; x < sw; ++x) {
        unsigned char* p = &sample[(static_cast<size_t>(y) * sw + x) * 4];
        p[0] = static_cast<unsigned char>(x * 9);
        p[1] = static_cast<unsigned char>(y * 20);
        p[2] = static_cast<unsigned char>((x + y) * 5);
        p[3] = 0xFF;
      }
    }
  }
  std::vector<unsigned char> cropped;
  {
    const ScreenshotBox box{2, 3, 7, 8};
    log.Check(ScreenshotCrop(sample.data(), 20, 10, box, &cropped),
              L"裁剪选区像素");
    bool same = cropped.size() == 25u * 4u;
    for (int y = 0; same && y < 5; ++y) {
      for (int x = 0; same && x < 5; ++x) {
        const unsigned char* a = &cropped[(static_cast<size_t>(y) * 5 + x) * 4];
        const unsigned char* b = &sample[((static_cast<size_t>(y + 3)) * 20 + (x + 2)) * 4];
        same = memcmp(a, b, 4) == 0;
      }
    }
    log.Check(same, L"裁剪内容逐像素对应且 alpha 为不透明");
    log.Check(!ScreenshotCrop(sample.data(), 20, 10, ScreenshotBox{15, 5, 25, 12}, &cropped),
              L"越界裁剪被拒绝");
  }

  std::vector<unsigned char> small_png;
  {
    std::vector<unsigned char> pixels;
    pixels.resize(static_cast<size_t>(32) * 24 * 4);
    for (int y = 0; y < 24; ++y) {
      for (int x = 0; x < 32; ++x) {
        unsigned char* p = &pixels[(static_cast<size_t>(y) * 32 + x) * 4];
        p[0] = static_cast<unsigned char>(x * 7);
        p[1] = static_cast<unsigned char>(y * 9);
        p[2] = static_cast<unsigned char>(200 - x - y);
        p[3] = 0xFF;
      }
    }
    log.Check(ScreenshotEncodePng(pixels.data(), 32, 24, &small_png),
              L"GDI+ 编码 PNG");
    log.Check(small_png.size() > 8 && small_png[0] == 0x89 && small_png[1] == 'P' &&
                  small_png[2] == 'N' && small_png[3] == 'G',
              L"PNG 签名正确");
    HBITMAP bitmap = nullptr;
    int decoded_w = 0;
    int decoded_h = 0;
    const bool decoded = weasel::DecodeImageBytesToBitmap(
        small_png.data(), small_png.size(), 0, &bitmap, &decoded_w, &decoded_h);
    log.Check(decoded && decoded_w == 32 && decoded_h == 24, L"PNG 可被剪贴板图片解码器还原");
    if (decoded && bitmap) {
      Gdiplus::Bitmap view(bitmap, nullptr);
      Gdiplus::Color c0;
      Gdiplus::Color c1;
      view.GetPixel(3, 4, &c0);
      view.GetPixel(31, 23, &c1);
      const bool rgb_ok =
          c0.GetR() == 193 && c0.GetG() == 36 && c0.GetB() == 21 &&
          c1.GetR() == 146 && c1.GetG() == 207 && c1.GetB() == 217;
      log.Check(rgb_ok, L"PNG 解码后的 RGB 与源像素一致");
    }
    if (bitmap)
      DeleteObject(bitmap);
  }

  {
    const std::wstring output_dir = root + L"\\selftest-screenshot\\out";
    std::wstring path;
    std::wstring error;
    log.Check(ScreenshotSavePng(output_dir, small_png, &path, &error),
              L"保存截图 PNG 到配置目录");
    std::string file_bytes;
    log.Check(ReadAll(path, &file_bytes) && file_bytes.size() == small_png.size() &&
                  memcmp(file_bytes.data(), small_png.data(), small_png.size()) == 0,
              L"保存文件字节与 PNG 一致");
    log.Check(path.find(L"截图-") != std::wstring::npos, L"保存文件使用截图命名");
    std::wstring second_path;
    log.Check(ScreenshotSavePng(output_dir, small_png, &second_path, &error) &&
                  second_path != path,
              L"同一秒内连续保存不会覆盖已有文件");
    DeleteFileW(path.c_str());
    DeleteFileW(second_path.c_str());
  }

  // --- toolbar layout ---
  {
    ScreenshotToolbar tb = LayoutScreenshotToolbar(
        ScreenshotBox{100, 100, 300, 260}, 0, 0, 1280, 800, 96);
    log.Check(!tb.above && tb.bar.top >= 260 && tb.bar.bottom <= 800,
              L"工具栏默认位于选区下方");
    log.Check(HitTestScreenshotToolbar(tb, (tb.copy_button.left + tb.copy_button.right) / 2,
                                       (tb.copy_button.top + tb.copy_button.bottom) / 2) ==
                  ScreenshotHover::Copy &&
                  HitTestScreenshotToolbar(tb, (tb.save_button.left + tb.save_button.right) / 2,
                                           (tb.save_button.top + tb.save_button.bottom) / 2) ==
                      ScreenshotHover::Save &&
                  HitTestScreenshotToolbar(tb, (tb.cancel_button.left + tb.cancel_button.right) / 2,
                                           (tb.cancel_button.top + tb.cancel_button.bottom) / 2) ==
                      ScreenshotHover::Cancel,
              L"工具栏三个按钮命中正确");
    log.Check(tb.copy_button.right <= tb.save_button.left &&
                  tb.save_button.right <= tb.cancel_button.left &&
                  tb.copy_button.left >= tb.bar.left && tb.cancel_button.right <= tb.bar.right,
              L"工具栏按钮从左到右排列在底条内");
    log.Check(HitTestScreenshotToolbar(tb, 0, 0) == ScreenshotHover::None,
              L"工具栏外不命中按钮");
    ScreenshotToolbar bottom = LayoutScreenshotToolbar(
        ScreenshotBox{100, 700, 400, 790}, 0, 0, 1280, 800, 96);
    log.Check(bottom.above && bottom.bar.top >= 0 && bottom.bar.bottom <= 700,
              L"下方空间不足时工具栏翻到选区上方");
    ScreenshotToolbar right = LayoutScreenshotToolbar(
        ScreenshotBox{1200, 100, 1270, 200}, 0, 0, 1280, 800, 96);
    log.Check(right.bar.left >= 0 && right.bar.right <= 1280,
              L"靠右选区不会让工具栏溢出屏幕");
    ScreenshotToolbar hidpi = LayoutScreenshotToolbar(
        ScreenshotBox{100, 100, 300, 260}, 0, 0, 1280, 800, 192);
    log.Check(hidpi.bar.Height() > tb.bar.Height(), L"高 DPI 下工具栏尺寸放大");
  }

  // --- clipboard ---
  {
    std::vector<unsigned char> pixels;
    pixels.resize(static_cast<size_t>(32) * 24 * 4);
    for (size_t i = 0; i < pixels.size(); i += 4) {
      const size_t pixel = i / 4;
      const int x = static_cast<int>(pixel % 32);
      const int y = static_cast<int>(pixel / 32);
      pixels[i] = static_cast<unsigned char>(x * 7);
      pixels[i + 1] = static_cast<unsigned char>(y * 9);
      pixels[i + 2] = static_cast<unsigned char>(200 - x - y);
      pixels[i + 3] = 0xFF;
    }
    std::vector<unsigned char> png;
    log.Check(ScreenshotEncodePng(pixels.data(), 32, 24, &png), L"准备剪贴板图片");
    std::wstring error;
    log.Check(ScreenshotCopyToClipboard(nullptr, pixels.data(), 32, 24, png, &error),
              L"截图写入剪贴板");
    log.Check(IsClipboardFormatAvailable(CF_DIB) != FALSE, L"剪贴板存在 CF_DIB");
    log.Check(ReadClipboardPng(png), L"剪贴板 PNG 原始字节与编码结果一致");
    int cw = 0;
    int ch = 0;
    log.Check(ClipboardHasImage(&cw, &ch) && cw == 32 && ch == 24,
              L"剪贴板 CF_DIB 可被解码为 32×24");
    if (OpenClipboard(nullptr)) {
      EmptyClipboard();
      CloseClipboard();
    }
  }

  // --- overlay end to end (copy -> save -> cancel) ---
  if (OpenClipboard(nullptr)) {
    EmptyClipboard();
    CloseClipboard();
  }
  {
    std::vector<unsigned char> pixels;
    pixels.resize(static_cast<size_t>(32) * 24 * 4);
    for (size_t i = 0; i < pixels.size(); i += 4) {
      pixels[i] = static_cast<unsigned char>(i / 4);
      pixels[i + 1] = 0x80;
      pixels[i + 2] = 0x40;
      pixels[i + 3] = 0xFF;
    }
    std::vector<unsigned char> png;
    ScreenshotEncodePng(pixels.data(), 32, 24, &png);
    std::wstring error;
    ScreenshotCopyToClipboard(nullptr, pixels.data(), 32, 24, png, &error);
    int cw = 0;
    int ch = 0;
    log.Check(ClipboardHasImage(&cw, &ch) && cw == 32 && ch == 24,
              L"截图剪贴板内容可解码");
  }

  const std::wstring out_dir = root + L"\\selftest-screenshot\\captures";
  {
    ScreenshotSettings settings;
    settings.default_is_save = false;
    settings.save_dir = out_dir;
    SaveScreenshotSettings(config_dir, settings);
  }
  // Some automation sessions (non-interactive desktop / no active display
  // surface) have no usable screen DC: GDI BitBlt fails there. Probe once so
  // the live-overlay checks can be reported as skipped instead of failing the
  // geometry / settings / clipboard checks above.
  bool capture_available = false;
  {
    std::vector<unsigned char> probe_screen;
    int probe_x = 0, probe_y = 0, probe_w = 0, probe_h = 0;
    std::wstring probe_error;
    capture_available = CaptureVirtualScreen(&probe_screen, &probe_x, &probe_y, &probe_w,
                                             &probe_h, &probe_error);
    if (capture_available) {
      log.Note(L"screen-capture=" + std::to_wstring(probe_w) + L"x" +
               std::to_wstring(probe_h));
    } else {
      log.Note(L"screen-capture unavailable in this session: " + probe_error +
               L"; live overlay and virtual-screen checks skipped");
    }
  }
  if (capture_available) {
    ScreenshotOverlay overlay(nullptr);
    ScreenshotOutcome captured;
    int finished = 0;
    overlay.SetOnFinished([&](const ScreenshotOutcome& outcome) {
      captured = outcome;
      ++finished;
    });
    std::wstring error;
    const bool started = overlay.Start(&error);
    log.Check(started, L"截图浮层启动并抓取桌面");
    if (started) {
      log.Check(overlay.IsVisible(), L"截图浮层可见");
      log.Check(overlay.GetHwnd() != nullptr, L"截图浮层窗口已创建");
      const int sw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
      const int sh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
      ScreenshotBox box;
      box.left = 10;
      box.top = 10;
      box.right = std::min(sw - 10, 170);
      box.bottom = std::min(sh - 10, 130);
      log.Check(ValidScreenshotBox(box), L"自测选区落在虚拟屏幕内");
      const ScreenshotOutcome copy_outcome =
          overlay.CompleteForTest(box, ScreenshotOutcomeKind::Copy);
      log.Check(copy_outcome.ok && finished == 1, L"浮层完成复制动作");
      log.Check(!overlay.IsVisible(), L"复制后浮层隐藏");
      log.Check(copy_outcome.message.find(L"已复制截图") != std::wstring::npos,
                L"复制动作提示正确");
      log.Check(IsClipboardFormatAvailable(CF_DIB) != FALSE, L"复制后剪贴板有 CF_DIB");
      int cw = 0;
      int ch = 0;
      log.Check(ClipboardHasImage(&cw, &ch) && cw == box.Width() && ch == box.Height(),
                L"复制后的 CF_DIB 尺寸与选区一致");

      finished = 0;
      captured = ScreenshotOutcome();
      const bool started2 = overlay.Start(&error);
      log.Check(started2, L"浮层可再次启动");
      if (started2) {
        const ScreenshotOutcome save_outcome =
            overlay.CompleteForTest(box, ScreenshotOutcomeKind::Save);
        log.Check(save_outcome.ok && finished == 1, L"浮层完成保存动作");
        const std::wstring prefix = out_dir + L"\\截图-";
        log.Check(save_outcome.message.find(prefix) != std::wstring::npos,
                  L"保存动作提示包含保存路径");
        const size_t pos = save_outcome.message.find(prefix);
        if (pos != std::wstring::npos) {
          const std::wstring file_path = save_outcome.message.substr(pos);
          std::string bytes;
          log.Check(ReadAll(file_path, &bytes) && bytes.size() > 8 &&
                        static_cast<unsigned char>(bytes[0]) == 0x89 &&
                        bytes[1] == 'P',
                    L"保存的截图文件是真实 PNG");
          HBITMAP bitmap = nullptr;
          int dw = 0;
          int dh = 0;
          const bool decoded =
              weasel::DecodeImageFileToBitmap(file_path, 0, &bitmap, &dw, &dh);
          log.Check(decoded && dw == box.Width() && dh == box.Height(),
                    L"保存的截图文件可解码且尺寸与选区一致");
          if (bitmap)
            DeleteObject(bitmap);
          DeleteFileW(file_path.c_str());
        }
        log.Check(!overlay.IsVisible(), L"保存后浮层隐藏");
      }

      finished = 0;
      captured = ScreenshotOutcome();
      const bool started3 = overlay.Start(&error);
      log.Check(started3, L"浮层可第三次启动（取消路径）");
      if (started3) {
        overlay.Cancel();
        log.Check(finished == 1 && captured.kind == ScreenshotOutcomeKind::Cancel &&
                      !overlay.IsVisible(),
                  L"取消结束截图流程并隐藏浮层");
      }
    }
    overlay.Destroy();
    log.Check(overlay.GetHwnd() == nullptr, L"浮层销毁后窗口句柄清空");
  }

  // --- real virtual-screen capture ---
  if (capture_available) {
    std::vector<unsigned char> screen;
    int x = 0, y = 0, w = 0, h = 0;
    std::wstring error;
    const bool ok = CaptureVirtualScreen(&screen, &x, &y, &w, &h, &error);
    log.Check(ok && w > 0 && h > 0, L"抓取整个虚拟屏幕");
    log.Check(ok && screen.size() == static_cast<size_t>(w) * h * 4,
              L"桌面缓冲尺寸与虚拟屏幕一致");
    bool opaque = ok;
    for (size_t alpha = 3; opaque && alpha < screen.size(); alpha += 4 * 997)
      opaque = screen[alpha] == 0xFF;
    log.Check(opaque, L"桌面缓冲 alpha 不透明");
    if (ok) {
      log.Note(L"virtual-screen=" + std::to_wstring(w) + L"x" + std::to_wstring(h));
    }
  }

  if (OpenClipboard(nullptr)) {
    EmptyClipboard();
    CloseClipboard();
  }
  DeleteFileW(config_path.c_str());
  const int saved = log.Save(log_path);
  return saved == 0 && log.failures == 0;
}

// --- command line helpers (isolated; never touch Rime or the real profile) ---

namespace {

int RunScreenshotSnapshot(const std::wstring& png_path) {
  if (png_path.empty())
    return 2;
  const int width = 1280;
  const int height = 800;
  const size_t bytes = static_cast<size_t>(width) * height * 4;
  std::vector<unsigned char> desktop(bytes);
  for (int y = 0; y < height; ++y) {
    for (int x = 0; x < width; ++x) {
      unsigned char* p = &desktop[(static_cast<size_t>(y) * width + x) * 4];
      // A calm teal-to-indigo desktop gradient with two fake windows so the
      // dim mask and the bright selection are easy to tell apart.
      const int wave = (x * 40 / width) + (y * 60 / height);
      p[0] = static_cast<unsigned char>(110 + wave);
      p[1] = static_cast<unsigned char>(70 + (y * 80 / height));
      p[2] = static_cast<unsigned char>(40 + (x * 120 / width));
      p[3] = 0xFF;
      if ((x > 90 && x < 560 && y > 120 && y < 520) ||
          (x > 620 && x < 1190 && y > 200 && y < 640)) {
        p[0] = static_cast<unsigned char>(228 - (y / 16));
        p[1] = static_cast<unsigned char>(230 - (y / 16));
        p[2] = static_cast<unsigned char>(236 - (y / 16));
        if (y < 150 && x > 90 && x < 560)
          p[0] = 230, p[1] = 232, p[2] = 238;
      }
      if (x > 110 && x < 135 && y > 132 && y < 142)
        p[0] = 220, p[1] = 90, p[2] = 80;
    }
  }
  std::vector<unsigned char> dim(bytes);
  for (size_t i = 0; i < bytes; i += 4) {
    dim[i] = static_cast<unsigned char>((desktop[i] * 140) >> 8);
    dim[i + 1] = static_cast<unsigned char>((desktop[i + 1] * 140) >> 8);
    dim[i + 2] = static_cast<unsigned char>((desktop[i + 2] * 140) >> 8);
    dim[i + 3] = 0xFF;
  }
  FrameInputs in;
  in.width = width;
  in.height = height;
  in.dpi = 96;
  in.desktop = desktop.data();
  in.dim = dim.data();
  in.has_box = true;
  in.box = ScreenshotBox{300, 180, 980, 610};
  in.toolbar = LayoutScreenshotToolbar(in.box, 0, 0, width, height, 96);
  in.hover_button = 2;
  in.show_hint = false;
  in.draw_crosshair = false;
  std::vector<unsigned char> frame(bytes);
  ComposeOverlayFrame(frame.data(), in);
  std::vector<unsigned char> png;
  if (!ScreenshotEncodePng(frame.data(), width, height, &png))
    return 3;
  std::error_code ec;
  std::filesystem::create_directories(
      std::filesystem::path(png_path).parent_path(), ec);
  if (!WriteAll(png_path, png.data(), png.size()))
    return 4;
  return 0;
}

}  // namespace

int RunBambooScreenshotCommand(const wchar_t* command) {
  if (!command)
    return -1;
  std::wstring text(command);
  const size_t start = text.find_first_not_of(L" \t");
  if (start == std::wstring::npos)
    return -1;
  const size_t end = text.find_last_not_of(L" \t");
  text = text.substr(start, end - start + 1);
  const size_t space = text.find_first_of(L" \t");
  const std::wstring verb =
      (space == std::wstring::npos) ? text : text.substr(0, space);
  std::wstring rest =
      (space == std::wstring::npos) ? std::wstring() : text.substr(space + 1);
  const size_t r0 = rest.find_first_not_of(L" \t");
  const size_t r1 = rest.find_last_not_of(L" \t");
  rest = (r0 == std::wstring::npos) ? std::wstring()
                                    : rest.substr(r0, r1 - r0 + 1);
  if (_wcsicmp(verb.c_str(), L"/screenshot-selftest") == 0)
    return RunScreenshotSelfTest(L"") ? 0 : 1;
  if (_wcsicmp(verb.c_str(), L"/screenshot-snapshot") == 0)
    return RunScreenshotSnapshot(rest);
  return -1;
}

}  // namespace bamboo
