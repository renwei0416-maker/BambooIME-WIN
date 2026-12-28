#include "stdafx.h"
#include "PracticePanel.h"

#include "BambooPopup.h"
#include "StatusBarTheme.h"

#include <BambooExtConfig.h>
#include <BambooMenu.h>
#include <WeaselUtility.h>
#include <gdiplus.h>
#include <windowsx.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cwctype>
#include <filesystem>
#include <string>
#include <utility>
#include <vector>

#pragma comment(lib, "gdiplus.lib")

namespace weasel {

using Gdiplus::REAL;
using namespace weasel::symbol_theme_detail;

PracticePanel* PracticePanel::s_instance = nullptr;

namespace {


constexpr wchar_t kWindowClass[] = L"BambooIMEPracticePanel";
constexpr int kWidth96 = 480;  // 逻辑宽度（96 DPI）
constexpr COLORREF kGoodTint = RGB(30, 142, 62);
constexpr COLORREF kBadTint = RGB(214, 64, 54);

std::wstring NormalizeDir(std::wstring dir) {
  while (!dir.empty() && (dir.back() == L'\\' || dir.back() == L'/'))
    dir.pop_back();
  return dir;
}

std::wstring ModuleDir() {
  wchar_t path[4096] = {0};
  const DWORD n = GetModuleFileNameW(nullptr, path, 4096);
  std::wstring text(path, n);
  const size_t pos = text.find_last_of(L"\\/");
  return pos == std::wstring::npos ? std::wstring() : text.substr(0, pos);
}

std::wstring JoinList(const std::vector<std::wstring>& items,
                      const wchar_t* sep) {
  std::wstring out;
  for (size_t i = 0; i < items.size(); ++i) {
    if (i > 0) out += sep;
    out += items[i];
  }
  return out;
}

COLORREF ReadableOn(COLORREF fill) {
  const int luminance = (GetRValue(fill) * 299 + GetGValue(fill) * 587 +
                         GetBValue(fill) * 114) /
                        1000;
  return luminance > 150 ? RGB(18, 24, 18) : RGB(250, 250, 246);
}

std::wstring TrimText(const std::wstring& raw) {
  size_t a = 0;
  size_t b = raw.size();
  while (a < b && (raw[a] == L' ' || raw[a] == L'\t' || raw[a] == L'\r' ||
                   raw[a] == L'\n'))
    ++a;
  while (b > a && (raw[b - 1] == L' ' || raw[b - 1] == L'\t' ||
                   raw[b - 1] == L'\r' || raw[b - 1] == L'\n'))
    --b;
  return raw.substr(a, b - a);
}

std::wstring Unquote(const std::wstring& raw) {
  std::wstring v = TrimText(raw);
  if (v.size() >= 2 && v.front() == L'"' && v.back() == L'"')
    v = v.substr(1, v.size() - 2);
  return v;
}

bool StampOfFile(const std::wstring& path, std::wstring* stamp) {
  WIN32_FILE_ATTRIBUTE_DATA data;
  if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data))
    return false;
  const unsigned long long size =
      (static_cast<unsigned long long>(data.nFileSizeHigh) << 32) |
      static_cast<unsigned long long>(data.nFileSizeLow);
  wchar_t buf[96] = {0};
  swprintf_s(buf, L"%08lx%08lx-%08lx%08lx-%llx",
             data.ftLastWriteTime.dwHighDateTime,
             data.ftLastWriteTime.dwLowDateTime,
             data.ftCreationTime.dwHighDateTime,
             data.ftCreationTime.dwLowDateTime, size);
  if (stamp) *stamp = buf;
  return true;
}

// 单行/多行文字绘制：
//   px       像素字号（已乘 DPI 缩放）
//   style    Gdiplus::FontStyleRegular / Bold ...
//   h/v      StringAlignmentNear / Center / Far
//   wrap     true 时允许换行；ellipsis 为 true 时末尾省略号
void DrawLabel(Gdiplus::Graphics& g,
               const std::wstring& text,
               const RECT& box,
               float px,
               int style,
               COLORREF color,
               BYTE alpha,
               Gdiplus::StringAlignment halign,
               Gdiplus::StringAlignment valign,
               bool wrap,
               bool ellipsis) {
  if (text.empty() || box.right <= box.left || box.bottom <= box.top) return;
  Gdiplus::FontFamily families[2] = {
      Gdiplus::FontFamily(L"Microsoft YaHei UI"),
      Gdiplus::FontFamily(L"Segoe UI")};
  Gdiplus::FontFamily* family =
      families[0].IsAvailable() ? &families[0] : &families[1];
  Gdiplus::Font font(family, px, style, Gdiplus::UnitPixel);
  Gdiplus::StringFormat format;
  format.SetAlignment(halign);
  format.SetLineAlignment(valign);
  if (!wrap) format.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
  if (ellipsis) format.SetTrimming(Gdiplus::StringTrimmingEllipsisCharacter);
  Gdiplus::RectF layout(static_cast<REAL>(box.left),
                        static_cast<REAL>(box.top),
                        static_cast<REAL>(box.right - box.left),
                        static_cast<REAL>(box.bottom - box.top));
  Gdiplus::SolidBrush brush(bamboo_popup::ToColor(color, alpha));
  g.DrawString(text.c_str(), static_cast<INT>(text.size()), &font, layout,
               &format, &brush);
}

void DrawRoundRect(Gdiplus::Graphics& g,
                   const RECT& rect,
                   float radius,
                   COLORREF fill,
                   bool border,
                   COLORREF border_color,
                   float border_width) {
  bamboo_popup::FillRoundRect(g, rect, radius, fill, 255);
  if (!border) return;
  Gdiplus::GraphicsPath path;
  const Gdiplus::RectF rf(static_cast<REAL>(rect.left),
                          static_cast<REAL>(rect.top),
                          static_cast<REAL>(rect.right - rect.left),
                          static_cast<REAL>(rect.bottom - rect.top));
  bamboo_popup::AddRoundRect(path, rf, radius);
  Gdiplus::Pen pen(bamboo_popup::ToColor(border_color, 255), border_width);
  g.DrawPath(&pen, &path);
}

int PngEncoderClsid(const WCHAR* mime, CLSID* clsid) {
  UINT num = 0, size = 0;
  if (Gdiplus::GetImageEncodersSize(&num, &size) != Gdiplus::Ok || size == 0)
    return -1;
  std::vector<BYTE> buffer(size);
  Gdiplus::ImageCodecInfo* info =
      reinterpret_cast<Gdiplus::ImageCodecInfo*>(buffer.data());
  if (Gdiplus::GetImageEncoders(num, size, info) != Gdiplus::Ok) return -1;
  for (UINT i = 0; i < num; ++i) {
    if (info[i].MimeType && wcscmp(info[i].MimeType, mime) == 0) {
      *clsid = info[i].Clsid;
      return i;
    }
  }
  return -1;
}

void EmitSelfTestLog(const std::wstring& text) {
  wchar_t path[4096] = {0};
  const DWORD n =
      GetEnvironmentVariableW(L"BAMBOOIME_PRACTICE_SELFTEST_LOG", path, 4096);
  if (n > 0 && n < 4096) {
    bamboo::practice::WriteUtf8File(std::wstring(path, n),
                                    bamboo::practice::WideToUtf8(text));
    return;
  }
  fputws(text.c_str(), stdout);
}

}  // namespace

PracticePanel::PracticePanel(UI& ui) : m_ui(ui) {}
PracticePanel::~PracticePanel() { Destroy(); }

bool PracticePanel::IsVisible() const { return m_hwnd && m_visible; }

BOOL PracticePanel::Create(HWND owner, const std::wstring& install_dir) {
  if (m_hwnd) return TRUE;
  // GDI+ must be started before any panel painting (text rendering in
  // particular dereferences process-wide GDI+ state).
  if (!bamboo_menu::GdiplusToken()) return FALSE;
  HINSTANCE hinst = reinterpret_cast<HINSTANCE>(GetModuleHandleW(nullptr));
  WNDCLASSEXW existing = {sizeof(existing)};
  if (!GetClassInfoExW(hinst, kWindowClass, &existing)) {
    WNDCLASSEXW wc = {sizeof(wc)};
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = &PracticePanel::WindowProc;
    wc.hInstance = hinst;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = kWindowClass;
    if (!RegisterClassExW(&wc)) return FALSE;
  }
  m_install_dir =
      install_dir.empty() ? ModuleDir() : NormalizeDir(install_dir);
  m_data_dir = m_install_dir + L"\\bamboo\\practice";
  m_data_root = bamboo::BambooDataRoot();
  m_owner = owner;
  m_dpi = 96;
  m_scale = 1.0f;
  const DWORD ex = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE |
                   WS_EX_TOPMOST;
  m_hwnd = CreateWindowExW(ex, kWindowClass, L"打字练习", WS_POPUP, 0, 0, 10,
                           10, owner, nullptr, hinst, this);
  if (!m_hwnd) return FALSE;
  SetWindowLongPtrW(m_hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(this));
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  if (m_dpi == 0) m_dpi = 96;
  m_scale = static_cast<float>(m_dpi) / 96.0f;
  m_prefs = bamboo::practice::PracticePrefs();
  s_instance = this;
  UpdateLayout();
  SyncTheme();
  return TRUE;
}

