#pragma once

#include <WeaselUI.h>
#include <windows.h>

#include "HandwritingEngine.h"
#include "SymbolTheme.h"

#include <functional>
#include <string>
#include <vector>

namespace Gdiplus {
class Graphics;
}

namespace weasel {

using ::bamboo::HandwritingCandidate;
using ::bamboo::HandwritingEngine;
using ::bamboo::HandwritingPoint;
using ::bamboo::HandwritingPrefs;
using ::bamboo::HandwritingStroke;
using ::bamboo::LoadHandwritingPrefs;

// BambooIME n16t: mouse handwriting board opened from the status bar's
// triangle menu.  The window is layered, topmost and never activated.  Canvas
// strokes arrive as ordinary window messages while the board holds mouse
// capture (SetCapture), so dragging works without stealing focus from the
// text field.  The low-level mouse hook only watches for outside clicks that
// dismiss the board; it must never consume mouse moves (doing so freezes the
// coordinates Windows reports and makes the cursor stall).
class HandwritingPanel {
 public:
  explicit HandwritingPanel(UI& ui);
  ~HandwritingPanel();

  // `install_dir` contains ochwpro.onnx, char_index.json, hanzi_pinyin.tsv and
  // onnxruntime.dll.  An empty path uses the directory containing the server.
  BOOL Create(HWND owner, const std::wstring& install_dir = L"");
  void Destroy();
  HWND GetHwnd() const { return m_hwnd; }
  bool IsVisible() const;
  bool EngineReady() const;
  const std::wstring& EngineError() const { return m_engine_error; }
  const std::wstring& InstallDir() const { return m_install_dir; }

  void ShowAt(const RECT& anchor_screen_rect);
  void Hide();
  // Worker-thread safe: asks the window's own thread to hide the board.
  void RequestDismiss();

  // Test seams: an empty injector restores the real SendInput implementation.
  void SetInjector(std::function<bool(const std::wstring&)> injector) {
    m_injector = std::move(injector);
  }
  // Text is only injected into the foreground window that owned the text
  // caret when the board opened / when a new writing session started.  An
  // empty probe restores the real foreground + focus validation; the probe
  // and setter let the self-test simulate focus changes without a desktop.
  void SetTargetProbe(std::function<bool(HWND)> probe) {
    m_target_probe = std::move(probe);
  }
  HWND CommitTarget() const { return m_commit_target; }
  void SetCommitTargetForTest(HWND target) { m_commit_target = target; }
  bool CommitCandidate(size_t index);
  void ClearBoard();
  bool RunRecognitionNow();

  const HandwritingPrefs& Preferences() const { return m_prefs; }
  const std::vector<HandwritingCandidate>& Candidates() const {
    return m_candidates;
  }
  const std::vector<HandwritingStroke>& Strokes() const { return m_strokes; }
  bool IsDrawing() const { return m_drawing; }
  bool IsRecognizing() const { return m_recognizing; }
  const std::wstring& Status() const { return m_status; }
  int CandidateRows() const { return m_candidate_rows; }
  RECT CandidateClientRect(size_t index) const;
  RECT CanvasClientRect() const { return m_canvas_rect; }

  static int RunSelfTest(const std::wstring& install_dir = L"");
  // Renders PNG previews (ready / ink / empty model error) without needing a
  // visible desktop; mainly used by package verification.
  static int RunSnapshot(const std::wstring& directory,
                         const std::wstring& install_dir = L"");

 private:
  static const UINT WM_HANDWRITING_DISMISS = WM_APP + 0x560;
  static const UINT WM_HANDWRITING_ESCAPE = WM_APP + 0x561;
  static const UINT_PTR kRecognitionTimer = 1;
  static const UINT_PTR kThemeTimer = 2;
  static const UINT kThemePollMs = 200;

  static LRESULT CALLBACK WindowProc(HWND hwnd,
                                     UINT message,
                                     WPARAM wparam,
                                     LPARAM lparam);
  LRESULT HandleMessage(UINT message, WPARAM wparam, LPARAM lparam);
  void Draw(Gdiplus::Graphics& graphics, int width, int height);
  bool Paint();
  bool SyncTheme();
  void ReloadPreferences();
  void PositionWindow();
  void UpdateLayout();
  void DrawCanvas(Gdiplus::Graphics& graphics);
  void DrawCandidates(Gdiplus::Graphics& graphics);
  void DrawHeader(Gdiplus::Graphics& graphics);
  void DrawFooter(Gdiplus::Graphics& graphics);
  void DrawButton(Gdiplus::Graphics& graphics, const RECT& rect,
                  const wchar_t* label, bool hover, bool pressed,
                  bool enabled);
  POINT CandidateTextCenter(size_t index) const;
  int CandidateAt(POINT client) const;
  bool InCanvas(POINT client) const;
  void EnsureMouseLeaveTracking();
  void UpdateHover(POINT client);
  void ClearRecognition();
  void OnPointerDown(POINT client);
  void OnPointerMove(POINT client);
  void OnPointerUp(POINT client);
  void OnThemeTick();
  void ApplyThemeAndLayout();
  bool CommitTargetValid() const;

  void InstallHooks();
  void RemoveHooks();
  static LRESULT CALLBACK KeyHookProc(int code, WPARAM wparam, LPARAM lparam);

  UI& m_ui;
  HandwritingEngine m_engine;
  std::wstring m_install_dir;
  std::wstring m_engine_error;
  HWND m_hwnd = nullptr;
  RECT m_anchor = {0, 0, 0, 0};
  UINT m_dpi = 96;
  float m_scale = 1.0f;
  int m_width = 0;
  int m_height = 0;

  HandwritingPrefs m_prefs;
  SymbolTheme m_theme;
  unsigned long long m_theme_signature = 0;
  RECT m_header_rect = {0, 0, 0, 0};
  RECT m_title_rect = {0, 0, 0, 0};
  RECT m_clear_rect = {0, 0, 0, 0};
  RECT m_close_rect = {0, 0, 0, 0};
  RECT m_canvas_rect = {0, 0, 0, 0};
  RECT m_candidates_rect = {0, 0, 0, 0};
  RECT m_footer_rect = {0, 0, 0, 0};
  int m_candidate_cols = 4;
  int m_candidate_rows = 0;
  int m_candidate_gap = 8;
  int m_candidate_cell_height = 56;

  std::vector<HandwritingStroke> m_strokes;
  HandwritingStroke m_active_stroke;
  std::vector<HandwritingCandidate> m_candidates;
  std::wstring m_status;
  bool m_drawing = false;
  bool m_recognizing = false;
  bool m_has_ink = false;

  int m_hover_candidate = -1;
  int m_pressed_candidate = -1;
  bool m_hover_clear = false;
  bool m_pressed_clear = false;
  bool m_hover_close = false;
  bool m_pressed_close = false;
  bool m_tracking_mouse = false;

  std::function<bool(const std::wstring&)> m_injector;
  HWND m_commit_target = nullptr;
  std::function<bool(HWND)> m_target_probe;
  static HandwritingPanel* s_hook_owner;
  static HHOOK s_key_hook;
};

// Command-line entry points handled before the single-instance path:
//   /handwriting-selftest       layout, mouse stroke, recognition, injection,
//                               theme and model-error checks
//   /handwriting-snapshot <dir> render PNG previews without showing a window
// Returns -1 when `command` is none of these.
int RunBambooHandwritingCommand(const wchar_t* command);

}  // namespace weasel
