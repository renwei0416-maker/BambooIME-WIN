#pragma once
// BambooIME shared popup menu (language bar / tray).
//
// One table (BuildRows) defines labels, command ids, grouping and icon glyphs
// for both entry points:
//   * WeaselTSF LanguageBar.cpp  - owner-drawn Win32 popup (icons) + ITfMenu
//                                  fallback (labels only; ITfMenu has no icons)
//   * WeaselServer WeaselTrayIcon.cpp - owner-drawn tray popup
//
// The renderer only uses documented Win32 / GDI+ APIs and never re-implements
// menu tracking: commands are still dispatched by the system through
// TrackPopupMenuEx (TPM_RETURNCMD) so keyboard navigation, dismissal and
// foreground behaviour stay exactly those of a normal popup menu.

#include <windows.h>
#include <objidl.h>
#include <gdiplus.h>

#include <cmath>
#include <cstdint>
#include <deque>
#include <string>
#include <utility>
#include <vector>

#include <resource.h>

#pragma comment(lib, "gdiplus.lib")
#pragma comment(lib, "msimg32.lib")
#pragma comment(lib, "comctl32.lib")

namespace bamboo_menu {

// Row ids that are display-only. They are never handled as commands.
constexpr UINT kRowHeader = 40900;
constexpr UINT kRowInputStatus = 40901;
constexpr UINT kRowSchemaStatus = 40902;

enum Lang { LangHans = 0, LangHant = 1, LangEn = 2 };

enum class RowKind { Header, Status, Command, Separator };

// Linear icon glyphs drawn by DrawGlyph (16x16 design grid, no bitmaps).
enum class Icon {
  None,
  App,            // bamboo leaf - header
  Layers,         // scheme / schema
  Book,           // scheme tools
  Switch,         // toggle Chinese <-> English
  Theme,          // theme & colours (contrast)
  Candidate,      // candidate window style
  Voice,          // voice input (microphone)
  Settings,       // settings center (sliders)
  Folder,         // user data folder
  FolderLog,      // log folder
  FolderInstall,  // install folder
  Refresh,        // deploy
  Power,          // restart algorithm service
  Update,         // check for updates
  Info,           // about
  Exit,           // quit
  InputZh,        // "中" badge
  InputEn,        // "A" badge
  Screenshot,     // screenshot (camera frame)
};

struct MenuState {
  int lang = LangHans;
  bool ascii_mode = false;
  // The service was disabled by Rime maintenance mode. Display-only.
  bool disabled = false;
  std::wstring schema_name;
  std::wstring schema_id;
};

struct Row {
  RowKind kind = RowKind::Command;
  UINT id = 0;
  Icon icon = Icon::None;
  bool enabled = true;
  std::wstring text;
};

inline std::wstring TrimCopy(const std::wstring& s) {
  size_t b = 0, e = s.size();
  auto is_space = [](wchar_t c) {
    return c == L' ' || c == L'\t' || c == L'\r' || c == L'\n' || c == 0x3000;
  };
  while (b < e && is_space(s[b])) ++b;
  while (e > b && is_space(s[e - 1])) --e;
  return s.substr(b, e - b);
}

inline const wchar_t* Tr(int lang,
                         const wchar_t* hans,
                         const wchar_t* hant,
                         const wchar_t* en) {
  return lang == LangHant ? hant : (lang == LangEn ? en : hans);
}

inline Row MakeCommand(UINT id, Icon icon, const wchar_t* hans,
                       const wchar_t* hant, const wchar_t* en, int lang) {
  Row r;
  r.kind = RowKind::Command;
  r.id = id;
  r.icon = icon;
  r.enabled = true;
  r.text = Tr(lang, hans, hant, en);
  return r;
}

// The single source of truth for both menus.
// `state` carries the live values shown in the (disabled) status rows.
inline std::vector<Row> BuildRows(const MenuState& state) {
  const int lang = state.lang;
  std::vector<Row> rows;

  Row header;
  header.kind = RowKind::Header;
  header.id = kRowHeader;
  header.icon = Icon::App;
  header.enabled = false;
  header.text = Tr(lang, L"BambooIME 苍竹输入法", L"BambooIME 蒼竹輸入法",
                   L"BambooIME");
  rows.push_back(header);

  Row mode;
  mode.kind = RowKind::Status;
  mode.id = kRowInputStatus;
  mode.enabled = false;
  mode.icon = state.ascii_mode ? Icon::InputEn : Icon::InputZh;
  if (lang == LangHant)
    mode.text = state.ascii_mode ? L"輸入狀態：英文" : L"輸入狀態：中文";
  else if (lang == LangEn)
    mode.text = state.ascii_mode ? L"Input mode: English"
                                 : L"Input mode: Chinese";
  else
    mode.text = state.ascii_mode ? L"输入状态：英文" : L"输入状态：中文";
  rows.push_back(mode);

  Row schema;
  schema.kind = RowKind::Status;
  schema.id = kRowSchemaStatus;
  schema.enabled = false;
  schema.icon = Icon::Layers;
  {
    std::wstring name = TrimCopy(state.schema_name);
    if (name.empty()) name = TrimCopy(state.schema_id);
    if (name.empty()) name = L"—";
    schema.text = std::wstring(Tr(lang, L"当前方案：", L"目前方案：", L"Scheme: ")) + name;
  }
  rows.push_back(schema);

  auto sep = [&rows]() {
    Row r;
    r.kind = RowKind::Separator;
    r.enabled = false;
    rows.push_back(r);
  };

  sep();
  rows.push_back(MakeCommand(
      ID_WEASELTRAY_TOGGLE_INPUT_MODE, Icon::Switch,
      state.ascii_mode ? L"切换到中文" : L"切换到英文",
      state.ascii_mode ? L"切換到中文" : L"切換到英文",
      state.ascii_mode ? L"Switch to Chinese" : L"Switch to English", lang));

  sep();
  rows.push_back(MakeCommand(ID_WEASELTRAY_SETTINGS_PAGE_SCHEMES, Icon::Layers,
                             L"方案管理…", L"方案管理…", L"Manage schemes…",
                             lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_SETTINGS_PAGE_TOOLS, Icon::Book,
                             L"方案工具…", L"方案工具…", L"Scheme tools…",
                             lang));

  sep();
  rows.push_back(MakeCommand(ID_WEASELTRAY_SETTINGS_PAGE_THEME, Icon::Theme,
                             L"主题与配色…", L"主題與配色…", L"Theme & colors…",
                             lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_SETTINGS_PAGE_CANDIDATE,
                             Icon::Candidate, L"候选样式…", L"候選樣式…",
                             L"Candidate style…", lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_VOICE, Icon::Voice,
                             L"语音输入（开始 / 结束）",
                             L"語音輸入（開始 / 結束）",
                             L"Voice input (start / stop)", lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_SCREENSHOT, Icon::Screenshot,
                             L"截图", L"截圖", L"Screenshot", lang));

  sep();
  rows.push_back(MakeCommand(ID_WEASELTRAY_SETTINGS, Icon::Settings,
                             L"设置中心…", L"設定中心…", L"BambooIME settings…",
                             lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_USERCONFIG, Icon::Folder,
                             L"用户数据文件夹", L"用戶資料夾", L"User data folder",
                             lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_LOGDIR, Icon::FolderLog,
                             L"日志文件夹", L"日誌資料夾", L"Log folder", lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_INSTALLDIR, Icon::FolderInstall,
                             L"打开安装目录", L"開啟安裝目錄", L"Open install folder",
                             lang));

  sep();
  rows.push_back(MakeCommand(ID_WEASELTRAY_DEPLOY, Icon::Refresh, L"重新部署",
                             L"重新部署", L"Deploy", lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_RERUN_SERVICE, Icon::Power,
                             L"重启算法服务", L"重啓算法服務",
                             L"Restart algorithm service", lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_CHECKUPDATE, Icon::Update,
                             L"检查更新", L"檢查更新", L"Check for updates", lang));

  sep();
  rows.push_back(MakeCommand(ID_WEASELTRAY_ABOUT, Icon::Info,
                             L"关于 BambooIME…", L"關於 BambooIME…",
                             L"About BambooIME…", lang));
  rows.push_back(MakeCommand(ID_WEASELTRAY_QUIT, Icon::Exit, L"退出", L"退出",
                             L"Exit", lang));
  return rows;
}

// ---------------------------------------------------------------------------
// Palette: follows the system menu colours of the hosting process so the
// owner-drawn rows always match the surrounding system-drawn popup chrome
// (light or dark, depending on the theme the host actually uses).
// ---------------------------------------------------------------------------
struct Palette {
  bool dark = false;
  COLORREF bg = 0;
  COLORREF text = 0;
  COLORREF muted = 0;
  COLORREF hot_bg = 0;
  COLORREF hot_text = 0;
  COLORREF accent = 0;
  COLORREF icon = 0;
  COLORREF separator = 0;
};

inline COLORREF MixColor(COLORREF a, COLORREF b, int percent_b) {
  auto mixc = [percent_b](int x, int y) { return x + (y - x) * percent_b / 100; };
  return RGB(mixc(GetRValue(a), GetRValue(b)), mixc(GetGValue(a), GetGValue(b)),
             mixc(GetBValue(a), GetBValue(b)));
}

inline int Luma(COLORREF c) {
  return (29 * GetRValue(c) + 150 * GetGValue(c) + 77 * GetBValue(c)) >> 8;
}

inline Palette MakePalette() {
  Palette p;
  p.bg = GetSysColor(COLOR_MENU);
  p.text = GetSysColor(COLOR_MENUTEXT);
  p.hot_bg = GetSysColor(COLOR_HIGHLIGHT);
  p.hot_text = GetSysColor(COLOR_HIGHLIGHTTEXT);
  p.dark = Luma(p.bg) < 110;
  const COLORREF gray = GetSysColor(COLOR_GRAYTEXT);
  const int gray_diff = Luma(gray) - Luma(p.bg);
  p.muted = (gray_diff > 25 || gray_diff < -25) ? gray
                                                : MixColor(p.bg, p.text, 45);
  // Bamboo green accent; brighter on dark menu surfaces.
  p.accent = p.dark ? RGB(150, 207, 160) : RGB(28, 117, 79);
  p.icon = MixColor(p.text, p.bg, p.dark ? 0 : 8);
  p.separator = MixColor(p.bg, p.text, p.dark ? 22 : 16);
  if (std::abs(Luma(p.hot_bg) - Luma(p.hot_text)) < 90) {
    p.hot_text = Luma(p.hot_bg) < 128 ? RGB(255, 255, 255) : RGB(24, 24, 24);
  }
  return p;
}

// ---------------------------------------------------------------------------
// DPI / font helpers. Both binaries target Windows 8.1 (_WIN32_WINNT 0x0603)
// so per-monitor DPI APIs are resolved dynamically.
// ---------------------------------------------------------------------------
inline UINT DpiForWindowCompat(HWND hwnd) {
  typedef UINT(WINAPI * GetDpiForWindowFn)(HWND);
  static GetDpiForWindowFn fn =
      reinterpret_cast<GetDpiForWindowFn>(reinterpret_cast<void*>(
          GetProcAddress(GetModuleHandleW(L"user32.dll"), "GetDpiForWindow")));
  if (fn && hwnd && IsWindow(hwnd)) {
    const UINT dpi = fn(hwnd);
    if (dpi) return dpi;
  }
  HDC dc = GetDC(nullptr);
  const UINT dpi = dc ? static_cast<UINT>(GetDeviceCaps(dc, LOGPIXELSX)) : 96;
  if (dc) ReleaseDC(nullptr, dc);
  return dpi ? dpi : 96;
}

inline LOGFONTW MenuLogFont(UINT dpi) {
  typedef BOOL(WINAPI * SystemParametersInfoForDpiFn)(UINT, UINT, PVOID, UINT,
                                                      UINT);
  static SystemParametersInfoForDpiFn fn =
      reinterpret_cast<SystemParametersInfoForDpiFn>(reinterpret_cast<void*>(
          GetProcAddress(GetModuleHandleW(L"user32.dll"),
                         "SystemParametersInfoForDpi")));
  NONCLIENTMETRICSW ncm;
  ZeroMemory(&ncm, sizeof(ncm));
  ncm.cbSize = sizeof(ncm);
  BOOL ok = FALSE;
  if (fn) ok = fn(SPI_GETNONCLIENTMETRICS, sizeof(ncm), &ncm, 0, dpi);
  if (!ok) {
    ncm.cbSize = sizeof(ncm);
    ok = SystemParametersInfoW(SPI_GETNONCLIENTMETRICS, sizeof(ncm), &ncm, 0);
  }
  LOGFONTW lf;
  ZeroMemory(&lf, sizeof(lf));
  if (ok) {
    lf = ncm.lfMenuFont;
  } else {
    lf.lfHeight = -MulDiv(9, static_cast<int>(dpi), 72);
    lf.lfWeight = FW_NORMAL;
    wcscpy_s(lf.lfFaceName, L"Microsoft YaHei UI");
  }
  return lf;
}

inline int ScaleInt(int value, float scale) {
  return static_cast<int>(std::lround(static_cast<double>(value) * scale));
}

// ---------------------------------------------------------------------------
// GDI+ helpers
// ---------------------------------------------------------------------------
inline ULONG_PTR GdiplusToken() {
  static ULONG_PTR token = []() -> ULONG_PTR {
    Gdiplus::GdiplusStartupInput input;
    ULONG_PTR t = 0;
    if (Gdiplus::GdiplusStartup(&t, &input, nullptr) != Gdiplus::Ok) return 0;
    return t;
  }();
  return token;
}

inline void AddRoundRect(Gdiplus::GraphicsPath& path, float x, float y, float w,
                         float h, float r) {
  if (w <= 0 || h <= 0) return;
  if (r > w / 2.0f) r = w / 2.0f;
  if (r > h / 2.0f) r = h / 2.0f;
  if (r <= 0.2f) {
    path.AddRectangle(Gdiplus::RectF(x, y, w, h));
    return;
  }
  const float d = 2.0f * r;
  path.AddArc(x, y, d, d, 180.0f, 90.0f);
  path.AddArc(x + w - d, y, d, d, 270.0f, 90.0f);
  path.AddArc(x + w - d, y + h - d, d, d, 0.0f, 90.0f);
  path.AddArc(x, y + h - d, d, d, 90.0f, 90.0f);
  path.CloseFigure();
}

inline void FillRoundRectAA(HDC hdc, const RECT& rc, int radius, COLORREF color) {
  const int w = static_cast<int>(rc.right - rc.left);
  const int h = static_cast<int>(rc.bottom - rc.top);
  if (w <= 0 || h <= 0) return;
  if (!GdiplusToken()) {
    HBRUSH b = CreateSolidBrush(color);
    if (b) {
      FillRect(hdc, &rc, b);
      DeleteObject(b);
    }
    return;
  }
  Gdiplus::Graphics g(hdc);
  g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
  Gdiplus::GraphicsPath path;
  AddRoundRect(path, static_cast<float>(rc.left), static_cast<float>(rc.top),
               static_cast<float>(w), static_cast<float>(h),
               static_cast<float>(radius));
  Gdiplus::SolidBrush brush(Gdiplus::Color(255, GetRValue(color),
                                           GetGValue(color), GetBValue(color)));
  g.FillPath(&brush, &path);
}

// Draws one glyph into a 16x16 design box scaled to `px` pixels.
inline void DrawGlyph(Gdiplus::Graphics& g, Icon icon, COLORREF color, float px) {
  using namespace Gdiplus;
  const Color col(255, GetRValue(color), GetGValue(color), GetBValue(color));
  Pen pen(col, 1.35f);
  pen.SetStartCap(LineCapRound);
  pen.SetEndCap(LineCapRound);
  pen.SetLineJoin(LineJoinRound);
  SolidBrush brush(col);

  const GraphicsState saved = g.Save();
  g.SetSmoothingMode(SmoothingModeAntiAlias);
  g.SetPixelOffsetMode(PixelOffsetModeHighQuality);
  g.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
  g.ScaleTransform(px / 16.0f, px / 16.0f);

  switch (icon) {
    case Icon::App: {
      // Bamboo leaf with a midrib.
      GraphicsPath leaf;
      leaf.AddBezier(2.8f, 13.2f, 3.2f, 8.2f, 7.2f, 4.0f, 13.4f, 2.8f);
      leaf.AddBezier(13.4f, 2.8f, 12.9f, 8.6f, 9.0f, 12.5f, 2.8f, 13.2f);
      leaf.CloseFigure();
      g.DrawPath(&pen, &leaf);
      g.DrawLine(&pen, 4.2f, 11.6f, 10.4f, 5.6f);
      break;
    }
    case Icon::Layers: {
      PointF top[] = {PointF(8.0f, 2.3f), PointF(14.1f, 5.6f),
                      PointF(8.0f, 8.9f), PointF(1.9f, 5.6f)};
      GraphicsPath p;
      p.AddPolygon(top, 4);
      g.DrawPath(&pen, &p);
      GraphicsPath c1;
      c1.AddLine(1.9f, 8.3f, 8.0f, 11.6f);
      c1.AddLine(8.0f, 11.6f, 14.1f, 8.3f);
      g.DrawPath(&pen, &c1);
      GraphicsPath c2;
      c2.AddLine(1.9f, 11.0f, 8.0f, 14.3f);
      c2.AddLine(8.0f, 14.3f, 14.1f, 11.0f);
      g.DrawPath(&pen, &c2);
      break;
    }
    case Icon::Book: {
      GraphicsPath p;
      p.AddBezier(2.2f, 4.4f, 4.2f, 3.7f, 6.2f, 4.1f, 8.0f, 5.3f);
      p.AddBezier(8.0f, 5.3f, 9.8f, 4.1f, 11.8f, 3.7f, 13.8f, 4.4f);
      p.AddLine(13.8f, 4.4f, 13.8f, 12.1f);
      p.AddBezier(13.8f, 12.1f, 11.8f, 11.4f, 9.8f, 11.8f, 8.0f, 13.0f);
      p.AddBezier(8.0f, 13.0f, 6.2f, 11.8f, 4.2f, 11.4f, 2.2f, 12.1f);
      p.CloseFigure();
      g.DrawPath(&pen, &p);
      g.DrawLine(&pen, 8.0f, 5.3f, 8.0f, 13.0f);
      break;
    }
    case Icon::Switch: {
      g.DrawLine(&pen, 2.6f, 5.3f, 13.4f, 5.3f);
      GraphicsPath a;
      a.AddLine(10.9f, 3.1f, 13.4f, 5.3f);
      a.AddLine(13.4f, 5.3f, 10.9f, 7.5f);
      g.DrawPath(&pen, &a);
      g.DrawLine(&pen, 13.4f, 10.7f, 2.6f, 10.7f);
      GraphicsPath b;
      b.AddLine(5.1f, 8.5f, 2.6f, 10.7f);
      b.AddLine(2.6f, 10.7f, 5.1f, 12.9f);
      g.DrawPath(&pen, &b);
      break;
    }
    case Icon::Theme: {
      GraphicsPath half;
      half.AddArc(2.6f, 2.6f, 10.8f, 10.8f, -90.0f, 180.0f);
      half.CloseFigure();
      g.FillPath(&brush, &half);
      g.DrawEllipse(&pen, 2.6f, 2.6f, 10.8f, 10.8f);
      break;
    }
    case Icon::Candidate: {
      GraphicsPath win;
      AddRoundRect(win, 2.2f, 2.9f, 11.6f, 10.2f, 2.3f);
      g.DrawPath(&pen, &win);
      g.DrawLine(&pen, 2.6f, 5.9f, 13.4f, 5.9f);
      g.DrawLine(&pen, 5.0f, 8.4f, 11.2f, 8.4f);
      g.DrawLine(&pen, 5.0f, 10.8f, 9.4f, 10.8f);
      break;
    }
    case Icon::Voice: {
      // Microphone: capsule, cradle arc and a short stand.
      GraphicsPath mic;
      AddRoundRect(mic, 6.0f, 1.8f, 4.0f, 7.0f, 2.0f);
      g.DrawPath(&pen, &mic);
      g.DrawArc(&pen, 3.8f, 4.6f, 8.4f, 8.2f, 0.0f, 180.0f);
      g.DrawLine(&pen, 8.0f, 12.8f, 8.0f, 14.4f);
      g.DrawLine(&pen, 5.6f, 14.4f, 10.4f, 14.4f);
      break;
    }
    case Icon::Screenshot: {
      // Camera: body, lens ring and a small viewfinder bump.
      GraphicsPath body;
      AddRoundRect(body, 1.8f, 4.6f, 12.4f, 8.4f, 2.0f);
      g.DrawPath(&pen, &body);
      g.DrawEllipse(&pen, 5.4f, 6.4f, 5.2f, 5.2f);
      g.DrawLine(&pen, 5.2f, 4.6f, 6.2f, 2.8f);
      g.DrawLine(&pen, 6.2f, 2.8f, 9.8f, 2.8f);
      g.DrawLine(&pen, 9.8f, 2.8f, 10.8f, 4.6f);
      break;
    }
    case Icon::Settings: {
      g.DrawLine(&pen, 2.4f, 4.2f, 3.4f, 4.2f);
      g.DrawLine(&pen, 7.4f, 4.2f, 13.6f, 4.2f);
      g.DrawEllipse(&pen, 3.4f, 2.2f, 4.0f, 4.0f);
      g.DrawLine(&pen, 2.4f, 8.0f, 8.4f, 8.0f);
      g.DrawLine(&pen, 12.4f, 8.0f, 13.6f, 8.0f);
      g.DrawEllipse(&pen, 8.4f, 6.0f, 4.0f, 4.0f);
      g.DrawLine(&pen, 2.4f, 11.8f, 4.6f, 11.8f);
      g.DrawLine(&pen, 8.6f, 11.8f, 13.6f, 11.8f);
      g.DrawEllipse(&pen, 4.6f, 9.8f, 4.0f, 4.0f);
      break;
    }
    case Icon::Folder:
    case Icon::FolderLog:
    case Icon::FolderInstall: {
      GraphicsPath p;
      p.AddLine(2.1f, 4.8f, 6.2f, 4.8f);
      p.AddLine(6.2f, 4.8f, 7.9f, 6.6f);
      p.AddLine(7.9f, 6.6f, 13.9f, 6.6f);
      p.AddLine(13.9f, 6.6f, 13.9f, 12.7f);
      p.AddLine(13.9f, 12.7f, 2.1f, 12.7f);
      p.CloseFigure();
      g.DrawPath(&pen, &p);
      if (icon == Icon::FolderLog) {
        g.DrawLine(&pen, 4.8f, 9.2f, 11.2f, 9.2f);
        g.DrawLine(&pen, 4.8f, 11.2f, 9.0f, 11.2f);
      } else if (icon == Icon::FolderInstall) {
        g.DrawLine(&pen, 10.6f, 7.9f, 10.6f, 11.1f);
        GraphicsPath a;
        a.AddLine(9.3f, 9.9f, 10.6f, 11.1f);
        a.AddLine(10.6f, 11.1f, 11.9f, 9.9f);
        g.DrawPath(&pen, &a);
      }
      break;
    }
    case Icon::Refresh: {
      const float r = 5.3f;
      const float startA = -65.0f, endA = 250.0f;
      g.DrawArc(&pen, 8.0f - r, 8.0f - r, 2.0f * r, 2.0f * r, startA,
                endA - startA);
      const float rad = endA * 3.14159265f / 180.0f;
      const float ex = 8.0f + r * cosf(rad);
      const float ey = 8.0f + r * sinf(rad);
      const float tx = -sinf(rad), ty = cosf(rad);
      GraphicsPath head;
      head.AddLine(ex, ey, ex - 2.5f * tx + 1.5f * ty, ey - 2.5f * ty - 1.5f * tx);
      head.AddLine(ex, ey, ex - 2.5f * tx - 1.5f * ty, ey - 2.5f * ty + 1.5f * tx);
      g.DrawPath(&pen, &head);
      break;
    }
    case Icon::Power: {
      g.DrawArc(&pen, 2.7f, 2.9f, 10.6f, 10.6f, -55.0f, 290.0f);
      g.DrawLine(&pen, 8.0f, 1.9f, 8.0f, 7.7f);
      break;
    }
    case Icon::Update: {
      g.DrawLine(&pen, 8.0f, 2.2f, 8.0f, 9.3f);
      GraphicsPath a;
      a.AddLine(5.3f, 6.6f, 8.0f, 9.3f);
      a.AddLine(8.0f, 9.3f, 10.7f, 6.6f);
      g.DrawPath(&pen, &a);
      GraphicsPath tray;
      tray.AddLine(2.8f, 10.5f, 2.8f, 13.3f);
      tray.AddLine(2.8f, 13.3f, 13.2f, 13.3f);
      tray.AddLine(13.2f, 13.3f, 13.2f, 10.5f);
      g.DrawPath(&pen, &tray);
      break;
    }
    case Icon::Info: {
      g.DrawEllipse(&pen, 2.5f, 2.5f, 11.0f, 11.0f);
      g.FillEllipse(&brush, 7.05f, 4.5f, 1.9f, 1.9f);
      g.DrawLine(&pen, 8.0f, 7.3f, 8.0f, 11.4f);
      break;
    }
    case Icon::Exit: {
      GraphicsPath door;
      door.AddLine(9.2f, 2.8f, 3.6f, 2.8f);
      door.AddLine(3.6f, 2.8f, 3.6f, 13.2f);
      door.AddLine(3.6f, 13.2f, 9.2f, 13.2f);
      g.DrawPath(&pen, &door);
      g.DrawLine(&pen, 7.4f, 8.0f, 13.8f, 8.0f);
      GraphicsPath a;
      a.AddLine(11.3f, 5.5f, 13.8f, 8.0f);
      a.AddLine(13.8f, 8.0f, 11.3f, 10.5f);
      g.DrawPath(&pen, &a);
      break;
    }
    case Icon::InputZh:
    case Icon::InputEn: {
      const bool zh = icon == Icon::InputZh;
      FontFamily fam(zh ? L"Microsoft YaHei UI" : L"Segoe UI");
      if (fam.GetLastStatus() == Ok) {
        Font font(&fam, 12.2f, FontStyleBold, UnitPixel);
        if (font.GetLastStatus() == Ok) {
          StringFormat fmt;
          fmt.SetAlignment(StringAlignmentCenter);
          fmt.SetLineAlignment(StringAlignmentCenter);
          fmt.SetFormatFlags(StringFormatFlagsNoWrap);
          RectF box(0.0f, 0.6f, 16.0f, 15.4f);
          g.DrawString(zh ? L"中" : L"A", -1, &font, box, &fmt, &brush);
        }
      }
      break;
    }
    default:
      break;
  }
  g.Restore(saved);
}

// Renders one glyph on a transparent 32bpp DIB and alpha-blends it onto `hdc`.
inline void DrawIconDib(HDC hdc, Icon icon, int x, int y, int px,
                        COLORREF color) {
  if (px <= 0 || !GdiplusToken()) return;
  BITMAPINFO bmi;
  ZeroMemory(&bmi, sizeof(bmi));
  bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
  bmi.bmiHeader.biWidth = px;
  bmi.bmiHeader.biHeight = -px;  // top-down
  bmi.bmiHeader.biPlanes = 1;
  bmi.bmiHeader.biBitCount = 32;
  bmi.bmiHeader.biCompression = BI_RGB;

  HDC mem = CreateCompatibleDC(hdc);
  if (!mem) return;
  void* bits = nullptr;
  HBITMAP bmp =
      CreateDIBSection(hdc, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
  if (!bmp || !bits) {
    if (bmp) DeleteObject(bmp);
    DeleteDC(mem);
    return;
  }
  HGDIOBJ old = SelectObject(mem, bmp);
  memset(bits, 0, static_cast<size_t>(px) * static_cast<size_t>(px) * 4);
  {
    Gdiplus::Graphics g(mem);
    DrawGlyph(g, icon, color, static_cast<float>(px));
  }
  BLENDFUNCTION bf;
  bf.BlendOp = AC_SRC_OVER;
  bf.BlendFlags = 0;
  bf.SourceConstantAlpha = 255;
  bf.AlphaFormat = AC_SRC_ALPHA;
  AlphaBlend(hdc, x, y, px, px, mem, 0, 0, px, px, bf);
  SelectObject(mem, old);
  DeleteObject(bmp);
  DeleteDC(mem);
}

// ---------------------------------------------------------------------------
// Owner-draw menu model
// ---------------------------------------------------------------------------
constexpr DWORD kOwnedRowMagic = 0x424D4E55;  // 'BMNU'

struct OwnedRow {
  DWORD magic = kOwnedRowMagic;
  Row row;
  UINT dpi = 96;
  LOGFONTW lf = {};
  int iconPx = 16;
  int leftPad = 14;
  int gap = 10;
  int rightPad = 14;
  int radius = 4;
  UINT itemWidth = 0;
  UINT itemHeight = 0;
};

class MenuModel {
 public:
  MenuModel() = default;
  ~MenuModel() { Destroy(); }
  MenuModel(const MenuModel&) = delete;
  MenuModel& operator=(const MenuModel&) = delete;

  // Builds an internally owned popup HMENU (language bar popup). WM_MEASUREITEM
  // is sent synchronously by AppendMenuW to the menu owner, so every OwnedRow
  // is fully initialised before appending.
  bool Create(const MenuState& state, UINT dpi) {
    Destroy();
    if (!Build(state, dpi)) return false;
    menu_ = CreatePopupMenu();
    if (!menu_) {
      rows_.clear();
      return false;
    }
    owns_menu_ = true;
    if (!AppendRows(menu_)) {
      Destroy();
      return false;
    }
    return true;
  }

  // Fills a menu owned by the caller (the tray popup built by CSystemTray).
  // Existing items are left untouched; Destroy() never destroys `menu`.
  bool Populate(HMENU menu, const MenuState& state, UINT dpi) {
    Destroy();
    if (!menu || !Build(state, dpi)) return false;
    if (!AppendRows(menu)) {
      rows_.clear();
      return false;
    }
    return true;
  }

  void Destroy() {
    if (menu_ && owns_menu_) DestroyMenu(menu_);
    menu_ = nullptr;
    owns_menu_ = false;
    rows_.clear();
  }

  HMENU hmenu() const { return menu_; }

 private:
  bool Build(const MenuState& state, UINT dpi) {
    dpi_ = dpi ? dpi : 96;
    const float scale = static_cast<float>(dpi_) / 96.0f;
    const LOGFONTW lf = MenuLogFont(dpi_);
    std::vector<Row> src = BuildRows(state);

    int maxText = 0;
    {
      HFONT font = CreateFontIndirectW(&lf);
      HDC dc = GetDC(nullptr);
      HGDIOBJ old = (dc && font) ? SelectObject(dc, font) : nullptr;
      for (const Row& row : src) {
        if (row.kind == RowKind::Separator) continue;
        SIZE sz = {0, 0};
        if (dc && font)
          GetTextExtentPoint32W(dc, row.text.c_str(),
                                static_cast<int>(row.text.size()), &sz);
        if (static_cast<int>(sz.cx) > maxText) maxText = static_cast<int>(sz.cx);
      }
      if (dc && old) SelectObject(dc, old);
      if (dc) ReleaseDC(nullptr, dc);
      if (font) DeleteObject(font);
    }

    const int iconPx = ScaleInt(16, scale);
    const int leftPad = ScaleInt(14, scale);
    const int gap = ScaleInt(10, scale);
    const int rightPad = ScaleInt(14, scale);
    const int rowH = ScaleInt(30, scale);
    const int headerH = ScaleInt(32, scale);
    const int sepH = ScaleInt(9, scale);
    const int minWidth = ScaleInt(236, scale);
    const int maxWidth = ScaleInt(480, scale);
    const int radius = ScaleInt(4, scale);
    int width = leftPad + iconPx + gap + maxText + rightPad;
    if (width < minWidth) width = minWidth;
    if (width > maxWidth) width = maxWidth;

    rows_.clear();
    rows_.resize(src.size());
    for (size_t i = 0; i < src.size(); ++i) {
      OwnedRow& r = rows_[i];
      r.row = std::move(src[i]);
      r.dpi = dpi_;
      r.lf = lf;
      r.iconPx = iconPx;
      r.leftPad = leftPad;
      r.gap = gap;
      r.rightPad = rightPad;
      r.radius = radius;
      r.itemWidth = static_cast<UINT>(width);
      r.itemHeight = static_cast<UINT>(
          r.row.kind == RowKind::Separator
              ? sepH
              : (r.row.kind == RowKind::Header ? headerH : rowH));
    }

    return true;
  }

  bool AppendRows(HMENU menu) {
    for (size_t i = 0; i < rows_.size(); ++i) {
      OwnedRow& r = rows_[i];
      const UINT flags = MF_OWNERDRAW | (r.row.enabled ? MF_ENABLED : MF_DISABLED);
      // AppendMenuW: uIDNewItem is the command id (returned by TrackPopupMenuEx
      // / reported in WM_COMMAND); lpNewItem is the dwItemData for MF_OWNERDRAW.
      if (!AppendMenuW(menu, flags,
                       static_cast<UINT_PTR>(r.row.id),
                       reinterpret_cast<LPCWSTR>(&r)))
        return false;
    }
    return true;
  }

  HMENU menu_ = nullptr;
  bool owns_menu_ = false;
  UINT dpi_ = 96;
  std::deque<OwnedRow> rows_;  // deque: pointers stay valid after build
};

// WM_MEASUREITEM / WM_DRAWITEM handlers for ODT_MENU items created above.
// Return true when the message was one of ours (caller returns TRUE).
inline bool MeasureMenuItem(MEASUREITEMSTRUCT* mis) {
  if (!mis || mis->CtlType != ODT_MENU) return false;
  const OwnedRow* r = reinterpret_cast<const OwnedRow*>(
      static_cast<uintptr_t>(mis->itemData));
  if (!r || r->magic != kOwnedRowMagic) return false;
  mis->itemWidth = r->itemWidth;
  mis->itemHeight = r->itemHeight;
  return true;
}

inline void DrawOwnedRow(const OwnedRow& r, const DRAWITEMSTRUCT& dis) {
  HDC hdc = dis.hDC;
  const RECT rc = dis.rcItem;
  const int w = static_cast<int>(rc.right - rc.left);
  const int h = static_cast<int>(rc.bottom - rc.top);
  if (!hdc || w <= 0 || h <= 0) return;
  const Palette pal = MakePalette();
  const float scale = static_cast<float>(r.dpi) / 96.0f;

  HBRUSH bg = CreateSolidBrush(pal.bg);
  if (bg) {
    FillRect(hdc, &rc, bg);
    DeleteObject(bg);
  }

  if (r.row.kind == RowKind::Separator) {
    const int y = rc.top + h / 2;
    const int thick = r.dpi >= 144 ? 2 : 1;
    RECT line = {rc.left + ScaleInt(12, scale), y, rc.right - ScaleInt(12, scale),
                 y + thick};
    HBRUSH b = CreateSolidBrush(pal.separator);
    if (b) {
      FillRect(hdc, &line, b);
      DeleteObject(b);
    }
    return;
  }

  const bool disabledState =
      (dis.itemState & (ODS_DISABLED | ODS_GRAYED)) != 0;
  const bool hot = ((dis.itemState & ODS_SELECTED) != 0) && !disabledState &&
                   r.row.enabled;

  if (hot) {
    RECT hr = rc;
    hr.left += ScaleInt(4, scale);
    hr.right -= ScaleInt(4, scale);
    hr.top += ScaleInt(2, scale);
    hr.bottom -= ScaleInt(2, scale);
    if (hr.right > hr.left && hr.bottom > hr.top)
      FillRoundRectAA(hdc, hr, r.radius, pal.hot_bg);
  }

  COLORREF iconColor = pal.icon;
  if (hot)
    iconColor = pal.hot_text;
  else if (r.row.kind == RowKind::Status || r.row.kind == RowKind::Header)
    iconColor = pal.accent;
  else if (!r.row.enabled || disabledState)
    iconColor = pal.muted;
  if (r.row.icon != Icon::None) {
    const int ix = rc.left + r.leftPad;
    const int iy = rc.top + (h - r.iconPx) / 2;
    DrawIconDib(hdc, r.row.icon, ix, iy, r.iconPx, iconColor);
  }

  COLORREF textColor = pal.text;
  if (hot)
    textColor = pal.hot_text;
  else if (r.row.kind == RowKind::Header)
    textColor = pal.muted;
  else if (r.row.kind == RowKind::Command && !r.row.enabled)
    textColor = pal.muted;

  HFONT font = CreateFontIndirectW(&r.lf);
  HGDIOBJ oldFont = font ? SelectObject(hdc, font) : nullptr;
  const int oldMode = SetBkMode(hdc, TRANSPARENT);
  const COLORREF oldText = SetTextColor(hdc, textColor);
  RECT tr = rc;
  tr.left = rc.left + r.leftPad + r.iconPx + r.gap;
  tr.right = rc.right - r.rightPad;
  if (tr.right > tr.left) {
    DrawTextW(hdc, r.row.text.c_str(), static_cast<int>(r.row.text.size()), &tr,
              DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX |
                  DT_END_ELLIPSIS);
  }
  SetTextColor(hdc, oldText);
  SetBkMode(hdc, oldMode);
  if (oldFont) SelectObject(hdc, oldFont);
  if (font) DeleteObject(font);
}

inline bool DrawMenuItem(const DRAWITEMSTRUCT* dis) {
  if (!dis || dis->CtlType != ODT_MENU) return false;
  const OwnedRow* r = reinterpret_cast<const OwnedRow*>(
      static_cast<uintptr_t>(dis->itemData));
  if (!r || r->magic != kOwnedRowMagic) return false;
  DrawOwnedRow(*r, *dis);
  return true;
}

// ---------------------------------------------------------------------------
// Helper owner window for host processes that cannot handle WM_DRAWITEM for
// us (WeaselTSF lives inside foreign applications). The menu is tracked with
// TPM_RETURNCMD so no WM_COMMAND is posted anywhere.
// ---------------------------------------------------------------------------
inline LRESULT CALLBACK MenuHostWndProc(HWND hwnd, UINT msg, WPARAM wp,
                                        LPARAM lp) {
  if (msg == WM_MEASUREITEM &&
      MeasureMenuItem(reinterpret_cast<MEASUREITEMSTRUCT*>(lp)))
    return TRUE;
  if (msg == WM_DRAWITEM &&
      DrawMenuItem(reinterpret_cast<const DRAWITEMSTRUCT*>(lp)))
    return TRUE;
  return DefWindowProcW(hwnd, msg, wp, lp);
}

inline UINT TrackOwnedPopup(HMENU menu, POINT pt, HINSTANCE hInstance) {
  if (!menu || !hInstance) return 0;
  const wchar_t* kClass = L"BambooIME.LangBarMenuHost";
  bool registered_here = false;
  WNDCLASSEXW existing;
  ZeroMemory(&existing, sizeof(existing));
  existing.cbSize = sizeof(existing);
  if (!GetClassInfoExW(hInstance, kClass, &existing)) {
    WNDCLASSEXW wc;
    ZeroMemory(&wc, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = MenuHostWndProc;
    wc.hInstance = hInstance;
    wc.lpszClassName = kClass;
    registered_here = RegisterClassExW(&wc) != 0;
    if (!registered_here) return 0;
  }
  HWND host = CreateWindowExW(0, kClass, L"", WS_POPUP, 0, 0, 0, 0, nullptr,
                              nullptr, hInstance, nullptr);
  if (!host) {
    if (registered_here) UnregisterClassW(kClass, hInstance);
    return 0;
  }
  // Same rule as the tray path (SystemTraySDK): the process that owns the
  // popup must be foreground, otherwise the menu can stay up when the user
  // clicks into another window. The private host is destroyed right after
  // the modal loop ends, so the previous foreground window is restored.
  SetForegroundWindow(host);
  const UINT cmd = static_cast<UINT>(
      TrackPopupMenuEx(menu,
                       TPM_NONOTIFY | TPM_RETURNCMD | TPM_HORPOSANIMATION,
                       pt.x, pt.y, host, nullptr));
  PostMessageW(host, WM_NULL, 0, 0);
  DestroyWindow(host);
  if (registered_here) UnregisterClassW(kClass, hInstance);
  return cmd;
}

}  // namespace bamboo_menu