void PracticePanel::Destroy() {
  if (!m_hwnd) {
    s_instance = (s_instance == this) ? nullptr : s_instance;
    return;
  }
  Hide();
  if (s_instance == this) s_instance = nullptr;
  if (bamboo::practice::GetPracticeKeySink() == &PracticePanel::KeySink)
    bamboo::practice::SetPracticeKeySink(nullptr);
  HWND hwnd = m_hwnd;
  DestroyWindow(hwnd);
  m_hwnd = nullptr;
}

bool PracticePanel::SyncTheme() {
  using namespace bamboo_statusbar_theme;
  const ColorMode mode = LoadColorMode(ConfigFilePath());
  const Palette palette = ResolvePalette(m_ui.style(), mode);
  const unsigned long long signature = PaletteSignature(palette);
  if (signature == m_theme_signature) {
    m_theme = palette.popup;
    return false;
  }
  m_theme = palette.popup;
  m_theme_signature = signature;
  return true;
}

bool PracticePanel::Playable() const {
  return m_catalog_loaded && !m_session.IsEmpty() && m_data_error.empty();
}

void PracticePanel::UpdateLayout() {
  auto pxf = [this](float v) -> int {
    return static_cast<int>(std::lround(v * m_scale));
  };
  auto clear = [](RECT& r) { SetRectEmpty(&r); };

  const int pad = pxf(22);
  const int header_h = pxf(40);
  const int gap = pxf(14);
  m_width = pxf(static_cast<float>(kWidth96));
  m_header.left = pad;
  m_header.top = pad;
  m_header.right = m_width - pad;
  m_header.bottom = pad + header_h;
  const int close = pxf(30);
  m_close.left = m_header.right - close;
  m_close.top = m_header.top + (header_h - close) / 2;
  m_close.right = m_header.right;
  m_close.bottom = m_close.top + close;

  clear(m_hanzi);
  clear(m_pinyin);
  clear(m_box[0]);
  clear(m_box[1]);
  clear(m_chip);
  clear(m_rank);
  clear(m_hint);
  clear(m_hint_btn);
  clear(m_next_btn);
  clear(m_order_btn);
  clear(m_exit_btn);

  if (!Playable()) {
    m_height = pad * 2 + header_h + pxf(170);
    return;
  }

  int y = m_header.bottom + gap;
  const int hero_h = pxf(70);
  m_hanzi.left = pad;
  m_hanzi.top = y;
  m_hanzi.right = m_width - pad;
  m_hanzi.bottom = y + hero_h;
  y += hero_h;
  const int pinyin_h = pxf(24);
  m_pinyin.left = pad;
  m_pinyin.top = y;
  m_pinyin.right = m_width - pad;
  m_pinyin.bottom = y + pinyin_h;
  y += pinyin_h + gap;

  const int box_w = pxf(104);
  const int box_h = pxf(58);
  const int box_gap = pxf(14);
  const int bx = (m_width - (box_w * 2 + box_gap)) / 2;
  for (int i = 0; i < 2; ++i) {
    const int x = bx + i * (box_w + box_gap);
    m_box[i].left = x;
    m_box[i].top = y;
    m_box[i].right = x + box_w;
    m_box[i].bottom = y + box_h;
  }
  y += box_h + gap;

  const int info_h = pxf(28);
  m_chip.left = pad;
  m_chip.top = y;
  m_chip.right = pad + pxf(150);
  m_chip.bottom = y + info_h;
  m_rank.left = m_chip.right + pxf(6);
  m_rank.top = y;
  m_rank.right = m_width - pad - pxf(112);
  m_rank.bottom = y + info_h;
  y += info_h + gap;

  if (m_session.HintOn()) {
    const int hint_h = pxf(76);
    m_hint.left = pad;
    m_hint.top = y;
    m_hint.right = m_width - pad;
    m_hint.bottom = y + hint_h;
    y += hint_h + pxf(12);
  }

  const int btn_h = pxf(40);
  const int btn_gap = pxf(10);
  const int hint_w = pxf(104);
  const int order_w = pxf(112);
  const int exit_w = pxf(86);
  const int next_w =
      (m_width - 2 * pad) - 3 * btn_gap - hint_w - order_w - exit_w;
  int x = pad;
  m_hint_btn.left = x;
  m_hint_btn.top = y;
  m_hint_btn.right = x + hint_w;
  m_hint_btn.bottom = y + btn_h;
  x += hint_w + btn_gap;
  m_next_btn.left = x;
  m_next_btn.top = y;
  m_next_btn.right = x + next_w;
  m_next_btn.bottom = y + btn_h;
  x += next_w + btn_gap;
  m_order_btn.left = x;
  m_order_btn.top = y;
  m_order_btn.right = x + order_w;
  m_order_btn.bottom = y + btn_h;
  x += order_w + btn_gap;
  m_exit_btn.left = x;
  m_exit_btn.top = y;
  m_exit_btn.right = x + exit_w;
  m_exit_btn.bottom = y + btn_h;
  m_height = y + btn_h + pad;
}

RECT PracticePanel::ClampRectToWorkArea(RECT rect, const RECT& work) const {
  const int w = rect.right - rect.left;
  const int h = rect.bottom - rect.top;
  if (w >= work.right - work.left) {
    rect.left = work.left;
  } else {
    rect.left = (std::min)((std::max)(rect.left, work.left),
                           work.right - w);
  }
  if (h >= work.bottom - work.top) {
    rect.top = work.top;
  } else {
    rect.top = (std::min)((std::max)(rect.top, work.top),
                          work.bottom - h);
  }
  rect.right = rect.left + w;
  rect.bottom = rect.top + h;
  return rect;
}

std::wstring PracticePanel::PositionFilePath() const {
  if (m_data_root.empty()) return L"practice-panel.ini";
  return NormalizeDir(m_data_root) + L"\\practice-panel.ini";
}

bool PracticePanel::LoadSavedPosition(POINT* out) const {
  if (!out) return false;
  std::string bytes;
  if (!bamboo::practice::ReadTextFile(PositionFilePath(), &bytes)) return false;
  std::wstring text = bamboo::practice::Utf8ToWide(bytes);
  bool has_x = false, has_y = false;
  long x = 0, y = 0;
  size_t pos = 0;
  while (pos < text.size()) {
    size_t eol = text.find(L'\n', pos);
    if (eol == std::wstring::npos) eol = text.size();
    std::wstring line = TrimText(text.substr(pos, eol - pos));
    pos = eol + 1;
    const size_t eq = line.find(L'=');
    if (eq == std::wstring::npos) continue;
    const std::wstring key = TrimText(line.substr(0, eq));
    const std::wstring value = TrimText(line.substr(eq + 1));
    if (value.empty()) continue;
    wchar_t* end = nullptr;
    const long number = wcstol(value.c_str(), &end, 10);
    if (!end || end == value.c_str()) continue;
    if (key == L"x") {
      x = number;
      has_x = true;
    } else if (key == L"y") {
      y = number;
      has_y = true;
    }
  }
  if (!has_x || !has_y) return false;
  out->x = x;
  out->y = y;
  return true;
}

void PracticePanel::SavePosition() {
  if (!m_has_position || m_data_root.empty()) return;
  const std::string bytes = "x=" + std::to_string(m_last_position.x) +
                            "\ny=" + std::to_string(m_last_position.y) +
                            "\n";
  bamboo::practice::WriteUtf8File(PositionFilePath(), bytes);
}

void PracticePanel::ResizeWindow(bool recenter) {
  if (!m_hwnd) return;
  UpdateLayout();
  if (!m_visible) return;
  RECT rect = {0, 0, 0, 0};
  if (recenter || !m_has_position) {
    POINT cursor = {0, 0};
    GetCursorPos(&cursor);
    RECT probe = {cursor.x, cursor.y, cursor.x + 1, cursor.y + 1};
    const RECT work = bamboo_popup::WorkAreaForRect(probe);
    rect.left = work.left + (work.right - work.left - m_width) / 2;
    rect.top = work.top + (work.bottom - work.top - m_height) / 2;
  } else {
    rect.left = m_last_position.x;
    rect.top = m_last_position.y;
  }
  rect.right = rect.left + m_width;
  rect.bottom = rect.top + m_height;
  const RECT work = bamboo_popup::WorkAreaForRect(rect);
  rect = ClampRectToWorkArea(rect, work);
  m_last_position.x = rect.left;
  m_last_position.y = rect.top;
  m_has_position = true;
  SetWindowPos(m_hwnd, HWND_TOPMOST, rect.left, rect.top, m_width, m_height,
               SWP_NOACTIVATE | SWP_SHOWWINDOW);
}

bool PracticePanel::FileStamp(std::wstring* stamp) const {
  return StampOfFile(bamboo::practice::PracticeConfigPath(m_data_root), stamp);
}

void PracticePanel::SavePrefs() {
  std::wstring error;
  bamboo::practice::SavePracticePrefs(m_data_root, m_prefs, &error);
  std::wstring stamp;
  m_config_stamp = FileStamp(&stamp) ? stamp : L"<missing>";
  m_has_config_stamp = true;
}

