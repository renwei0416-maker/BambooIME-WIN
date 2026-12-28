#include <WeaselUI.h>
#include <BambooExtConfig.h>
#include <BambooGlossary.h>
#include <BambooWenquxing.h>

#include "Layout.h"
#include "d2d.h"
#include <WeaselUtility.h>
#include <vector>

namespace weasel {

class WeaselPanel {
 public:
  WeaselPanel(UI& ui);
  ~WeaselPanel() {
    ReleaseAllResources();
    if (!m_current_zhung_icon.empty())
      DestroyIcon(m_iconEnabled);
    if (!m_current_ascii_icon.empty())
      DestroyIcon(m_iconAlpha);
    if (!m_current_half_icon.empty())
      DestroyIcon(m_iconHalf);
    if (!m_current_full_icon.empty())
      DestroyIcon(m_iconFull);
  }
  void MoveTo(RECT rc);
  void Refresh();
  void RepositionPreview();

  BOOL IsWindow() const;
  void ShowWindow(int nCmdShow);
  void DestroyWindow();
  // release all resources associated with this panel (window + shared devices)
  void ReleaseAllResources();
  BOOL Create(HWND parent, bool preview_mode = false);
  void SetPreviewMode(bool enabled) { m_preview_mode = enabled; }
  bool GetIsReposition() { return m_istorepos; }
  bool RenderToPixels(std::vector<uint8_t>& pixels, int& width, int& height);
  // n42 文曲星「，」「。」键：',','.' 由 TSF 判断是否接管（返回 true=已消费）。
  bool HandleWenquxingPunctuation(wchar_t ch);

  static const int AUTOREV_TIMER = 20241209;
  static const int AUTOHIDE_TIMER = 20241107;

  HWND hwnd() const;

 private:
  void RedrawWindow() { InvalidateRect(m_hWnd, nullptr, true); }
  void _CreateLayout();
  bool _DrawPreedit(const Text& text, bool isPreedit);
  bool _DrawCandidates();
  bool _ResizeWindow();
  void _Reposition(bool adj = false);
  void _TextOut(CRect& rc,
                const wstring& text,
                size_t cch,
                uint32_t color,
                ComPtr<IDWriteTextFormat1>& pTextFormat);
  void _HighlightRect(const RECT& rect,
                      float radius,
                      uint32_t border,
                      uint32_t back_color,
                      uint32_t shadow_color,
                      uint32_t border_color,
                      const IsToRoundStruct& roundInfo);
  CRect _GetInflatedCandRect(int i);
  void _CaptureRect(CRect& rect);
  void _UpdateHideCandidates();
  // 外语学习区：绘制在候选窗内部的下方，不创建独立窗口。
  void _PrepareGlossary();
  void _DrawGlossary();
  void _DrawGlossaryText(const wstring& text,
                         const CRect& rect,
                         uint32_t color);
  // glyph: 1=朝下的三角（折叠）；2=朝上的三角（已展开）。
  void _DrawGlossaryGlyph(int glyph, const CRect& rect, uint32_t color);
  bool _GlossaryHitTest(CPoint pt, std::wstring* commit, int* toggleIndex = nullptr);
  // 文曲星词条区：与外语学习区共用候选窗底部位置，二者互斥。
  void _PrepareWenquxing();
  void _DrawWenquxing();
  void _DrawWenquxingText(const wstring& text,
                          const CRect& rect,
                          uint32_t color,
                          bool underline);
  void _DrawWenquxingWrapped(const CRect& rect,
                             const wstring& text,
                             uint32_t color,
                             const wstring& highlight,
                             uint32_t highlightColor);
  bool _WenquxingHitTest(CPoint pt, std::wstring* commit, int* toggleIndex);

  void _UpdateOffsetY(CRect& arc, CRect& prc);

  void DoPaint(std::vector<uint8_t>* capture = nullptr,
               int* captureWidth = nullptr,
               int* captureHeight = nullptr);
  void OnDestroy();
  HRESULT OnScroll(UINT uMsg, WPARAM wParam, LPARAM lParam);
  LRESULT OnMouseMove(UINT uMsg, WPARAM wParam, LPARAM lParam);
  LRESULT OnMouseActive(UINT uMsg, WPARAM wParam, LPARAM lParam);
  LRESULT OnLeftClickUp(UINT uMsg, WPARAM wParam, LPARAM lParam);
  LRESULT OnLeftClickDown(UINT uMsg, WPARAM wParam, LPARAM lParam);

  LRESULT MsgHandler(HWND hwnd, UINT uMsg, WPARAM wParam, LPARAM lParam);
  static LRESULT CALLBACK WindowProc(HWND hwnd,
                                     UINT uMsg,
                                     WPARAM wParam,
                                     LPARAM lParam);

  // helper to clear any active timers
  void _ClearTimers();

