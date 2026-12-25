#pragma once

#include <windows.h>

#include <functional>
#include <string>
#include <vector>

#include "ScreenshotCapture.h"

namespace bamboo {

// --- toolbar layout (pure geometry, shared with the isolated self-test) ----
struct ScreenshotToolbar {
  ScreenshotBox bar;
  ScreenshotBox copy_button;
  ScreenshotBox save_button;
  ScreenshotBox cancel_button;
  ScreenshotBox size_label;
  bool above = false;
};

enum class ScreenshotHover { None, Copy, Save, Cancel };

// Lays out the floating [复制][保存][取消] bar for a selection.  Coordinates are
// desktop (virtual-screen) pixels; `area_*` is the virtual screen.  The bar
// sits below the selection, or above it when there is no room below.
ScreenshotToolbar LayoutScreenshotToolbar(const ScreenshotBox& selection,
                                          int area_left, int area_top,
                                          int area_width, int area_height,
                                          int dpi);
ScreenshotHover HitTestScreenshotToolbar(const ScreenshotToolbar& toolbar, int x,
                                         int y);

enum class ScreenshotOutcomeKind { None, Copy, Save, Cancel };

struct ScreenshotOutcome {
  ScreenshotOutcomeKind kind = ScreenshotOutcomeKind::None;
  bool ok = false;
  std::wstring message;
};

// Full-screen selection overlay, owned by the WeaselServer UI thread.
//
//   - Start() grabs the whole virtual screen with GDI BitBlt while the status
//     bar / notice are hidden, then shows a topmost layered window with the
//     frozen shot, a dim mask, a rubber-band selection, eight resize handles,
//     a drag-to-move selection body and a floating action bar.
//   - Keys: Enter = default action (screenshot.ini default_action), C copy,
//     S save, arrows nudge by 1 px (Shift = 10 px), Ctrl+A select all, Esc
//     cancel.  Right click clears the selection, or cancels without one.
//   - Completion crops the frozen desktop pixels (never a screen re-capture),
//     encodes PNG, then copies (PNG + CF_DIB) and/or saves to the configured
//     folder, hides itself and calls the finished callback.
class ScreenshotOverlay {
 public:
  explicit ScreenshotOverlay(HWND owner);
  ~ScreenshotOverlay();

  bool Create();
  void Destroy();
  HWND GetHwnd() const { return m_hwnd; }
  bool IsVisible() const { return m_visible; }

  bool Start(std::wstring* out_error);
  // Runs the before-capture hook now, waits delay_ms on the message loop, then
  // takes the shot (so a just-hidden status bar / notice can disappear first).
  bool StartAfter(int delay_ms, std::wstring* out_error);
  void Cancel();

  void SetOnFinished(std::function<void(const ScreenshotOutcome&)> callback) {
    m_on_finished = std::move(callback);
  }
  // Invoked right before the desktop is grabbed (the owner hides the status
  // bar and any notice here so neither ends up in the screenshot).
  void SetBeforeCapture(std::function<void()> callback) {
    m_before_capture = std::move(callback);
  }

  // Drives the same crop/encode/copy/save completion path with an explicit
  // box; used by /screenshot-selftest so no real pointer input is needed.
  ScreenshotOutcome CompleteForTest(const ScreenshotBox& box,
                                    ScreenshotOutcomeKind kind);

 private:
  static LRESULT CALLBACK WindowProc(HWND hwnd, UINT message, WPARAM wparam,
                                     LPARAM lparam);
  LRESULT HandleMessage(UINT message, WPARAM wparam, LPARAM lparam);
  void OnMouseMove(int x, int y);
  void OnLeftDown(int x, int y);
  void OnLeftUp(int x, int y);
  void OnRightDown(int x, int y);
  void OnKeyDown(UINT vk);
  void Render();
  void Hide();
  ScreenshotOutcome Complete(ScreenshotOutcomeKind kind);
  void Finish(const ScreenshotOutcome& outcome);
  void UpdateToolbar();
  void UpdateCursor();
  int HitTestHandles(int x, int y) const;
  void Nudge(int dx, int dy);
  void SelectAll();
  bool InToolbar(int x, int y) const;

  HWND m_owner = nullptr;
  HWND m_hwnd = nullptr;
  HWND m_tooltip_owner = nullptr;
  bool m_visible = false;
  bool m_start_pending = false;

  int m_x = 0;
  int m_y = 0;
  int m_w = 0;
  int m_h = 0;
  int m_dpi = 96;

  std::vector<unsigned char> m_desktop;  // bright frozen desktop (BGRA)
  std::vector<unsigned char> m_dim;      // dimmed copy for everything outside
  std::vector<unsigned char> m_buffer;   // layered-window frame (premultiplied)
  HDC m_dib_dc = nullptr;
  HBITMAP m_dib = nullptr;
  HGDIOBJ m_old_dib = nullptr;
  unsigned char* m_dib_bits = nullptr;

  bool m_has_box = false;
  ScreenshotBox m_box;
  bool m_selecting = false;  // mouse-drag creating a fresh box
  int m_drag_mode = 0;       // 0 none, 1 select, 2 move, 3 resize
  int m_drag_handle = -1;
  POINT m_drag_origin = {0, 0};
  ScreenshotBox m_drag_start_box;
  POINT m_cursor = {-1, -1};
  bool m_cursor_inside = false;

  ScreenshotToolbar m_toolbar;
  int m_hover_button = 0;  // 0 none, 1 copy, 2 save, 3 cancel
  int m_pressed_button = 0;

  ScreenshotSettings m_settings;
  std::function<void(const ScreenshotOutcome&)> m_on_finished;
  std::function<void()> m_before_capture;
};

// Grabs the whole virtual screen as opaque top-down 32bpp BGRA pixels.
bool CaptureVirtualScreen(std::vector<unsigned char>* pixels, int* out_x,
                          int* out_y, int* out_width, int* out_height,
                          std::wstring* out_error);

// /screenshot-selftest: runs the isolated capture/config/geometry/PNG/clipboard
// checks and writes a PASS/FAIL log to `log_path` (empty -> env
// BAMBOOIME_SCREENSHOT_SELFTEST_LOG).  Returns true when every check passed.
bool RunScreenshotSelfTest(const std::wstring& log_path);

// /screenshot-selftest and /screenshot-snapshot <png>; returns -1 when the
// command line is not a screenshot command.
int RunBambooScreenshotCommand(const wchar_t* command);

}  // namespace bamboo
