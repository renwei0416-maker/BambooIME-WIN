#pragma once

#include <WeaselUI.h>
#include <windows.h>

#include "SymbolUsage.h"

#include <functional>
#include <string>
#include <vector>

namespace Gdiplus {
class Graphics;
}

namespace weasel {

// The BambooIME "符号面板": a popup symbol picker modelled on the Android
// LyraIME SymbolPanelWindow.  Pages of symbol groups are shown as a scrollable
// grid under a horizontally scrollable tab strip; a tab with more than one
// group carries a small drop-down arrow that opens the group list; the
// "常用" page shows the most frequently used symbols and can be cleared by
// long-pressing its tab (right-click works too).
//
// Like the status bar and the triangle menu this is a layered, never-activated
// topmost window: clicking a symbol must not move focus away from the edit
// field.  Clicking a symbol injects it as Unicode text with SendInput and the
// panel stays open, so the same or a different symbol can be clicked again
// right away.
class SymbolPanel {
 public:
  explicit SymbolPanel(UI& ui);
  ~SymbolPanel();

  BOOL Create(HWND owner);
  void Destroy();
  HWND GetHwnd() const { return m_hwnd; }
  bool IsVisible() const;

  // Shows the panel above `anchor_screen_rect` (the status-bar triangle
  // button).  The initial page follows the input mode: Chinese → 中文,
  // English → 英文, exactly like Android's entryPageOf().
  void ShowAt(const RECT& anchor_screen_rect);
  void Hide();
  // Worker-thread safe: asks the window's own thread to hide the panel.
  void RequestDismiss();

  // Seam for tests: replaces SendInput with a recorder.  An empty function
  // restores the real Unicode injector.
  void SetInjector(std::function<bool(const std::wstring&)> injector) {
    m_injector = std::move(injector);
  }

  int PageCount() const;
  int CurrentPage() const { return m_page; }
  int CurrentGroup() const { return m_group; }
  int ScrollOffset() const { return m_scroll; }
  int MaxScroll() const { return m_max_scroll; }
  const std::vector<std::wstring>& DisplayedItems() const { return m_items; }
  const std::wstring& Toast() const { return m_toast; }
  bool GroupPopupOpen() const { return m_group_popup_open; }
  int GroupPopupPage() const { return m_popup_page; }
  bool ConfirmOpen() const { return m_confirm_open; }
  int TabScrollOffset() const { return m_tab_scroll_x; }
  int TabContentWidth() const { return m_tab_content_width; }

  void GotoPage(int page, int group = 0);
  bool SelectGroup(int index);
  bool OpenGroupPopup(int page);
  void CloseGroupPopup();
  void ScrollBy(int delta_pixels);
  // Commits the displayed item at `index` exactly like a click on its cell.
  // Returns true when the injector accepted the text.
  bool CommitItem(size_t index);
  bool OpenClearConfirm();
  void CancelClearConfirm();
  void ConfirmClearFavorites();

  static int RunSelfTest();
  static int RunInjectTest();
  // Renders PNG previews of the main panel states into `directory`.
  static int RunSnapshot(const std::wstring& directory);
  // Renders and shapes every emoji-page item against the active font source
  // (isolated BAMBOOIME_ROOT required) and writes pixel/shaping statistics.
  static int RunEmojiTest(const std::wstring& directory);

 private:
  static const UINT WM_SYMBOL_DISMISS = WM_APP + 0x540;
  static const UINT WM_SYMBOL_ESCAPE = WM_APP + 0x541;
  static const UINT_PTR kToastTimer = 1;
  static const UINT_PTR kLongPressTimer = 2;
  static const UINT_PTR kThemeTimer = 3;
  static const UINT kLongPressMs = 600;
  static const UINT kThemePollMs = 200;

  struct TabLayout {
    int left = 0;   // content coordinates (relative to the tab strip's start)
    int right = 0;
    int label_left = 0;
    int label_right = 0;
    int arrow_left = 0;
    int arrow_right = 0;
    bool has_arrow = false;
    std::wstring text;
  };

  static LRESULT CALLBACK WindowProc(HWND hwnd,
                                     UINT message,
                                     WPARAM wparam,
                                     LPARAM lparam);
  LRESULT HandleMessage(UINT message, WPARAM wparam, LPARAM lparam);
  void Draw(Gdiplus::Graphics& graphics, int width, int height);
  void DrawGrid(Gdiplus::Graphics& graphics);
  void DrawExitButton(Gdiplus::Graphics& graphics);
  void DrawGroupPopup(Gdiplus::Graphics& graphics, int width, int height);
  void DrawConfirmDialog(Gdiplus::Graphics& graphics);
  void DrawToast(Gdiplus::Graphics& graphics);
  bool Paint();
  // Re-resolves the colour mode and palette signature; true when either
  // changed since the previous call.
  bool SyncTheme();