  RECT m_inputPos{0, 0, 0, 0};
  CPoint m_lastCursorPos = {-1, -1};

  Context& m_ctx;
  Status& m_status;
  const bool& m_in_server;
  UIStyle& m_style;
  UIStyle& m_ostyle;

  int m_candidateCount;
  int m_lastCandidateCount = 0;
  int m_hoverIndex = -1;
  bool hide_candidates;

  int m_offsetys[MAX_CANDIDATES_COUNT];  // offset y for candidates when
                                         // vertical layout over bottom
  int m_offsety_preedit = 0;
  int m_offsety_aux = 0;
  bool m_istorepos = false;
  bool m_sticky = false;
  float m_bar_scale = 1.0f;
  HMONITOR m_hMonitor = NULL;
  bool m_redraw_by_monitor_change = false;
  // ------------------------------------------------------------
  an<D2D> m_pD2D;
  the<Layout> m_layout;
  HICON m_iconAlpha;
  HICON m_iconEnabled;
  HICON m_iconFull;
  HICON m_iconHalf;
  HICON m_iconDisabled;
  wstring m_current_zhung_icon;
  wstring m_current_ascii_icon;
  wstring m_current_half_icon;
  wstring m_current_full_icon;
  UICallbackFunc& m_uiCallback;
  GlossaryCallbackFunc& m_glossaryCallback;
  bamboo::ExtConfigStore m_extConfig;
  bamboo::GlossaryConfig m_glossaryConfig;
  ComPtr<IDWriteTextFormat1> m_glossaryFormat;
  struct GlossaryDrawItem {
    CRect rect;
    wstring text;
    uint32_t color = 0;
    bool clickable = false;
    int glyph = 0;  // 0=文字；1=朝下的三角；2=朝上的三角
  };
  struct GlossaryHit {
    CRect rect;
    wstring commit;
    int toggle = -1;
  };
  std::vector<GlossaryDrawItem> m_glossaryDrawItems;
  std::vector<GlossaryHit> m_glossaryHits;
  CRect m_glossaryArea;
  CRect m_glossaryDivider;
  CRect m_glossaryScrollbarTrack;
  CRect m_glossaryScrollbarThumb;
  bool m_glossaryHasArea = false;
  bool m_glossaryDisabledForLayout = false;
  int m_glossaryExpanded = -1;
  int m_glossaryScroll = 0;
  int m_glossaryMaxScroll = 0;
  int m_glossaryScrollStep = 0;
  std::wstring m_glossarySignature;
  bamboo::WenquxingConfig m_wenquxingConfig;
  ComPtr<IDWriteTextFormat1> m_wenquxingFormat;
  ComPtr<IDWriteTextFormat1> m_wenquxingWrapFormat;
  struct WenquxingDrawItem {
    CRect rect;
    wstring text;
    uint32_t color = 0;
    bool clickable = false;
    bool underline = false;
    bool wrap = false;
    wstring highlightKey;
    uint32_t highlightColor = 0;
  };
  struct WenquxingHit {
    CRect rect;
    wstring commit;
    int toggle = -1;
  };
  std::vector<WenquxingDrawItem> m_wenquxingDrawItems;
  std::vector<WenquxingHit> m_wenquxingHits;
  std::vector<bamboo::WenquxingEntry> m_wenquxingEntries;
  // n42：全部命中的条目（按全文长度降序、去重、最多 99 条），不受 max_rows 截断。
  // m_wenquxingEntries 只是从 m_wenquxingRotation 起的 max_rows 条可见窗口。
  std::vector<bamboo::WenquxingEntry> m_wenquxingAll;
  size_t m_wenquxingRotation = 0;
  CRect m_wenquxingArea;
  CRect m_wenquxingDivider;
  CRect m_wenquxingScrollbarTrack;
  CRect m_wenquxingScrollbarThumb;
  bool m_wenquxingHasArea = false;
  int m_wenquxingExpanded = -1;
  int m_wenquxingScroll = 0;
  int m_wenquxingMaxScroll = 0;
  int m_wenquxingScrollStep = 0;
  std::wstring m_wenquxingSignature;
  // window handle and per-instance click timer
  HWND m_hWnd;
  HWND m_parent = nullptr;
  bool m_preview_mode = false;
  bool m_preview_positioned = false;
  bool m_preview_detached = false;
  bool m_dragging = false;
  POINT m_drag_start{0, 0};
  RECT m_drag_window{0, 0, 0, 0};
  UINT_PTR m_clickTimer = 0;
  UINT_PTR m_autoHideTimer = 0;
  int m_lastWindowWidth = -1;
  int m_lastWindowHeight = -1;
  unsigned m_layoutGeneration = 0;
  bool m_refreshPending = false;

 public:
  void ShowWithTimeout(size_t millisec);
  bool IsCountingDown() const;
};
}  // namespace weasel