bool PracticePanel::LoadCatalog() {
  m_catalog_loaded = true;
  return m_catalog.Load(m_data_dir);
}

bool PracticePanel::BuildSession() {
  m_session = bamboo::practice::PracticeSession();
  m_session_scheme.clear();
  m_session_aux.clear();
  m_data_error.clear();
  if (!m_catalog_loaded) LoadCatalog();
  if (m_catalog.schemes.empty()) {
    m_data_error = L"题库索引加载失败，请重新安装本应用。";
    return false;
  }
  bamboo::practice::PracticeRepository repo;
  if (!repo.Load(m_data_dir, m_prefs.scheme, m_prefs.aux_variant)) {
    m_data_error = repo.Error().empty()
                       ? std::wstring(L"题库文件缺失或已损坏，请重新安装本应用。")
                       : repo.Error();
    return false;
  }
  bamboo::practice::PracticeSession session(repo.Entries(), m_prefs.AuxMode(),
                                            m_prefs.order, 0);
  session.SetHintOn(m_prefs.show_hint);
  m_session = std::move(session);
  m_session_scheme = m_prefs.scheme;
  m_session_aux = m_prefs.aux_variant;
  return !m_session.IsEmpty();
}

void PracticePanel::UpdateGate() {
  using namespace bamboo::practice;
  const bool active = m_hwnd && m_visible && m_enabled && m_prefs.enabled &&
                      Playable();
  if (active) {
    SetPracticeKeySink(&PracticePanel::KeySink);
    SetPracticeGateActive(true);
  } else {
    SetPracticeGateActive(false);
    if (GetPracticeKeySink() == &PracticePanel::KeySink)
      SetPracticeKeySink(nullptr);
  }
}

void PracticePanel::ShowAt() {
  if (!m_hwnd) return;
  if (m_visible) {
    Hide();
    return;
  }
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  if (m_dpi == 0) m_dpi = 96;
  m_scale = static_cast<float>(m_dpi) / 96.0f;
  m_data_error.clear();

  m_prefs = bamboo::practice::LoadPracticePrefs(m_data_root);
  const bool need_enable = !m_prefs.enabled;
  if (need_enable) m_prefs.enabled = true;

  bool ok = false;
  if (!m_catalog_loaded) LoadCatalog();
  if (m_catalog.schemes.empty()) {
    m_data_error = L"题库索引加载失败，请重新安装本应用。";
  } else if (m_session.IsEmpty() || m_session_scheme != m_prefs.scheme ||
             m_session_aux != m_prefs.aux_variant) {
    ok = BuildSession();
  } else {
    if (m_session.GetState() == bamboo::practice::PracticeSession::State::Correct)
      m_session.Next();
    m_session.ForceAuxMode(m_prefs.AuxMode());
    m_session.SetHintOn(m_prefs.show_hint);
    m_session.SetOrder(m_prefs.order);
    ok = true;
  }
  if (ok && need_enable) SavePrefs();
  if (!m_has_config_stamp) {
    std::wstring stamp;
    m_config_stamp = FileStamp(&stamp) ? stamp : L"<missing>";
    m_has_config_stamp = true;
  }
  m_enabled = ok && m_prefs.enabled;

  if (!m_has_position) {
    POINT saved = {0, 0};
    if (LoadSavedPosition(&saved)) {
      m_last_position = saved;
      m_has_position = true;
    }
  }

  m_visible = true;
  ResizeWindow(!m_has_position);
  UpdateGate();
  if (m_enabled) bamboo::practice::RequestPracticeClear();
  KillTimer(m_hwnd, kTimerAutoNext);
  SetTimer(m_hwnd, kTimerPoll, kPollMs, nullptr);
  ShowWindow(m_hwnd, SW_SHOWNOACTIVATE);
  Paint();
}

void PracticePanel::Hide() {
  if (!m_hwnd) {
    m_visible = false;
    return;
  }
  KillTimer(m_hwnd, kTimerAutoNext);
  KillTimer(m_hwnd, kTimerPoll);
  const bool was_visible = m_visible;
  m_visible = false;
  m_enabled = false;
  m_dragging = false;
  m_drag_moved = false;
  m_pressed = kHotNone;
  m_hover = kHotNone;
  m_tracking_mouse = false;
  if (GetCapture() == m_hwnd) ReleaseCapture();
  bamboo::practice::SetPracticeGateActive(false);
  if (bamboo::practice::GetPracticeKeySink() == &PracticePanel::KeySink)
    bamboo::practice::SetPracticeKeySink(nullptr);
  if (was_visible) {
    if (!m_session.IsEmpty() &&
        m_session.GetState() == bamboo::practice::PracticeSession::State::Correct)
      m_session.Next();
    ShowWindow(m_hwnd, SW_HIDE);
  }
}

void PracticePanel::ExitPractice() {
  m_enabled = false;
  m_prefs.enabled = false;
  SavePrefs();
  Hide();
}

void PracticePanel::EnsureMouseLeaveTracking() {
  if (m_tracking_mouse || !m_hwnd) return;
  TRACKMOUSEEVENT tme = {sizeof(tme), TME_LEAVE, m_hwnd, 0};
  if (TrackMouseEvent(&tme)) m_tracking_mouse = true;
}

void PracticePanel::ActivateHot(Hot hot) {
  if (m_hover == hot) return;
  m_hover = hot;
  Paint();
}

PracticePanel::Hot PracticePanel::HitTest(POINT p) const {
  if (PtInRect(&m_close, p)) return kHotClose;
  if (!Playable()) return kHotNone;
  if (PtInRect(&m_chip, p)) return kHotMode;
  if (PtInRect(&m_hint_btn, p)) return kHotHint;
  if (PtInRect(&m_next_btn, p)) return kHotNext;
  if (PtInRect(&m_order_btn, p)) return kHotOrder;
  if (PtInRect(&m_exit_btn, p)) return kHotExit;
  return kHotNone;
}

void PracticePanel::CancelAutoNext() {
  if (m_hwnd) KillTimer(m_hwnd, kTimerAutoNext);
}

void PracticePanel::ScheduleAutoNext() {
  if (!m_hwnd) return;
  KillTimer(m_hwnd, kTimerAutoNext);
  SetTimer(m_hwnd, kTimerAutoNext, bamboo::practice::kPracticeAutoNextMs, nullptr);
}

void PracticePanel::ToggleMode() {
  using namespace bamboo::practice;
  CancelAutoNext();
  const bool aux = !m_session.AuxMode();
  m_session.ForceAuxMode(aux);
  m_prefs.mode = aux ? kModeAux : kModeDp;
  m_prefs.enabled = true;
  SavePrefs();
  Paint();
}

void PracticePanel::ToggleHint() {
  m_session.ToggleHint();
  m_prefs.show_hint = m_session.HintOn();
  SavePrefs();
  ResizeWindow(false);
  Paint();
}

void PracticePanel::ToggleOrder() {
  using namespace bamboo::practice;
  const std::wstring next =
      m_session.Order() == kOrderFreq ? kOrderRandom : kOrderFreq;
  m_session.SetOrder(next);
  m_prefs.order = next;
  SavePrefs();
  Paint();
}

void PracticePanel::NextQuestion() {
  CancelAutoNext();
  m_session.Next();
  Paint();
}

bool PracticePanel::PracticeKey(wchar_t letter, int special) {
  using namespace bamboo::practice;
  if (!m_hwnd || !m_visible || !m_enabled || !Playable()) return false;
  if (special == kPracticeKeyBackspace) {
    CancelAutoNext();
    m_session.Backspace();
    Paint();
    return true;
  }
  if (special == kPracticeKeySpace || special == kPracticeKeyEnter) return true;
  if (letter >= L'A' && letter <= L'Z')
    letter = static_cast<wchar_t>(letter - L'A' + L'a');
  if (letter < L'a' || letter > L'z') return false;
  if (m_session.GetState() == PracticeSession::State::Correct) return true;
  m_session.Input(letter);
  if (m_session.GetState() == PracticeSession::State::Correct)
    ScheduleAutoNext();
  Paint();
  return true;
}

bool PracticePanel::KeySink(wchar_t letter, int special) {
  return s_instance ? s_instance->PracticeKey(letter, special) : false;
}

void PracticePanel::PollConfig() {
  if (!m_hwnd) return;
  std::wstring stamp;
  m_config_stamp = FileStamp(&stamp) ? stamp : L"<missing>";
  const bamboo::practice::PracticePrefs next =
      bamboo::practice::LoadPracticePrefs(m_data_root);
  const bool visible = m_visible;
  m_prefs = next;
  if (!visible) return;
  if (!next.enabled) {
    Hide();
    return;
  }
  m_enabled = true;
  bool rebuilt = false;
  if (m_session.IsEmpty() || m_session_scheme != next.scheme ||
      m_session_aux != next.aux_variant) {
    rebuilt = BuildSession();
    if (rebuilt) m_session_scheme = next.scheme;
  }
  if (m_session.IsEmpty()) {
    UpdateLayout();
    ResizeWindow(false);
    UpdateGate();
    Paint();
    return;
  }
  if (!rebuilt) {
    m_session.SetAuxMode(next.AuxMode());
    m_session.SetHintOn(next.show_hint);
    m_session.SetOrder(next.order);
  }
  if (m_session.GetState() != bamboo::practice::PracticeSession::State::Correct)
    CancelAutoNext();
  UpdateLayout();
  ResizeWindow(false);
  UpdateGate();
  Paint();
}