  void UpdateLayout();
  void RebuildTabs(bool center_selected);
  void EnsureSelectedTabVisible();
  void RebuildItems();
  void UpdateScrollRange();
  int Columns() const;
  int CellWidth() const;
  RECT TabClientRect(int index) const;
  RECT TabLabelClientRect(int index) const;
  RECT TabArrowClientRect(int index) const;
  int TabAt(POINT client) const;      // -1 none
  int ArrowAt(POINT client) const;    // -1 none
  int ItemAt(POINT client) const;
  int PopupItemAt(POINT client) const;
  void ComputePopupRect();
  void OpenClearConfirmInternal();
  void ComputeConfirmRects();
  void ShowToast(const std::wstring& text, UINT duration_ms = 1600);
  void ClearToast();
  void EnsureMouseLeaveTracking();
  void UpdateHover(POINT client);

  void InstallHooks();
  void RemoveHooks();
  static LRESULT CALLBACK KeyHookProc(int code, WPARAM wparam, LPARAM lparam);

  UI& m_ui;
  SymbolUsage m_usage;
  HWND m_hwnd = nullptr;
  RECT m_anchor = {0, 0, 0, 0};
  UINT m_dpi = 96;
  float m_scale = 1.0f;
  int m_width = 0;
  int m_height = 0;

  RECT m_tab_bar = {0, 0, 0, 0};
  RECT m_exit_rect = {0, 0, 0, 0};
  RECT m_grid_rect = {0, 0, 0, 0};
  int m_row_height = 46;
  int m_grid_columns = 6;
  std::vector<TabLayout> m_tabs;
  int m_tab_content_width = 0;
  int m_tab_strip_width = 0;
  int m_tab_scroll_x = 0;

  int m_page = 0;
  int m_group = 0;
  int m_scroll = 0;
  int m_max_scroll = 0;
  std::vector<std::wstring> m_items;

  // Hover / pressed state.  hover: -1 none, otherwise tab index.
  int m_hover_tab = -1;
  int m_hover_arrow = -1;
  int m_hover_item = -1;
  int m_pressed_item = -1;
  int m_pressed_tab = -1;
  int m_pressed_arrow = -1;
  bool m_hover_exit = false;
  bool m_pressed_exit = false;
  bool m_tracking_mouse = false;
  // Last colour mode and palette signature observed by the theme poll timer.
  bool m_follow_theme = false;
  unsigned long long m_theme_signature = 0;

  // Tab strip press / drag / long-press.
  bool m_tab_pointer_down = false;
  bool m_tab_dragging = false;
  bool m_tab_drag_moved = false;
  bool m_long_press_fired = false;
  POINT m_tab_drag_down = {0, 0};
  int m_tab_drag_origin = 0;

  // Group drop-down (an overlay inside the panel, like Android's ListView).
  bool m_group_popup_open = false;
  int m_popup_page = 0;
  int m_popup_scroll = 0;
  int m_popup_max_scroll = 0;
  int m_popup_item_height = 44;
  int m_popup_hover = -1;
  int m_popup_pressed = -1;
  RECT m_popup_rect = {0, 0, 0, 0};

  // "清空常用记录？" confirmation dialog (an overlay, no message box so focus
  // is never stolen from the edit field).
  bool m_confirm_open = false;
  RECT m_confirm_rect = {0, 0, 0, 0};
  RECT m_confirm_cancel = {0, 0, 0, 0};
  RECT m_confirm_clear = {0, 0, 0, 0};
  int m_confirm_hover = 0;   // 0 none, 1 cancel, 2 clear
  int m_confirm_pressed = 0;

  // In-panel toast (Android Toast replacement).
  std::wstring m_toast;
  ULONGLONG m_toast_until = 0;

  std::function<bool(const std::wstring&)> m_injector;

  static SymbolPanel* s_hook_owner;
  static HHOOK s_key_hook;
};

// Command-line entry points handled before the single-instance path:
//   /symbolpanel-selftest   registry / layout / click / clearing self-test
//   /symbolpanel-injecttest real SendInput Unicode delivery test
//   /symbolpanel-snapshot <dir>   render PNG previews without showing a window
//   /trianglemenu-selftest  triangle menu self-test
// Returns -1 when `command` is none of these.
int RunBambooSymbolCommand(const wchar_t* command);

}  // namespace weasel
