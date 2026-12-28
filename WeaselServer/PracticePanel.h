#pragma once

#include <BambooPractice.h>
#include <windows.h>

#include <string>
#include <vector>

#include "SymbolTheme.h"

namespace Gdiplus {
class Graphics;
}

namespace weasel {

class UI;

// BambooIME n51: 独立「打字练习」浮动面板。
//
// 与剪贴板 / 手写板同族：无边框、置顶、不抢焦点（WS_EX_NOACTIVATE），
// 但默认出现在光标所在屏幕工作区的中部，可由标题栏拖动并记住位置。
// 只有面板可见、练习开启且有题库时才会把 RimeWithWeasel 送来的
// 字母 / Backspace / 空格 / Enter 按下事件吃掉；隐藏即暂停，不吞键。
class PracticePanel {
 public:
  explicit PracticePanel(UI& ui);
  ~PracticePanel();

  BOOL Create(HWND owner, const std::wstring& install_dir = L"");
  void Destroy();
  HWND GetHwnd() const { return m_hwnd; }
  bool IsVisible() const;

  // 三角菜单入口：隐藏时显示并开始练习（若 enabled=0 会写回 enabled=1），
  // 已显示时等同于隐藏（暂停）。
  void ShowAt();
  // 关闭按钮 / 切到其它面板：只隐藏并暂停，不改 enabled。
  void Hide();
  // 「退出」按钮语义：隐藏并把 enabled 写回 0（Android PracticeGate.EXIT）。
  void ExitPractice();

  static int RunSelfTest(const std::wstring& install_dir);
  static int RunSnapshot(const std::wstring& directory,
                         const std::wstring& install_dir);

 private:
  enum Hot {
    kHotNone = 0,
    kHotClose,
    kHotMode,
    kHotHint,
    kHotNext,
    kHotOrder,
    kHotExit,
  };

  static const UINT kWindowClassMessage;
  static constexpr UINT_PTR kTimerPoll = 1;
  static constexpr UINT kPollMs = 200;
  static constexpr UINT_PTR kTimerAutoNext = 2;

  static LRESULT CALLBACK WindowProc(HWND hwnd,
                                     UINT message,
                                     WPARAM wparam,
                                     LPARAM lparam);
  LRESULT HandleMessage(UINT message, WPARAM wparam, LPARAM lparam);
  void Paint();
  void Draw(Gdiplus::Graphics& g, int width, int height);
  void DrawError(Gdiplus::Graphics& g, int width, int height);
  bool Playable() const;
  bool SyncTheme();
  void UpdateLayout();
  void ResizeWindow(bool recenter);
  void EnsureMouseLeaveTracking();
  void UpdateGate();
  Hot HitTest(POINT client) const;
  void ActivateHot(Hot hot);
  void Click(Hot hot);
  void ToggleMode();
  void ToggleHint();
  void ToggleOrder();
  void NextQuestion();
  void CancelAutoNext();
  void ScheduleAutoNext();
  bool PracticeKey(wchar_t letter, int special);
  static bool KeySink(wchar_t letter, int special);

  // 配置 / 题库。
  bool LoadCatalog();
  bool BuildSession();
  void AdoptPrefs(const bamboo::practice::PracticePrefs& prefs, bool reload_all);
  void PollConfig();
  void SavePrefs();
  bool FileStamp(std::wstring* stamp) const;
  // 拖动与位置记忆。
  void SavePosition();
  RECT ClampRectToWorkArea(RECT rect, const RECT& work) const;
  std::wstring PositionFilePath() const;
  bool LoadSavedPosition(POINT* out) const;

  UI& m_ui;
  HWND m_hwnd = nullptr;
  HWND m_owner = nullptr;
  std::wstring m_install_dir;
  std::wstring m_data_dir;   // <install>\bamboo\practice
  std::wstring m_data_root;  // BambooDataRoot()（可被自检覆盖）

  UINT m_dpi = 96;
  float m_scale = 1.0f;
  int m_width = 0;
  int m_height = 0;
  SymbolTheme m_theme;
  unsigned long long m_theme_signature = 0;

  // 题库与配置。
  bamboo::practice::PracticePrefs m_prefs;
  bamboo::practice::PracticeCatalog m_catalog;
  bool m_catalog_loaded = false;
  bamboo::practice::PracticeSession m_session;
  std::wstring m_session_scheme;
  std::wstring m_session_aux;
  std::wstring m_data_error;
  bool m_enabled = false;
  bool m_visible = false;
  std::wstring m_config_stamp;
  bool m_has_config_stamp = false;

  // 命中区域（物理像素）。
  RECT m_header = {0, 0, 0, 0};
  RECT m_close = {0, 0, 0, 0};
  RECT m_hanzi = {0, 0, 0, 0};
  RECT m_pinyin = {0, 0, 0, 0};
  RECT m_box[2] = {{0, 0, 0, 0}, {0, 0, 0, 0}};
  RECT m_chip = {0, 0, 0, 0};
  RECT m_rank = {0, 0, 0, 0};
  RECT m_hint = {0, 0, 0, 0};
  RECT m_hint_btn = {0, 0, 0, 0};
  RECT m_next_btn = {0, 0, 0, 0};
  RECT m_order_btn = {0, 0, 0, 0};
  RECT m_exit_btn = {0, 0, 0, 0};

  Hot m_hover = kHotNone;
  Hot m_pressed = kHotNone;
  bool m_tracking_mouse = false;

  // 拖动状态：WM_CAPTURECHANGED 与 ReleaseCapture 重入必须分清。
  bool m_dragging = false;
  bool m_drag_moved = false;
  POINT m_drag_cursor_start = {0, 0};
  RECT m_drag_window_start = {0, 0, 0, 0};

  POINT m_last_position = {0, 0};
  bool m_has_position = false;

  static PracticePanel* s_instance;
};

// WeaselServer 命令行入口：/practice-selftest、/practice-snapshot <dir>。
// 返回 -1 表示不是本模块的命令。
int RunBambooPracticePanelCommand(const wchar_t* command);

}  // namespace weasel
