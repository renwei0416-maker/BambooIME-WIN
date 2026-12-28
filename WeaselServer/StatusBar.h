#pragma once

#include <WeaselUI.h>

#include <windows.h>
#include <gdiplus.h>
#include <atomic>
#include <functional>
#include <mutex>
#include <string>
#include <vector>

namespace weasel {

// Glyphs the status bar can paint.  Gear, Microphone and Triangle are built
// from primitives; the rest are outlines lifted from the Android build's
// bundled icon font (see StatusBarGlyphs.h) and filled as vectors, so they
// stay crisp at every DPI without an installed icon font.
enum class StatusBarIcon {
  None,
  Gear,
  Microphone,
  Triangle,
  Ideogram,      // 文 - Chinese input
  LatinLetters,  // ab - English input
  LetterA,       // A  - Caps Lock is on
  MoonHalf,      // half moon  - half-width
  MoonFull,      // full moon  - full-width
  PunctChinese,  // ring + comma   - Chinese punctuation
  PunctAscii,    // comma + dot    - English punctuation
};

// A small, register-driven input status bar in the spirit of the KawaiiBar
// used by the Android build: [中/英] [半/全] [标点] [⚙].  Buttons are ordinary
// entries in a registry, so features can add or remove their own buttons
// without touching the painting/layout code.
struct StatusBarButton {
  StatusBarButton()
      : icon(StatusBarIcon::None), width(34) {}

  std::wstring id;
  // Text label for the current status. Empty for icon-only buttons.
  std::function<std::wstring(const Status&)> label;
  // Highlighted/selected state.
  std::function<bool(const Status&)> active;
  // Optional; a missing predicate means always enabled.
  std::function<bool(const Status&)> enabled;
  // Optional; a missing predicate means always visible.
  std::function<bool(const Status&)> visible;
  std::function<void()> click;
  // Optional; picks the icon from the current status (中/英/A, 半/全, 。，/,.).
  // When set it overrides the fixed icon and the text label is not painted.
  std::function<StatusBarIcon(const Status&)> icon_for;
  StatusBarIcon icon;
  int width;  // logical pixels at 96 DPI
};

// Owned by WeaselServerApp.  RequestRefresh()/OnActivationChanged() may be
// called from the IPC worker thread; the window itself is created, painted and
// clicked on the server message thread.
class WeaselStatusBar {
 public:
  struct ButtonView {
    std::wstring id;
    std::wstring label;
    bool active = false;
    bool enabled = true;
    bool visible = true;
    StatusBarIcon icon = StatusBarIcon::None;
  };

  explicit WeaselStatusBar(UI& ui);
  ~WeaselStatusBar();

  BOOL Create(HWND owner);
  void Destroy();
  HWND GetHwnd() const { return m_hwnd.load(); }

  // Worker-thread safe: snapshot the current UI status and post a refresh.
  void RequestRefresh();
  // Worker-thread safe: show/hide according to input-focus activation.
  void OnActivationChanged(bool active);
  // n21: temporarily hide the bar while a screenshot is taken. Safe to call
  // from the server message thread; the refresh is applied synchronously so
  // the capture cannot pick up the bar.
  void SetCaptureSuppressed(bool suppressed);

  // Button registry. Register/unregister on the thread that owns the window.
  void RegisterButton(StatusBarButton button);
  void UnregisterButton(const std::wstring& id);
  size_t ButtonCount() const { return m_buttons.size(); }

  // Called on the UI thread from a button. Returns false when the button does
  // not exist or is currently hidden/disabled. Also used by the self-test.
  bool InvokeButton(const std::wstring& id);
  // Snapshot of the registry as rendered for the most recently applied status.
  std::vector<ButtonView> Buttons() const;
  // Screen-space rectangle of a currently visible slot (used to anchor popups
  // such as the triangle menu and the symbol panel).
  bool GetButtonScreenRect(const std::wstring& id, RECT& out) const;

  void SetOptionHandler(
      std::function<void(const std::string&, bool)> callback) {
    m_option_callback = std::move(callback);
  }
  void SetSettingsHandler(std::function<void()> callback) {
    m_settings_callback = std::move(callback);
  }
  void SetVoiceHandler(std::function<void()> callback) {
    m_voice_callback = std::move(callback);
  }
  void SetSymbolsHandler(std::function<void()> callback) {
    m_symbols_callback = std::move(callback);
  }

  // Command-line helpers (run before the single-instance/server path).
  //   /statusbar-demo     show a live preview with no Rime/TSF dependency
  //   /statusbar-selftest exercise registry/toggle logic without Rime
  static int RunStatusBarCommand(const wchar_t* command);

 private:
  static const UINT WM_STATUS_REFRESH = WM_APP + 0x53B;
  struct Snapshot {
    Snapshot() : valid(false) {}
    bool valid;
    Status status;
  };

  static LRESULT CALLBACK WindowProc(HWND hwnd,
                                     UINT message,
                                     WPARAM wparam,
                                     LPARAM lparam);
  LRESULT HandleMessage(UINT message, WPARAM wparam, LPARAM lparam);
  void ApplyRefresh();
  void Paint(HDC hdc);
  void Draw(Gdiplus::Graphics& graphics, int width, int height);
  bool UpdateLayered();
  void UpdateLayout();
  void ClampToVisibleWorkArea();
  void MoveWindowClamped(int x, int y);
  void SavePosition();
  bool LoadPosition(POINT& position) const;
  std::wstring PositionFilePath() const;
  int SlotAt(POINT client_point) const;
  int SlotForButton(size_t button_index) const;
  void EnsureMouseLeaveTracking();

  static void RegisterDefaults(WeaselStatusBar& bar);
  static int RunDemo();
  static int RunSelfTest();

  UI& m_ui;
  std::mutex m_state_mutex;
  Snapshot m_pending;
  bool m_pending_active = false;
  std::atomic<HWND> m_hwnd{nullptr};
  std::atomic<bool> m_capture_suppressed{false};

  std::vector<StatusBarButton> m_buttons;
  std::vector<RECT> m_slot_rects;
  std::vector<size_t> m_slot_buttons;
  Status m_last_status;
  bool m_last_active = false;
  bool m_last_valid = false;

  std::function<void(const std::string&, bool)> m_option_callback;
  std::function<void()> m_settings_callback;
  std::function<void()> m_voice_callback;
  std::function<void()> m_symbols_callback;

  UINT m_dpi = 96;
  float m_scale = 1.0f;
  int m_width = 0;
  int m_height = 0;

  int m_hover_button = -1;
  int m_pressed_button = -1;
  std::vector<std::wstring> m_hidden;
  // Master visibility switch from [statusbar] enabled=0.  Kept separate from
  // m_hidden so disabling the bar never discards the per-button choices.
  bool m_bar_enabled = true;
  bool m_caps_on = false;
  // Last colour mode and palette signature seen by the poll timer.  The
  // palette itself is resolved from m_ui.style() whenever the bar draws.
  bool m_follow_theme = false;
  unsigned long long m_theme_signature = 0;
  bool m_dragging = false;
  bool m_tracking_mouse = false;
  POINT m_drag_down = {0, 0};
  POINT m_drag_origin = {0, 0};
};

}  // namespace weasel
