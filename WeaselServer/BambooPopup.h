#pragma once

#include <windows.h>
#include <gdiplus.h>

#include <algorithm>
#include <cmath>
#include <functional>

// Small helpers shared by the layered, never-activated popup windows that
// hang off the input status bar (the triangle menu and the symbol panel).
// Header-only so each popup stays a pair of .h/.cpp files in the project.
namespace weasel {
namespace bamboo_popup {

inline UINT DpiForWindowCompat(HWND hwnd) {
  using GetDpiForWindowFn = UINT(WINAPI*)(HWND);
  HMODULE user32 = GetModuleHandleW(L"user32.dll");
  if (user32) {
    auto fn = reinterpret_cast<GetDpiForWindowFn>(
        GetProcAddress(user32, "GetDpiForWindow"));
    if (fn) {
      const UINT dpi = fn(hwnd);
      if (dpi)
        return dpi;
    }
  }
  HDC dc = GetDC(nullptr);
  const UINT dpi =
      dc ? static_cast<UINT>(GetDeviceCaps(dc, LOGPIXELSX)) : 96;
  if (dc)
    ReleaseDC(nullptr, dc);
  return dpi ? dpi : 96;
}

// Resolve the DPI of the monitor that owns a screen-space anchor.  A popup is
// created on one monitor and then moved to the status bar's monitor, so
// GetDpiForWindow on the hidden window would still report the old monitor.
inline UINT DpiForRectCompat(const RECT& rect) {
  const POINT anchor = {rect.left, rect.top};
  const HMONITOR monitor =
      MonitorFromPoint(anchor, MONITOR_DEFAULTTONEAREST);
  using GetDpiForMonitorFn =
      HRESULT(WINAPI*)(HMONITOR, DWORD, UINT*, UINT*);
  HMODULE shcore = LoadLibraryW(L"shcore.dll");
  if (shcore) {
    auto fn = reinterpret_cast<GetDpiForMonitorFn>(
        GetProcAddress(shcore, "GetDpiForMonitor"));
    UINT dpi_x = 96;
    UINT dpi_y = 96;
    // MDT_EFFECTIVE_DPI is the first enum value on Windows 8.1+.
    const HRESULT hr =
        fn ? fn(monitor, 0, &dpi_x, &dpi_y) : E_NOINTERFACE;
    FreeLibrary(shcore);
    if (SUCCEEDED(hr) && dpi_x)
      return dpi_x;
  }
  HWND anchor_window = WindowFromPoint(anchor);
  if (anchor_window) {
    const UINT dpi = DpiForWindowCompat(anchor_window);
    if (dpi)
      return dpi;
  }
  return DpiForWindowCompat(GetDesktopWindow());
}

inline Gdiplus::Color ToColor(COLORREF value, BYTE alpha = 255) {
  return Gdiplus::Color(alpha, GetRValue(value), GetGValue(value),
                        GetBValue(value));
}

inline void AddRoundRect(Gdiplus::GraphicsPath& path,
                         const Gdiplus::RectF& rect,
                         float radius) {
  const float r = (std::max)(0.0f, (std::min)(radius, (std::min)(
                                                     rect.Width, rect.Height) /
                                                     2.0f));
  if (r <= 0.0f) {
    path.AddRectangle(rect);
    return;
  }
  const float d = r * 2.0f;
  path.AddArc(rect.X, rect.Y, d, d, 180.0f, 90.0f);
  path.AddArc(rect.X + rect.Width - d, rect.Y, d, d, 270.0f, 90.0f);
  path.AddArc(rect.X + rect.Width - d, rect.Y + rect.Height - d, d, d, 0.0f,
              90.0f);
  path.AddArc(rect.X, rect.Y + rect.Height - d, d, d, 90.0f, 90.0f);
  path.CloseFigure();
}

inline void FillRoundRect(Gdiplus::Graphics& graphics,
                          const RECT& rect,
                          float radius,
                          COLORREF color,
                          BYTE alpha = 255) {
  if (rect.right <= rect.left || rect.bottom <= rect.top)
    return;
  Gdiplus::GraphicsPath path;
  AddRoundRect(path,
               Gdiplus::RectF(static_cast<Gdiplus::REAL>(rect.left),
                              static_cast<Gdiplus::REAL>(rect.top),
                              static_cast<Gdiplus::REAL>(rect.right - rect.left),
                              static_cast<Gdiplus::REAL>(rect.bottom - rect.top)),
               radius);
  Gdiplus::SolidBrush brush(ToColor(color, alpha));
  graphics.FillPath(&brush, &path);
}

// Paints `draw` into a top-down 32bpp premultiplied DIB and pushes it to a
// layered window with per-pixel alpha.  The caller owns the window size.
inline bool PushLayered(HWND hwnd,
                        const std::function<void(Gdiplus::Graphics&, int, int)>&
                            draw) {
  if (!hwnd || !draw)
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
      Gdiplus::Bitmap bitmap(width, height, width * 4,
                             PixelFormat32bppPARGB,
                             static_cast<BYTE*>(bits));
      Gdiplus::Graphics graphics(&bitmap);
      draw(graphics, width, height);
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

inline RECT WorkAreaForRect(const RECT& rect) {
  RECT work = {0, 0, GetSystemMetrics(SM_CXSCREEN),
               GetSystemMetrics(SM_CYSCREEN)};
  HMONITOR monitor = MonitorFromRect(&rect, MONITOR_DEFAULTTONEAREST);
  MONITORINFO info = {sizeof(info)};
  if (monitor && GetMonitorInfoW(monitor, &info))
    work = info.rcWork;
  return work;
}

inline int ClampInt(int value, int low, int high) {
  if (high < low)
    high = low;
  if (value < low)
    return low;
  if (value > high)
    return high;
  return value;
}

// Contiguous-range helper: true when the two screen rectangles share at least
// one pixel.  Used to keep clicks on the anchor button from counting as
// "outside" clicks.
inline bool RectsIntersect(const RECT& a, const RECT& b) {
  return a.left < b.right && b.left < a.right && a.top < b.bottom &&
         b.top < a.bottom;
}

}  // namespace bamboo_popup
}  // namespace weasel