void PracticePanel::Paint() {
  if (!m_hwnd || !m_visible) return;
  bamboo_popup::PushLayered(m_hwnd,
                            [this](Gdiplus::Graphics& g, int w, int h) {
                              Draw(g, w, h);
                            });
}

void PracticePanel::DrawError(Gdiplus::Graphics& g, int width, int height) {
  const float s = m_scale;
  auto pxf = [s](float v) { return v * s; };

  // 头部：与正常态一致，保留可用的关闭按钮。
  const RECT bar = {m_header.left, m_header.top + static_cast<int>(pxf(8)),
                    m_header.left + static_cast<int>(pxf(4)),
                    m_header.top + static_cast<int>(pxf(30))};
  bamboo_popup::FillRoundRect(g, bar, 2.0f * s, m_theme.accent, 255);
  RECT title = m_header;
  title.left += static_cast<int>(pxf(12));
  title.right = m_close.left - static_cast<int>(pxf(6));
  title.bottom = title.top + static_cast<int>(pxf(36));
  DrawLabel(g, L"打字练习", title, pxf(17.0f), Gdiplus::FontStyleBold,
            m_theme.text, 255, Gdiplus::StringAlignmentNear,
            Gdiplus::StringAlignmentCenter, false, true);
  {
    const float cx = (m_close.left + m_close.right) / 2.0f;
    const float cy = (m_close.top + m_close.bottom) / 2.0f;
    const float r = pxf(5.0f);
    Gdiplus::Pen pen(
        bamboo_popup::ToColor(m_hover == kHotClose ? m_theme.text : m_theme.sub),
        (std::max)(1.4f, pxf(1.8f)));
    pen.SetStartCap(Gdiplus::LineCapRound);
    pen.SetEndCap(Gdiplus::LineCapRound);
    g.DrawLine(&pen, cx - r, cy - r, cx + r, cy + r);
    g.DrawLine(&pen, cx - r, cy + r, cx + r, cy - r);
  }

  const int pad = static_cast<int>(pxf(22.0f));
  int y = m_header.bottom + static_cast<int>(pxf(30.0f));
  const int badge = static_cast<int>(pxf(52.0f));
  RECT badge_rect = {width / 2 - badge / 2, y, width / 2 + badge / 2,
                     y + badge};
  bamboo_popup::FillRoundRect(g, badge_rect, pxf(15.0f),
                              Mix(m_theme.key_bg, kBadTint, 0.35f), 255);
  DrawLabel(g, L"!", badge_rect, pxf(28.0f), Gdiplus::FontStyleBold,
            ReadableOn(Mix(m_theme.key_bg, kBadTint, 0.35f)), 255,
            Gdiplus::StringAlignmentCenter, Gdiplus::StringAlignmentCenter,
            false, false);
  y += badge + static_cast<int>(pxf(16.0f));

  RECT heading = {pad, y, width - pad, y + static_cast<int>(pxf(26.0f))};
  DrawLabel(g, L"无法打开打字练习", heading, pxf(16.0f),
            Gdiplus::FontStyleBold, m_theme.text, 255,
            Gdiplus::StringAlignmentCenter, Gdiplus::StringAlignmentCenter,
            false, true);
  y += static_cast<int>(pxf(26.0f)) + static_cast<int>(pxf(8.0f));

  RECT detail = {pad + static_cast<int>(pxf(12.0f)), y,
                 width - pad - static_cast<int>(pxf(12.0f)),
                 y + static_cast<int>(pxf(62.0f))};
  const std::wstring message =
      m_data_error.empty() ? std::wstring(L"题库文件缺失或已损坏。") : m_data_error;
  DrawLabel(g, message, detail, pxf(12.5f), Gdiplus::FontStyleRegular,
            m_theme.sub, 255, Gdiplus::StringAlignmentCenter,
            Gdiplus::StringAlignmentNear, true, false);
  y = detail.bottom + static_cast<int>(pxf(6.0f));
  RECT guide = {pad, y, width - pad, y + static_cast<int>(pxf(20.0f))};
  DrawLabel(g, L"请确认安装目录下存在 bamboo\\practice，或重新安装本应用。",
            guide, pxf(11.5f), Gdiplus::FontStyleRegular, m_theme.sub, 220,
            Gdiplus::StringAlignmentCenter, Gdiplus::StringAlignmentNear,
            true, false);
  (void)height;
}

