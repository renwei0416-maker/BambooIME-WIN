#pragma once

#include <WeaselUI.h>
#include <windows.h>

#include "ClipboardStore.h"
#include "SymbolTheme.h"

#include <functional>
#include <string>
#include <unordered_map>
#include <vector>

namespace Gdiplus {
class Graphics;
}

namespace weasel {

using ::bamboo::ClipboardEntry;
using ::bamboo::ClipboardKind;
using ::bamboo::ClipboardPrefs;
using ::bamboo::ClipboardStore;

// BambooIME n18: clipboard history popup opened from the status bar triangle
// menu.  Like the handwriting board the window is layered, topmost and never
// activated, so the text field that was focused when it opened keeps the
// caret.  The panel listens for WM_CLIPBOARDUPDATE (registered in Create) and
// stores every captured text or bitmap into the active profile directory.
class ClipboardPanel {
 public:
  explicit ClipboardPanel(UI& ui);
  ~ClipboardPanel();

  BOOL Create(HWND owner);
  void Destroy();
  HWND GetHwnd() const { return m_hwnd; }
  bool IsVisible() const;
  void ShowAt(const RECT& anchor_screen_rect);
  void Hide();
  // Worker-thread safe: asks the window's own thread to hide the panel.
  void RequestDismiss();

  // Test seams: empty callbacks restore the real clipboard + SendInput path.
  void SetInjector(std::function<bool(const std::wstring&)> injector) {
    m_injector = std::move(injector);
  }
  void SetImagePasteSeam(std::function<bool(const std::wstring&)> seam) {
    m_image_paste = std::move(seam);
  }
  void SetTargetProbe(std::function<bool(HWND)> probe) {
    m_target_probe = std::move(probe);
  }
  HWND CommitTarget() const { return m_commit_target; }
  void SetCommitTargetForTest(HWND target) { m_commit_target = target; }
  // BambooIME n20 seams: deterministic foreground source for the focus
  // switching tests, thumbnail cache probe and the CF_HDROP file intake path.
  void SetForegroundProviderForTest(std::function<HWND()> provider) {
    m_foreground = std::move(provider);
  }
  bool ThumbnailForTest(const std::wstring& file, int* width, int* height);
  int IngestImageFilesForTest(const std::vector<std::wstring>& paths);

  // Capture entry points.  OnClipboardUpdate reads the real Win32 clipboard;
  // IngestText / IngestImage are the seams used by the self-test.
  void OnClipboardUpdate();
  bool IngestText(const std::wstring& text);
  bool IngestImage(const std::wstring& image_file);

  // State accessors (also used by the self-test).
  const ClipboardPrefs& Preferences() const { return m_prefs; }
  const ClipboardStore& Store() const { return m_store; }
  const std::wstring& Status() const { return m_status; }
  int Filter() const { return m_filter; }
  const std::wstring& Query() const { return m_query; }
  bool Searching() const { return m_searching; }
  bool SearchHostActive() const { return m_search_host != nullptr; }
  bool MultiSelect() const { return m_multi_mode; }
  int ScrollOffset() const { return m_scroll_offset; }
  int VisibleRowCount() const { return static_cast<int>(m_row_rects.size()); }
  int FilteredCount() const { return static_cast<int>(m_visible_ids.size()); }
  int SelectedCount() const { return static_cast<int>(m_selected.size()); }
  bool IsSelected(unsigned int id) const;
  std::vector<unsigned int> RowEntryIds() const;
  unsigned int RowEntryId(int row) const;
  std::wstring RowPreview(int row) const;
  RECT RowClientRect(int row) const;
  RECT StarClientRect(int row) const;
  RECT DeleteClientRect(int row) const;
  RECT FilterClientRect(int index) const;
  RECT SearchClientRect() const { return m_search_rect; }
  RECT CloseClientRect() const { return m_close_rect; }
  RECT ClearClientRect() const { return m_clear_rect; }
  RECT UndoClientRect() const { return m_undo_rect; }
  RECT MultiClientRect() const { return m_multi_rect; }

  // Direct manipulation shared by mouse / keyboard handling and the tests.
  void SetFilter(int filter);
  void SetQuery(const std::wstring& query);
  void SetSearching(bool searching);
  void AppendSearchChar(wchar_t ch);
  void BackspaceSearch();
  bool ToggleFavorite(unsigned int id);
  bool DeleteEntry(unsigned int id);
  bool ActivateEntry(unsigned int id);
  bool UndoLast();
  bool ClearAll();
  void ToggleMultiSelect();
  bool ToggleSelected(unsigned int id);
  bool DeleteSelected();
  void ScrollRows(int delta);
  void ReloadPreferences();
  const std::wstring& HistoryPath() const { return m_history_path; }
  const std::wstring& ImageDir() const { return m_image_dir; }

  static int RunSelfTest();
  // Renders PNG previews (empty / list / search / select / light) without
  // showing the window.
  static int RunSnapshot(const std::wstring& directory);

 private:
  enum class Hit {
    None = 0,
    Close,
    Clear,
    Undo,
    Multi,
    Search,
    Filter,
    RowBody,
    RowStar,
    RowDelete,
  };
  struct Target {
    Hit kind = Hit::None;
    int index = -1;
    bool operator==(const Target& other) const {
      return kind == other.kind && index == other.index;
    }
    bool operator!=(const Target& other) const { return !(*this == other); }
  };
  enum class KeyMsg {
    Char = 1,
    Backspace = 2,
    Commit = 3,
    ToggleSearch = 4,
    Paste = 5,
  };

