#include "WeaselPanel.h"
#include "FullScreenLayout.h"
#include "HorizontalLayout.h"
#include "VHorizontalLayout.h"
#include "VerticalLayout.h"
#include <BambooDiag.h>
#include <algorithm>
#include <cmath>
#include <cwctype>
#include <filesystem>
#include <memory>
#include <resource.h>
#include <windowsx.h>
#include <wrl/client.h>

#ifdef min
#undef min
#endif
#ifdef max
#undef max
#endif

namespace fs = std::filesystem;

using namespace weasel;

#define DPI_SCALE(t) (int)(t * m_pD2D->m_dpiScaleLayout)
#define COLORTRANSPARENT(color) ((color & 0xff000000) == 0)
#define COLORNOTTRANSPARENT(color) ((color & 0xff000000) != 0)
#define TRANS_COLOR 0x00000000
#define HALF_ALPHA_COLOR(color) \
  ((((color & 0xff000000) >> 25) & 0xff) << 24) | (color & 0x00ffffff)

namespace {
constexpr UINT WM_WEASEL_REFRESH = WM_APP + 1;

class ThreadDpiAwarenessScope {
 public:
  ThreadDpiAwarenessScope() {
    using SetThreadDpiAwarenessContextFunc =
        DPI_AWARENESS_CONTEXT(WINAPI*)(DPI_AWARENESS_CONTEXT);
    const auto pSetThreadDpiAwarenessContext =
        reinterpret_cast<SetThreadDpiAwarenessContextFunc>(GetProcAddress(
            GetModuleHandleW(L"user32.dll"), "SetThreadDpiAwarenessContext"));
    if (pSetThreadDpiAwarenessContext) {
      old_context_ = pSetThreadDpiAwarenessContext(
          DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
      setter_ = pSetThreadDpiAwarenessContext;
    }
  }

  ~ThreadDpiAwarenessScope() {
    if (setter_) {
      setter_(old_context_);
    }
  }

 private:
  DPI_AWARENESS_CONTEXT old_context_ = nullptr;
  DPI_AWARENESS_CONTEXT(WINAPI* setter_)(DPI_AWARENESS_CONTEXT) = nullptr;
};

wstring FormatCandidateLabel(const wstring& label, const wchar_t* format) {
  wchar_t buffer[128];
  swprintf_s<128>(buffer, format, label.c_str());
  return wstring(buffer);
}

uint32_t GlossaryBackgroundColor(const std::wstring& text) {
  if (text.size() != 7 || text[0] != L'#')
    return 0;
  uint32_t value = 0;
  for (size_t i = 1; i < text.size(); ++i) {
    const wchar_t c = text[i];
    value <<= 4;
    if (c >= L'0' && c <= L'9')
      value |= static_cast<uint32_t>(c - L'0');
    else if (c >= L'a' && c <= L'f')
      value |= static_cast<uint32_t>(c - L'a' + 10);
    else if (c >= L'A' && c <= L'F')
      value |= static_cast<uint32_t>(c - L'A' + 10);
    else
      return 0;
  }
  // 样式颜色按 0xAABBGGRR 存放（D2D::SetBrushColor 按此拆分 R/B），
  // 而设置里填写的是 #RRGGBB，需要交换 R 与 B 通道。
  return 0xff000000 | ((value & 0xff) << 16) | (value & 0xff00) |
         ((value >> 16) & 0xff);
}

uint32_t GlossaryColorOr(uint32_t color, uint32_t fallback) {
  return (color & 0xff000000) ? color : fallback;
}
}  // namespace

void LoadIconIfNeed(wstring& oicofile,
                    const wstring& icofile,
                    HICON& hIcon,
                    UINT id) {
  if (oicofile == icofile)
    return;
  if (!oicofile.empty() && hIcon)
    DestroyIcon(hIcon);
  oicofile = icofile;
  const int STATUS_ICON_SIZE = GetSystemMetrics(SM_CXICON);
  HINSTANCE hInstance = GetModuleHandle(NULL);
  if (!icofile.empty() && fs::exists(fs::path(icofile)))
    hIcon =
        (HICON)LoadImage(hInstance, icofile.c_str(), IMAGE_ICON,
                         STATUS_ICON_SIZE, STATUS_ICON_SIZE, LR_LOADFROMFILE);
  else
    hIcon = (HICON)LoadImage(hInstance, MAKEINTRESOURCE(id), IMAGE_ICON,
                             STATUS_ICON_SIZE, STATUS_ICON_SIZE, LR_SHARED);
}

WeaselPanel::WeaselPanel(UI& ui)
    : m_hWnd(nullptr),
      m_ctx(ui.ctx()),
      m_layout(nullptr),
      m_pD2D(nullptr),
      m_status(ui.status()),
      m_in_server(ui.InServer()),
      m_style(ui.style()),
      m_uiCallback(ui.uiCallback()),
      m_glossaryCallback(ui.glossaryCallback()),
      m_ostyle(ui.ostyle()),
      m_candidateCount(0),
      m_lastCandidateCount(0),
      hide_candidates(false) {
  // Prepare shared graphics resources early to reduce first paint latency.
  m_pD2D = std::make_shared<D2D>(m_style);
  auto hInstance = GetModuleHandle(nullptr);
  m_iconAlpha = (HICON)LoadImage(hInstance, MAKEINTRESOURCE(IDI_EN), IMAGE_ICON,
                                 STATUS_ICON_SIZE, STATUS_ICON_SIZE, LR_SHARED);
  m_iconEnabled =
      (HICON)LoadImage(hInstance, MAKEINTRESOURCE(IDI_ZH), IMAGE_ICON,
                       STATUS_ICON_SIZE, STATUS_ICON_SIZE, LR_SHARED);
  m_iconFull =
      (HICON)LoadImage(hInstance, MAKEINTRESOURCE(IDI_FULL_SHAPE), IMAGE_ICON,
                       STATUS_ICON_SIZE, STATUS_ICON_SIZE, LR_SHARED);
  m_iconHalf =
      (HICON)LoadImage(hInstance, MAKEINTRESOURCE(IDI_HALF_SHAPE), IMAGE_ICON,
                       STATUS_ICON_SIZE, STATUS_ICON_SIZE, LR_SHARED);
  m_iconDisabled =
      (HICON)LoadImage(hInstance, MAKEINTRESOURCE(IDI_RELOAD), IMAGE_ICON,
                       STATUS_ICON_SIZE, STATUS_ICON_SIZE, LR_SHARED);
}

BOOL WeaselPanel::IsWindow() const {
  return ::IsWindow(m_hWnd);
}

HWND WeaselPanel::hwnd() const {
  return m_hWnd;
}

void WeaselPanel::_ClearTimers() {
  if (!m_hWnd)
    return;
  if (m_clickTimer) {
    ::KillTimer(m_hWnd, AUTOREV_TIMER);
    m_clickTimer = 0;
  }
  if (m_autoHideTimer) {
    ::KillTimer(m_hWnd, AUTOHIDE_TIMER);
    m_autoHideTimer = 0;
  }
}

void WeaselPanel::ShowWithTimeout(size_t millisec) {
  if (!m_hWnd)
    return;
  ShowWindow(SW_SHOWNA);
  // cancel existing auto-hide timer if any
  if (m_autoHideTimer) {
    ::KillTimer(m_hWnd, m_autoHideTimer);
    m_autoHideTimer = 0;
  }
  m_autoHideTimer =
      ::SetTimer(m_hWnd, AUTOHIDE_TIMER, static_cast<UINT>(millisec), NULL);
}

bool WeaselPanel::IsCountingDown() const {
  return m_autoHideTimer != 0;
}

void WeaselPanel::ShowWindow(int nCmdShow) {
  if (IsLoaderLockHeld())
    return;
  ::ShowWindow(m_hWnd, nCmdShow);
  if (m_pD2D) {
    if (nCmdShow != SW_HIDE) {
      // ensure window resources exist when showing
      if (!m_pD2D->swapChain) {
        m_pD2D->AttachWindow(m_hWnd);
        if (!m_style.font_face.empty())
          m_pD2D->InitDirectWriteResources();
      }
    }
  }
}

void WeaselPanel::DestroyWindow() {
  // clear timers before releasing window resources
  _ClearTimers();

  if (m_pD2D) {
    if (IsLoaderLockHeld()) {
      D2D::DeferRelease(std::move(m_pD2D));
    } else {
      m_pD2D->ReleaseWindowResources();
    }
  }
  ::DestroyWindow(m_hWnd);
  m_hWnd = nullptr;
}

void WeaselPanel::ReleaseAllResources() {
  // ensure timers are killed before releasing window/device resources
  _ClearTimers();

  if (m_pD2D) {
    if (IsLoaderLockHeld()) {
      D2D::DeferRelease(std::move(m_pD2D));
      return;
    }
    m_pD2D->ReleaseWindowResources();
    // explicitly reset shared devices
    DeviceResources::Get().Reset();
    m_pD2D.reset();
  }
  D2D::ReleaseDeferred();
}

void WeaselPanel::MoveTo(RECT rc) {
  if (!m_hWnd || !m_layout || !m_pD2D || IsLoaderLockHeld())
    return;
  m_redraw_by_monitor_change = false;
  bool should_reset_sticky =
      (m_ctx.empty() || (abs(rc.left - m_inputPos.left) > 50) ||
       (abs(rc.top - m_inputPos.top) > 50));
  if (should_reset_sticky && m_sticky) {
    m_sticky = false;
    m_inputPos = rc;
    m_inputPos.bottom += 6;
    _Reposition(true);
    RedrawWindow();
    return;
  }
  if (m_style.ascii_tip_follow_cursor && m_ctx.empty() &&
      (!m_status.composing) && m_layout->ShouldDisplayStatusIcon()) {
    POINT p;
    ::GetCursorPos(&p);
    RECT irc{p.x - STATUS_ICON_SIZE, p.y - STATUS_ICON_SIZE, p.x, p.y};
    m_inputPos = irc;
    _Reposition(true);
    RedrawWindow();
  } else if (!(rc.left == m_inputPos.left && rc.bottom != m_inputPos.bottom &&
               abs(rc.bottom - m_inputPos.bottom) < 6) ||
             m_layout->ShouldDisplayStatusIcon()) {
    m_inputPos = rc;
    m_inputPos.bottom += 6;
    bool m_istorepos_buf = m_istorepos;
    _Reposition(true);
    if (m_redraw_by_monitor_change) {
      Refresh();
      return;
    }
    if (m_istorepos != m_istorepos_buf || !m_ctx.aux.empty() ||
        m_layout->ShouldDisplayStatusIcon()) {
      RedrawWindow();
    }
  }
}

bool WeaselPanel::_ResizeWindow() {
  // SetWindowPos can re-enter Refresh() and replace the owning layout.
  const CSize size = m_layout->GetContentSize();
  const unsigned generation = m_layoutGeneration;
  const HWND hwnd = m_hWnd;
  // Reject invalid signed dimensions before OnResize converts them to UINT.
  if (size.cx <= 0 || size.cy <= 0) {
    DEBUG << "Skipping invalid candidate window size: " << size.cx << "x"
          << size.cy;
    return false;
  }
  RECT client_rect{};
  GetClientRect(m_hWnd, &client_rect);
  const int client_width = client_rect.right - client_rect.left;
  const int client_height = client_rect.bottom - client_rect.top;
  if (m_lastWindowWidth == size.cx && m_lastWindowHeight == size.cy &&
      client_width == size.cx && client_height == size.cy &&
      m_pD2D->IsReady()) {
    return true;
  }
  if (!SetWindowPos(hwnd, 0, 0, 0, size.cx, size.cy,
                    SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOREDRAW))
    return false;
  if (!m_hWnd || m_hWnd != hwnd || !m_pD2D)
    return false;
  if (generation != m_layoutGeneration) {
    // The outer SetWindowPos may have overwritten the nested refresh's size.
    if (!m_refreshPending)
      m_refreshPending = !!PostMessage(hwnd, WM_WEASEL_REFRESH, 0, 0);
    return false;
  }
  if (!m_pD2D->OnResize(size.cx, size.cy))
    return false;
  m_lastWindowWidth = size.cx;
  m_lastWindowHeight = size.cy;
  return true;
}

void WeaselPanel::_CreateLayout() {
  the<Layout> layout;
  if (m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT ||
      m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN) {
    layout =
        std::make_unique<VHorizontalLayout>(m_style, m_ctx, m_status, m_pD2D);
  } else {
    if (m_style.layout_type == UIStyle::LAYOUT_VERTICAL ||
        m_style.layout_type == UIStyle::LAYOUT_VERTICAL_FULLSCREEN) {
      layout =
          std::make_unique<VerticalLayout>(m_style, m_ctx, m_status, m_pD2D);
    } else if (m_style.layout_type == UIStyle::LAYOUT_HORIZONTAL ||
               m_style.layout_type == UIStyle::LAYOUT_HORIZONTAL_FULLSCREEN) {
      layout =
          std::make_unique<HorizontalLayout>(m_style, m_ctx, m_status, m_pD2D);
    }
  }
  if (IS_FULLSCREENLAYOUT(m_style)) {
    layout = std::make_unique<FullScreenLayout>(
        m_style, m_ctx, m_status, m_inputPos, std::move(layout), m_pD2D);
  }
  m_layout = std::move(layout);
  ++m_layoutGeneration;
}

void WeaselPanel::_UpdateHideCandidates() {
  bool should_show_icon =
      (m_status.ascii_mode || !m_status.composing || !m_ctx.aux.empty());
  m_candidateCount = MIN((int)m_ctx.cinfo.candies.size(), MAX_CANDIDATES_COUNT);
  // When candidate list vanishes, release sticky top/bottom placement state.
  if (m_lastCandidateCount > 0 && m_candidateCount == 0) {
    m_sticky = false;
  }
  m_lastCandidateCount = m_candidateCount;
  // check if to hide candidates window
  // show tips status, two kind of situation: 1) only aux strings, don't care
  // icon status; 2)only icon(ascii mode switching)
  bool show_tips =
      m_in_server &&
      ((!m_ctx.aux.empty() && m_ctx.cinfo.empty() && m_ctx.preedit.empty()) ||
       (m_ctx.empty() && should_show_icon));
  // show schema menu status: schema_id == L".default"
  bool show_schema_menu = m_status.schema_id == L".default";
  bool margin_negative =
      (DPI_SCALE(m_style.margin_x) < 0 || DPI_SCALE(m_style.margin_y) < 0);
  // when to hide_cadidates?
  // 1. margin_negative, and not in show tips mode( ascii switching /
  // half-full switching / simp-trad switching / error tips), and not in
  // schema menu
  // 2. inline preedit without candidates
  bool inline_no_candidates =
      (m_style.inline_preedit && m_candidateCount == 0) && !show_tips;
  hide_candidates = inline_no_candidates ||
                    (margin_negative && !show_tips && !show_schema_menu);
}

void WeaselPanel::Refresh() {
  if (!m_hWnd || IsLoaderLockHeld())
    return;
  if (!m_pD2D)
    m_pD2D = std::make_shared<D2D>(m_style);
  m_pD2D->AttachWindow(m_hWnd);
  if (!m_style.font_face.empty() &&
      (m_ostyle != m_style || !m_pD2D->pTextFormat))
    m_pD2D->InitDirectWriteResources();
  m_ostyle = m_style;
  _UpdateHideCandidates();
  auto hr = m_pD2D->direct3dDevice
                ? m_pD2D->direct3dDevice->GetDeviceRemovedReason()
                : DXGI_ERROR_DEVICE_REMOVED;
  if (hr != S_OK) {
    DEBUG << "Device removed detected: " << HRESULTToString(hr);
    DeviceResources::Get().Reset();
    if (m_pD2D->swapChain)  // only reinit window resources if attached
      m_pD2D->InitDirect2D();
  }
  _CreateLayout();
  m_layout->DoLayout();
  _PrepareGlossary();
  _PrepareWenquxing();
  if (!_ResizeWindow())
    return;
  if (m_preview_mode) {
    if (!m_preview_positioned && !m_preview_detached)
      RepositionPreview();
  } else {
    _Reposition();
  }
  RedrawWindow();
}

void WeaselPanel::RepositionPreview() {
  if (!m_hWnd || !m_preview_mode || m_preview_detached || !m_parent ||
      !m_layout)
    return;
  RECT parent_rect{};
  if (!GetWindowRect(m_parent, &parent_rect))
    return;
  const int width = m_layout->GetContentSize().cx;
  const int height = m_layout->GetContentSize().cy;
  const int x =
      parent_rect.left + (parent_rect.right - parent_rect.left - width) / 2;
  const int y = parent_rect.top - height;
  SetWindowPos(m_hWnd, HWND_TOP, x, y, 0, 0,
               SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
  m_preview_positioned = true;
}

BOOL WeaselPanel::Create(HWND parent, bool preview_mode) {
  if (IsLoaderLockHeld())
    return FALSE;
  D2D::ReleaseDeferred();
  if (m_hWnd)
    return !!m_hWnd;
  m_parent = parent;
  m_preview_mode = preview_mode;
  m_preview_positioned = false;
  m_preview_detached = false;
  m_hoverIndex = -1;
  POINT cursor_pos = {0, 0};
  if (::GetCursorPos(&cursor_pos)) {
    m_lastCursorPos = CPoint(cursor_pos.x, cursor_pos.y);
  } else {
    m_lastCursorPos = CPoint(-1, -1);
  }
  HINSTANCE hInstance = GetModuleHandle(nullptr);
  WNDCLASS wc = {};
  wc.lpfnWndProc = WeaselPanel::WindowProc;
  wc.hInstance = hInstance;
  wc.hCursor = LoadCursor(NULL, IDC_ARROW);
  wc.lpszClassName = L"WeaselPanel";
  ATOM atom = RegisterClass(&wc);
  if (!atom && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) {
    return FALSE;
  }
  ThreadDpiAwarenessScope dpi_scope;
  const DWORD ex_style = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE |
                         (m_preview_mode ? 0 : WS_EX_TOPMOST) |
                         WS_EX_NOREDIRECTIONBITMAP;
  m_hWnd = CreateWindowEx(
      ex_style, L"WeaselPanel", L"WeaselPanel", WS_POPUP | WS_CLIPSIBLINGS,
      CW_USEDEFAULT, CW_USEDEFAULT, 10, 10, parent, nullptr, hInstance, this);
  if (m_hWnd) {
    if (!m_pD2D) {
      DEBUG << "m_style.font_face: " << m_style.font_face;
      m_pD2D = std::make_shared<D2D>(m_style);
    }
    m_pD2D->AttachWindow(m_hWnd);
    if (!m_style.font_face.empty())
      m_pD2D->InitDirectWriteResources();
    m_ostyle = m_style;
  }
  return !!m_hWnd;
}

void WeaselPanel::_UpdateOffsetY(CRect& arc, CRect& prc) {
  if (m_istorepos) {
    std::vector<CRect> rects(m_candidateCount);
    std::vector<int> btmys(m_candidateCount);
    for (int i = 0; i < m_candidateCount && i < MAX_CANDIDATES_COUNT; ++i) {
      rects[i] = m_layout->GetCandidateRect(i);
      btmys[i] = rects[i].bottom;
    }
    m_offsety_preedit = m_candidateCount && !m_layout->IsInlinePreedit() &&
                                !m_ctx.preedit.str.empty()
                            ? rects.back().bottom - prc.bottom
                            : 0;
    m_offsety_aux = m_candidateCount && !m_ctx.aux.str.empty()
                        ? rects.back().bottom - arc.bottom
                        : 0;
    int base_gap =
        !m_ctx.aux.str.empty()
            ? arc.Height() + DPI_SCALE(m_style.spacing)
            : (!m_layout->IsInlinePreedit() && !m_ctx.preedit.str.empty()
                   ? prc.Height() + DPI_SCALE(m_style.spacing)
                   : 0);
    for (int i = 0; i < m_candidateCount && i < MAX_CANDIDATES_COUNT; ++i) {
      m_offsetys[i] = i == 0 ? btmys.back() - base_gap - rects[i].bottom
                             : rects[i - 1].top + m_offsetys[i - 1] -
                                   DPI_SCALE(m_style.candidate_spacing) -
                                   rects[i].bottom;
    }
  }
}

bool WeaselPanel::RenderToPixels(std::vector<uint8_t>& pixels,
                                 int& width,
                                 int& height) {
  pixels.clear();
  width = 0;
  height = 0;
  if (IsLoaderLockHeld() || !m_pD2D || !m_layout)
    return false;
  DoPaint(&pixels, &width, &height);
  return !pixels.empty() && width > 0 && height > 0;
}

void WeaselPanel::DoPaint(std::vector<uint8_t>* capture,
                          int* captureWidth,
                          int* captureHeight) {
  if (IsLoaderLockHeld() || !m_pD2D || !m_layout)
    return;
  if (!m_pD2D->IsReady()) {
    m_pD2D->InitDirect2D();
    if (!m_pD2D->IsReady())
      return;
  }
  auto hr = m_pD2D->direct3dDevice
                ? m_pD2D->direct3dDevice->GetDeviceRemovedReason()
                : DXGI_ERROR_DEVICE_REMOVED;
  if (FAILED(hr)) {
    DEBUG << HRESULTToString(hr);
    m_pD2D->InitDirect2D();
    if (!m_pD2D->IsReady())
      return;
  }
  m_pD2D->dc->BeginDraw();
  m_pD2D->dc->Clear(D2D1::ColorF({0.0f, 0.0f, 0.0f, 0.0f}));
  if (!hide_candidates) {
    const bool should_draw_background =
        ((!m_ctx.empty() && !m_style.inline_preedit) ||
         (m_style.inline_preedit && (m_candidateCount || !m_ctx.aux.empty())));
    if (should_draw_background) {
      CRect& rc = m_layout->GetContentRect();
      IsToRoundStruct roundInfo;
      _HighlightRect(rc, DPI_SCALE(m_style.round_corner_ex),
                     DPI_SCALE(m_style.border), m_style.back_color,
                     m_style.shadow_color, m_style.border_color, roundInfo);
    }
    CRect& prc = m_layout->GetPreeditRect();
    CRect& arc = m_layout->GetAuxiliaryRect();
    // if vertical auto reverse triggered
    _UpdateOffsetY(arc, prc);
    if (!m_layout->IsInlinePreedit() && !m_ctx.preedit.empty()) {
      _DrawPreedit(m_ctx.preedit, true);
    }
    if (!m_ctx.aux.empty()) {
      _DrawPreedit(m_ctx.aux, false);
    }
    if (m_candidateCount) {
      _DrawCandidates();
    }
    if (m_glossaryHasArea) {
      _DrawGlossary();
    }
    if (m_wenquxingHasArea) {
      _DrawWenquxing();
    }
    if (m_layout->ShouldDisplayStatusIcon()) {
      ComPtr<ID2D1Bitmap1> pBitmap;
#define LOADICON(x, icon, id) LoadIconIfNeed(m_##x, m_style.##x, icon, id)
      LOADICON(current_ascii_icon, m_iconAlpha, IDI_EN);
      LOADICON(current_zhung_icon, m_iconEnabled, IDI_ZH);
      LOADICON(current_full_icon, m_iconFull, IDI_FULL_SHAPE);
      LOADICON(current_half_icon, m_iconHalf, IDI_HALF_SHAPE);
#undef LOADICON

      HICON& ico =
          m_status.disabled ? m_iconDisabled
          : m_status.ascii_mode
              ? m_iconAlpha
              : (m_status.type == SCHEMA
                     ? m_iconEnabled
                     : (m_status.full_shape ? m_iconFull : m_iconHalf));
      HRESULT hrIcon = m_pD2D->GetCachedBmpFromIcon(ico, pBitmap);
      // Draw the bitmap
      if (SUCCEEDED(hrIcon) && pBitmap) {
        auto iconRect = m_layout->GetStatusIconRect();
        if (m_istorepos)
          iconRect.OffsetRect(0, m_offsety_preedit);
        D2D1_RECT_F iconRectf = D2D1::RectF(iconRect.left, iconRect.top,
                                            iconRect.right, iconRect.bottom);
        m_pD2D->dc->DrawBitmap(pBitmap.Get(), iconRectf);
      }
    }
  }

  auto hrEnd = m_pD2D->dc->EndDraw();
  if (FAILED(hrEnd)) {
    DEBUG << "EndDraw failed: " << HRESULTToString(hrEnd);
    DeviceResources::Get().Reset();
    m_pD2D->InitDirect2D();
    return;
  }
  if (capture) {
    // Copy the composition swap-chain texture directly to CPU memory. The
    // content is read before Present so no composition/presentation side
    // effects are needed for a settings-card bitmap.
    ComPtr<ID3D11Texture2D> backBuffer;
    HRESULT hrBuffer =
        m_pD2D->swapChain->GetBuffer(0, IID_PPV_ARGS(&backBuffer));
    if (SUCCEEDED(hrBuffer) && backBuffer) {
      D3D11_TEXTURE2D_DESC desc{};
      backBuffer->GetDesc(&desc);
      desc.Usage = D3D11_USAGE_STAGING;
      desc.BindFlags = 0;
      desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
      desc.MiscFlags = 0;
      ComPtr<ID3D11Texture2D> staging;
      hrBuffer =
          m_pD2D->direct3dDevice->CreateTexture2D(&desc, nullptr, &staging);
      if (SUCCEEDED(hrBuffer) && staging) {
        ComPtr<ID3D11DeviceContext> context;
        m_pD2D->direct3dDevice->GetImmediateContext(&context);
        if (context) {
          context->CopyResource(staging.Get(), backBuffer.Get());
          D3D11_MAPPED_SUBRESOURCE mapped{};
          hrBuffer = context->Map(staging.Get(), 0, D3D11_MAP_READ, 0,
                                  &mapped);
          if (SUCCEEDED(hrBuffer)) {
            const int width = static_cast<int>(desc.Width);
            const int height = static_cast<int>(desc.Height);
            capture->resize(static_cast<size_t>(width) * height * 4);
            for (int row = 0; row < height; ++row) {
              memcpy(capture->data() + static_cast<size_t>(row) * width * 4,
                     static_cast<const uint8_t*>(mapped.pData) +
                         static_cast<size_t>(row) * mapped.RowPitch,
                     static_cast<size_t>(width) * 4);
            }
            if (captureWidth)
              *captureWidth = width;
            if (captureHeight)
              *captureHeight = height;
            context->Unmap(staging.Get(), 0);
          }
        }
      }
    }
    return;
  }
  // Make the swap chain available to the composition engine
  HRESULT hrPresent = m_pD2D->swapChain->Present(1, 0);  // sync
  if (hrPresent == DXGI_ERROR_DEVICE_REMOVED ||
      hrPresent == DXGI_ERROR_DEVICE_RESET) {
    DEBUG << "Device lost during Present: " << HRESULTToString(hrPresent);
    DeviceResources::Get().Reset();
    m_pD2D->InitDirect2D();
  } else if (FAILED(hrPresent)) {
    DEBUG << "Present failed: " << HRESULTToString(hrPresent);
    DeviceResources::Get().Reset();
    m_pD2D->InitDirect2D();
  }
}

bool WeaselPanel::_GlossaryHitTest(CPoint pt,
                                   std::wstring* commit,
                                   int* toggleIndex) {
  if (commit)
    commit->clear();
  if (toggleIndex)
    *toggleIndex = -1;
  if (!m_glossaryHasArea || !m_glossaryArea.PtInRect(pt))
    return false;
  for (const auto& hit : m_glossaryHits) {
    if (!hit.rect.PtInRect(pt))
      continue;
    if (hit.toggle >= 0) {
      if (toggleIndex)
        *toggleIndex = hit.toggle;
      return true;
    }
    if (commit)
      *commit = hit.commit;
    return true;
  }
  return false;
}

void WeaselPanel::_PrepareGlossary() {
  m_glossaryDrawItems.clear();
  m_glossaryHits.clear();
  m_glossaryFormat.Reset();
  m_glossaryHasArea = false;
  m_glossaryMaxScroll = 0;
  m_glossaryScrollStep = 0;
  m_glossaryScrollbarTrack.SetRectEmpty();
  m_glossaryScrollbarThumb.SetRectEmpty();
  auto resetState = [this]() {
    m_glossaryExpanded = -1;
    m_glossaryScroll = 0;
    m_glossaryMaxScroll = 0;
    m_glossarySignature.clear();
  };
  if (!m_layout || !m_pD2D || !m_pD2D->m_pWriteFactory) {
    resetState();
    return;
  }
  m_glossaryConfig = m_extConfig.Get().glossary;
  m_glossaryConfig.Sanitize();
  if (!m_glossaryConfig.enabled || hide_candidates || m_candidateCount <= 0) {
    resetState();
    return;
  }
  // 竖排文字/全屏布局由各自排版器控制整窗几何；学习区只在普通候选窗启用。
  if (m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT ||
      m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN ||
      IS_FULLSCREENLAYOUT(m_style)) {
    resetState();
    return;
  }

  std::vector<std::wstring> candidates;
  candidates.reserve(static_cast<size_t>(m_candidateCount));
  for (int i = 0; i < m_candidateCount &&
                  i < static_cast<int>(m_ctx.cinfo.candies.size());
       ++i)
    candidates.push_back(m_ctx.cinfo.candies[static_cast<size_t>(i)].str);
  auto rows = bamboo::BuildGlossaryRows(candidates, m_ctx.cinfo.highlighted,
                                        m_glossaryConfig);
  if (rows.empty()) {
    resetState();
    return;
  }
  m_glossaryFormat = m_pD2D->GetOrCreateTextFormat(
      m_style.font_face, m_glossaryConfig.font_size,
      DWRITE_WORD_WRAPPING_NO_WRAP);
  if (!m_glossaryFormat) {
    resetState();
    return;
  }

  // 候选、高亮或配置变化后收起已展开项并回到顶部。
  std::wstring signature;
  signature.reserve(256);
  signature += std::to_wstring(m_ctx.cinfo.highlighted);
  for (const auto& c : candidates) {
    signature += L'\x1f';
    signature += c;
  }
  signature += L'\x1f';
  signature += m_glossaryConfig.language;
  auto addNumber = [&signature](int value) {
    signature += L'|';
    signature += std::to_wstring(value);
  };
  addNumber(m_glossaryConfig.display_mode);
  addNumber(m_glossaryConfig.max_rows);
  addNumber(m_glossaryConfig.scan_count);
  addNumber(m_glossaryConfig.sense_count);
  addNumber(m_glossaryConfig.max_chars);
  addNumber(m_glossaryConfig.show_pos ? 1 : 0);
  addNumber(m_glossaryConfig.show_style ? 1 : 0);
  addNumber(m_glossaryConfig.show_domain ? 1 : 0);
  addNumber(m_glossaryConfig.show_cl ? 1 : 0);
  addNumber(m_glossaryConfig.font_size);
  addNumber(m_glossaryConfig.min_width);
  addNumber(m_glossaryConfig.max_width);
  addNumber(m_glossaryConfig.continuous ? 1 : 0);
  signature += L'|';
  signature += m_glossaryConfig.background;
  if (signature != m_glossarySignature) {
    m_glossarySignature = signature;
    m_glossaryExpanded = -1;
    m_glossaryScroll = 0;
  }
  auto measure = [this](const std::wstring& text, float* width,
                        float* height) -> bool {
    *width = 0;
    *height = 0;
    if (text.empty() || !m_glossaryFormat || !m_pD2D ||
        !m_pD2D->m_pWriteFactory)
      return false;
    ComPtr<IDWriteTextLayout> layout;
    HRESULT hr = m_pD2D->m_pWriteFactory->CreateTextLayout(
        text.c_str(), static_cast<UINT32>(text.size()),
        m_glossaryFormat.Get(), 100000.0f, 1000.0f,
        reinterpret_cast<IDWriteTextLayout**>(layout.GetAddressOf()));
    if (FAILED(hr) || !layout)
      return false;
    DWRITE_TEXT_METRICS metrics{};
    if (FAILED(layout->GetMetrics(&metrics)))
      return false;
    *width = metrics.widthIncludingTrailingWhitespace;
    *height = metrics.height;
    return true;
  };

  const int padx = std::max(8, DPI_SCALE(10));
  const int pady = std::max(6, DPI_SCALE(8));
  const int rowGap = std::max(4, DPI_SCALE(6));
  const int lineGap = std::max(1, DPI_SCALE(2));
  const int dividerHeight = std::max(1, DPI_SCALE(1));
  const int scrollbarWidth = std::max(5, DPI_SCALE(6));
  const int scrollbarGap = std::max(3, DPI_SCALE(4));
  // 行尾三角按钮（n41）：尺寸随词条字号缩放并放大到约 1.1×字号宽、0.65×字号高，
  // 固定占用行尾等宽的一列，所有行对齐；列宽与点击热区同步放宽。
  const int glyphWidth = std::max(
      DPI_SCALE(9),
      static_cast<int>(std::lround(DPI_SCALE(m_glossaryConfig.font_size * 1.10f))));
  const int glyphHeight = std::max(
      DPI_SCALE(6),
      static_cast<int>(std::lround(DPI_SCALE(m_glossaryConfig.font_size * 0.65f))));
  const int toggleCellWidth =
      std::max(glyphWidth + DPI_SCALE(18), DPI_SCALE(32));
  const int toggleGap = std::max(4, DPI_SCALE(6));
  const int toggleReserve = toggleCellWidth + toggleGap;
  std::vector<float> prefixWidths;
  std::vector<std::wstring> prefixes;
  prefixWidths.reserve(rows.size());
  prefixes.reserve(rows.size());
  int lineHeight = 0;
  for (const auto& row : rows) {
    // 学习区行首不再显示 EN/JA 语言标签，直接以命中的候选词开头；
    // 前置 3 个空格让词条起点离候选窗左边缘留出一点缩进。
    std::wstring prefix = L"   " + row.candidate;
    if (!row.spans.empty())
      prefix += L" ";
    float pw = 0, ph = 0;
    measure(prefix, &pw, &ph);
    lineHeight = std::max(lineHeight, static_cast<int>(std::ceil(ph)));
    prefixes.push_back(std::move(prefix));
    prefixWidths.push_back(pw);
  }
  if (lineHeight <= 0)
    return;
  // 折叠摘要显示未截断的全部义项（full_spans）。窗口自然宽度按它估算：
  // 在 max_width 以内把每条词条尽量一行显示完整，超过上限才截断出三角按钮。
  auto contentSpansOf = [](const bamboo::GlossaryRow& row)
      -> const std::vector<bamboo::GlossarySpan>& {
    return row.truncated && !row.full_spans.empty() ? row.full_spans
                                                    : row.spans;
  };
  std::vector<int> contentWidths(rows.size(), 0);
  int naturalWidth = 0;
  for (size_t r = 0; r < rows.size(); ++r) {
    int rowWidth = std::max(1, static_cast<int>(std::ceil(prefixWidths[r])));
    for (const auto& span : contentSpansOf(rows[r])) {
      float sw = 0, sh = 0;
      measure(span.text, &sw, &sh);
      lineHeight = std::max(lineHeight, static_cast<int>(std::ceil(sh)));
      rowWidth += std::max(1, static_cast<int>(std::ceil(sw)));
    }
    contentWidths[r] = rowWidth;
    naturalWidth = std::max(naturalWidth, rowWidth + padx * 2);
  }
  lineHeight += std::max(1, DPI_SCALE(1));
  const CRect base = m_layout->GetContentRect();
  const int currentWidth = base.Width();
  if (currentWidth <= 0)
    return;
  // min_width / max_width 指词条文字区域的最小、最大宽度；
  // 行尾三角按钮固定占用额外一列，词条区宽度在配置值之外再加上这一列。
  const int minWidth = std::max(
      currentWidth, DPI_SCALE(m_glossaryConfig.min_width) + toggleReserve);
  const int maxWidth = std::max(
      minWidth, DPI_SCALE(m_glossaryConfig.max_width) + toggleReserve);
  const int targetWidth = std::max(currentWidth,
                                   std::min(maxWidth, std::max(minWidth,
                                                               naturalWidth)));
  const int textLeft = base.left + padx;
  const int sbRight =
      base.left + targetWidth - std::max(4, DPI_SCALE(6));
  const int sbLeft = sbRight - scrollbarWidth;
  int usableWidth = std::max(1, targetWidth - padx * 2);
  auto rowNeedsToggle = [&contentWidths](size_t r, int width) {
    return contentWidths[r] > width;
  };
  // 只有折叠宽度下确实有内容放不完的行才允许保持展开。
  if (m_glossaryExpanded >= static_cast<int>(rows.size()) ||
      (m_glossaryExpanded >= 0 &&
       !rowNeedsToggle(static_cast<size_t>(m_glossaryExpanded), usableWidth)))
    m_glossaryExpanded = -1;
  // 展开时为右侧滚动条留出宽度，正文在剩余宽度内折行。
  if (m_glossaryExpanded >= 0)
    usableWidth = std::max(40, sbLeft - scrollbarGap - textLeft);
  // 是否需要 "..." 和三角按钮按实际可用宽度判断：展开后滚动条占位，
  // 原本一行放得下的行若因此放不下，同样截断并给出按钮。
  std::vector<bool> rowToggles(rows.size(), false);
  for (size_t r = 0; r < rows.size(); ++r)
    rowToggles[r] = rowNeedsToggle(r, usableWidth);

  const uint32_t textColor =
      GlossaryColorOr(m_style.text_color, 0xff000000);
  const uint32_t labelColor =
      GlossaryColorOr(m_style.label_text_color, textColor);
  const uint32_t candidateColor =
      GlossaryColorOr(m_style.candidate_text_color, textColor);
  const uint32_t prefixColor =
      GlossaryColorOr(m_style.comment_text_color, labelColor);
  // 词条正文与候选字颜色对调：可点击的外文词用候选字色，
  // 其余不可点击的词条文字用原先可点击外文词的标签色；行首前缀保持注释色。
  const uint32_t clickColor = candidateColor;
  const uint32_t glossTextColor = labelColor;
  const int areaTop = base.bottom;
  int y = 0;
  int lastRowBottom = 0;
  for (size_t r = 0; r < rows.size(); ++r) {
    const auto& row = rows[r];
    int x = padx;
    const bool hit = row.hit;
    uint32_t prefixDrawColor = hit ? prefixColor : HALF_ALPHA_COLOR(prefixColor);
    if (!COLORNOTTRANSPARENT(prefixDrawColor))
      prefixDrawColor = hit ? labelColor : HALF_ALPHA_COLOR(labelColor);
    const bool expanded = m_glossaryExpanded == static_cast<int>(r);
    const bool needToggle = rowToggles[r];
    const std::vector<bamboo::GlossarySpan>& contentSpans = contentSpansOf(row);
    if (expanded) {
      // n41：展开后不再重复显示摘要行，也不画 "..."——从本行行顶开始只显示一份完整内容。
      // 首行右侧仍为 ▲ 按钮留出一列（点击可收起），其后各行占满整个可用宽度。
      const int rowTopY = y;
      const int firstLineLimit = std::max(1, usableWidth - toggleReserve);
      bool firstLine = true;
      auto placeExpandedPart = [&](const std::wstring& part, uint32_t color,
                                   bool clickable,
                                   const std::wstring& commit) {
        size_t offset = 0;
        while (offset < part.size()) {
          const int limit = firstLine ? firstLineLimit : usableWidth;
          const int remain = limit - x;
          if (remain <= 0) {
            firstLine = false;
            x = padx;
            y += lineHeight + lineGap;
            continue;
          }
          // 找到当前行剩余宽度内能放下的最长前缀（不拆代理对）。
          size_t lo = 1, hi = part.size() - offset, best = 0;
          while (lo <= hi) {
            const size_t mid = lo + (hi - lo) / 2;
            size_t end = std::min(part.size(), offset + mid);
            if (end < part.size() && part[end - 1] >= 0xD800 &&
                part[end - 1] <= 0xDBFF && part[end] >= 0xDC00 &&
                part[end] <= 0xDFFF)
              --end;
            if (end <= offset) {
              lo = mid + 1;
              continue;
            }
            float cw = 0, ch = 0;
            if (measure(part.substr(offset, end - offset), &cw, &ch) &&
                cw <= static_cast<float>(remain)) {
              best = end - offset;
              lo = mid + 1;
            } else {
              hi = mid - 1;
            }
          }
          if (best == 0) {
            // 当前行连一个字符都放不下：非行首时换行重试；行首则至少放一个码点，避免死循环。
            if (firstLine || x > padx) {
              firstLine = false;
              x = padx;
              y += lineHeight + lineGap;
              continue;
            }
            best = 1;
            if (offset + 1 < part.size() && part[offset] >= 0xD800 &&
                part[offset] <= 0xDBFF && part[offset + 1] >= 0xDC00 &&
                part[offset + 1] <= 0xDFFF)
              best = 2;
          }
          const std::wstring piece = part.substr(offset, best);
          float pieceWidth = 0, pieceHeight = 0;
          measure(piece, &pieceWidth, &pieceHeight);
          const int w = std::max(1, static_cast<int>(std::ceil(pieceWidth)));
          const int visible = std::max(1, std::min(w, remain));
          CRect rect(base.left + x, areaTop + pady + y,
                     base.left + x + visible, areaTop + pady + y + lineHeight);
          GlossaryDrawItem item;
          item.rect = rect;
          item.text = piece;
          item.color = color;
          item.clickable = clickable;
          m_glossaryDrawItems.push_back(std::move(item));
          if (clickable) {
            CRect hitRect = rect;
            hitRect.InflateRect(std::max(1, DPI_SCALE(1)), 0);
            GlossaryHit spanHit;
            spanHit.rect = hitRect;
            spanHit.commit = commit;
            spanHit.toggle = -1;
            m_glossaryHits.push_back(std::move(spanHit));
          }
          x += w;
          offset += best;
          if (offset < part.size()) {
            firstLine = false;
            x = padx;
            y += lineHeight + lineGap;
          }
        }
      };
      placeExpandedPart(prefixes[r], prefixDrawColor, false, L"");
      for (const auto& span : contentSpans) {
        const bool clickable = span.clickable && !span.commit.empty();
        const uint32_t color = clickable ? clickColor : glossTextColor;
        placeExpandedPart(span.text, color, clickable, span.commit);
      }
      // 首行行尾的 ▲（点击收起），列位置与折叠态的 ▼ 对齐。
      const int cellLeft = padx + usableWidth - toggleCellWidth;
      CRect cell(base.left + cellLeft, areaTop + pady + rowTopY,
                 base.left + cellLeft + toggleCellWidth,
                 areaTop + pady + rowTopY + lineHeight);
      GlossaryDrawItem tri;
      tri.rect = cell;
      tri.color = clickColor;
      tri.glyph = 2;
      m_glossaryDrawItems.push_back(std::move(tri));
      GlossaryHit toggleHit;
      toggleHit.rect = cell;
      toggleHit.rect.InflateRect(DPI_SCALE(2), 0);
      toggleHit.toggle = static_cast<int>(r);
      m_glossaryHits.push_back(std::move(toggleHit));
      lastRowBottom = y + lineHeight;
      y = lastRowBottom + rowGap;
      continue;
    }
    // 折叠摘要只占一行；需要展开时行尾留给 "..." 和固定一列的三角按钮。
    const int rowBudget =
        std::max(1, usableWidth - (needToggle ? toggleReserve : 0));
    float dotsWidth = 0, dotsHeight = 0;
    if (needToggle)
      measure(L"...", &dotsWidth, &dotsHeight);
    const int dotsWidthPx =
        needToggle ? std::max(1, static_cast<int>(std::ceil(dotsWidth))) : 0;
    const int textLimit = padx + rowBudget - dotsWidthPx;
    bool lineFull = false;
    // 折叠摘要一行尽量显示完整：放得下就全部显示（不出现三角按钮），
    // 放不下时截到行尾文字预算并在行尾补 "..."，行尾固定一列画三角按钮。
    auto placeSummaryPart = [&](const std::wstring& part, float width,
                                uint32_t color, bool clickable,
                                const std::wstring& commit) {
      if (lineFull || part.empty())
        return;
      const int fullWidth = std::max(1, static_cast<int>(std::ceil(width)));
      std::wstring piece = part;
      float pieceWidth = width;
      if (x + fullWidth > textLimit) {
        const int remain = textLimit - x;
        if (remain <= 0) {
          lineFull = true;
          return;
        }
        // 整个词放不下：按字符测量截取能放下的前缀；可点击词仍提交完整单词。
        size_t lo = 1, hi = part.size(), best = 0;
        while (lo <= hi) {
          const size_t mid = lo + (hi - lo) / 2;
          size_t end = std::min(part.size(), mid);
          if (end < part.size() && part[end - 1] >= 0xD800 &&
              part[end - 1] <= 0xDBFF && part[end] >= 0xDC00 &&
              part[end] <= 0xDFFF)
            --end;
          if (end == 0) {
            lo = mid + 1;
            continue;
          }
          float cw = 0, ch = 0;
          if (measure(part.substr(0, end), &cw, &ch) &&
              cw <= static_cast<float>(remain)) {
            best = end;
            lo = mid + 1;
          } else {
            hi = mid - 1;
          }
        }
        if (best == 0) {
          lineFull = true;
          return;
        }
        piece = part.substr(0, best);
        float ch = 0;
        measure(piece, &pieceWidth, &ch);
        lineFull = true;
      }
      const int w = std::max(1, static_cast<int>(std::ceil(pieceWidth)));
      const int visible = std::max(1, std::min(w, textLimit - x));
      CRect rect(base.left + x, areaTop + pady + y,
                 base.left + x + visible, areaTop + pady + y + lineHeight);
      GlossaryDrawItem item;
      item.rect = rect;
      item.text = piece;
      item.color = color;
      item.clickable = clickable;
      m_glossaryDrawItems.push_back(std::move(item));
      if (clickable) {
        CRect hitRect = rect;
        hitRect.InflateRect(std::max(1, DPI_SCALE(1)), 0);
        GlossaryHit spanHit;
        spanHit.rect = hitRect;
        spanHit.commit = commit;
        spanHit.toggle = -1;
        m_glossaryHits.push_back(std::move(spanHit));
      }
      x += w;
    };
    placeSummaryPart(prefixes[r], prefixWidths[r], prefixDrawColor, false, L"");
    for (const auto& span : contentSpans) {
      float sw = 0, sh = 0;
      measure(span.text, &sw, &sh);
      const bool clickable = span.clickable && !span.commit.empty();
      const uint32_t color = clickable ? clickColor : glossTextColor;
      placeSummaryPart(span.text, sw, color, clickable, span.commit);
    }
    if (needToggle) {
      const int dotsLeft = padx + rowBudget - dotsWidthPx;
      if (dotsWidthPx > 0) {
        GlossaryDrawItem dots;
        dots.rect = CRect(base.left + dotsLeft, areaTop + pady + y,
                          base.left + dotsLeft + dotsWidthPx,
                          areaTop + pady + y + lineHeight);
        dots.text = L"...";
        dots.color = glossTextColor;
        m_glossaryDrawItems.push_back(std::move(dots));
      }
      const int cellLeft = padx + usableWidth - toggleCellWidth;
      CRect cell(base.left + cellLeft, areaTop + pady + y,
                 base.left + cellLeft + toggleCellWidth,
                 areaTop + pady + y + lineHeight);
      GlossaryDrawItem tri;
      tri.rect = cell;
      tri.color = clickColor;
      tri.glyph = 1;
      m_glossaryDrawItems.push_back(std::move(tri));
      GlossaryHit toggleHit;
      toggleHit.rect = cell;
      toggleHit.rect.InflateRect(DPI_SCALE(2), 0);
      toggleHit.toggle = static_cast<int>(r);
      m_glossaryHits.push_back(std::move(toggleHit));
    }
    lastRowBottom = y + lineHeight;
    y = lastRowBottom + rowGap;
  }
  const int contentHeight = pady + lastRowBottom + pady;
  // 展开全文后的学习区高度不超过工作区的 40%，超出部分用滚轮滚动查看。
  int capHeight = 0;
  if (m_glossaryExpanded >= 0) {
    RECT workArea{};
    HMONITOR mon = MonitorFromRect(&m_inputPos, MONITOR_DEFAULTTONEAREST);
    MONITORINFO info{};
    info.cbSize = sizeof(info);
    if (mon && GetMonitorInfo(mon, &info))
      workArea = info.rcWork;
    const int workHeight = workArea.bottom - workArea.top;
    if (workHeight > 0)
      capHeight =
          std::max(1, static_cast<int>(std::floor(workHeight * 0.40)));
  }
  int visibleHeight = contentHeight;
  if (capHeight > 0 && visibleHeight > capHeight)
    visibleHeight = capHeight;
  m_glossaryMaxScroll = std::max(0, contentHeight - visibleHeight);
  m_glossaryScroll =
      std::max(0, std::min(m_glossaryScroll, m_glossaryMaxScroll));
  if (m_glossaryScroll > 0) {
    for (auto& item : m_glossaryDrawItems)
      item.rect.OffsetRect(0, -m_glossaryScroll);
    for (auto& hit : m_glossaryHits)
      hit.rect.OffsetRect(0, -m_glossaryScroll);
  }
  if (m_glossaryMaxScroll > 0) {
    const int trackTop = areaTop + pady;
    const int trackBottom = areaTop + visibleHeight - pady;
    const int trackHeight = std::max(1, trackBottom - trackTop);
    m_glossaryScrollbarTrack = CRect(sbLeft, trackTop, sbRight, trackBottom);
    int thumbHeight = static_cast<int>(std::lround(
        static_cast<double>(trackHeight) * visibleHeight / contentHeight));
    thumbHeight = std::max(scrollbarWidth, thumbHeight);
    thumbHeight = std::min(trackHeight, thumbHeight);
    const int thumbTop =
        trackTop + static_cast<int>(std::lround(
                       static_cast<double>(trackHeight - thumbHeight) *
                       m_glossaryScroll / m_glossaryMaxScroll));
    m_glossaryScrollbarThumb =
        CRect(sbLeft, thumbTop, sbRight, thumbTop + thumbHeight);
  }
  const int areaHeight = visibleHeight;
  m_glossaryArea = CRect(base.left, areaTop, base.left + targetWidth,
                         areaTop + areaHeight);
  m_glossaryDivider = CRect(base.left, areaTop, base.left + targetWidth,
                            areaTop + dividerHeight);
  const int deltaWidth = targetWidth - currentWidth;
  if (deltaWidth > 0) {
    m_layout->GetContentSize().cx += deltaWidth;
    m_layout->GetContentRect().right += deltaWidth;
  }
  m_layout->GetContentSize().cy += areaHeight;
  m_layout->GetContentRect().bottom += areaHeight;
  m_glossaryScrollStep = std::max(1, (lineHeight + lineGap) * 3);
  m_glossaryHasArea = true;
}

void WeaselPanel::_DrawGlossaryText(const wstring& text,
                                    const CRect& rect,
                                    uint32_t color) {
  if (text.empty() || !m_glossaryFormat || !m_pD2D ||
      !m_pD2D->m_pWriteFactory)
    return;
  ComPtr<IDWriteTextLayout> layout;
  HRESULT hr = m_pD2D->m_pWriteFactory->CreateTextLayout(
      text.c_str(), static_cast<UINT32>(text.size()), m_glossaryFormat.Get(),
      static_cast<float>(std::max(1, rect.Width())),
      static_cast<float>(std::max(1, rect.Height())),
      reinterpret_cast<IDWriteTextLayout**>(layout.GetAddressOf()));
  if (FAILED(hr) || !layout)
    return;
  m_pD2D->DrawTextLayout(layout, static_cast<float>(rect.left),
                         static_cast<float>(rect.top), color);
}

// glyph: 1=朝下的三角（可点击展开）；2=朝上的三角（已展开，可点击收起）。
void WeaselPanel::_DrawGlossaryGlyph(int glyph,
                                     const CRect& rect,
                                     uint32_t color) {
  if ((glyph != 1 && glyph != 2) || !m_pD2D || !m_pD2D->dc ||
      !m_pD2D->d2Factory || !m_pD2D->m_pBrush)
    return;
  const int glyphWidth = std::max(
      DPI_SCALE(9),
      static_cast<int>(
          std::lround(DPI_SCALE(m_glossaryConfig.font_size * 1.10f))));
  const int glyphHeight = std::max(
      DPI_SCALE(6),
      static_cast<int>(
          std::lround(DPI_SCALE(m_glossaryConfig.font_size * 0.65f))));
  const float w = static_cast<float>(
      std::max(2, std::min(glyphWidth, rect.Width() - DPI_SCALE(4))));
  const float h = static_cast<float>(
      std::max(2, std::min(glyphHeight, rect.Height() - DPI_SCALE(2))));
  const float cx =
      (static_cast<float>(rect.left) + static_cast<float>(rect.right)) / 2.0f;
  const float cy =
      (static_cast<float>(rect.top) + static_cast<float>(rect.bottom)) / 2.0f;
  const float halfW = w / 2.0f;
  const float halfH = h / 2.0f;
  const D2D1_POINT_2F p1 = glyph == 1
                               ? D2D1::Point2F(cx - halfW, cy - halfH)
                               : D2D1::Point2F(cx - halfW, cy + halfH);
  const D2D1_POINT_2F p2 = glyph == 1
                               ? D2D1::Point2F(cx + halfW, cy - halfH)
                               : D2D1::Point2F(cx + halfW, cy + halfH);
  const D2D1_POINT_2F p3 = glyph == 1 ? D2D1::Point2F(cx, cy + halfH)
                                      : D2D1::Point2F(cx, cy - halfH);
  ComPtr<ID2D1PathGeometry> geometry;
  if (FAILED(
          m_pD2D->d2Factory->CreatePathGeometry(geometry.GetAddressOf())))
    return;
  ComPtr<ID2D1GeometrySink> sink;
  if (FAILED(geometry->Open(sink.GetAddressOf())))
    return;
  sink->SetFillMode(D2D1_FILL_MODE_WINDING);
  sink->BeginFigure(p1, D2D1_FIGURE_BEGIN_FILLED);
  sink->AddLine(p2);
  sink->AddLine(p3);
  sink->EndFigure(D2D1_FIGURE_END_CLOSED);
  if (FAILED(sink->Close()))
    return;
  m_pD2D->SetBrushColor(color);
  m_pD2D->dc->FillGeometry(geometry.Get(), m_pD2D->m_pBrush.Get());
}

void WeaselPanel::_DrawGlossary() {
  if (!m_glossaryHasArea || !m_pD2D || !m_pD2D->dc)
    return;
  const uint32_t customBackground =
      GlossaryBackgroundColor(m_glossaryConfig.background);
  if (customBackground) {
    IsToRoundStruct roundInfo;
    roundInfo.IsTopLeftNeedToRound = false;
    roundInfo.IsTopRightNeedToRound = false;
    _HighlightRect(m_glossaryArea, 0, 0, customBackground, 0, 0, roundInfo);
  } else if (COLORNOTTRANSPARENT(m_style.border_color)) {
    m_pD2D->SetBrushColor(m_style.border_color);
    m_pD2D->dc->FillRectangle(
        D2D1::RectF(static_cast<float>(m_glossaryDivider.left),
                    static_cast<float>(m_glossaryDivider.top),
                    static_cast<float>(m_glossaryDivider.right),
                    static_cast<float>(m_glossaryDivider.bottom)),
        m_pD2D->m_pBrush.Get());
  }
  m_pD2D->dc->PushAxisAlignedClip(
      D2D1::RectF(static_cast<float>(m_glossaryArea.left),
                  static_cast<float>(m_glossaryArea.top),
                  static_cast<float>(m_glossaryArea.right),
                  static_cast<float>(m_glossaryArea.bottom)),
      D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
  for (const auto& item : m_glossaryDrawItems) {
    if (item.glyph != 0)
      _DrawGlossaryGlyph(item.glyph, item.rect, item.color);
    else
      _DrawGlossaryText(item.text, item.rect, item.color);
  }
  if (m_glossaryMaxScroll > 0 && m_pD2D->m_pBrush) {
    const uint32_t labelColor = GlossaryColorOr(
        m_style.label_text_color,
        GlossaryColorOr(m_style.text_color, 0xff000000));
    const uint32_t commentColor =
        GlossaryColorOr(m_style.comment_text_color, labelColor);
    const uint32_t trackColor = HALF_ALPHA_COLOR(labelColor);
    if (COLORNOTTRANSPARENT(trackColor)) {
      m_pD2D->SetBrushColor(trackColor);
      m_pD2D->dc->FillRectangle(
          D2D1::RectF(static_cast<float>(m_glossaryScrollbarTrack.left),
                      static_cast<float>(m_glossaryScrollbarTrack.top),
                      static_cast<float>(m_glossaryScrollbarTrack.right),
                      static_cast<float>(m_glossaryScrollbarTrack.bottom)),
          m_pD2D->m_pBrush.Get());
    }
    m_pD2D->SetBrushColor(commentColor);
    m_pD2D->dc->FillRectangle(
        D2D1::RectF(static_cast<float>(m_glossaryScrollbarThumb.left),
                    static_cast<float>(m_glossaryScrollbarThumb.top),
                    static_cast<float>(m_glossaryScrollbarThumb.right),
                    static_cast<float>(m_glossaryScrollbarThumb.bottom)),
        m_pD2D->m_pBrush.Get());
  }
  m_pD2D->dc->PopAxisAlignedClip();
}

bool WeaselPanel::_WenquxingHitTest(CPoint pt,
                                    std::wstring* commit,
                                    int* toggleIndex) {
  if (commit)
    commit->clear();
  if (toggleIndex)
    *toggleIndex = -1;
  if (!m_wenquxingHasArea || !m_wenquxingArea.PtInRect(pt))
    return false;
  for (const auto& hit : m_wenquxingHits) {
    if (!hit.rect.PtInRect(pt))
      continue;
    if (hit.toggle >= 0) {
      if (toggleIndex)
        *toggleIndex = hit.toggle;
      return true;
    }
    if (commit)
      *commit = hit.commit;
    return true;
  }
  return false;
}

void WeaselPanel::_PrepareWenquxing() {
  m_wenquxingDrawItems.clear();
  m_wenquxingHits.clear();
  m_wenquxingFormat.Reset();
  m_wenquxingWrapFormat.Reset();
  m_wenquxingEntries.clear();
  m_wenquxingAll.clear();
  m_wenquxingHasArea = false;
  m_wenquxingMaxScroll = 0;
  m_wenquxingScrollStep = 0;
  m_wenquxingScrollbarTrack.SetRectEmpty();
  m_wenquxingScrollbarThumb.SetRectEmpty();
  // n44：keepRotation=true 只收起展开/滚动，保留「。」轮换位置与签名。
  // 候选列表短暂清空（keyup 触发的 hide_candidates/count=0 瞬态）不是新的
  // 输入，不能把轮换位置清零，否则每次「。」后都会回到第一条。
  auto resetState = [this](bool keepRotation) {
    m_wenquxingExpanded = -1;
    m_wenquxingScroll = 0;
    m_wenquxingMaxScroll = 0;
    if (!keepRotation) {
      m_wenquxingRotation = 0;
      m_wenquxingSignature.clear();
    }
  };
  if (!m_layout || !m_pD2D || !m_pD2D->m_pWriteFactory) {
    weasel::bamboo::DiagLog(L"wxdiag: prepare reset reason=no-layout");
    resetState(false);
    return;
  }
  m_wenquxingConfig = m_extConfig.Get().wenquxing;
  m_wenquxingConfig.Sanitize();
  // 竖排文字/全屏布局由各自排版器控制整窗几何；词条区只在普通候选窗启用。
  if (!m_wenquxingConfig.enabled || hide_candidates ||
      m_candidateCount <= 0 || m_glossaryHasArea ||
      m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT ||
      m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN ||
      IS_FULLSCREENLAYOUT(m_style)) {
    weasel::bamboo::DiagLog(
        L"wxdiag: prepare reset reason=disabled enabled=" +
        std::to_wstring(m_wenquxingConfig.enabled ? 1 : 0) + L" hide=" +
        std::to_wstring(hide_candidates ? 1 : 0) + L" count=" +
        std::to_wstring(m_candidateCount) + L" gloss=" +
        std::to_wstring(m_glossaryHasArea ? 1 : 0) + L" layout=" +
        std::to_wstring(m_style.layout_type) + L" rot=" +
        std::to_wstring(m_wenquxingRotation));
    const bool transient =
        m_wenquxingConfig.enabled && !m_glossaryHasArea &&
        m_style.layout_type != UIStyle::LAYOUT_VERTICAL_TEXT &&
        m_style.layout_type != UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN &&
        !IS_FULLSCREENLAYOUT(m_style) &&
        (hide_candidates || m_candidateCount <= 0);
    resetState(transient);
    return;
  }

  std::vector<std::wstring> candidates;
  candidates.reserve(static_cast<size_t>(m_candidateCount));
  for (int i = 0;
       i < m_candidateCount &&
       i < static_cast<int>(m_ctx.cinfo.candies.size());
       ++i)
    candidates.push_back(m_ctx.cinfo.candies[static_cast<size_t>(i)].str);
  // n42：保留全部命中（不按 max_rows 截断），「。」轮换与「，」上屏首条都按
  // 全部命中计算：total>=3 时轮换；total==2 时上屏下一条；total<2 时「，」上屏
  // 唯一一条，「。」交给输入法当普通句号。显示仍只取从 rotation 起的 max_rows 条。
  std::vector<bamboo::WenquxingEntry> all =
      bamboo::BuildWenquxingEntriesAll(candidates, m_ctx.cinfo.highlighted,
                                       m_wenquxingConfig, 6);
  if (all.empty()) {
    weasel::bamboo::DiagLog(L"wxdiag: prepare reset reason=no-hits count=" +
                            std::to_wstring(candidates.size()));
    resetState(false);
    return;
  }

  // 候选、高亮或配置变化后收起已展开项并回到顶部。
  std::wstring signature;
  signature.reserve(256);
  signature += std::to_wstring(m_ctx.cinfo.highlighted);
  for (const auto& c : candidates) {
    signature += L'\x1f';
    signature += c;
  }
  signature += L'\x1f';
  signature += m_wenquxingConfig.enabled_packs;
  auto addNumber = [&signature](int value) {
    signature += L'|';
    signature += std::to_wstring(value);
  };
  addNumber(m_wenquxingConfig.max_rows);
  addNumber(m_wenquxingConfig.max_chars);
  addNumber(m_wenquxingConfig.min_title_len);
  addNumber(m_wenquxingConfig.min_seg_len);
  addNumber(m_wenquxingConfig.font_size);
  addNumber(m_wenquxingConfig.min_width);
  addNumber(m_wenquxingConfig.max_width);
  addNumber(m_wenquxingConfig.continuous ? 1 : 0);
  addNumber(m_wenquxingConfig.show_source ? 1 : 0);
  signature += L'|';
  signature += m_wenquxingConfig.background;
  if (signature != m_wenquxingSignature) {
    std::wstring first = candidates.empty() ? L"" : candidates[0].substr(0, 12);
    weasel::bamboo::DiagLog(
        L"wxdiag: sig change hl=" + std::to_wstring(m_ctx.cinfo.highlighted) +
        L" cands=" + std::to_wstring(candidates.size()) + L" total=" +
        std::to_wstring(all.size()) + L" rot=" +
        std::to_wstring(m_wenquxingRotation) + L" first=" + first);
    m_wenquxingSignature = signature;
    m_wenquxingExpanded = -1;
    m_wenquxingScroll = 0;
    m_wenquxingRotation = 0;
  }
  const size_t total = all.size();
  if (m_wenquxingRotation >= total)
    m_wenquxingRotation = 0;
  const size_t visible =
      std::min(total, static_cast<size_t>(std::max(1, m_wenquxingConfig.max_rows)));
  m_wenquxingEntries.clear();
  m_wenquxingEntries.reserve(visible);
  for (size_t i = 0; i < visible; ++i)
    m_wenquxingEntries.push_back(all[(m_wenquxingRotation + i) % total]);
  m_wenquxingAll = std::move(all);
  if (m_wenquxingExpanded >= static_cast<int>(m_wenquxingEntries.size()))
    m_wenquxingExpanded = -1;

  m_wenquxingFormat = m_pD2D->GetOrCreateTextFormat(
      m_style.font_face, m_wenquxingConfig.font_size,
      DWRITE_WORD_WRAPPING_NO_WRAP);
  m_wenquxingWrapFormat = m_pD2D->GetOrCreateTextFormat(
      m_style.font_face, m_wenquxingConfig.font_size,
      DWRITE_WORD_WRAPPING_WRAP);
  if (!m_wenquxingFormat || !m_wenquxingWrapFormat) {
    resetState(false);
    return;
  }

  auto measure = [this](const std::wstring& text, float* width,
                        float* height) -> bool {
    *width = 0;
    *height = 0;
    if (text.empty() || !m_wenquxingFormat || !m_pD2D ||
        !m_pD2D->m_pWriteFactory)
      return false;
    ComPtr<IDWriteTextLayout> layout;
    HRESULT hr = m_pD2D->m_pWriteFactory->CreateTextLayout(
        text.c_str(), static_cast<UINT32>(text.size()),
        m_wenquxingFormat.Get(), 100000.0f, 1000.0f,
        reinterpret_cast<IDWriteTextLayout**>(layout.GetAddressOf()));
    if (FAILED(hr) || !layout)
      return false;
    DWRITE_TEXT_METRICS metrics{};
    if (FAILED(layout->GetMetrics(&metrics)))
      return false;
    *width = metrics.widthIncludingTrailingWhitespace;
    *height = metrics.height;
    return true;
  };
  auto measureWrapped = [this](const std::wstring& text, int width,
                               float* outHeight) -> bool {
    *outHeight = 0;
    if (text.empty() || !m_wenquxingWrapFormat || !m_pD2D ||
        !m_pD2D->m_pWriteFactory)
      return false;
    ComPtr<IDWriteTextLayout> layout;
    HRESULT hr = m_pD2D->m_pWriteFactory->CreateTextLayout(
        text.c_str(), static_cast<UINT32>(text.size()),
        m_wenquxingWrapFormat.Get(), static_cast<float>(std::max(1, width)),
        100000.0f,
        reinterpret_cast<IDWriteTextLayout**>(layout.GetAddressOf()));
    if (FAILED(hr) || !layout)
      return false;
    DWRITE_TEXT_METRICS metrics{};
    if (FAILED(layout->GetMetrics(&metrics)))
      return false;
    *outHeight = metrics.height;
    return true;
  };

  const int padx = std::max(8, DPI_SCALE(10));
  const int pady = std::max(6, DPI_SCALE(8));
  const int rowGap = std::max(4, DPI_SCALE(6));
  const int lineGap = std::max(1, DPI_SCALE(2));
  const int dividerHeight = std::max(1, DPI_SCALE(1));
  const int scrollbarWidth = std::max(5, DPI_SCALE(6));
  const int scrollbarGap = std::max(3, DPI_SCALE(4));
  const int tokenGap = std::max(2, DPI_SCALE(4));

  const uint32_t textColor =
      GlossaryColorOr(m_style.text_color, 0xff000000);
  const uint32_t labelColor =
      GlossaryColorOr(m_style.label_text_color, textColor);
  const uint32_t candidateColor =
      GlossaryColorOr(m_style.candidate_text_color, textColor);
  const uint32_t commentColor =
      GlossaryColorOr(m_style.comment_text_color, labelColor);

  auto brief = [](const std::wstring& full, int maxChars,
                  bool* truncated) -> std::wstring {
    *truncated = false;
    std::wstring one;
    one.reserve(full.size());
    for (size_t i = 0; i < full.size(); ++i) {
      const wchar_t c = full[i];
      if (c == L'\r') {
        if (i + 1 < full.size() && full[i + 1] == L'\n')
          continue;
        one += L' ';
      } else if (c == L'\n') {
        one += L' ';
      } else {
        one += c;
      }
    }
    size_t a = 0, b = one.size();
    while (a < b && std::iswspace(one[a]))
      ++a;
    while (b > a && std::iswspace(one[b - 1]))
      --b;
    one = one.substr(a, b - a);
    if (static_cast<int>(one.size()) > maxChars) {
      *truncated = true;
      one.resize(static_cast<size_t>(maxChars));
      if (!one.empty() && one.back() >= 0xD800 && one.back() <= 0xDBFF)
        one.pop_back();
      one += L'\u2026';
    }
    return one;
  };

  struct Token {
    std::wstring text;
    float width = 0;
    float height = 0;
    uint32_t color = 0;
    bool clickable = false;
    bool underline = false;
    std::wstring commit;
    int toggle = -1;
  };
  struct Row {
    std::vector<Token> tokens;
    std::wstring full;
    std::wstring key;
    float naturalWidth = 0;
  };
  std::vector<Row> rows;
  rows.reserve(m_wenquxingEntries.size());
  int lineHeight = 0;
  int naturalWidth = 0;
  for (size_t i = 0; i < m_wenquxingEntries.size(); ++i) {
    const auto& e = m_wenquxingEntries[i];
    Row row;
    row.full = e.text;
    row.key = e.key;
    auto addToken = [&row, &measure, &lineHeight](std::wstring text,
                                                  uint32_t color,
                                                  bool clickable,
                                                  bool underline,
                                                  const std::wstring& commit,
                                                  int toggle) {
      Token t;
      float w = 0, h = 0;
      measure(text, &w, &h);
      t.text = std::move(text);
      t.width = w;
      t.height = h;
      t.color = color;
      t.clickable = clickable;
      t.underline = underline;
      t.commit = commit;
      t.toggle = toggle;
      lineHeight = std::max(lineHeight, static_cast<int>(std::ceil(h)));
      row.tokens.push_back(std::move(t));
    };
    std::wstring number;
    if (i < 20)
      number += static_cast<wchar_t>(0x2460 + i);
    else
      number += std::to_wstring(i + 1);
    addToken(number, commentColor, false, false, L"", -1);
    bool truncated = false;
    const std::wstring summary =
        brief(e.text, m_wenquxingConfig.max_chars, &truncated);
    addToken(L"\u3014" + summary + L"\u3015", textColor, true, false, e.text,
             -1);
    if (truncated) {
      const bool expanded = m_wenquxingExpanded == static_cast<int>(i);
      addToken(expanded ? L"收起" : L"展开全文", candidateColor, true, true,
               L"", static_cast<int>(i));
    }
    if (m_wenquxingConfig.show_source) {
      const std::wstring source =
          e.pack_title.empty() ? e.pack_id : e.pack_title;
      if (!source.empty())
        addToken(source, labelColor, false, false, L"", -1);
    }
    float natural = 0;
    for (const auto& t : row.tokens)
      natural += t.width + tokenGap;
    if (!row.tokens.empty())
      natural -= tokenGap;
    row.naturalWidth = natural;
    naturalWidth =
        std::max(naturalWidth, static_cast<int>(std::ceil(natural)) + padx * 2);
    rows.push_back(std::move(row));
  }
  if (lineHeight <= 0) {
    resetState(false);
    return;
  }
  lineHeight += std::max(1, DPI_SCALE(1));

  const CRect base = m_layout->GetContentRect();
  const int currentWidth = base.Width();
  if (currentWidth <= 0) {
    resetState(false);
    return;
  }
  const int minWidth =
      std::max(currentWidth, DPI_SCALE(m_wenquxingConfig.min_width));
  const int maxWidth =
      std::max(minWidth, DPI_SCALE(m_wenquxingConfig.max_width));
  const int targetWidth =
      std::max(currentWidth,
               std::min(maxWidth, std::max(minWidth, naturalWidth)));
  const int textLeft = base.left + padx;
  const int sbRight =
      base.left + targetWidth - std::max(4, DPI_SCALE(6));
  const int sbLeft = sbRight - scrollbarWidth;
  int usableWidth = std::max(1, targetWidth - padx * 2);
  if (m_wenquxingExpanded >= 0)
    usableWidth = std::max(40, sbLeft - scrollbarGap - textLeft);

  const int areaTop = base.bottom;
  const int contentTop = areaTop + pady;
  int y = 0;
  int lastBottom = 0;
  const int rowAdvance = lineHeight + lineGap;
  int x = 0;
  auto placeChunk = [&](const std::wstring& part, int w, uint32_t color,
                        bool clickable, bool underline,
                        const std::wstring& commit, int toggle) {
    if (x > 0 && x + w > usableWidth) {
      x = 0;
      y += rowAdvance;
    }
    const int drawWidth = std::min(w, usableWidth);
    CRect rect(textLeft + x, contentTop + y, textLeft + x + drawWidth,
               contentTop + y + lineHeight);
    WenquxingDrawItem item;
    item.rect = rect;
    item.text = part;
    item.color = color;
    item.clickable = clickable;
    item.underline = underline && clickable;
    m_wenquxingDrawItems.push_back(std::move(item));
    if (clickable) {
      CRect hitRect = rect;
      hitRect.InflateRect(std::max(1, DPI_SCALE(1)), 0);
      WenquxingHit hit;
      hit.rect = hitRect;
      hit.commit = commit;
      hit.toggle = toggle;
      m_wenquxingHits.push_back(std::move(hit));
    }
    x += w;
  };
  auto placeToken = [&](const Token& t) {
    const int fullWidth =
        std::max(1, static_cast<int>(std::ceil(t.width)));
    if (fullWidth <= usableWidth) {
      placeChunk(t.text, fullWidth, t.color, t.clickable, t.underline,
                 t.commit, t.toggle);
      return;
    }
    // 单个 token 超过可用宽度：按字符测量切块，各块保持同一点击语义。
    size_t offset = 0;
    while (offset < t.text.size()) {
      size_t remaining = t.text.size() - offset;
      size_t lo = 1, hi = remaining, best = 1;
      while (lo <= hi) {
        size_t mid = lo + (hi - lo) / 2;
        size_t end = offset + mid;
        if (end < t.text.size() && t.text[end - 1] >= 0xD800 &&
            t.text[end - 1] <= 0xDBFF && t.text[end] >= 0xDC00 &&
            t.text[end] <= 0xDFFF)
          --end;
        if (end <= offset) {
          lo = mid + 1;
          continue;
        }
        float cw = 0, ch = 0;
        if (measure(t.text.substr(offset, end - offset), &cw, &ch) &&
            cw <= static_cast<float>(usableWidth)) {
          best = end - offset;
          lo = mid + 1;
        } else {
          hi = mid - 1;
        }
      }
      std::wstring piece = t.text.substr(offset, best);
      float pw = 0, ph = 0;
      measure(piece, &pw, &ph);
      placeChunk(piece, std::max(1, static_cast<int>(std::ceil(pw))),
                 t.color, t.clickable, t.underline, t.commit, t.toggle);
      offset += best;
    }
  };

  for (size_t r = 0; r < rows.size(); ++r) {
    x = 0;
    for (size_t k = 0; k < rows[r].tokens.size(); ++k) {
      if (k > 0)
        x += tokenGap;
      placeToken(rows[r].tokens[k]);
    }
    lastBottom = y + lineHeight;
    if (m_wenquxingExpanded == static_cast<int>(r)) {
      // 展开全文另起一行，保留换行并高亮命中的候选词。
      y = lastBottom + lineGap;
      float fullHeight = 0;
      if (measureWrapped(rows[r].full, usableWidth, &fullHeight) &&
          fullHeight > 0) {
        const int hh = static_cast<int>(std::ceil(fullHeight));
        CRect rect(textLeft, contentTop + y, textLeft + usableWidth,
                   contentTop + y + hh);
        WenquxingDrawItem item;
        item.rect = rect;
        item.text = rows[r].full;
        item.color = textColor;
        item.clickable = true;
        item.wrap = true;
        item.highlightKey = rows[r].key;
        item.highlightColor = candidateColor;
        m_wenquxingDrawItems.push_back(std::move(item));
        WenquxingHit hit;
        hit.rect = rect;
        hit.commit = rows[r].full;
        m_wenquxingHits.push_back(std::move(hit));
        lastBottom = y + hh;
      }
    }
    y = lastBottom + rowGap;
  }

  const int contentHeight = pady + lastBottom + pady;
  int capHeight = 0;
  if (m_wenquxingExpanded >= 0) {
    RECT workArea{};
    HMONITOR mon = MonitorFromRect(&m_inputPos, MONITOR_DEFAULTTONEAREST);
    MONITORINFO info{};
    info.cbSize = sizeof(info);
    if (mon && GetMonitorInfo(mon, &info))
      workArea = info.rcWork;
    const int workHeight = workArea.bottom - workArea.top;
    if (workHeight > 0)
      capHeight =
          std::max(1, static_cast<int>(std::floor(workHeight * 0.40)));
  }
  int visibleHeight = contentHeight;
  if (capHeight > 0 && visibleHeight > capHeight)
    visibleHeight = capHeight;
  m_wenquxingMaxScroll = std::max(0, contentHeight - visibleHeight);
  m_wenquxingScroll =
      std::max(0, std::min(m_wenquxingScroll, m_wenquxingMaxScroll));
  if (m_wenquxingScroll > 0) {
    for (auto& item : m_wenquxingDrawItems)
      item.rect.OffsetRect(0, -m_wenquxingScroll);
    for (auto& hit : m_wenquxingHits)
      hit.rect.OffsetRect(0, -m_wenquxingScroll);
  }
  if (m_wenquxingMaxScroll > 0) {
    const int trackTop = areaTop + pady;
    const int trackBottom = areaTop + visibleHeight - pady;
    const int trackHeight = std::max(1, trackBottom - trackTop);
    m_wenquxingScrollbarTrack = CRect(sbLeft, trackTop, sbRight, trackBottom);
    int thumbHeight = static_cast<int>(std::lround(
        static_cast<double>(trackHeight) * visibleHeight / contentHeight));
    thumbHeight = std::max(scrollbarWidth, thumbHeight);
    thumbHeight = std::min(trackHeight, thumbHeight);
    const int thumbTop =
        trackTop + static_cast<int>(std::lround(
                       static_cast<double>(trackHeight - thumbHeight) *
                       m_wenquxingScroll / m_wenquxingMaxScroll));
    m_wenquxingScrollbarThumb =
        CRect(sbLeft, thumbTop, sbRight, thumbTop + thumbHeight);
  }

  const int deltaWidth = targetWidth - currentWidth;
  if (deltaWidth > 0) {
    m_layout->GetContentSize().cx += deltaWidth;
    m_layout->GetContentRect().right += deltaWidth;
  }
  m_layout->GetContentSize().cy += visibleHeight;
  m_layout->GetContentRect().bottom += visibleHeight;
  m_wenquxingArea =
      CRect(base.left, areaTop, base.left + targetWidth,
            areaTop + visibleHeight);
  m_wenquxingDivider = CRect(base.left, areaTop, base.left + targetWidth,
                             areaTop + dividerHeight);
  m_wenquxingScrollStep = std::max(1, rowAdvance * 3);
  m_wenquxingHasArea = true;
}

// n42：文曲星「，」「。」键（对齐安卓版 WenquxingTips.consumeKeyText 的口径）：
//   「，」：上屏当前显示的第一条（与 max_rows 无关，按全部命中去重排序）。
//   「。」：全部命中数 <2 → 不接管（当普通句号交给 Rime）；==2 → 上屏第二条；
//          >=3 → 循环左移一位（只重绘轮换，不上屏）。
// 上屏后回到未轮换状态；轮换时收起已展开项并回到顶部。
bool WeaselPanel::HandleWenquxingPunctuation(wchar_t ch) {
  if (ch != L',' && ch != L'.')
    return false;
  weasel::bamboo::DiagLog(
      std::wstring(L"wxdiag: key ") + ch + L" total=" +
      std::to_wstring(m_wenquxingAll.size()) + L" entries=" +
      std::to_wstring(m_wenquxingEntries.size()) + L" rot=" +
      std::to_wstring(m_wenquxingRotation) + L" expanded=" +
      std::to_wstring(m_wenquxingExpanded) + L" hwnd=" +
      std::to_wstring(m_hWnd ? 1 : 0) + L" visible=" +
      std::to_wstring((m_hWnd && IsWindowVisible(m_hWnd)) ? 1 : 0) +
      L" area=" + std::to_wstring(m_wenquxingHasArea ? 1 : 0));
  // n43：上屏后候选窗会被隐藏/销毁，但面板里还留着上一次文曲星的命中与
  // 列表（OnDestroy 以前只清了 signature）。没有在显示的文曲星词条区时
  // 「，」「。」必须原样交回 Rime，不能吃掉标点或上屏过期词条。
  if (!m_wenquxingHasArea || m_wenquxingEntries.empty())
    return false;
  if (!m_glossaryCallback || m_wenquxingAll.empty() ||
      m_wenquxingEntries.empty())
    return false;
  const size_t total = m_wenquxingAll.size();
  const size_t head = m_wenquxingRotation % total;
  auto commitAt = [this](size_t index) {
    const size_t n = m_wenquxingAll.size();
    if (n == 0)
      return;
    const std::wstring word = m_wenquxingAll[index % n].text;
    weasel::bamboo::DiagLog(L"wxdiag: commit index=" +
                            std::to_wstring(index % n) + L" n=" +
                            std::to_wstring(n));
    m_wenquxingRotation = 0;
    m_wenquxingExpanded = -1;
    m_wenquxingScroll = 0;
    Refresh();
    if (m_glossaryCallback)
      m_glossaryCallback(word, m_wenquxingConfig.continuous);
  };
  if (ch == L',') {
    commitAt(head);
    return true;
  }
  if (total < 2)
    return false;
  if (total == 2) {
    commitAt(head + 1);
    return true;
  }
  m_wenquxingRotation = (head + 1) % total;
  weasel::bamboo::DiagLog(L"wxdiag: rotated to " +
                          std::to_wstring(m_wenquxingRotation) + L"/" +
                          std::to_wstring(total));
  m_wenquxingExpanded = -1;
  m_wenquxingScroll = 0;
  Refresh();
  weasel::bamboo::DiagLog(
      L"wxdiag: after refresh rot=" + std::to_wstring(m_wenquxingRotation) +
      L" entries=" + std::to_wstring(m_wenquxingEntries.size()) +
      L" hwnd=" + std::to_wstring(m_hWnd ? 1 : 0));
  return true;
}

void WeaselPanel::_DrawWenquxingText(const wstring& text,
                                     const CRect& rect,
                                     uint32_t color,
                                     bool underline) {
  if (text.empty() || !m_wenquxingFormat || !m_pD2D ||
      !m_pD2D->m_pWriteFactory)
    return;
  ComPtr<IDWriteTextLayout> layout;
  HRESULT hr = m_pD2D->m_pWriteFactory->CreateTextLayout(
      text.c_str(), static_cast<UINT32>(text.size()),
      m_wenquxingFormat.Get(), static_cast<float>(std::max(1, rect.Width())),
      static_cast<float>(std::max(1, rect.Height())),
      reinterpret_cast<IDWriteTextLayout**>(layout.GetAddressOf()));
  if (FAILED(hr) || !layout)
    return;
  m_pD2D->DrawTextLayout(layout, static_cast<float>(rect.left),
                         static_cast<float>(rect.top), color);
  if (underline && m_pD2D->dc && m_pD2D->m_pBrush) {
    const float thickness =
        std::max(1.0f, m_pD2D->m_dpiScaleLayout * 1.0f);
    const float uy = static_cast<float>(rect.bottom) - thickness -
                     m_pD2D->m_dpiScaleLayout * 2.5f;
    m_pD2D->SetBrushColor(color);
    m_pD2D->dc->FillRectangle(
        D2D1::RectF(static_cast<float>(rect.left), uy,
                    static_cast<float>(rect.right), uy + thickness),
        m_pD2D->m_pBrush.Get());
  }
}

void WeaselPanel::_DrawWenquxingWrapped(const CRect& rect,
                                        const wstring& text,
                                        uint32_t color,
                                        const wstring& highlight,
                                        uint32_t highlightColor) {
  if (text.empty() || !m_wenquxingWrapFormat || !m_pD2D ||
      !m_pD2D->m_pWriteFactory || !m_pD2D->dc)
    return;
  ComPtr<IDWriteTextLayout> layout;
  HRESULT hr = m_pD2D->m_pWriteFactory->CreateTextLayout(
      text.c_str(), static_cast<UINT32>(text.size()),
      m_wenquxingWrapFormat.Get(),
      static_cast<float>(std::max(1, rect.Width())),
      static_cast<float>(std::max(1, rect.Height())),
      reinterpret_cast<IDWriteTextLayout**>(layout.GetAddressOf()));
  if (FAILED(hr) || !layout)
    return;
  m_pD2D->DrawTextLayout(layout, static_cast<float>(rect.left),
                         static_cast<float>(rect.top), color);
  if (highlight.empty() || highlightColor == 0)
    return;
  const float left = static_cast<float>(rect.left);
  const float top = static_cast<float>(rect.top);
  size_t pos = 0;
  while ((pos = text.find(highlight, pos)) != std::wstring::npos) {
    UINT32 count = 0;
    layout->HitTestTextRange(static_cast<UINT32>(pos),
                             static_cast<UINT32>(highlight.size()), 0, 0,
                             nullptr, 0, &count);
    if (count > 0) {
      std::vector<DWRITE_HIT_TEST_METRICS> metrics(count);
      UINT32 actual = 0;
      if (SUCCEEDED(layout->HitTestTextRange(
              static_cast<UINT32>(pos),
              static_cast<UINT32>(highlight.size()), 0, 0, metrics.data(),
              count, &actual))) {
        for (UINT32 i = 0; i < actual; ++i) {
          const DWRITE_HIT_TEST_METRICS& m = metrics[i];
          D2D1_RECT_F clip = D2D1::RectF(
              left + m.left - 1.0f, top + m.top - 1.0f,
              left + m.left + m.width + 1.0f,
              top + m.top + m.height + 1.0f);
          m_pD2D->dc->PushAxisAlignedClip(
              clip, D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
          m_pD2D->DrawTextLayout(layout, left, top, highlightColor);
          m_pD2D->dc->PopAxisAlignedClip();
        }
      }
    }
    pos += highlight.size();
  }
}

void WeaselPanel::_DrawWenquxing() {
  if (!m_wenquxingHasArea || !m_pD2D || !m_pD2D->dc)
    return;
  const uint32_t customBackground =
      GlossaryBackgroundColor(m_wenquxingConfig.background);
  if (customBackground) {
    IsToRoundStruct roundInfo;
    roundInfo.IsTopLeftNeedToRound = false;
    roundInfo.IsTopRightNeedToRound = false;
    _HighlightRect(m_wenquxingArea, 0, 0, customBackground, 0, 0, roundInfo);
  } else if (COLORNOTTRANSPARENT(m_style.border_color)) {
    m_pD2D->SetBrushColor(m_style.border_color);
    m_pD2D->dc->FillRectangle(
        D2D1::RectF(static_cast<float>(m_wenquxingDivider.left),
                    static_cast<float>(m_wenquxingDivider.top),
                    static_cast<float>(m_wenquxingDivider.right),
                    static_cast<float>(m_wenquxingDivider.bottom)),
        m_pD2D->m_pBrush.Get());
  }
  m_pD2D->dc->PushAxisAlignedClip(
      D2D1::RectF(static_cast<float>(m_wenquxingArea.left),
                  static_cast<float>(m_wenquxingArea.top),
                  static_cast<float>(m_wenquxingArea.right),
                  static_cast<float>(m_wenquxingArea.bottom)),
      D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
  for (const auto& item : m_wenquxingDrawItems) {
    if (item.wrap) {
      _DrawWenquxingWrapped(item.rect, item.text, item.color,
                            item.highlightKey, item.highlightColor);
    } else {
      _DrawWenquxingText(item.text, item.rect, item.color, item.underline);
    }
  }
  if (m_wenquxingMaxScroll > 0 && m_pD2D->m_pBrush) {
    const uint32_t labelColor = GlossaryColorOr(
        m_style.label_text_color,
        GlossaryColorOr(m_style.text_color, 0xff000000));
    const uint32_t commentColor =
        GlossaryColorOr(m_style.comment_text_color, labelColor);
    const uint32_t trackColor = HALF_ALPHA_COLOR(
        labelColor);
    if (COLORNOTTRANSPARENT(trackColor)) {
      m_pD2D->SetBrushColor(trackColor);
      m_pD2D->dc->FillRectangle(
          D2D1::RectF(static_cast<float>(m_wenquxingScrollbarTrack.left),
                      static_cast<float>(m_wenquxingScrollbarTrack.top),
                      static_cast<float>(m_wenquxingScrollbarTrack.right),
                      static_cast<float>(m_wenquxingScrollbarTrack.bottom)),
          m_pD2D->m_pBrush.Get());
    }
    m_pD2D->SetBrushColor(commentColor);
    m_pD2D->dc->FillRectangle(
        D2D1::RectF(static_cast<float>(m_wenquxingScrollbarThumb.left),
                    static_cast<float>(m_wenquxingScrollbarThumb.top),
                    static_cast<float>(m_wenquxingScrollbarThumb.right),
                    static_cast<float>(m_wenquxingScrollbarThumb.bottom)),
        m_pD2D->m_pBrush.Get());
  }
  m_pD2D->dc->PopAxisAlignedClip();
}

bool WeaselPanel::_DrawPreedit(const Text& text, bool isPreedit) {
  bool drawn = false;
  wstring const& t = text.str;
  PtTextFormat& pTextFormat = m_pD2D->pPreeditFormat;

  if (!t.empty()) {
    const TextRange& range = m_layout->GetPreeditRange();
    if (range.start < range.end) {
      auto before_str = t.substr(0, range.start);
      auto hilited_str = t.substr(range.start, range.end - range.start);
      auto after_str = t.substr(range.end);

      // Use precomputed rectangles - make copies when we need to modify them
      CRect rc_before = isPreedit ? m_layout->GetPreeditBeforeRect()
                                  : m_layout->GetAuxBeforeRect();
      CRect rc_hi = isPreedit ? m_layout->GetPreeditHiliteRect()
                              : m_layout->GetAuxHiliteRect();
      CRect rc_after = isPreedit ? m_layout->GetPreeditAfterRect()
                                 : m_layout->GetAuxAfterRect();

      // Apply m_istorepos offset if needed
      if (m_istorepos) {
        int offsetY = isPreedit ? m_offsety_preedit : m_offsety_aux;
        rc_before.OffsetRect(0, offsetY);
        rc_hi.OffsetRect(0, offsetY);
        rc_after.OffsetRect(0, offsetY);
      }

      // Use DPI_SCALE macro for consistency with other code
      auto padx = DPI_SCALE(m_style.hilite_padding_x);
      auto pady = DPI_SCALE(m_style.hilite_padding_y);

      if (range.start > 0 && !rc_before.IsRectNull()) {
        _TextOut(rc_before, before_str, before_str.length(), m_style.text_color,
                 pTextFormat);
      }
      if (!rc_hi.IsRectNull()) {
        // zzz[yyy]
        CRect rc_hib = rc_hi;
        rc_hib.InflateRect(padx, pady);
        const IsToRoundStruct& roundInfo = m_layout->GetTextRoundInfo();
        _HighlightRect(rc_hib, DPI_SCALE(m_style.round_corner),
                       DPI_SCALE(m_style.border), m_style.hilited_back_color,
                       m_style.hilited_shadow_color, 0, roundInfo);
        _TextOut(rc_hi, hilited_str, hilited_str.length(),
                 m_style.hilited_text_color, pTextFormat);
      }
      if (range.end < static_cast<int>(t.length()) && !rc_after.IsRectNull()) {
        // zzz[yyy]xxx
        _TextOut(rc_after, after_str, after_str.length(), m_style.text_color,
                 pTextFormat);
      }
    } else {
      // No highlighted text, use the base rectangle from layout
      CRect rcText =
          isPreedit ? m_layout->GetPreeditRect() : m_layout->GetAuxiliaryRect();

      // Apply m_istorepos offset if needed
      if (m_istorepos) {
        int offsetY = isPreedit ? m_offsety_preedit : m_offsety_aux;
        rcText.OffsetRect(0, offsetY);
      }

      _TextOut(rcText, t.c_str(), t.length(), m_style.text_color, pTextFormat);
    }
    if (m_candidateCount && !m_style.inline_preedit &&
        COLORNOTTRANSPARENT(m_style.prevpage_color) &&
        COLORNOTTRANSPARENT(m_style.nextpage_color)) {
      const std::wstring pre = L"<";
      const std::wstring next = L">";
      CRect prc = m_layout->GetPrepageRect();
      if (m_istorepos)
        prc.OffsetRect(0, m_offsety_preedit);
      // clickable color / disabled color
      int color =
          m_ctx.cinfo.currentPage ? m_style.prevpage_color : m_style.text_color;
      _TextOut(prc, pre.c_str(), pre.length(), color, pTextFormat);

      CRect nrc = m_layout->GetNextpageRect();
      if (m_istorepos)
        nrc.OffsetRect(0, m_offsety_preedit);
      // clickable color / disabled color
      color = m_ctx.cinfo.is_last_page ? m_style.text_color
                                       : m_style.nextpage_color;
      _TextOut(nrc, next.c_str(), next.length(), color, pTextFormat);
    }
    drawn = true;
  }
  return drawn;
}

CRect WeaselPanel::_GetInflatedCandRect(int i) {
  CRect rc;
  if (!m_layout || i < 0 || i >= m_candidateCount ||
      i >= MAX_CANDIDATES_COUNT) {
    rc.SetRectEmpty();
    return rc;
  }
  rc = m_layout->GetCandidateRect(i);
  if (m_istorepos)
    rc.OffsetRect(0, m_offsetys[i]);
  const auto padx = DPI_SCALE(m_style.hilite_padding_x);
  const auto pady = DPI_SCALE(m_style.hilite_padding_y);
  rc.InflateRect(padx, pady);
  return rc;
}

bool WeaselPanel::_DrawCandidates() {
  bool drawn = false;
  if (m_candidateCount <= 0)
    return false;
  const int highlighted = (m_ctx.cinfo.highlighted >= 0 &&
                           m_ctx.cinfo.highlighted < m_candidateCount)
                              ? m_ctx.cinfo.highlighted
                              : -1;
  const vector<Text>& candidates(m_ctx.cinfo.candies);
  const vector<Text>& comments(m_ctx.cinfo.comments);
  const vector<Text>& labels(m_ctx.cinfo.labels);
  PtTextFormat& txtFormat = m_pD2D->pTextFormat;
  PtTextFormat& labeltxtFormat = m_pD2D->pLabelFormat;
  PtTextFormat& commenttxtFormat = m_pD2D->pCommentFormat;
  auto padx = DPI_SCALE(m_style.hilite_padding_x);
  auto pady = DPI_SCALE(m_style.hilite_padding_y);
  const auto hilitefunc = [&](int i, uint32_t back_color, uint32_t shadow_color,
                              uint32_t border_color, uint32_t border = 0) {
    auto rect = _GetInflatedCandRect(i);
    const IsToRoundStruct& roundInfo = m_layout->GetRoundInfo(i);
    _HighlightRect(rect, DPI_SCALE(m_style.round_corner), DPI_SCALE(border),
                   back_color, shadow_color, border_color, roundInfo);
  };
  for (auto i = 0; i < m_candidateCount; i++) {
    if (i == m_hoverIndex)
      continue;
    bool hilited = (i == highlighted);
    int shadow_color = hilited ? m_style.hilited_candidate_shadow_color
                               : m_style.candidate_shadow_color;
    if (COLORNOTTRANSPARENT(shadow_color))
      hilitefunc(i, 0, shadow_color, 0);
    drawn = true;
  }
  if (m_hoverIndex >= 0 && m_hoverIndex < m_candidateCount) {
    hilitefunc(m_hoverIndex,
               HALF_ALPHA_COLOR(m_style.hilited_candidate_back_color),
               HALF_ALPHA_COLOR(m_style.hilited_candidate_shadow_color),
               HALF_ALPHA_COLOR(m_style.hilited_candidate_border_color));
  }
  // draw highlighted background and text
  const auto drawText = [&](int i, const vector<Text>& texts, int color,
                            PtTextFormat& textFormat, CRect rc) {
    if (i < 0 || i >= (int)texts.size())
      return;
    const auto& text = texts[i].str;
    if (COLORTRANSPARENT(color) || rc.IsRectNull() || text.empty() ||
        !textFormat.Get())
      return;
    if (m_istorepos)
      rc.OffsetRect(0, m_offsetys[i]);
    _TextOut(rc, text, text.length(), color, textFormat);
  };
  for (auto i = 0; i < m_candidateCount; i++) {
    bool hilited = (i == highlighted);
    int label_text_color =
        hilited ? m_style.hilited_label_text_color : m_style.label_text_color;
    int candidate_text_color = hilited ? m_style.hilited_candidate_text_color
                                       : m_style.candidate_text_color;
    int comment_text_color = hilited ? m_style.hilited_comment_text_color
                                     : m_style.comment_text_color;
    int back_color = hilited ? m_style.hilited_candidate_back_color
                             : m_style.candidate_back_color;
    int border_color = hilited ? m_style.hilited_candidate_border_color
                               : m_style.candidate_border_color;
    hilitefunc(i, back_color, 0, border_color, m_style.border);
    if (i >= 0 && i < (int)labels.size()) {
      auto rc = m_layout->GetCandidateLabelRect(i);
      auto label = FormatCandidateLabel(labels[i].str,
                                        m_style.label_text_format.c_str());
      if (!COLORTRANSPARENT(label_text_color) && !rc.IsRectNull() &&
          !label.empty() && labeltxtFormat.Get()) {
        if (m_istorepos)
          rc.OffsetRect(0, m_offsetys[i]);
        _TextOut(rc, label, label.length(), label_text_color, labeltxtFormat);
      }
    }
    drawText(i, candidates, candidate_text_color, txtFormat,
             m_layout->GetCandidateTextRect(i));
    drawText(i, comments, comment_text_color, commenttxtFormat,
             m_layout->GetCandidateCommentRect(i));
    drawn = true;
  }
  // draw highlight mark
  if (COLORNOTTRANSPARENT(m_style.hilited_mark_color) && highlighted >= 0) {
    CRect rc = _GetInflatedCandRect(highlighted);
    if (!m_style.mark_text.empty()) {
      int vgap =
          m_layout->mark_height ? (rc.Height() - m_layout->mark_height) / 2 : 0;
      int hgap =
          m_layout->mark_width ? (rc.Width() - m_layout->mark_width) / 2 : 0;
      CRect hlRc;
      if (m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT ||
          m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN)
        hlRc = CRect(rc.left + hgap, rc.top + pady,
                     rc.left + hgap + m_layout->mark_width,
                     rc.top + pady + m_layout->mark_height);
      else
        hlRc = CRect(rc.left + padx, rc.top + vgap,
                     rc.left + padx + m_layout->mark_width, rc.bottom - vgap);
      _TextOut(hlRc, m_style.mark_text.c_str(), m_style.mark_text.length(),
               m_style.hilited_mark_color, txtFormat);
    } else {
      int height = MIN(rc.Height() - pady * 2,
                       rc.Height() - DPI_SCALE(m_style.round_corner) * 2);
      int width = MIN(rc.Width() - padx * 2,
                      rc.Width() - DPI_SCALE(m_style.round_corner) * 2);
      width = MIN(width, static_cast<int>(rc.Width() * 0.618));
      height = MIN(height, static_cast<int>(rc.Height() * 0.618));
      if (m_bar_scale != 1.0f) {
        width = static_cast<int>(width * m_bar_scale);
        height = static_cast<int>(height * m_bar_scale);
      }

      CRect mkrc;
      int mark_radius;
      if (m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT ||
          m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN) {
        int x = rc.left + (rc.Width() - width) / 2;
        mkrc = CRect(x, rc.top, x + width, rc.top + m_layout->mark_height);
        mark_radius = mkrc.Height() / 2;
      } else {
        int y = rc.top + (rc.Height() - height) / 2;
        mkrc = CRect(rc.left, y, rc.left + m_layout->mark_width, y + height);
        mark_radius = mkrc.Width() / 2;
      }
      IsToRoundStruct roundInfo;
      _HighlightRect(mkrc, mark_radius, 0, m_style.hilited_mark_color, 0, 0,
                     roundInfo);
    }
  }
  return drawn;
}

void WeaselPanel::_TextOut(CRect& rc,
                           const wstring& text,
                           size_t cch,
                           uint32_t color,
                           PtTextFormat& pTextFormat) {
  if (!pTextFormat.Get() || !m_pD2D || !m_pD2D->m_pWriteFactory)
    return;
  m_pD2D->SetBrushColor(color);

  ComPtr<IDWriteTextLayout> pTextLayout;
  HRESULT hr = m_pD2D->m_pWriteFactory->CreateTextLayout(
      text.c_str(), cch, pTextFormat.Get(), rc.Width(), rc.Height(),
      reinterpret_cast<IDWriteTextLayout**>(pTextLayout.GetAddressOf()));
  if (FAILED(hr) || !pTextLayout)
    return;
  if (m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT ||
      m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN) {
    DWRITE_FLOW_DIRECTION flow = m_style.vertical_text_left_to_right
                                     ? DWRITE_FLOW_DIRECTION_LEFT_TO_RIGHT
                                     : DWRITE_FLOW_DIRECTION_RIGHT_TO_LEFT;
    pTextLayout->SetReadingDirection(DWRITE_READING_DIRECTION_TOP_TO_BOTTOM);
    pTextLayout->SetFlowDirection(flow);
  } else {
    pTextLayout->SetReadingDirection(DWRITE_READING_DIRECTION_LEFT_TO_RIGHT);
    pTextLayout->SetFlowDirection(DWRITE_FLOW_DIRECTION_TOP_TO_BOTTOM);
  }
  float offsetx = (float)rc.left;
  float offsety = (float)rc.top;

  DWRITE_OVERHANG_METRICS omt;
  pTextLayout->GetOverhangMetrics(&omt);
  if (m_style.layout_type != UIStyle::LAYOUT_VERTICAL_TEXT &&
      m_style.layout_type != UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN &&
      omt.left > 0)
    offsetx += omt.left;
  if ((m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT ||
       m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN) &&
      omt.top > 0)
    offsety += omt.top;

  m_pD2D->DrawTextLayout(pTextLayout, offsetx, offsety, color);
  // draw rectangle for debug
  // m_pD2D->dc->DrawRectangle(
  //     D2D1::RectF((float)rc.left, (float)rc.top, (float)rc.right,
  //                 (float)rc.bottom),
  //     m_pD2D->m_pBrush.Get(), 1.0f); // 1.0f is the border width
}

void WeaselPanel::_HighlightRect(const RECT& rect,
                                 float radius,
                                 uint32_t border,
                                 uint32_t back_color,
                                 uint32_t shadow_color,
                                 uint32_t border_color,
                                 const IsToRoundStruct& roundInfo) {
  if (roundInfo.Hemispherical)
    radius = DPI_SCALE(m_style.round_corner_ex) - DPI_SCALE(border) / 2.0f;
  // draw shadow
  if (COLORNOTTRANSPARENT(shadow_color) && DPI_SCALE(m_style.shadow_radius))
    m_pD2D->FillGeometry(rect, shadow_color, radius, roundInfo, true);
  // draw back color
  if (COLORNOTTRANSPARENT(back_color))
    m_pD2D->FillGeometry(rect, back_color, radius, roundInfo);
  // draw border
  if (COLORNOTTRANSPARENT(border_color) && border) {
    float hb = -(float)border / 2;
    ComPtr<ID2D1PathGeometry> pGeometry;
    HR(m_pD2D->CreateRoundedRectanglePath(rect, radius + hb, roundInfo,
                                          pGeometry));
    m_pD2D->SetBrushColor(border_color);
    m_pD2D->dc->DrawGeometry(pGeometry.Get(), m_pD2D->m_pBrush.Get(), border);
  }
}

void WeaselPanel::_Reposition(bool adj) {
  if (!m_layout || !m_hWnd || !m_pD2D || IsLoaderLockHeld())
    return;
  RECT rcWorkArea;
  memset(&rcWorkArea, 0, sizeof(rcWorkArea));
  HMONITOR hMonitor = MonitorFromRect(&m_inputPos, MONITOR_DEFAULTTONEAREST);
  if (hMonitor) {
    MONITORINFO info;
    info.cbSize = sizeof(MONITORINFO);
    if (GetMonitorInfo(hMonitor, &info)) {
      rcWorkArea = info.rcWork;
    }
    if (hMonitor != m_hMonitor) {
      m_hMonitor = hMonitor;
      m_redraw_by_monitor_change = true;
    }
  }
  CRect rcWindow;
  GetWindowRect(m_hWnd, &rcWindow);
  int width = rcWindow.Width();
  int height = rcWindow.Height();
  rcWorkArea.right -= width;
  rcWorkArea.bottom -= height;
  int x = m_inputPos.left;
  int y = m_inputPos.bottom;
  if (DPI_SCALE(m_style.shadow_radius)) {
    x -= (DPI_SCALE(m_style.shadow_offset_x) >= 0 ||
          COLORTRANSPARENT(m_style.shadow_color))
             ? m_layout->offsetX
             : (m_layout->offsetX / 2);
    if (adj)
      y -= (DPI_SCALE(m_style.shadow_offset_y) > 0 ||
            COLORTRANSPARENT(m_style.shadow_color))
               ? m_layout->offsetY
               : (m_layout->offsetY / 2);
  }
  if (m_style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT &&
      !m_style.vertical_text_left_to_right) {
    x += m_layout->offsetX - width;
    if (DPI_SCALE(m_style.shadow_offset_x) < 0)
      x += m_layout->offsetX;
  }
  if (adj)
    m_istorepos = false;
  if (x > rcWorkArea.right)
    x = rcWorkArea.right;
  if (x < rcWorkArea.left)
    x = rcWorkArea.left;
  if (y > rcWorkArea.bottom || m_sticky) {
    if (!m_sticky)
      m_sticky = true;
    y = m_inputPos.top - height - 6;
    if (DPI_SCALE(m_style.shadow_radius) &&
        DPI_SCALE(m_style.shadow_offset_y) > 0)
      y -= DPI_SCALE(m_style.shadow_offset_y);
    m_istorepos = (m_style.vertical_auto_reverse &&
                   m_style.layout_type == UIStyle::LAYOUT_VERTICAL);
    if (DPI_SCALE(m_style.shadow_radius) > 0)
      y += (DPI_SCALE(m_style.shadow_offset_y) < 0 ||
            COLORTRANSPARENT(m_style.shadow_color))
               ? m_layout->offsetY
               : (m_layout->offsetY / 2);
  }
  if (y < rcWorkArea.top)
    y = rcWorkArea.top;
  m_inputPos.bottom = y;
  SetWindowPos(m_hWnd, HWND_TOPMOST, x, y, 0, 0,
               SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOREDRAW);
}

static HBITMAP CopyDCToBitmap(HDC hDC, LPRECT lpRect) {
  if (!hDC || !lpRect || IsRectEmpty(lpRect))
    return NULL;
  int nWidth = lpRect->right - lpRect->left;
  int nHeight = lpRect->bottom - lpRect->top;
  HDC hMemDC = CreateCompatibleDC(hDC);
  if (!hMemDC)
    return NULL;
  HBITMAP hBitmap = CreateCompatibleBitmap(hDC, nWidth, nHeight);
  if (!hBitmap) {
    DeleteDC(hMemDC);
    return NULL;
  }
  HBITMAP hOldBitmap = (HBITMAP)SelectObject(hMemDC, hBitmap);
  StretchBlt(hMemDC, 0, 0, nWidth, nHeight, hDC, lpRect->left, lpRect->top,
             nWidth, nHeight, SRCCOPY);
  SelectObject(hMemDC, hOldBitmap);
  DeleteDC(hMemDC);
  return hBitmap;
}

void WeaselPanel::_CaptureRect(CRect& rect) {
  HDC ScreenDC = ::GetDC(NULL);
  RECT rc_screen = rect;
  ::MapWindowPoints(m_hWnd, HWND_DESKTOP, reinterpret_cast<LPPOINT>(&rc_screen),
                    2);
  // capture input window
  if (::OpenClipboard(m_hWnd)) {
    HBITMAP bmp = CopyDCToBitmap(ScreenDC, &rc_screen);
    EmptyClipboard();
    HANDLE result = SetClipboardData(CF_BITMAP, bmp);
    CloseClipboard();
    if (!result && bmp) {
      DeleteObject(bmp);
    }
  }
  ::ReleaseDC(NULL, ScreenDC);
}

void WeaselPanel::OnDestroy() {
  // ensure timers are cleared and then reset state
  _ClearTimers();
  if (GetCapture() == m_hWnd)
    ReleaseCapture();

  m_hoverIndex = -1;
  m_layout.reset();
  ++m_layoutGeneration;
  // The next HWND starts with a small placeholder size.
  m_refreshPending = false;
  m_lastWindowWidth = -1;
  m_lastWindowHeight = -1;
  m_sticky = false;
  m_dragging = false;
  m_wenquxingExpanded = -1;
  m_wenquxingScroll = 0;
  m_wenquxingMaxScroll = 0;
  m_wenquxingScrollStep = 0;
  m_wenquxingSignature.clear();
  m_wenquxingAll.clear();
  m_wenquxingEntries.clear();
  m_wenquxingRotation = 0;
  m_glossaryExpanded = -1;
  m_glossaryScroll = 0;
  m_glossaryMaxScroll = 0;
  m_glossaryScrollStep = 0;
  m_glossarySignature.clear();
}

HRESULT WeaselPanel::OnScroll(UINT uMsg, WPARAM wParam, LPARAM lParam) {
  if (m_preview_mode)
    return 0;
  int delta = GET_WHEEL_DELTA_WPARAM(wParam);
  // Wheel routing is decided by where the pointer is. When the desktop is
  // locked the cursor cannot be queried, but WM_MOUSEWHEEL still carries the
  // pointer's screen position in lParam, so fall back to that.
  POINT scrollPoint{};
  if (GetCursorPos(&scrollPoint)) {
    ScreenToClient(m_hWnd, &scrollPoint);
  } else {
    scrollPoint.x = GET_X_LPARAM(lParam);
    scrollPoint.y = GET_Y_LPARAM(lParam);
    ScreenToClient(m_hWnd, &scrollPoint);
  }
  if (m_glossaryHasArea && m_glossaryExpanded >= 0 &&
      m_glossaryMaxScroll > 0) {
    if (m_glossaryArea.PtInRect(CPoint(scrollPoint))) {
      if (delta != 0) {
        const int notches = std::max(1, std::abs(delta) / WHEEL_DELTA);
        const int amount = std::max(1, m_glossaryScrollStep) * notches;
        const int next = m_glossaryScroll + (delta < 0 ? amount : -amount);
        m_glossaryScroll =
            std::max(0, std::min(m_glossaryMaxScroll, next));
        Refresh();
      }
      return 0;
    }
  }
  if (m_wenquxingHasArea && m_wenquxingExpanded >= 0 &&
      m_wenquxingMaxScroll > 0) {
    if (m_wenquxingArea.PtInRect(CPoint(scrollPoint))) {
      if (delta != 0) {
        const int notches = std::max(1, std::abs(delta) / WHEEL_DELTA);
        const int amount = std::max(1, m_wenquxingScrollStep) * notches;
        const int next = m_wenquxingScroll + (delta < 0 ? amount : -amount);
        m_wenquxingScroll =
            std::max(0, std::min(m_wenquxingMaxScroll, next));
        Refresh();
      }
      return 0;
    }
  }
  if (m_uiCallback && delta != 0) {
    bool scroll_down = delta < 0;
    m_uiCallback(NULL, NULL, NULL, &scroll_down);
  }
  return 0;
}

LRESULT WeaselPanel::OnMouseMove(UINT uMsg, WPARAM wParam, LPARAM lParam) {
  if (m_preview_mode) {
    if (m_dragging) {
      POINT point{};
      GetCursorPos(&point);
      const int dx = point.x - m_drag_start.x;
      const int dy = point.y - m_drag_start.y;
      SetWindowPos(m_hWnd, nullptr, m_drag_window.left + dx,
                   m_drag_window.top + dy, 0, 0,
                   SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
    }
    return 0;
  }
  if (m_style.hover_type == UIStyle::NONE)
    return 0;
  CPoint point(GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam));
  bool hovered = false;
  bool hover_index_change = false;
  CPoint ptScreen = point;
  ClientToScreen(m_hWnd, &ptScreen);
  if (ptScreen == m_lastCursorPos)
    return 0;
  m_lastCursorPos = ptScreen;
  for (int i = 0; i < m_candidateCount; i++) {
    CRect rect = _GetInflatedCandRect(i);
    if (rect.PtInRect(point)) {
      hovered = true;
      if (i != m_ctx.cinfo.highlighted) {
        if (m_style.hover_type == UIStyle::HoverType::HILITE) {
          if (m_uiCallback) {
            size_t hover_index = i;
            m_uiCallback(nullptr, &hover_index, nullptr, nullptr);
          }
        } else if (m_hoverIndex != i) {
          m_hoverIndex = i;
          hover_index_change = true;
        }
      } else if (m_style.hover_type == UIStyle::HoverType::SEMI_HILITE &&
                 m_hoverIndex != -1) {
        m_hoverIndex = -1;
        hover_index_change = true;
      }
    }
  }
  if (!hovered && m_hoverIndex >= 0) {
    m_hoverIndex = -1;
    hover_index_change = true;
  }
  if (hover_index_change)
    RedrawWindow();
  return 0;
}

LRESULT WeaselPanel::OnMouseActive(UINT uMsg, WPARAM wParam, LPARAM lParam) {
  return MA_NOACTIVATE;
}

LRESULT WeaselPanel::OnLeftClickUp(UINT uMsg, WPARAM wParam, LPARAM lParam) {
  if (m_preview_mode) {
    if (m_dragging) {
      m_dragging = false;
      ReleaseCapture();
      // A click without a drag reattaches the preview to its parent dialog.
      POINT point{};
      GetCursorPos(&point);
      const int dx = point.x - m_drag_start.x;
      const int dy = point.y - m_drag_start.y;
      const int cx = GetSystemMetrics(SM_CXDRAG);
      const int cy = GetSystemMetrics(SM_CYDRAG);
      if (dx > -cx && dx < cx && dy > -cy && dy < cy) {
        m_preview_detached = false;
        RepositionPreview();
      }
    }
    return 0;
  }
  CPoint point(GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam));
  std::wstring glossaryCommit;
  int glossaryToggle = -1;
  if (_GlossaryHitTest(point, &glossaryCommit, &glossaryToggle)) {
    m_bar_scale = 1.0f;
    m_clickTimer = 0;
    ::KillTimer(m_hWnd, AUTOREV_TIMER);
    if (glossaryToggle >= 0) {
      m_glossaryExpanded = (m_glossaryExpanded == glossaryToggle)
                               ? -1
                               : glossaryToggle;
      m_glossaryScroll = 0;
      Refresh();
      return 0;
    }
    if (m_glossaryCallback && !glossaryCommit.empty())
      m_glossaryCallback(glossaryCommit, m_glossaryConfig.continuous);
    return 0;
  }
  std::wstring wenquxingCommit;
  int wenquxingToggle = -1;
  if (_WenquxingHitTest(point, &wenquxingCommit, &wenquxingToggle)) {
    m_bar_scale = 1.0f;
    m_clickTimer = 0;
    ::KillTimer(m_hWnd, AUTOREV_TIMER);
    if (wenquxingToggle >= 0) {
      m_wenquxingExpanded = (m_wenquxingExpanded == wenquxingToggle)
                                 ? -1
                                 : wenquxingToggle;
      m_wenquxingScroll = 0;
      Refresh();
      return 0;
    }
    if (m_glossaryCallback && !wenquxingCommit.empty()) {
      m_glossaryCallback(wenquxingCommit, m_wenquxingConfig.continuous);
      return 0;
    }
  }
  if (hide_candidates || m_candidateCount <= 0)
    return 0;
  const int highlighted = (m_ctx.cinfo.highlighted >= 0 &&
                           m_ctx.cinfo.highlighted < m_candidateCount)
                              ? m_ctx.cinfo.highlighted
                              : -1;
  if (highlighted < 0)
    return 0;
  ::KillTimer(m_hWnd, AUTOREV_TIMER);
  m_bar_scale = 1.0;
  m_clickTimer = 0;

  auto rect = _GetInflatedCandRect(highlighted);
  if (rect.PtInRect(point)) {
    size_t i = (size_t)highlighted;
    if (m_uiCallback) {
      m_uiCallback(&i, nullptr, nullptr, nullptr);
      if (!m_status.composing)
        DestroyWindow();
    }
  } else {
    RedrawWindow();
  }
  return 0;
}

LRESULT WeaselPanel::OnLeftClickDown(UINT uMsg, WPARAM wParam, LPARAM lParam) {
  if (m_preview_mode) {
    GetCursorPos(&m_drag_start);
    GetWindowRect(m_hWnd, &m_drag_window);
    m_dragging = true;
    m_preview_detached = true;
    SetCapture(m_hWnd);
    return 0;
  }
  CPoint point(GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam));
  if (m_glossaryHasArea && _GlossaryHitTest(point, nullptr)) {
    // 词块和普通候选不重叠；这里只吞掉按下，上屏统一在鼠标抬起时做一次。
    m_bar_scale = 1.0f;
    m_clickTimer = 0;
    return 0;
  }
  if (m_wenquxingHasArea && _WenquxingHitTest(point, nullptr, nullptr)) {
    m_bar_scale = 1.0f;
    m_clickTimer = 0;
    return 0;
  }
  if (hide_candidates || m_candidateCount <= 0)
    return 0;
  const int highlighted = (m_ctx.cinfo.highlighted >= 0 &&
                           m_ctx.cinfo.highlighted < m_candidateCount)
                              ? m_ctx.cinfo.highlighted
                              : -1;
  auto padx = DPI_SCALE(m_style.hilite_padding_x);
  auto pady = DPI_SCALE(m_style.hilite_padding_y);
  // capture
  if (m_style.click_to_capture) {
    CRect rcw;
    GetClientRect(m_hWnd, &rcw);
    auto recth = highlighted >= 0 ? _GetInflatedCandRect(highlighted) : CRect();
    if (recth.PtInRect(point))
      _CaptureRect(recth);
    else {
      CRect crc(rcw);
      // if shadow_color transparent, decrease the capture rectangle size
      if (COLORTRANSPARENT(m_style.shadow_color) &&
          DPI_SCALE(m_style.shadow_radius) != 0) {
        int shadow_gap =
            (m_style.shadow_offset_x == 0 && m_style.shadow_offset_y == 0)
                ? 2 * DPI_SCALE(m_style.shadow_radius)
                : DPI_SCALE(m_style.shadow_radius) +
                      DPI_SCALE(m_style.shadow_radius) / 2;
        int ofx = padx + abs(DPI_SCALE(m_style.shadow_offset_x)) + shadow_gap >
                          abs(DPI_SCALE(m_style.margin_x))
                      ? padx + abs(DPI_SCALE(m_style.shadow_offset_x)) +
                            shadow_gap - abs(DPI_SCALE(m_style.margin_x))
                      : 0;
        int ofy = pady + abs(DPI_SCALE(m_style.shadow_offset_y)) + shadow_gap >
                          abs(DPI_SCALE(m_style.margin_y))
                      ? pady + abs(DPI_SCALE(m_style.shadow_offset_y)) +
                            shadow_gap - abs(DPI_SCALE(m_style.margin_y))
                      : 0;
        crc.DeflateRect(m_layout->offsetX - ofx, m_layout->offsetY - ofy);
      }
      _CaptureRect(crc);
    }
  }
  // page buttons, and click to select
  {
    if (!m_style.inline_preedit && m_candidateCount != 0 &&
        COLORNOTTRANSPARENT(m_style.prevpage_color) &&
        COLORNOTTRANSPARENT(m_style.nextpage_color)) {
      // click prepage
      if (m_ctx.cinfo.currentPage != 0) {
        CRect prc = m_layout->GetPrepageRect();
        if (m_istorepos)
          prc.OffsetRect(0, m_offsety_preedit);
        if (prc.PtInRect(point)) {
          bool nextPage = false;
          if (m_uiCallback)
            m_uiCallback(NULL, NULL, &nextPage, NULL);
          return 0;
        }
      }
      // click nextpage
      if (!m_ctx.cinfo.is_last_page) {
        CRect prc = m_layout->GetNextpageRect();
        if (m_istorepos)
          prc.OffsetRect(0, m_offsety_preedit);
        if (prc.PtInRect(point)) {
          bool nextPage = true;
          if (m_uiCallback)
            m_uiCallback(NULL, NULL, &nextPage, NULL);
          return 0;
        }
      }
    }
    // select by click relative actions
    for (size_t i = 0; i < m_candidateCount && i < MAX_CANDIDATES_COUNT; ++i) {
      auto rect = _GetInflatedCandRect(i);
      if (rect.PtInRect(point)) {
        m_bar_scale = 0.8f;
        //  modify highlighted
        if (i != m_ctx.cinfo.highlighted) {
          if (m_uiCallback)
            m_uiCallback(NULL, &i, NULL, NULL);
        } else {
          RedrawWindow();
        }
        m_clickTimer = ::SetTimer(m_hWnd, AUTOREV_TIMER, 1000, NULL);
        return 0;
      }
    }
  }
  return 0;
}

LRESULT CALLBACK WeaselPanel::WindowProc(HWND hwnd,
                                         UINT uMsg,
                                         WPARAM wParam,
                                         LPARAM lParam) {
  if (uMsg == WM_NCCREATE) {
    auto self = static_cast<WeaselPanel*>(
        reinterpret_cast<LPCREATESTRUCT>(lParam)->lpCreateParams);
    SetWindowLongPtr(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
  }
  auto self =
      reinterpret_cast<WeaselPanel*>(GetWindowLongPtr(hwnd, GWLP_USERDATA));
  if (self)
    return self->MsgHandler(hwnd, uMsg, wParam, lParam);
  return DefWindowProc(hwnd, uMsg, wParam, lParam);
}

LRESULT WeaselPanel::MsgHandler(HWND hwnd,
                                UINT uMsg,
                                WPARAM wParam,
                                LPARAM lParam) {
  switch (uMsg) {
    case WM_WEASEL_REFRESH:
      m_refreshPending = false;
      Refresh();
      return 0;
    case WM_PAINT:
      DoPaint();
      break;
    case WM_DESTROY:
      OnDestroy();
      return 0;
    case WM_NCDESTROY:
      SetWindowLongPtr(hwnd, GWLP_USERDATA, 0);
      return DefWindowProc(hwnd, uMsg, wParam, lParam);
    case WM_MOUSEMOVE:
      OnMouseMove(uMsg, wParam, lParam);
      break;
    case WM_MOUSEACTIVATE:
      return OnMouseActive(uMsg, wParam, lParam);
    case WM_MOUSEWHEEL:
      return OnScroll(uMsg, wParam, lParam);
    case WM_LBUTTONUP:
      return OnLeftClickUp(uMsg, wParam, lParam);
    case WM_LBUTTONDOWN:
      return OnLeftClickDown(uMsg, wParam, lParam);
    case WM_DPICHANGED:
      if (IsLoaderLockHeld())
        return 0;
      if (lParam) {
        const auto* rc = reinterpret_cast<const RECT*>(lParam);
        ::SetWindowPos(hwnd, nullptr, rc->left, rc->top, rc->right - rc->left,
                       rc->bottom - rc->top,
                       SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOREDRAW);
      }
      if (m_pD2D) {
        m_pD2D->InitDpiInfo();
        if (!m_style.font_face.empty())
          m_pD2D->InitDirectWriteResources();
      }
      Refresh();
      return 0;
    case WM_TIMER:
      if (wParam == AUTOREV_TIMER) {
        ::KillTimer(m_hWnd, AUTOREV_TIMER);
        m_clickTimer = 0;
        m_bar_scale = 1.0f;
        InvalidateRect(m_hWnd, nullptr, TRUE);
        return 0;
      } else if (wParam == AUTOHIDE_TIMER) {
        ::KillTimer(m_hWnd, AUTOHIDE_TIMER);
        m_autoHideTimer = 0;
        // hide the panel on auto-hide
        ShowWindow(SW_HIDE);
        return 0;
      }
  }
  return DefWindowProc(hwnd, uMsg, wParam, lParam);
}