void PracticePanel::Draw(Gdiplus::Graphics& g, int width, int height) {
  using namespace bamboo::practice;
  const float s = m_scale;
  auto pxf = [s](float v) { return v * s; };

  // 卡片底：圆角 + 1px 细边；PushLayered 画布本身是透明，所以只填这个圆角矩形。
  {
    const RECT full = {0, 0, width, height};
    const float radius = pxf(15.0f);
    bamboo_popup::FillRoundRect(g, full, radius, m_theme.back, 255);
    Gdiplus::GraphicsPath path;
    bamboo_popup::AddRoundRect(
        path,
        Gdiplus::RectF(0.5f, 0.5f, static_cast<REAL>(width - 1),
                       static_cast<REAL>(height - 1)),
        radius);
    Gdiplus::Pen edge(
        bamboo_popup::ToColor(Mix(m_theme.back, m_theme.sub, 0.32f)), 1.0f);
    g.DrawPath(&edge, &path);
  }

  if (!Playable()) {
    DrawError(g, width, height);
    return;
  }

  const PracticeEntry* entry = m_session.Entry();
  const PracticeSession::State state = m_session.GetState();
  const std::wstring typed = m_session.Typed();
  const int pad = static_cast<int>(pxf(22.0f));

  // ---- 头部：强调条、标题、副标题、关闭 ----
  {
    const RECT bar = {m_header.left, m_header.top + static_cast<int>(pxf(8)),
                      m_header.left + static_cast<int>(pxf(4)),
                      m_header.top + static_cast<int>(pxf(30))};
    bamboo_popup::FillRoundRect(g, bar, 2.0f * s, m_theme.accent, 255);
    RECT title = m_header;
    title.left += static_cast<int>(pxf(12.0f));
    title.right = m_close.left - static_cast<int>(pxf(6.0f));
    title.bottom = title.top + static_cast<int>(pxf(22.0f));
    DrawLabel(g, L"打字练习", title, pxf(17.0f), Gdiplus::FontStyleBold,
              m_theme.text, 255, Gdiplus::StringAlignmentNear,
              Gdiplus::StringAlignmentCenter, false, true);
    RECT sub = {title.left, title.bottom - static_cast<int>(pxf(2.0f)),
                title.right, m_header.bottom};
    DrawLabel(g, m_catalog.ComboName(m_prefs.scheme, m_prefs.aux_variant), sub,
              pxf(11.0f), Gdiplus::FontStyleRegular, m_theme.sub, 230,
              Gdiplus::StringAlignmentNear, Gdiplus::StringAlignmentCenter,
              false, true);
    const float cx = (m_close.left + m_close.right) / 2.0f;
    const float cy = (m_close.top + m_close.bottom) / 2.0f;
    const float r = pxf(5.0f);
    Gdiplus::Pen pen(
        bamboo_popup::ToColor(m_hover == kHotClose ? m_theme.text : m_theme.sub),
        (std::max)(1.4f, pxf(1.8f)));
    pen.SetStartCap(Gdiplus::LineCapRound);
    pen.SetEndCap(Gdiplus::LineCapRound);
    g.DrawLine(&pen, cx - r, cy - r, cx + r, cy + r);
    g.DrawLine(&pen, cx - r, cy + r, cx + r, cy - r);
  }

  if (!entry) return;

  // ---- 题目：大字 + 拼音 ----
  {
    COLORREF hanzi_color = m_theme.text;
    if (state == PracticeSession::State::Correct)
      hanzi_color = Mix(m_theme.text, kGoodTint, 0.45f);
    else if (state == PracticeSession::State::Wrong)
      hanzi_color = Mix(m_theme.text, kBadTint, 0.35f);
    DrawLabel(g, entry->hanzi, m_hanzi, pxf(58.0f), Gdiplus::FontStyleBold,
              hanzi_color, 255, Gdiplus::StringAlignmentCenter,
              Gdiplus::StringAlignmentCenter, false, false);
    DrawLabel(g, entry->pinyin, m_pinyin, pxf(15.0f), Gdiplus::FontStyleRegular,
              m_theme.sub, 245, Gdiplus::StringAlignmentCenter,
              Gdiplus::StringAlignmentCenter, false, true);
  }

  // ---- 两个输入格 ----
  for (int i = 0; i < 2; ++i) {
    const RECT& box = m_box[i];
    const int st = m_session.CharState(i);
    COLORREF fill = m_theme.key_bg;
    COLORREF rim = Mix(m_theme.back, m_theme.sub, 0.42f);
    if (st == 1) {
      fill = Mix(m_theme.key_bg, kGoodTint, 0.44f);
      rim = Mix(m_theme.key_bg, kGoodTint, 0.9f);
    } else if (st == 2) {
      fill = Mix(m_theme.key_bg, kBadTint, 0.44f);
      rim = Mix(m_theme.key_bg, kBadTint, 0.9f);
    }
    DrawRoundRect(g, box, pxf(11.0f), fill, true, rim,
                  (std::max)(1.2f, pxf(1.6f)));
    if (static_cast<size_t>(i) < typed.size()) {
      const wchar_t raw = typed[static_cast<size_t>(i)];
      const wchar_t shown =
          static_cast<wchar_t>(std::towupper(static_cast<wint_t>(raw)));
      const std::wstring letter(1, shown);
      DrawLabel(g, letter, box, pxf(28.0f), Gdiplus::FontStyleBold,
                ReadableOn(fill), 255, Gdiplus::StringAlignmentCenter,
                Gdiplus::StringAlignmentCenter, false, false);
    } else {
      DrawLabel(g, L"·", box, pxf(24.0f), Gdiplus::FontStyleBold,
                Mix(m_theme.sub, fill, 0.35f), 255,
                Gdiplus::StringAlignmentCenter, Gdiplus::StringAlignmentCenter,
                false, false);
    }
  }

  // ---- 信息行：模式胶囊 / 进度 / 统计 ----
  {
    const bool aux = m_session.AuxMode();
    const std::wstring chip_text = aux ? L"辅码练习 · 切换" : L"双拼练习 · 切换";
    COLORREF chip_fill = Mix(m_theme.key_bg, m_theme.accent, 0.18f);
    if (m_hover == kHotMode)
      chip_fill = Mix(chip_fill, m_theme.accent, m_pressed == kHotMode ? 0.28f : 0.14f);
    DrawRoundRect(g, m_chip, pxf(14.0f), chip_fill, true,
                  Mix(m_theme.back, m_theme.accent, 0.42f), 1.0f);
    DrawLabel(g, chip_text, m_chip, pxf(11.5f), Gdiplus::FontStyleRegular,
              Mix(m_theme.text, m_theme.accent, 0.35f), 255,
              Gdiplus::StringAlignmentCenter, Gdiplus::StringAlignmentCenter,
              false, true);

    std::wstring mid;
    COLORREF mid_color = m_theme.sub;
    if (state == PracticeSession::State::Correct) {
      mid = L"答对了，即将进入下一题";
      mid_color = Mix(m_theme.text, m_theme.accent, 0.45f);
    } else if (state == PracticeSession::State::Wrong) {
      mid = L"字频第 " + std::to_wstring(m_session.Index() + 1) + L" 位 · 再试一次";
      mid_color = Mix(m_theme.text, kBadTint, 0.35f);
    } else {
      mid = L"字频第 " + std::to_wstring(m_session.Index() + 1) + L" 位";
    }
    DrawLabel(g, mid, m_rank, pxf(11.5f), Gdiplus::FontStyleRegular, mid_color,
              245, Gdiplus::StringAlignmentCenter,
              Gdiplus::StringAlignmentCenter, false, true);

    RECT stats = {m_rank.right, m_rank.top, m_width - pad, m_rank.bottom};
    const std::wstring stat_text = L"第 " + std::to_wstring(m_session.Total()) +
                                   L" 题 · 答对 " +
                                   std::to_wstring(m_session.Correct());
    DrawLabel(g, stat_text, stats, pxf(11.0f), Gdiplus::FontStyleRegular,
              m_theme.sub, 230, Gdiplus::StringAlignmentFar,
              Gdiplus::StringAlignmentCenter, false, true);
  }

  // ---- 提示区 ----
  if (m_session.HintOn() && m_hint.bottom > m_hint.top) {
    const bool aux = m_session.AuxMode();
    DrawRoundRect(g, m_hint, pxf(11.0f), Mix(m_theme.key_bg, m_theme.back, 0.5f),
                  true, Mix(m_theme.back, m_theme.sub, 0.26f), 1.0f);
    std::wstring line1;
    if (aux) {
      std::vector<std::wstring> codes = m_session.AllAuxCodes();
      std::wstring list = JoinList(codes, L" / ");
      if (list.empty()) list = m_session.WantedCode();
      line1 = L"辅码　" + list;
    } else {
      line1 = L"双拼　" + m_session.WantedCode();
      const std::vector<std::wstring> alts = m_session.AltCodes();
      if (!alts.empty()) line1 += L"　或 " + JoinList(alts, L" / ");
    }
    std::wstring split = entry->split;
    if (split.empty()) split = L"—";
    const std::wstring line2 = L"拆分　" + split;
    const int inner_h = static_cast<int>(pxf(76.0f) / 2.0f);
    RECT r1 = {m_hint.left + static_cast<int>(pxf(14.0f)), m_hint.top,
               m_hint.right - static_cast<int>(pxf(14.0f)),
               m_hint.top + inner_h};
    RECT r2 = {r1.left, m_hint.top + inner_h, r1.right, m_hint.bottom};
    DrawLabel(g, line1, r1, pxf(16.0f), Gdiplus::FontStyleRegular,
              Mix(m_theme.text, m_theme.accent, 0.30f), 250,
              Gdiplus::StringAlignmentNear, Gdiplus::StringAlignmentCenter,
              false, true);
    DrawLabel(g, line2, r2, pxf(16.0f), Gdiplus::FontStyleRegular, m_theme.sub,
              240, Gdiplus::StringAlignmentNear,
              Gdiplus::StringAlignmentCenter, false, true);
  }

  // ---- 按钮 ----
  auto button = [&](const RECT& r, const std::wstring& label, Hot hot,
                    bool primary, bool active) {
    const bool hovered = m_hover == hot && m_pressed != hot;
    const bool pressed = m_pressed == hot && m_hover == hot;
    COLORREF fill = m_theme.key_bg;
    if (primary) fill = Mix(m_theme.key_bg, m_theme.accent, active ? 0.5f : 0.36f);
    else if (active) fill = Mix(m_theme.key_bg, m_theme.accent, 0.22f);
    if (hovered) fill = Mix(fill, m_theme.accent, 0.16f);
    if (pressed) fill = Mix(fill, m_theme.accent, 0.28f);
    DrawRoundRect(g, r, pxf(9.0f), fill, true,
                  Mix(m_theme.back, m_theme.sub, primary ? 0.0f : 0.24f), 1.0f);
    DrawLabel(g, label, r, pxf(12.0f),
              primary ? Gdiplus::FontStyleBold : Gdiplus::FontStyleRegular,
              m_theme.text, 250, Gdiplus::StringAlignmentCenter,
              Gdiplus::StringAlignmentCenter, false, true);
  };

  button(m_hint_btn, m_session.HintOn() ? L"隐藏提示" : L"提示", kHotHint, false,
         m_session.HintOn());
  button(m_next_btn, L"下一个", kHotNext, true, false);
  button(m_order_btn,
         m_session.Order() == kOrderFreq ? L"随机抽取" : L"按字频出题",
         kHotOrder, false, false);
  button(m_exit_btn, L"退出", kHotExit, false, false);
}

void PracticePanel::Click(Hot hot) {
  switch (hot) {
    case kHotClose:
      Hide();
      break;
    case kHotMode:
      ToggleMode();
      break;
    case kHotHint:
      ToggleHint();
      break;
    case kHotNext:
      NextQuestion();
      break;
    case kHotOrder:
      ToggleOrder();
      break;
    case kHotExit:
      ExitPractice();
      break;
    default:
      break;
  }
}