  static const UINT WM_CLIPBOARD_DISMISS = WM_APP + 0x580;
  static const UINT WM_CLIPBOARD_KEY = WM_APP + 0x581;
  static const UINT WM_CLIPBOARD_FOREGROUND = WM_APP + 0x582;
  static const UINT_PTR kThemeTimer = 1;
  static const UINT kThemePollMs = 200;

  static LRESULT CALLBACK WindowProc(HWND hwnd,
                                     UINT message,
                                     WPARAM wparam,
                                     LPARAM lparam);
  LRESULT HandleMessage(UINT message, WPARAM wparam, LPARAM lparam);
  void Draw(Gdiplus::Graphics& graphics, int width, int height);
  bool Paint();
  bool SyncTheme();
  void PositionWindow();
  void UpdateLayout();
  void DrawHeader(Gdiplus::Graphics& graphics);
  void DrawFilters(Gdiplus::Graphics& graphics);
  void DrawRows(Gdiplus::Graphics& graphics);
  void DrawFooter(Gdiplus::Graphics& graphics);
  void DrawButton(Gdiplus::Graphics& graphics, const RECT& rect,
                  const wchar_t* label, bool hover, bool pressed,
                  bool enabled);
  void EnsureMouseLeaveTracking();
  void UpdateHover(POINT client);
  void OnThemeTick();
  void ApplyThemeAndLayout();
  Target HitTest(POINT client) const;
  bool CommitTargetValid();
  bool IsExternalForeground(HWND hwnd) const;
  void HandleForegroundEvent(HWND hwnd);
  static void CALLBACK ForegroundEventProc(HWINEVENTHOOK hook,
                                           DWORD event,
                                           HWND hwnd,
                                           LONG id_object,
                                           LONG id_child,
                                           DWORD event_thread,
                                           DWORD event_time);
  void RefreshView(bool reset_scroll);
  void SaveHistory();
  void SetStatus(const std::wstring& text);
  void PruneOrphanImages();
  std::wstring ImagePath(const std::wstring& file) const;
  std::wstring NextImageFile(const wchar_t* extension);
  struct Thumbnail {
    HBITMAP bitmap = nullptr;
    int width = 0;
    int height = 0;
    bool tried = false;
  };
  struct ClipboardCapture {
    std::wstring text;
    HBITMAP bitmap = nullptr;
    std::vector<unsigned char> png_bytes;
    std::vector<std::wstring> files;
  };
  Thumbnail& EnsureThumbnail(const std::wstring& file);
  void ClearThumbnails();
  void IngestCapture(ClipboardCapture&& capture);
  int ProcessImageFiles(const std::vector<std::wstring>& paths);

  void InstallHooks();
  void RemoveHooks();
  static LRESULT CALLBACK KeyHookProc(int code, WPARAM wparam, LPARAM lparam);
  void RaiseSearchHost();
  bool BeginSearch();
  void EndSearchHost(bool restore_foreground);
  void OnSearchHostText(const std::wstring& text);
  void OnSearchHostEvent(UINT event);

  UI& m_ui;
  HWND m_hwnd = nullptr;
  HWND m_owner = nullptr;
  RECT m_anchor = {0, 0, 0, 0};
  UINT m_dpi = 96;
  float m_scale = 1.0f;
  int m_width = 0;
  int m_height = 0;

  ClipboardPrefs m_prefs;
  ClipboardStore m_store;
  std::wstring m_history_path;
  std::wstring m_image_dir;
  SymbolTheme m_theme;
  unsigned long long m_theme_signature = 0;
  int m_ignore_updates = 0;
  int m_image_counter = 0;

  RECT m_header_rect = {0, 0, 0, 0};
  RECT m_title_rect = {0, 0, 0, 0};
  RECT m_search_rect = {0, 0, 0, 0};
  RECT m_clear_rect = {0, 0, 0, 0};
  RECT m_close_rect = {0, 0, 0, 0};
  RECT m_filters_rect = {0, 0, 0, 0};
  RECT m_list_rect = {0, 0, 0, 0};
  RECT m_footer_rect = {0, 0, 0, 0};
  RECT m_undo_rect = {0, 0, 0, 0};
  RECT m_multi_rect = {0, 0, 0, 0};
  std::vector<RECT> m_filter_rects;

  int m_filter = 0;
  std::wstring m_query;
  bool m_searching = false;
  bool m_multi_mode = false;
  std::vector<unsigned int> m_selected;
  std::vector<unsigned int> m_visible_ids;
  std::vector<RECT> m_row_rects;
  int m_scroll_offset = 0;
  std::wstring m_status;

  Target m_hover;
  Target m_pressed;
  bool m_tracking_mouse = false;

  std::function<bool(const std::wstring&)> m_injector;
  std::function<bool(const std::wstring&)> m_image_paste;
  std::function<bool(HWND)> m_target_probe;
  std::function<HWND()> m_foreground;
  HWND m_commit_target = nullptr;
  HWND m_search_host = nullptr;
  HANDLE m_search_host_process = nullptr;
  DWORD m_search_host_pid = 0;
  std::unordered_map<std::wstring, Thumbnail> m_thumbnails;

  static ClipboardPanel* s_hook_owner;
  static HHOOK s_key_hook;
  static HWINEVENTHOOK s_foreground_hook;
};

// Command-line entry points handled before the single-instance path:
//   /clipboard-selftest         store, masking, paste, undo, persistence
//   /clipboard-snapshot <dir>   render PNG previews without showing a window
// Returns -1 when `command` is none of these.
int RunBambooClipboardCommand(const wchar_t* command);

}  // namespace weasel
