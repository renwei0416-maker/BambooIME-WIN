#pragma once

#include <WeaselUI.h>
#include <windows.h>

#include <functional>
#include <string>
#include <vector>

namespace Gdiplus {
class Graphics;
}

namespace weasel {

// The little popup menu opened by the status-bar triangle button.  Items are
// registered by id with their own action, so later tools (a clipboard panel,
// a screenshot entry, ...) only add one more item here instead of touching the
// painting or hit-testing code.
//
// The menu is a layered, never-activated topmost window: opening it must not
// take focus away from the edit field (the input status bar would hide).  It
// dismisses on Escape, on a click outside itself (and outside the anchor
// button), or when the caller hides it explicitly.
class TriangleMenu {
 public:
  // Vector icons painted before each label.  None still receives a neutral
  // bullet so custom registrations never produce a bare text-only row.
  enum class MenuIcon {
    None,
    Symbols,
    Handwriting,
    Clipboard,
    Screenshot,
    Glossary,
    Wenquxing,
    Phrase,
    Practice,
  };

  struct Item {
    Item() : enabled(true), icon(MenuIcon::None) {}
    std::wstring id;
    std::wstring label;
    std::function<void()> invoke;
    bool enabled;
    MenuIcon icon;
  };

  explicit TriangleMenu(UI& ui);
  ~TriangleMenu();

  BOOL Create(HWND owner);
  void Destroy();
  HWND GetHwnd() const { return m_hwnd; }

  bool IsVisible() const;
  // Worker-thread safe: asks the window's own thread to hide the menu.
  void RequestDismiss();

  void RegisterItem(Item item);
  void UnregisterItem(const std::wstring& id);
  void SetItemLabel(const std::wstring& id, const std::wstring& label);
  size_t ItemCount() const { return m_items.size(); }
  // Invokes the item named `id` (also used by the self-test).  Returns false
  // when the item does not exist or is disabled.
  bool InvokeItem(const std::wstring& id);
  // Ids in registration order.
  std::vector<std::wstring> ItemIds() const;

  // Shows the menu right above `anchor_screen_rect` (the triangle button),
  // clamped to the work area of the monitor the anchor is on.
  void ShowAt(const RECT& anchor_screen_rect);
  void Hide();

  static int RunSelfTest();

 private:
  static const UINT WM_TRIANGLE_DISMISS = WM_APP + 0x53D;
  static const UINT WM_TRIANGLE_REFRESH = WM_APP + 0x53E;
  static const UINT_PTR kThemeTimer = 1;
  static const UINT kThemePollMs = 200;

  static LRESULT CALLBACK WindowProc(HWND hwnd,
                                     UINT message,
                                     WPARAM wparam,
                                     LPARAM lparam);
  LRESULT HandleMessage(UINT message, WPARAM wparam, LPARAM lparam);
  void Draw(Gdiplus::Graphics& graphics, int width, int height);
  bool Paint();
  // Re-resolves the colour mode and palette signature; true when either
  // changed since the previous call.
  bool SyncTheme();
  void UpdateLayout();
  int ItemAt(POINT client_point) const;
  void InstallHooks();
  void RemoveHooks();
  static LRESULT CALLBACK MouseHookProc(int code, WPARAM wparam, LPARAM lparam);
  static LRESULT CALLBACK KeyHookProc(int code, WPARAM wparam, LPARAM lparam);

  UI& m_ui;
  HWND m_hwnd = nullptr;
  std::vector<Item> m_items;
  RECT m_anchor = {0, 0, 0, 0};
  UINT m_dpi = 96;
  float m_scale = 1.0f;
  int m_width = 0;
  int m_height = 0;
  int m_hover = -1;
  int m_pressed = -1;
  bool m_tracking_mouse = false;
  // Last colour mode and palette signature observed by the theme poll timer.
  bool m_follow_theme = false;
  unsigned long long m_theme_signature = 0;

  static TriangleMenu* s_hook_owner;
  static HHOOK s_mouse_hook;
  static HHOOK s_key_hook;
};

}  // namespace weasel