LRESULT CALLBACK PracticePanel::WindowProc(HWND hwnd, UINT message,
                                           WPARAM wparam, LPARAM lparam) {
  PracticePanel* self = reinterpret_cast<PracticePanel*>(
      GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  if (message == WM_NCCREATE) {
    const CREATESTRUCTW* cs = reinterpret_cast<const CREATESTRUCTW*>(lparam);
    self = cs ? reinterpret_cast<PracticePanel*>(cs->lpCreateParams) : nullptr;
    if (self) {
      self->m_hwnd = hwnd;
      SetWindowLongPtrW(hwnd, GWLP_USERDATA,
                        reinterpret_cast<LONG_PTR>(self));
      return TRUE;
    }
    return DefWindowProcW(hwnd, message, wparam, lparam);
  }
  if (self) return self->HandleMessage(message, wparam, lparam);
  return DefWindowProcW(hwnd, message, wparam, lparam);
}

LRESULT PracticePanel::HandleMessage(UINT message,
                                     WPARAM wparam,
                                     LPARAM lparam) {
  switch (message) {
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT ps;
      HDC dc = BeginPaint(m_hwnd, &ps);
      if (dc) EndPaint(m_hwnd, &ps);
      Paint();
      return 0;
    }
    case WM_MOUSEACTIVATE:
      return MA_NOACTIVATE;
    case WM_SETCURSOR: {
      if (LOWORD(lparam) != HTCLIENT) break;
      POINT pt = {0, 0};
      GetCursorPos(&pt);
      ScreenToClient(m_hwnd, &pt);
      if (m_dragging) {
        SetCursor(LoadCursorW(nullptr, IDC_SIZEALL));
      } else if (HitTest(pt) != kHotNone) {
        SetCursor(LoadCursorW(nullptr, IDC_HAND));
      } else if (PtInRect(&m_header, pt)) {
        SetCursor(LoadCursorW(nullptr, IDC_SIZEALL));
      } else {
        SetCursor(LoadCursorW(nullptr, IDC_ARROW));
      }
      return TRUE;
    }
    case WM_TIMER: {
      if (wparam == kTimerPoll) {
        const bool themed = SyncTheme();
        PollConfig();
        if (themed && m_visible) Paint();
        return 0;
      }
      if (wparam == kTimerAutoNext) {
        KillTimer(m_hwnd, kTimerAutoNext);
        if (m_visible &&
            m_session.GetState() ==
                bamboo::practice::PracticeSession::State::Correct) {
          m_session.Next();
          Paint();
        }
        return 0;
      }
      break;
    }
    case WM_DPICHANGED: {
      const UINT dpi = HIWORD(wparam);
      if (dpi > 0) {
        m_dpi = dpi;
        m_scale = static_cast<float>(m_dpi) / 96.0f;
      }
      if (m_visible) {
        ResizeWindow(false);
        Paint();
      } else {
        UpdateLayout();
      }
      return 0;
    }
    case WM_MOUSEMOVE: {
      POINT pt = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (m_dragging) {
        POINT cursor = {0, 0};
        GetCursorPos(&cursor);
        const int dx = cursor.x - m_drag_cursor_start.x;
        const int dy = cursor.y - m_drag_cursor_start.y;
        if (dx != 0 || dy != 0) {
          m_drag_cursor_start = cursor;
          RECT r = {0, 0, 0, 0};
          GetWindowRect(m_hwnd, &r);
          OffsetRect(&r, dx, dy);
          const RECT work = bamboo_popup::WorkAreaForRect(r);
          r = ClampRectToWorkArea(r, work);
          SetWindowPos(m_hwnd, nullptr, r.left, r.top, 0, 0,
                       SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
          m_last_position.x = r.left;
          m_last_position.y = r.top;
          m_has_position = true;
          m_drag_moved = true;
        }
        return 0;
      }
      EnsureMouseLeaveTracking();
      const Hot hit = HitTest(pt);
      if (m_pressed != kHotNone) {
        if (hit != m_hover) {
          m_hover = hit;
          Paint();
        }
        return 0;
      }
      ActivateHot(hit);
      return 0;
    }
    case WM_MOUSELEAVE:
      m_tracking_mouse = false;
      if (m_pressed == kHotNone && !m_dragging) ActivateHot(kHotNone);
      return 0;
    case WM_LBUTTONDOWN: {
      POINT pt = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (PtInRect(&m_header, pt) && !PtInRect(&m_close, pt)) {
        m_dragging = true;
        m_drag_moved = false;
        GetCursorPos(&m_drag_cursor_start);
        GetWindowRect(m_hwnd, &m_drag_window_start);
        SetCapture(m_hwnd);
        return 0;
      }
      const Hot hit = HitTest(pt);
      if (hit != kHotNone) {
        m_pressed = hit;
        m_hover = hit;
        SetCapture(m_hwnd);
        Paint();
      }
      return 0;
    }
    case WM_LBUTTONUP: {
      POINT pt = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (m_dragging) {
        m_dragging = false;
        const bool moved = m_drag_moved;
        m_drag_moved = false;
        if (GetCapture() == m_hwnd) ReleaseCapture();
        if (moved) SavePosition();
        if (m_visible) Paint();
        return 0;
      }
      if (m_pressed != kHotNone) {
        const Hot pressed = m_pressed;
        const Hot hit = HitTest(pt);
        m_pressed = kHotNone;
        if (GetCapture() == m_hwnd) ReleaseCapture();
        if (hit == pressed && hit != kHotNone) {
          Click(hit);
        } else if (m_visible) {
          m_hover = hit;
          Paint();
        }
        return 0;
      }
      return 0;
    }
    case WM_CAPTURECHANGED: {
      const bool was_dragging = m_dragging;
      const bool moved = m_drag_moved;
      m_dragging = false;
      m_drag_moved = false;
      m_pressed = kHotNone;
      if (was_dragging && moved) SavePosition();
      if (m_visible) {
        m_hover = kHotNone;
        Paint();
      }
      return 0;
    }
    case WM_RBUTTONUP:
      Hide();
      return 0;
    case WM_DESTROY:
      return 0;
    default:
      break;
  }
  return DefWindowProcW(m_hwnd, message, wparam, lparam);
}

// ------------------------------------------------------------------ 自检

namespace {

std::wstring TempRootForSelfTest() {
  wchar_t override_path[1024] = {0};
  const DWORD n = GetEnvironmentVariableW(L"BAMBOOIME_PRACTICE_SELFTEST_ROOT",
                                          override_path, 1024);
  if (n > 0 && n < 1024)
    return NormalizeDir(std::wstring(override_path, n));
  wchar_t temp[MAX_PATH] = {0};
  const DWORD m = GetTempPathW(MAX_PATH, temp);
  std::wstring root(temp, m);
  root = NormalizeDir(root);
  wchar_t suffix[64] = {0};
  swprintf_s(suffix, L"BambooIME-n51-practice-selftest-%lu",
             static_cast<unsigned long>(GetCurrentProcessId()));
  return root + L"\\" + suffix;
}

}  // namespace

int PracticePanel::RunSelfTest(const std::wstring& install_dir) {
  using namespace bamboo::practice;
  wchar_t env_probe[8] = {0};
  if (GetEnvironmentVariableW(L"BAMBOOIME_ROOT", env_probe, 8) == 0) {
    EmitSelfTestLog(
        L"FAIL 未设置 BAMBOOIME_ROOT，拒绝在真实数据目录上运行自检。\n"
        L"RESULT: FAIL\n");
    return 1;
  }

  std::wstring log;
  int failures = 0;
  auto check = [&](bool ok, const wchar_t* name) {
    log += ok ? L"PASS " : L"FAIL ";
    log += name;
    log += L"\n";
    if (!ok) ++failures;
    // Self-test diagnostics: flush every line so a crash leaves a trail.
    EmitSelfTestLog(log);
  };
  auto finish = [&]() {
    log += failures == 0 ? L"RESULT: PASS\n" : L"RESULT: FAIL\n";
    EmitSelfTestLog(log);
    return failures == 0 ? 0 : 1;
  };

  const std::wstring dir =
      install_dir.empty() ? ModuleDir() : NormalizeDir(install_dir);
  const std::wstring data_dir = dir + L"\\bamboo\\practice";
  const std::wstring root = TempRootForSelfTest();
  std::error_code ec;
  std::filesystem::remove_all(root, ec);
  std::filesystem::create_directories(root, ec);
  if (!std::filesystem::exists(root, ec)) {
    log += L"FAIL 无法创建自检临时目录\n";
    ++failures;
    return finish();
  }

  UI ui;
  PracticePanel panel(ui);
  check(panel.Create(nullptr, dir) != FALSE, L"面板窗口创建成功");
  if (!panel.GetHwnd()) return finish();
  panel.m_data_root = root;
  panel.m_prefs = PracticePrefs();
  panel.m_has_config_stamp = false;
  panel.m_has_position = false;
  panel.m_catalog_loaded = false;
  panel.Destroy();
  // 上面只是预检窗口能建立；真正流程从头来一遍（临时 data root）。
  check(panel.Create(nullptr, dir) != FALSE, L"面板窗口重复创建成功");
  if (!panel.GetHwnd()) return finish();
  panel.m_data_root = root;
  panel.m_prefs = PracticePrefs();
  panel.m_has_config_stamp = false;
  panel.m_has_position = false;
  panel.m_catalog_loaded = false;
  panel.m_session = PracticeSession();

  // 首次打开：默认关闭 → 显式开启并写回 practice.ini。
  check(!panel.IsVisible(), L"初始隐藏");
  panel.ShowAt();
  check(panel.IsVisible(), L"ShowAt 后面板可见");
  check(panel.Playable(), L"题库加载成功");
  check(panel.m_enabled && PracticeGateActive(), L"练习开启且按键门控激活");
  check(GetPracticeKeySink() == &PracticePanel::KeySink, L"按键槽已注册");
  check(LoadPracticePrefs(root).enabled, L"打开时 enabled 写回 1");
  check(!panel.m_session.IsEmpty(), L"练习会话有题目");
  {
    RECT wr = {0, 0, 0, 0};
    GetWindowRect(panel.GetHwnd(), &wr);
    const RECT work = bamboo_popup::WorkAreaForRect(wr);
    const bool inside = wr.left >= work.left && wr.top >= work.top &&
                        wr.right <= work.right && wr.bottom <= work.bottom;
    check(inside, L"首次打开位置在工作区内");
    check(wr.right - wr.left == panel.m_width && wr.bottom - wr.top == panel.m_height,
          L"窗口尺寸与布局一致");
  }

  // 键盘语义：双拼模式下输入编码。
  PracticeSession& s = panel.m_session;
  const PracticeEntry* entry = s.Entry();
  check(entry != nullptr, L"当前题存在");
  if (!entry) return finish();
  const std::wstring want = s.WantedCode();
  check(want.size() == 2, L"双拼编码为 2 个字母");

  check(panel.PracticeKey(L'1', kPracticeKeyNone) == false, L"数字键不吞");
  check(panel.PracticeKey(0, kPracticeKeyNone) == false, L"无关键事件不吞");
  s.ResetTyping();
  check(panel.PracticeKey(want[0], kPracticeKeyNone), L"首字母被吞下");
  check(s.GetState() == PracticeSession::State::Typing, L"首字母为前缀 → 继续输入");
  check(s.Typed().size() == 1 && s.CharState(0) == 1, L"首字母标绿");
  wchar_t wrong_second = 0;
  for (wchar_t c = L'a'; c <= L'z'; ++c) {
    if (!entry->accept(want.substr(0, 1) + c, false) &&
        !entry->prefixOk(want.substr(0, 1) + c, false)) {
      wrong_second = c;
      break;
    }
  }
  check(wrong_second != 0, L"找到能构成错码的第二个字母");
  if (wrong_second != 0) {
    check(panel.PracticeKey(wrong_second, kPracticeKeyNone), L"错码字母被吞下");
    check(s.GetState() == PracticeSession::State::Wrong, L"错码进入 Wrong 状态");
    check(s.CharState(0) == 1 && s.CharState(1) == 2, L"正确位绿、错位红");
    check(s.Typed().size() == 2, L"错码后保留两位输入");
    check(panel.PracticeKey(L'x', kPracticeKeyNone) && s.Typed().size() == 2,
          L"Wrong 后第 3 个字母不再追加");
    check(panel.PracticeKey(0, kPracticeKeyBackspace), L"Backspace 被吞下");
    check(s.Typed().size() == 1, L"Backspace 删掉一位");
    check(s.GetState() == PracticeSession::State::Typing, L"删后回到前缀态");
    check(panel.PracticeKey(0, kPracticeKeyBackspace), L"Backspace 再次被吞下");
    check(s.Typed().empty(), L"Backspace 删空");
    check(panel.PracticeKey(0, kPracticeKeyBackspace), L"空输入时 Backspace 仍被吞下");
    check(panel.PracticeKey(0, kPracticeKeySpace), L"空格被吞下");
    check(panel.PracticeKey(0, kPracticeKeyEnter), L"回车被吞下");
    check(s.Typed().empty() && s.GetState() == PracticeSession::State::Typing,
          L"空格/回车不改变练习输入");
  }

  // 答对 + 自动下一题。
  {
    const int index_before = s.Index();
    const int correct_before = s.Correct();
    const int total_before = s.Total();
    s.ResetTyping();
    check(panel.PracticeKey(want[0], kPracticeKeyNone) &&
              panel.PracticeKey(want[1], kPracticeKeyNone),
          L"输入正确编码的两个字母被吞下");
    check(s.GetState() == PracticeSession::State::Correct, L"正确后进入 Correct");
    check(s.Correct() == correct_before + 1, L"答对计数 +1");
    check(panel.PracticeKey(L'a', kPracticeKeyNone) &&
              s.GetState() == PracticeSession::State::Correct &&
              s.Typed() == want,
          L"Correct 后多余字母被吞且不改输入");
    check(panel.PracticeKey(0, kPracticeKeySpace) &&
              s.GetState() == PracticeSession::State::Correct,
          L"Correct 后空格被吞且不提前切题");
    SendMessageW(panel.GetHwnd(), WM_TIMER,
                 static_cast<WPARAM>(PracticePanel::kTimerAutoNext), 0);
    check(s.GetState() == PracticeSession::State::Typing && s.Typed().empty(),
          L"300ms 定时器触发后自动进入下一题");
    check(s.Index() == (index_before + 1) % static_cast<int>(s.Entries().size()),
          L"字频模式按顺序出下一题");
    check(s.Total() == total_before + 1, L"切题后题数 +1");

    // 手动「下一个」。
    const int idx2 = s.Index();
    panel.Click(PracticePanel::kHotNext);
    check(s.Index() == (idx2 + 1) % static_cast<int>(s.Entries().size()) &&
              s.GetState() == PracticeSession::State::Typing,
          L"下一个按钮切到下一题并清空输入");
  }

  // 命中测试。
  {
    auto center = [](const RECT& r) {
      POINT p = {(r.left + r.right) / 2, (r.top + r.bottom) / 2};
      return p;
    };
    check(panel.HitTest(center(panel.m_close)) == kHotClose, L"命中关闭按钮");
    check(panel.HitTest(center(panel.m_chip)) == kHotMode, L"命中模式胶囊");
    check(panel.HitTest(center(panel.m_hint_btn)) == kHotHint, L"命中提示按钮");
    check(panel.HitTest(center(panel.m_next_btn)) == kHotNext, L"命中下一个按钮");
    check(panel.HitTest(center(panel.m_order_btn)) == kHotOrder, L"命中出题顺序按钮");
    check(panel.HitTest(center(panel.m_exit_btn)) == kHotExit, L"命中退出按钮");
    POINT blank = {panel.m_hanzi.left + 2, panel.m_hanzi.top + 2};
    check(panel.HitTest(blank) == kHotNone, L"题目区域不响应鼠标操作");
  }

  // 提示：热切换 + 高度 + 持久化 + 配置回读。
  {
    const int h0 = panel.m_height;
    const bool hint_before = s.HintOn();
    panel.Click(PracticePanel::kHotHint);
    check(s.HintOn() == !hint_before, L"提示按钮切换 HintOn");
    check(!s.HintOn() || panel.m_height > h0, L"显示提示时窗口增高");
    check(!s.HintOn() || (panel.m_hint.bottom > panel.m_hint.top),
          L"提示区域布局生效");
    check(LoadPracticePrefs(root).show_hint == s.HintOn(), L"show_hint 写回 practice.ini");
    if (!s.HintOn()) {
      panel.Click(PracticePanel::kHotHint);
      check(s.HintOn() && panel.m_height > h0, L"再次点提示后恢复显示并增高");
    }
  }

  // 出题顺序。
  {
    const std::wstring before = s.Order();
    panel.Click(PracticePanel::kHotOrder);
    check(s.Order() != before, L"顺序按钮切换 order");
    check(LoadPracticePrefs(root).order == s.Order(), L"order 写回 practice.ini");
    panel.Click(PracticePanel::kHotOrder);
    check(s.Order() == before, L"顺序按钮可切回");
    check(LoadPracticePrefs(root).order == before, L"切回后的 order 写回");
  }

  // 模式切换：不改题号、重置输入、切换后辅码也能判定。
  {
    const int idx = s.Index();
    s.ResetTyping();
    s.Input(L'z');
    const bool aux_before = s.AuxMode();
    panel.Click(PracticePanel::kHotMode);
    check(s.AuxMode() == !aux_before, L"模式胶囊切换 双拼/辅码");
    check(s.Index() == idx, L"切模式不改题号");
    check(s.Typed().empty() && s.GetState() == PracticeSession::State::Typing,
          L"切模式清空当前输入");
    const std::wstring aux_want = s.WantedCode();
    check(aux_want == s.Entry()->bestAux(L""), L"辅码模式下 WantedCode 取 bestAux");
    check(LoadPracticePrefs(root).AuxMode() == s.AuxMode(), L"mode 写回 practice.ini");
    const std::wstring aux_scheme = panel.m_prefs.aux_variant;
    check(!aux_scheme.empty(), L"辅码方案已选择");
    for (size_t i = 0; i < aux_want.size(); ++i)
      panel.PracticeKey(aux_want[i], kPracticeKeyNone);
    check(s.GetState() == PracticeSession::State::Correct, L"辅码模式可用辅码判定正确");
    SendMessageW(panel.GetHwnd(), WM_TIMER,
                 static_cast<WPARAM>(PracticePanel::kTimerAutoNext), 0);
    check(s.GetState() == PracticeSession::State::Typing, L"辅码模式自动下一题正常");
    panel.Click(PracticePanel::kHotMode);
    check(!s.AuxMode() && LoadPracticePrefs(root).AuxMode() == false,
          L"切回双拼并写回 mode=dp");
  }

  // 位置保存/恢复 + 拖动夹取。
  {
    RECT wr_now = {0, 0, 0, 0};
    GetWindowRect(panel.GetHwnd(), &wr_now);
    const RECT work = bamboo_popup::WorkAreaForRect(wr_now);
    check(work.right - work.left > 100 && work.bottom - work.top > 100,
          L"取得可用工作区");
    RECT off = {work.right + 200, work.bottom + 200, work.right + 700,
                work.bottom + 600};
    RECT clamped = panel.ClampRectToWorkArea(off, work);
    check(clamped.right <= work.right && clamped.bottom <= work.bottom &&
              clamped.left >= work.left && clamped.top >= work.top &&
              clamped.right - clamped.left == 500,
          L"越界窗口被夹回工作区且保持大小");
    RECT oversized = {work.left - 100, work.top - 100, work.left + 5000,
                      work.top + 5000};
    RECT fit = panel.ClampRectToWorkArea(oversized, work);
    check(fit.left == work.left && fit.top == work.top,
          L"比工作区还大的窗口贴左上角");
    panel.m_last_position.x = work.left + 23;
    panel.m_last_position.y = work.top + 31;
    panel.m_has_position = true;
    panel.SavePosition();
    POINT loaded = {-1, -1};
    check(panel.LoadSavedPosition(&loaded), L"位置文件可读回");
    check(loaded.x == work.left + 23 && loaded.y == work.top + 31,
          L"位置坐标往返一致");
    panel.Hide();
    panel.ShowAt();
    RECT wr = {0, 0, 0, 0};
    GetWindowRect(panel.GetHwnd(), &wr);
    check(wr.left == work.left + 23 && wr.top == work.top + 31,
          L"再次打开时沿用保存的位置");
  }

  // 隐藏 = 暂停：不吞键、不改 enabled；重新显示继续练习。
  {
    const bool enabled_before = LoadPracticePrefs(root).enabled;
    panel.Hide();
    check(!panel.IsVisible(), L"Hide 后面板不可见");
    check(!PracticeGateActive(), L"Hide 后门控关闭");
    check(panel.PracticeKey(L'a', kPracticeKeyNone) == false, L"Hide 后练习键不被吞");
    check(LoadPracticePrefs(root).enabled == enabled_before, L"Hide 不改 enabled");
    check(IsWindowVisible(panel.GetHwnd()) == FALSE, L"Hide 后窗口不可见");
    panel.ShowAt();
    check(panel.IsVisible() && PracticeGateActive(), L"重新显示恢复门控");
    check(LoadPracticePrefs(root).enabled, L"重新显示 enabled 仍为 1");
  }

  // 「退出」：停止练习并写 enabled=0；再次从菜单打开会重新开启。
  {
    panel.Click(PracticePanel::kHotExit);
    check(!panel.IsVisible() && !PracticeGateActive(), L"退出后隐藏并关闭门控");
    check(!LoadPracticePrefs(root).enabled, L"退出写回 enabled=0");
    check(panel.PracticeKey(L'a', kPracticeKeyNone) == false, L"退出后不吞键");
    panel.ShowAt();
    check(panel.IsVisible() && PracticeGateActive() && LoadPracticePrefs(root).enabled,
          L"退出后再次打开会重新开启并写回 enabled=1");
  }

  // 外部改配置（设置页保存）后的实时同步。
  {
    Sleep(40);
    PracticePrefs p = LoadPracticePrefs(root);
    p.scheme = L"zrm";
    p.aux_variant = L"zrm";
    p.show_hint = false;
    p.mode = kModeDp;
    SavePracticePrefs(root, p);
    panel.PollConfig();
    check(panel.m_session_scheme == L"zrm", L"配置改方案后会话切换方案");
    check(panel.m_session.GetState() == PracticeSession::State::Typing &&
              panel.m_session.Typed().empty(),
          L"换方案后重置输入");
    check(panel.m_catalog.SchemeName(L"zrm").size() > 0, L"新方案名称可解析");

    Sleep(40);
    p.show_hint = true;
    SavePracticePrefs(root, p);
    const int h0 = panel.m_height;
    panel.PollConfig();
    check(panel.m_session.HintOn() && panel.m_height > h0,
          L"外部开启提示后高度与 HintOn 同步");
    check(!panel.m_session.AuxMode(), L"外部保持双拼模式");

    Sleep(40);
    p.enabled = false;
    SavePracticePrefs(root, p);
    panel.PollConfig();
    check(!panel.IsVisible() && !PracticeGateActive(), L"外部关闭 enabled 后面板隐藏并暂停");
  }

  // 坏数据：错误态可见，但不激活门控、不吞键。
  {
    panel.m_data_dir = root + L"\\missing-data";
    panel.m_catalog_loaded = false;
    panel.m_session = PracticeSession();
    panel.m_data_error.clear();
    panel.m_has_position = false;
    panel.ShowAt();
    check(panel.IsVisible(), L"题库缺失时错误态可见");
    check(!panel.Playable() && !panel.m_enabled, L"题库缺失时不可练习");
    check(!PracticeGateActive(), L"错误态不激活门控");
    check(panel.PracticeKey(L'a', kPracticeKeyNone) == false, L"错误态不吞键");
    check(!panel.m_data_error.empty(), L"错误态给出原因");
    panel.Hide();
    check(!panel.IsVisible(), L"错误态可关闭");
  }

  panel.Destroy();
  check(!PracticeGateActive() && GetPracticeKeySink() == nullptr,
        L"销毁后门控与按键槽已清理");
  std::filesystem::remove_all(root, ec);
  panel.m_data_root.clear();
  return finish();
}

int PracticePanel::RunSnapshot(const std::wstring& directory,
                               const std::wstring& install_dir) {
  using namespace bamboo::practice;
  if (directory.empty()) return 1;
  std::error_code ec;
  std::filesystem::create_directories(directory, ec);
  if (!std::filesystem::exists(directory, ec)) return 1;
  const std::wstring dir =
      install_dir.empty() ? ModuleDir() : NormalizeDir(install_dir);
  const std::wstring data_root = NormalizeDir(directory) + L"\\data-root";
  std::filesystem::remove_all(data_root, ec);
  std::filesystem::create_directories(data_root, ec);
  PracticePrefs prefs;
  prefs.enabled = true;
  if (!SavePracticePrefs(data_root, prefs)) return 1;

  UI ui;
  PracticePanel panel(ui);
  if (!panel.Create(nullptr, dir)) return 1;
  panel.m_dpi = 96;
  panel.m_scale = 1.0f;
  panel.m_data_root = data_root;
  panel.m_prefs = LoadPracticePrefs(data_root);
  panel.m_catalog_loaded = false;
  panel.m_data_error.clear();
  panel.LoadCatalog();
  if (!panel.BuildSession()) {
    panel.Destroy();
    return 1;
  }
  panel.SyncTheme();
  panel.UpdateLayout();

  int saved = 0;
  int failed = 0;
  auto render = [&](const wchar_t* name) {
    panel.UpdateLayout();
    Gdiplus::Bitmap bitmap(panel.m_width, panel.m_height,
                           PixelFormat32bppPARGB);
    {
      Gdiplus::Graphics graphics(&bitmap);
      panel.Draw(graphics, panel.m_width, panel.m_height);
      graphics.Flush(Gdiplus::FlushIntentionSync);
    }
    CLSID clsid;
    if (PngEncoderClsid(L"image/png", &clsid) < 0) {
      ++failed;
      return;
    }
    const std::wstring path = NormalizeDir(directory) + L"\\" + name;
    if (bitmap.Save(path.c_str(), &clsid, nullptr) == Gdiplus::Ok)
      ++saved;
    else
      ++failed;
  };

  // 演示用固定题：直接用题库的第一题；不同方案下编码会变化，所以重新取。
  panel.m_session.SetHintOn(true);
  panel.m_session.ForceAuxMode(false);
  panel.m_session.ResetTyping();
  render(L"practice-hint.png");

  panel.m_session.SetHintOn(false);
  panel.m_session.ResetTyping();
  const std::wstring dp = panel.m_session.WantedCode();
  if (dp.size() == 2) {
    panel.m_session.Input(dp[0]);
    render(L"practice-typing.png");
    // 找能构成错码的第二个字母。
    const PracticeEntry* entry = panel.m_session.Entry();
    if (entry) {
      for (wchar_t c = L'a'; c <= L'z'; ++c) {
        const std::wstring t = dp.substr(0, 1) + c;
        if (!entry->accept(t, false) && !entry->prefixOk(t, false)) {
          panel.m_session.Input(c);
          break;
        }
      }
    }
    render(L"practice-wrong.png");
    panel.m_session.ResetTyping();
    panel.m_session.Input(dp[0]);
    panel.m_session.Input(dp[1]);
    render(L"practice-correct.png");
  }

  panel.m_session.ForceAuxMode(true);
  panel.m_session.SetHintOn(true);
  panel.m_session.ResetTyping();
  panel.m_session.Input(panel.m_session.WantedCode().empty()
                            ? L'a'
                            : panel.m_session.WantedCode()[0]);
  render(L"practice-aux-hint.png");

  // 错误态：指向不存在的数据目录。
  panel.m_data_dir = NormalizeDir(directory) + L"\\missing-data";
  panel.m_catalog_loaded = false;
  panel.m_data_error = L"题库索引加载失败，请重新安装本应用。";
  panel.m_session = PracticeSession();
  panel.m_prefs.show_hint = false;
  render(L"practice-error.png");

  panel.Destroy();
  return (failed == 0 && saved == 6) ? 0 : 1;
}

int RunBambooPracticePanelCommand(const wchar_t* command) {
  if (!command) return -1;
  std::wstring text = TrimText(command);
  if (text.empty()) return -1;
  const size_t space = text.find_first_of(L" \t");
  const std::wstring verb =
      space == std::wstring::npos ? text : text.substr(0, space);
  const std::wstring rest =
      space == std::wstring::npos ? std::wstring() : TrimText(text.substr(space + 1));
  if (_wcsicmp(verb.c_str(), L"/practice-selftest") == 0)
    return PracticePanel::RunSelfTest(Unquote(rest));
  if (_wcsicmp(verb.c_str(), L"/practice-snapshot") == 0) {
    const size_t bar = rest.find(L'|');
    if (bar == std::wstring::npos)
      return PracticePanel::RunSnapshot(Unquote(rest), L"");
    return PracticePanel::RunSnapshot(Unquote(rest.substr(0, bar)),
                                      Unquote(rest.substr(bar + 1)));
  }
  return -1;
}

}  // namespace weasel
