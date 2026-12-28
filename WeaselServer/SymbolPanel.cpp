#include "stdafx.h"
#include "SymbolPanel.h"

#include "BambooPopup.h"
#include "SymbolPagesData.h"
#include "SymbolTheme.h"
#include "StatusBarTheme.h"
#include "TriangleMenu.h"

#include <BambooMenu.h>
#include <BambooExtConfig.h>
#include <gdiplus.h>
#include <windowsx.h>

// stdafx.h pins NTDDI_VERSION to the Windows 8.1 baseline, which hides the
// DirectDraw/DirectWrite 5 declarations in dcommon.h and dwrite_3.h. They are
// only touched through QueryInterface at runtime, so asking the SDK for the
// declarations (before dcommon.h is first pulled in) is safe.
#undef NTDDI_VERSION
#define NTDDI_VERSION NTDDI_WIN10_RS2
#include <d2d1_1.h>
#include <dwrite_3.h>
#include <wincodec.h>
#include <wrl/client.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

#pragma comment(lib, "gdiplus.lib")
// n52: Direct2D/DirectWrite colour emoji (Noto Color Emoji / Segoe UI Emoji).
#pragma comment(lib, "d2d1.lib")
#pragma comment(lib, "dwrite.lib")
#pragma comment(lib, "windowscodecs.lib")

namespace weasel {

using Gdiplus::REAL;

const UINT SymbolPanel::WM_SYMBOL_DISMISS;
const UINT SymbolPanel::WM_SYMBOL_ESCAPE;
const UINT_PTR SymbolPanel::kToastTimer;
const UINT_PTR SymbolPanel::kLongPressTimer;
const UINT_PTR SymbolPanel::kThemeTimer;
const UINT SymbolPanel::kLongPressMs;
const UINT SymbolPanel::kThemePollMs;

SymbolPanel* SymbolPanel::s_hook_owner = nullptr;
HHOOK SymbolPanel::s_key_hook = nullptr;

namespace {

std::wstring EnvString(const wchar_t* name) {
  const DWORD needed = GetEnvironmentVariableW(name, nullptr, 0);
  if (!needed)
    return std::wstring();
  std::wstring value(needed, L'\0');
  const DWORD written = GetEnvironmentVariableW(name, &value[0], needed);
  value.resize(written);
  return value;
}

void PumpFor(int milliseconds) {
  const ULONGLONG end = GetTickCount64() + milliseconds;
  MSG msg;
  for (;;) {
    while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
      TranslateMessage(&msg);
      DispatchMessageW(&msg);
    }
    if (GetTickCount64() >= end)
      break;
    Sleep(5);
  }
}

std::string ToUtf8(const std::wstring& text) {
  if (text.empty())
    return std::string();
  const int size = WideCharToMultiByte(CP_UTF8, 0, text.c_str(),
                                       static_cast<int>(text.size()), nullptr, 0,
                                       nullptr, nullptr);
  std::string out(size > 0 ? size : 0, '\0');
  if (size > 0)
    WideCharToMultiByte(CP_UTF8, 0, text.c_str(),
                        static_cast<int>(text.size()), &out[0], size, nullptr,
                        nullptr);
  return out;
}

std::wstring TempDir() {
  wchar_t path[MAX_PATH] = {0};
  const DWORD n = GetTempPathW(MAX_PATH, path);
  return n ? std::wstring(path, n) : std::wstring(L".\\");
}

struct TestLog {
  std::vector<std::wstring> lines;
  int checks = 0;
  int failures = 0;

  void Check(bool ok, const std::wstring& name) {
    ++checks;
    if (!ok)
      ++failures;
    lines.push_back((ok ? L"PASS " : L"FAIL ") + name);
  }
  void Note(const std::wstring& text) { lines.push_back(L"NOTE " + text); }
  int Save(const std::wstring& path) const {
    std::string out = "\xEF\xBB\xBF";
    for (const std::wstring& line : lines) {
      out += ToUtf8(line);
      out += "\r\n";
    }
    out += "RESULT: ";
    out += (failures == 0) ? "PASS" : "FAIL";
    out += " checks=" + std::to_string(checks) +
           " failures=" + std::to_string(failures) + "\r\n";
    std::ofstream file(path.c_str(), std::ios::binary | std::ios::trunc);
    if (!file)
      return -1;
    file.write(out.data(), static_cast<std::streamsize>(out.size()));
    return file ? 0 : -1;
  }
};

int MeasureTextGdi(const std::wstring& text, int pixel_height, bool bold) {
  if (text.empty())
    return 0;
  HDC dc = GetDC(nullptr);
  if (!dc)
    return static_cast<int>(text.size()) * pixel_height;
  HFONT font = CreateFontW(
      -pixel_height, 0, 0, 0, bold ? FW_SEMIBOLD : FW_NORMAL, FALSE, FALSE,
      FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
      CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_DONTCARE, L"Microsoft YaHei UI");
  SIZE size = {0, 0};
  if (font) {
    HGDIOBJ old = SelectObject(dc, font);
    GetTextExtentPoint32W(dc, text.c_str(), static_cast<int>(text.size()),
                          &size);
    SelectObject(dc, old);
    DeleteObject(font);
  } else {
    size.cx = static_cast<LONG>(text.size()) * pixel_height;
  }
  ReleaseDC(nullptr, dc);
  return size.cx;
}

bool IsCjk(unsigned int cp) {
  return (cp >= 0x3000 && cp <= 0x9FFF) || (cp >= 0xF900 && cp <= 0xFAFF) ||
         (cp >= 0xFF00 && cp <= 0xFFEF);
}

enum class ItemFontKind { Ui, Emoji, Symbol };

ItemFontKind PickItemFontKind(const std::wstring& text) {
  bool cjk = false;
  bool astral = false;
  bool symbols = false;
  for (wchar_t ch : text) {
    const unsigned int cp = static_cast<unsigned int>(ch);
    if (cp >= 0xD800 && cp <= 0xDFFF) {
      astral = true;
      continue;
    }
    if (IsCjk(cp))
      cjk = true;
    else if (cp >= 0x2000 && cp <= 0x2BFF)
      symbols = true;
  }
  if (cjk)
    return ItemFontKind::Ui;
  if (astral)
    return ItemFontKind::Emoji;
  if (symbols)
    return ItemFontKind::Symbol;
  return ItemFontKind::Ui;
}

const Gdiplus::FontFamily* PickUiFamily(Gdiplus::FontFamily& yahei,
                                        Gdiplus::FontFamily& segoe) {
  if (yahei.IsAvailable())
    return &yahei;
  if (segoe.IsAvailable())
    return &segoe;
  return Gdiplus::FontFamily::GenericSansSerif();
}

bool InjectUnicodeText(const std::wstring& text) {
  if (text.empty())
    return true;
  if (!GetForegroundWindow())
    return false;
  std::vector<INPUT> inputs;
  inputs.reserve(text.size() * 2);
  for (wchar_t ch : text) {
    INPUT down = {};
    down.type = INPUT_KEYBOARD;
    down.ki.wVk = 0;
    down.ki.wScan = ch;
    down.ki.dwFlags = KEYEVENTF_UNICODE;
    INPUT up = down;
    up.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
    inputs.push_back(down);
    inputs.push_back(up);
  }
  const UINT total = static_cast<UINT>(inputs.size());
  const UINT sent = SendInput(total, inputs.data(), sizeof(INPUT));
  return sent == total;
}

// n16q: in default mode the symbol panel uses the status bar's black surface
// with white glyphs.  Follow-theme mode maps the same resolver as the status
// bar, so the panel keeps the selected theme's background, text and highlight.
SymbolTheme StatusBarPanelTheme(const UIStyle& style, bool follow_theme) {
  using namespace bamboo_statusbar_theme;
  return ResolvePalette(style, follow_theme ? ColorMode::FollowTheme
                                            : ColorMode::Default)
      .popup;
}

void FillTabArrow(Gdiplus::Graphics& g, const RECT& rect, COLORREF color,
                  BYTE alpha, float scale) {
  const float cx = (rect.left + rect.right) * 0.5f;
  const float cy = (rect.top + rect.bottom) * 0.5f;
  const float hw = 3.4f * scale;
  const float hh = 2.2f * scale;
  Gdiplus::PointF points[3] = {
      Gdiplus::PointF(cx - hw, cy - hh * 0.7f),
      Gdiplus::PointF(cx + hw, cy - hh * 0.7f),
      Gdiplus::PointF(cx, cy + hh * 1.3f)};
  Gdiplus::SolidBrush brush(bamboo_popup::ToColor(color, alpha));
  g.FillPolygon(&brush, points, 3);
}

int EncoderClsid(const WCHAR* mime, CLSID* clsid) {
  UINT count = 0;
  UINT bytes = 0;
  Gdiplus::GetImageEncodersSize(&count, &bytes);
  if (!bytes)
    return -1;
  std::vector<BYTE> buffer(bytes);
  Gdiplus::ImageCodecInfo* info =
      reinterpret_cast<Gdiplus::ImageCodecInfo*>(buffer.data());
  Gdiplus::GetImageEncoders(count, bytes, info);
  for (UINT i = 0; i < count; ++i) {
    if (wcscmp(info[i].MimeType, mime) == 0) {
      *clsid = info[i].Clsid;
      return static_cast<int>(i);
    }
  }
  return -1;
}

struct InjectTestState {
  std::wstring received;
};

LRESULT CALLBACK InjectTestWndProc(HWND hwnd,
                                   UINT message,
                                   WPARAM wparam,
                                   LPARAM lparam) {
  if (message == WM_NCCREATE) {
    const CREATESTRUCTW* cs = reinterpret_cast<const CREATESTRUCTW*>(lparam);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA,
                      reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
    return TRUE;
  }
  if (message == WM_CHAR) {
    InjectTestState* state = reinterpret_cast<InjectTestState*>(
        GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (state)
      state->received.push_back(static_cast<wchar_t>(wparam));
    return 0;
  }
  return DefWindowProcW(hwnd, message, wparam, lparam);
}

// ---- n52: colour emoji rendering -----------------------------------------
// Noto Color Emoji is a CBDT/CBLC bitmap font.  GDI+ splits ZWJ/flag/keycap
// sequences into their pieces and its fallback cannot draw the newer code
// points at all (tofu boxes).  Direct2D's software WIC render target with
// D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT shapes the sequence and draws the
// colour glyph.  The premultiplied result is cached and composited with
// Gdiplus::Graphics::DrawImage, so the panel paint path (including the
// layered window) and all non-emoji pages stay unchanged.  Without the
// downloaded font the same path falls back to the system "Segoe UI Emoji".

const size_t kEmojiCacheMax = 512;

// Code points that make a symbol an emoji presentation candidate even on
// pages other than PAGE_EMOJI (favourites reuse recorded symbols).  Only the
// BMP ranges used by emoji data are listed; the emoji page itself always uses
// the colour path.
bool IsEmojiColorText(const std::wstring& text) {
  for (const wchar_t ch : text) {
    const unsigned int cp = static_cast<unsigned int>(ch);
    if (cp >= 0xD800 && cp <= 0xDFFF)  // surrogate pair (astral emoji)
      return true;
    if (cp == 0x200D || cp == 0xFE0F || cp == 0x20E3)
      return true;
    if (cp == 0x00A9 || cp == 0x00AE || cp == 0x203C || cp == 0x2049 ||
        cp == 0x2122 || cp == 0x2139 || cp == 0x24C2 || cp == 0x3030 ||
        cp == 0x303D || cp == 0x3297 || cp == 0x3299)
      return true;
    if ((cp >= 0x2194 && cp <= 0x21AA) || (cp >= 0x231A && cp <= 0x23FA) ||
        (cp >= 0x25AA && cp <= 0x25FE) || (cp >= 0x2600 && cp <= 0x27BF) ||
        (cp >= 0x2934 && cp <= 0x2935) || (cp >= 0x2B05 && cp <= 0x2B55))
      return true;
  }
  return false;
}

class EmojiRenderer {
 public:
  static EmojiRenderer& Instance() {
    // Process-lifetime singleton on purpose: WeaselServer calls
    // CoUninitialize before static destructors run, so releasing DirectWrite /
    // WIC / GDI+ objects there could touch already torn-down runtimes.  The
    // renderer is only ever needed while the process is alive.
    static EmojiRenderer* renderer = new EmojiRenderer();
    return *renderer;
  }

  // Re-reads the font file signature (path, size, mtime).  A change drops the
  // private collection and every cached glyph; the next Draw() rebuilds it,
  // so downloading or removing the font takes effect on the next repaint
  // without restarting WeaselServer.
  void SyncFontSource() {
    if (!EnsureInit())
      return;
    const std::wstring path =
        bamboo::BambooDataRoot() + L"\\fonts\\NotoColorEmoji.ttf";
    std::wstring signature = path;
    WIN32_FILE_ATTRIBUTE_DATA info = {};
    bool exists = false;
    if (GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &info) &&
        !(info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) {
      exists = true;
      wchar_t tail[96];
      swprintf_s(tail, L"|%08lX|%08lX|%08lX%08lX",
                 static_cast<unsigned long>(info.nFileSizeHigh),
                 static_cast<unsigned long>(info.nFileSizeLow),
                 static_cast<unsigned long>(info.ftLastWriteTime.dwHighDateTime),
                 static_cast<unsigned long>(info.ftLastWriteTime.dwLowDateTime));
      signature += tail;
    }
    if (signature == m_font_signature)
      return;
    m_font_signature = signature;
    m_noto.Reset();
    m_cache.clear();
    if (exists)
      BuildFontCollection(path);
  }

  // Returns a cached cell-sized bitmap (premultiplied alpha) or nullptr when
  // the colour path is unavailable; the caller then falls back to GDI+.
  Gdiplus::Bitmap* Draw(const std::wstring& text,
                        int width,
                        int height,
                        float font_px,
                        COLORREF color) {
    if (!m_init_ok || text.empty() || width <= 0 || height <= 0 ||
        width > 1024 || height > 1024)
      return nullptr;
    const int font_q =
        static_cast<int>(std::lround(font_px * 4.f));
    if (font_q < 8)
      return nullptr;
    wchar_t tail[96];
    swprintf_s(tail, L"|%d|%d|%d|%06lX", width, height, font_q,
               static_cast<unsigned long>(color & 0xFFFFFF));
    std::wstring key = text + tail;
    auto found = m_cache.find(key);
    if (found != m_cache.end())
      return found->second.image.get();
    if (m_cache.size() >= kEmojiCacheMax)
      m_cache.clear();
    EmojiCacheEntry entry;
    if (!RenderToPixels(text, width, height, static_cast<float>(font_q) / 4.f,
                        color, &entry.pixels))
      return nullptr;
    entry.image.reset(new Gdiplus::Bitmap(
        width, height, width * 4, PixelFormat32bppPARGB, entry.pixels.data()));
    if (!entry.image || entry.image->GetLastStatus() != Gdiplus::Ok)
      return nullptr;
    auto inserted = m_cache.emplace(std::move(key), std::move(entry));
    return inserted.first->second.image.get();
  }

  bool HasPrivateFont() const { return m_noto.Get() != nullptr; }
  size_t CachedGlyphCount() const { return m_cache.size(); }

  // Test-only helper: shapes `text` with the active font source and reports
  // how many glyph runs / glyphs DirectWrite produced.  A ZWJ family, flag or
  // keycap sequence should count one glyph; without shaping each code point
  // would come out as its own glyph.
  bool ShapeStats(const std::wstring& text, float font_px, int* glyphs,
                  int* runs, float* advance) {
    if (!m_init_ok || text.empty() || !glyphs || !runs || !advance)
      return false;
    *glyphs = 0;
    *runs = 0;
    *advance = 0.f;
    const bool private_font = m_noto.Get() != nullptr;
    const wchar_t* family =
        private_font ? L"Noto Color Emoji" : L"Segoe UI Emoji";
    IDWriteFontCollection* collection =
        private_font ? m_noto.Get() : nullptr;
    Microsoft::WRL::ComPtr<IDWriteTextFormat> format;
    HRESULT hr = m_dw->CreateTextFormat(
        family, collection, DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STYLE_NORMAL,
        DWRITE_FONT_STRETCH_NORMAL, font_px, L"en-us", &format);
    if (FAILED(hr))
      return false;
    format->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
    Microsoft::WRL::ComPtr<IDWriteTextLayout> layout;
    hr = m_dw->CreateTextLayout(
        text.c_str(), static_cast<UINT32>(text.size()), format.Get(), 256.f,
        256.f, &layout);
    if (FAILED(hr))
      return false;
    CountingTextRenderer counter;
    hr = layout->Draw(nullptr, &counter, 0.f, 0.f);
    if (FAILED(hr))
      return false;
    DWRITE_TEXT_METRICS metrics = {};
    layout->GetMetrics(&metrics);
    *glyphs = counter.glyphs;
    *runs = counter.runs;
    *advance = metrics.widthIncludingTrailingWhitespace;
    return counter.runs > 0;
  }

 private:
  struct CountingTextRenderer : public IDWriteTextRenderer {
    ULONG STDMETHODCALLTYPE AddRef() override { return 1; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid,
                                             void** object) override {
      if (riid == __uuidof(IUnknown) || riid == __uuidof(IDWriteTextRenderer) ||
          riid == __uuidof(IDWritePixelSnapping)) {
        *object = this;
        return S_OK;
      }
      *object = nullptr;
      return E_NOINTERFACE;
    }
    HRESULT STDMETHODCALLTYPE IsPixelSnappingDisabled(
        void*, BOOL* disabled) override {
      *disabled = TRUE;
      return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetCurrentTransform(
        void*, DWRITE_MATRIX* transform) override {
      *transform = DWRITE_MATRIX{1.f, 0.f, 0.f, 1.f, 0.f, 0.f};
      return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetPixelsPerDip(void*, FLOAT* dip) override {
      *dip = 1.f;
      return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DrawGlyphRun(
        void*, FLOAT, FLOAT, DWRITE_MEASURING_MODE,
        const DWRITE_GLYPH_RUN* run, const DWRITE_GLYPH_RUN_DESCRIPTION*,
        IUnknown*) override {
      ++runs;
      if (run)
        glyphs += static_cast<int>(run->glyphCount);
      return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DrawUnderline(void*, FLOAT, FLOAT,
                                             const DWRITE_UNDERLINE*,
                                             IUnknown*) override {
      return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DrawStrikethrough(void*, FLOAT, FLOAT,
                                                 const DWRITE_STRIKETHROUGH*,
                                                 IUnknown*) override {
      return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DrawInlineObject(void*, FLOAT, FLOAT,
                                                IDWriteInlineObject*, BOOL, BOOL,
                                                IUnknown*) override {
      return S_OK;
    }
    int glyphs = 0;
    int runs = 0;
  };

  struct EmojiCacheEntry {
    std::vector<BYTE> pixels;
    std::unique_ptr<Gdiplus::Bitmap> image;
  };

  bool EnsureInit() {
    if (m_init_tried)
      return m_init_ok;
    m_init_tried = true;
    // WeaselServer may already have initialised COM on this thread; an
    // RPC_E_CHANGED_MODE answer is fine because WIC still works.
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr,
                                CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&m_wic))))
      return false;
    if (FAILED(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,
                                 IID_PPV_ARGS(&m_d2d))))
      return false;
    if (FAILED(DWriteCreateFactory(
            DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
            reinterpret_cast<IUnknown**>(m_dw.GetAddressOf()))))
      return false;
    if (FAILED(m_dw.As(&m_dw5)))
      return false;
    m_init_ok = true;
    return true;
  }

  void BuildFontCollection(const std::wstring& path) {
    if (m_dw5.Get() == nullptr)
      return;
    Microsoft::WRL::ComPtr<IDWriteFontSetBuilder> builder;
    HRESULT hr = m_dw5->CreateFontSetBuilder(&builder);
    Microsoft::WRL::ComPtr<IDWriteFontSetBuilder1> builder1;
    if (SUCCEEDED(hr))
      hr = builder.As(&builder1);
    Microsoft::WRL::ComPtr<IDWriteFontFile> file;
    if (SUCCEEDED(hr))
      hr = m_dw->CreateFontFileReference(path.c_str(), nullptr, &file);
    if (SUCCEEDED(hr))
      hr = builder1->AddFontFile(file.Get());
    Microsoft::WRL::ComPtr<IDWriteFontSet> set;
    if (SUCCEEDED(hr))
      hr = builder1->CreateFontSet(&set);
    Microsoft::WRL::ComPtr<IDWriteFontCollection1> collection;
    if (SUCCEEDED(hr))
      hr = m_dw5->CreateFontCollectionFromFontSet(set.Get(), &collection);
    if (FAILED(hr) || collection.Get() == nullptr ||
        collection->GetFontFamilyCount() < 1)
      return;
    m_noto = collection;
  }

  bool RenderToPixels(const std::wstring& text,
                      int width,
                      int height,
                      float font_px,
                      COLORREF color,
                      std::vector<BYTE>* out) {
    Microsoft::WRL::ComPtr<IWICBitmap> target;
    HRESULT hr = m_wic->CreateBitmap(
        static_cast<UINT>(width), static_cast<UINT>(height),
        GUID_WICPixelFormat32bppPBGRA, WICBitmapCacheOnLoad, &target);
    if (FAILED(hr))
      return false;
    const D2D1_RENDER_TARGET_PROPERTIES props = D2D1::RenderTargetProperties(
        D2D1_RENDER_TARGET_TYPE_SOFTWARE,
        D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM,
                          D2D1_ALPHA_MODE_PREMULTIPLIED),
        96.0f, 96.0f);
    Microsoft::WRL::ComPtr<ID2D1RenderTarget> rt;
    hr = m_d2d->CreateWicBitmapRenderTarget(target.Get(), &props, &rt);
    if (FAILED(hr))
      return false;
    const bool private_font = m_noto.Get() != nullptr;
    const wchar_t* family =
        private_font ? L"Noto Color Emoji" : L"Segoe UI Emoji";
    IDWriteFontCollection* collection =
        private_font ? m_noto.Get() : nullptr;
    Microsoft::WRL::ComPtr<IDWriteTextFormat> format;
    hr = m_dw->CreateTextFormat(
        family, collection, DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STYLE_NORMAL,
        DWRITE_FONT_STRETCH_NORMAL, font_px, L"en-us", &format);
    if (FAILED(hr))
      return false;
    format->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_CENTER);
    format->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
    format->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
    Microsoft::WRL::ComPtr<IDWriteTextLayout> layout;
    hr = m_dw->CreateTextLayout(
        text.c_str(), static_cast<UINT32>(text.size()), format.Get(),
        static_cast<float>(width), static_cast<float>(height), &layout);
    if (FAILED(hr))
      return false;
    rt->BeginDraw();
    rt->Clear(nullptr);  // transparent black; the panel backdrop shows through
    Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> brush;
    const D2D1_COLOR_F ink =
        D2D1::ColorF(GetRValue(color) / 255.0f, GetGValue(color) / 255.0f,
                     GetBValue(color) / 255.0f, 1.0f);
    if (SUCCEEDED(rt->CreateSolidColorBrush(ink, &brush))) {
      rt->DrawTextLayout(D2D1::Point2F(0.f, 0.f), layout.Get(), brush.Get(),
                         D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT);
    }
    hr = rt->EndDraw();
    if (FAILED(hr))
      return false;
    WICRect rect = {0, 0, width, height};
    Microsoft::WRL::ComPtr<IWICBitmapLock> lock;
    hr = target->Lock(&rect, WICBitmapLockRead, &lock);
    if (FAILED(hr))
      return false;
    UINT stride = 0;
    hr = lock->GetStride(&stride);
    if (FAILED(hr) || stride < static_cast<UINT>(width * 4))
      return false;
    UINT buffer_size = 0;
    BYTE* data = nullptr;
    hr = lock->GetDataPointer(&buffer_size, &data);
    if (FAILED(hr) || data == nullptr)
      return false;
    const size_t row_bytes = static_cast<size_t>(width) * 4;
    if (buffer_size < (static_cast<size_t>(height) - 1) * stride + row_bytes)
      return false;
    out->resize(row_bytes * static_cast<size_t>(height));
    for (int y = 0; y < height; ++y)
      std::memcpy(out->data() + static_cast<size_t>(y) * row_bytes,
                  data + static_cast<size_t>(y) * stride, row_bytes);
    return true;
  }

  bool m_init_tried = false;
  bool m_init_ok = false;
  Microsoft::WRL::ComPtr<IWICImagingFactory> m_wic;
  Microsoft::WRL::ComPtr<ID2D1Factory> m_d2d;
  Microsoft::WRL::ComPtr<IDWriteFactory> m_dw;
  Microsoft::WRL::ComPtr<IDWriteFactory5> m_dw5;
  Microsoft::WRL::ComPtr<IDWriteFontCollection1> m_noto;
  std::wstring m_font_signature;
  std::unordered_map<std::wstring, EmojiCacheEntry> m_cache;
};

}  // namespace

SymbolPanel::SymbolPanel(UI& ui) : m_ui(ui) {}

SymbolPanel::~SymbolPanel() { Destroy(); }

BOOL SymbolPanel::Create(HWND owner) {
  if (m_hwnd)
    return TRUE;
  if (!bamboo_menu::GdiplusToken())
    return FALSE;
  const wchar_t* class_name = L"BambooIMESymbolPanel";
  HINSTANCE instance = GetModuleHandleW(nullptr);
  WNDCLASSEXW wc = {sizeof(wc)};
  if (!GetClassInfoExW(instance, class_name, &wc)) {
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = &SymbolPanel::WindowProc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = class_name;
    if (!RegisterClassExW(&wc))
      return FALSE;
  }
  const DWORD ex_style = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE |
                         WS_EX_TOPMOST;
  m_hwnd = CreateWindowExW(ex_style, class_name, L"", WS_POPUP, 0, 0, 10, 10,
                           owner, nullptr, instance, this);
  if (!m_hwnd)
    return FALSE;
  SetWindowLongPtrW(m_hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(this));
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  m_scale = m_dpi / 96.0f;
  return TRUE;
}

void SymbolPanel::Destroy() {
  if (m_hwnd) {
    RemoveHooks();
    KillTimer(m_hwnd, kToastTimer);
    KillTimer(m_hwnd, kLongPressTimer);
    KillTimer(m_hwnd, kThemeTimer);
    HWND hwnd = m_hwnd;
    m_hwnd = nullptr;
    DestroyWindow(hwnd);
  }
}

bool SymbolPanel::IsVisible() const {
  return m_hwnd && IsWindowVisible(m_hwnd) != FALSE;
}

void SymbolPanel::RequestDismiss() {
  if (m_hwnd)
    PostMessageW(m_hwnd, WM_SYMBOL_DISMISS, 0, 0);
}

int SymbolPanel::PageCount() const {
  return static_cast<int>(bamboo_symbols::Pages().size());
}

int SymbolPanel::Columns() const {
  const auto& pages = bamboo_symbols::Pages();
  if (m_page < 0 || m_page >= static_cast<int>(pages.size()))
    return 6;
  return bamboo_popup::ClampInt(pages[m_page].columns, 1, 8);
}

int SymbolPanel::CellWidth() const {
  if (m_grid_columns <= 0)
    return 1;
  return (m_grid_rect.right - m_grid_rect.left) / m_grid_columns;
}

RECT SymbolPanel::TabClientRect(int index) const {
  RECT r = {0, 0, 0, 0};
  if (index < 0 || index >= static_cast<int>(m_tabs.size()))
    return r;
  const int offset = m_tab_bar.left - m_tab_scroll_x;
  r.left = offset + m_tabs[index].left;
  r.right = offset + m_tabs[index].right;
  r.top = m_tab_bar.top;
  r.bottom = m_tab_bar.bottom;
  return r;
}

RECT SymbolPanel::TabLabelClientRect(int index) const {
  RECT r = {0, 0, 0, 0};
  if (index < 0 || index >= static_cast<int>(m_tabs.size()))
    return r;
  const int offset = m_tab_bar.left - m_tab_scroll_x;
  r.left = offset + m_tabs[index].label_left;
  r.right = offset + m_tabs[index].label_right;
  r.top = m_tab_bar.top;
  r.bottom = m_tab_bar.bottom;
  return r;
}

RECT SymbolPanel::TabArrowClientRect(int index) const {
  RECT r = {0, 0, 0, 0};
  if (index < 0 || index >= static_cast<int>(m_tabs.size()))
    return r;
  const int offset = m_tab_bar.left - m_tab_scroll_x;
  r.left = offset + m_tabs[index].arrow_left;
  r.right = offset + m_tabs[index].arrow_right;
  r.top = m_tab_bar.top;
  r.bottom = m_tab_bar.bottom;
  return r;
}

int SymbolPanel::TabAt(POINT client) const {
  if (client.y < m_tab_bar.top || client.y >= m_tab_bar.bottom)
    return -1;
  if (client.x < m_tab_bar.left || client.x >= m_tab_bar.right)
    return -1;
  const int content_x = client.x - m_tab_bar.left + m_tab_scroll_x;
  for (int i = 0; i < static_cast<int>(m_tabs.size()); ++i) {
    if (content_x >= m_tabs[i].left && content_x < m_tabs[i].right)
      return i;
  }
  return -1;
}

int SymbolPanel::ArrowAt(POINT client) const {
  if (client.y < m_tab_bar.top || client.y >= m_tab_bar.bottom)
    return -1;
  if (client.x < m_tab_bar.left || client.x >= m_tab_bar.right)
    return -1;
  const int content_x = client.x - m_tab_bar.left + m_tab_scroll_x;
  for (int i = 0; i < static_cast<int>(m_tabs.size()); ++i) {
    if (!m_tabs[i].has_arrow)
      continue;
    if (content_x >= m_tabs[i].arrow_left &&
        content_x < m_tabs[i].arrow_right)
      return i;
  }
  return -1;
}

int SymbolPanel::ItemAt(POINT client) const {
  if (!PtInRect(&m_grid_rect, client))
    return -1;
  if (m_grid_columns <= 0)
    return -1;
  const int cell_w = CellWidth();
  if (cell_w <= 0)
    return -1;
  const int rel_y = client.y - m_grid_rect.top + m_scroll;
  if (rel_y < 0)
    return -1;
  const int row = rel_y / m_row_height;
  const int col = (client.x - m_grid_rect.left) / cell_w;
  if (col < 0 || col >= m_grid_columns)
    return -1;
  const int index = row * m_grid_columns + col;
  if (index < 0 || index >= static_cast<int>(m_items.size()))
    return -1;
  return index;
}

int SymbolPanel::PopupItemAt(POINT client) const {
  if (!m_group_popup_open)
    return -1;
  if (!PtInRect(&m_popup_rect, client))
    return -1;
  const auto& pages = bamboo_symbols::Pages();
  if (m_popup_page < 0 || m_popup_page >= static_cast<int>(pages.size()))
    return -1;
  const int rel_y = client.y - m_popup_rect.top -
                    static_cast<int>(std::lround(1.f * m_scale)) +
                    m_popup_scroll;
  if (rel_y < 0)
    return -1;
  const int index = rel_y / m_popup_item_height;
  if (index < 0 || index >= static_cast<int>(pages[m_popup_page].groups.size()))
    return -1;
  return index;
}

void SymbolPanel::UpdateLayout() {
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  m_scale = m_dpi / 96.0f;
  const float s = m_scale;
  const int pad = static_cast<int>(std::lround(8.f * s));
  const int tab_top = static_cast<int>(std::lround(4.f * s));
  const int tab_h = static_cast<int>(std::lround(32.f * s));
  // n16q: reserve a square exit button at the far right of the tab row.
  const int outer_right = m_width - pad;
  m_exit_rect.left = outer_right - tab_h;
  m_exit_rect.top = tab_top;
  m_exit_rect.right = outer_right;
  m_exit_rect.bottom = tab_top + tab_h;
  m_tab_bar.left = pad;
  m_tab_bar.top = tab_top;
  m_tab_bar.right =
      (std::max)(m_tab_bar.left,
                 m_exit_rect.left - static_cast<int>(std::lround(4.f * s)));
  m_tab_bar.bottom = tab_top + tab_h;
  m_tab_strip_width =
      (std::max)(0, static_cast<int>(m_tab_bar.right - m_tab_bar.left));
  m_grid_rect.left = pad;
  m_grid_rect.top = m_tab_bar.bottom + static_cast<int>(std::lround(3.f * s));
  m_grid_rect.right = m_width - pad;
  m_grid_rect.bottom = m_height - static_cast<int>(std::lround(2.f * s));
  m_row_height = (std::max)(1, static_cast<int>(std::lround(46.f * s)));
  m_grid_columns = (std::min)(8, (std::max)(1, Columns()));
}

void SymbolPanel::RebuildTabs(bool center_selected) {
  const auto& pages = bamboo_symbols::Pages();
  const float s = m_scale;
  m_tabs.clear();
  const int gap = static_cast<int>(std::lround(2.f * s));
  int x = 0;
  for (int i = 0; i < static_cast<int>(pages.size()); ++i) {
    const bamboo_symbols::Page& page = pages[i];
    std::wstring text(page.title);
    if (i == m_page && m_group > 0 &&
        m_group < static_cast<int>(page.groups.size())) {
      text += L"\u00B7";
      text += std::wstring(page.groups[m_group].name);
    }
    const bool has_arrow =
        page.groups.size() > 1 && i != bamboo_symbols::PAGE_FAVORITE;
    const int text_w =
        MeasureTextGdi(text, static_cast<int>(std::lround(14.f * s)),
                       i == m_page) +
        2;
    const int arrow_w = static_cast<int>(std::lround(12.f * s));
    const int left_pad = static_cast<int>(std::lround(8.f * s));
    const int right_pad =
        has_arrow ? static_cast<int>(std::lround(2.f * s))
                  : static_cast<int>(std::lround(8.f * s));
    const int tab_w =
        left_pad + text_w + (has_arrow ? arrow_w + right_pad : right_pad);
    TabLayout tab;
    x += gap;
    tab.left = x;
    tab.right = x + tab_w;
    tab.label_left = x + left_pad;
    tab.label_right = tab.label_left + text_w;
    tab.has_arrow = has_arrow;
    if (has_arrow) {
      tab.arrow_left = tab.right - right_pad - arrow_w;
      tab.arrow_right = tab.right - right_pad;
    } else {
      tab.arrow_left = 0;
      tab.arrow_right = 0;
    }
    tab.text = text;
    m_tabs.push_back(tab);
    x += tab_w + gap;
  }
  m_tab_content_width = x;
    m_tab_strip_width =
        (std::max)(0, static_cast<int>(m_tab_bar.right - m_tab_bar.left));
  const int max_scroll = (std::max)(0, m_tab_content_width - m_tab_strip_width);
  if (center_selected && m_page >= 0 &&
      m_page < static_cast<int>(m_tabs.size())) {
    const int tab_w = m_tabs[m_page].right - m_tabs[m_page].left;
    m_tab_scroll_x = bamboo_popup::ClampInt(
        m_tabs[m_page].left - (m_tab_strip_width - tab_w) / 2, 0, max_scroll);
  } else {
    m_tab_scroll_x =
        bamboo_popup::ClampInt(m_tab_scroll_x, 0, max_scroll);
  }
}

void SymbolPanel::EnsureSelectedTabVisible() {
  if (m_tabs.empty() || m_page < 0 ||
      m_page >= static_cast<int>(m_tabs.size()))
    return;
    m_tab_strip_width =
        (std::max)(0, static_cast<int>(m_tab_bar.right - m_tab_bar.left));
  const int max_scroll = (std::max)(0, m_tab_content_width - m_tab_strip_width);
  if (max_scroll == 0) {
    m_tab_scroll_x = 0;
    return;
  }
  const int tab_left = m_tabs[m_page].left;
  const int tab_width = m_tabs[m_page].right - m_tabs[m_page].left;
  const int desired = tab_left - (m_tab_strip_width - tab_width) / 2;
  m_tab_scroll_x = bamboo_popup::ClampInt(desired, 0, max_scroll);
}

void SymbolPanel::RebuildItems() {
  m_items.clear();
  const auto& pages = bamboo_symbols::Pages();
  if (m_page == bamboo_symbols::PAGE_FAVORITE) {
    m_items = m_usage.Favorites();
    return;
  }
  if (m_page < 0 || m_page >= static_cast<int>(pages.size()))
    return;
  const auto& groups = pages[m_page].groups;
  if (m_group < 0 || m_group >= static_cast<int>(groups.size()))
    return;
  m_items = groups[m_group].items;
}

void SymbolPanel::UpdateScrollRange() {
  const int cols = (std::max)(1, m_grid_columns);
  const int rows =
      static_cast<int>((m_items.size() + static_cast<size_t>(cols) - 1) /
                       static_cast<size_t>(cols));
  const int content_h = rows * m_row_height;
    const int view_h =
        (std::max)(0, static_cast<int>(m_grid_rect.bottom - m_grid_rect.top));
  m_max_scroll = (std::max)(0, content_h - view_h);
  m_scroll = bamboo_popup::ClampInt(m_scroll, 0, m_max_scroll);
}

void SymbolPanel::ShowToast(const std::wstring& text, UINT duration_ms) {
  m_toast = text;
  m_toast_until = GetTickCount64() + duration_ms;
  if (m_hwnd)
    SetTimer(m_hwnd, kToastTimer, duration_ms, nullptr);
  Paint();
}

void SymbolPanel::ClearToast() {
  m_toast.clear();
  m_toast_until = 0;
  if (m_hwnd)
    KillTimer(m_hwnd, kToastTimer);
}

void SymbolPanel::ComputePopupRect() {
  const auto& pages = bamboo_symbols::Pages();
  if (m_popup_page < 0 || m_popup_page >= static_cast<int>(pages.size()))
    return;
  const bamboo_symbols::Page& page = pages[m_popup_page];
  const int count = static_cast<int>(page.groups.size());
  const int font_px = static_cast<int>(std::lround(15.f * m_scale));
  int max_text = 0;
  for (int i = 0; i < count; ++i) {
    std::wstring label =
        (i == m_group ? std::wstring(L"\u2713 ") : std::wstring()) +
        page.groups[i].name;
    max_text = (std::max)(max_text, MeasureTextGdi(label, font_px, false));
  }
  int w = max_text + static_cast<int>(std::lround(28.f * m_scale));
  w = bamboo_popup::ClampInt(w,
                             static_cast<int>(std::lround(88.f * m_scale)),
                             static_cast<int>(std::lround(220.f * m_scale)));
  if (w > m_width - static_cast<int>(std::lround(8.f * m_scale)))
    w = (std::max)(static_cast<int>(std::lround(88.f * m_scale)),
                   m_width - static_cast<int>(std::lround(8.f * m_scale)));
  const RECT arrow = TabArrowClientRect(m_popup_page);
  const int anchor_cx = (arrow.left + arrow.right) / 2;
  int left = anchor_cx - w / 2;
  left = bamboo_popup::ClampInt(left,
                                static_cast<int>(std::lround(4.f * m_scale)),
                                m_width - w -
                                    static_cast<int>(std::lround(4.f * m_scale)));
  const int top = m_tab_bar.bottom;
  int room = m_height - top - static_cast<int>(std::lround(6.f * m_scale));
  if (room < 0)
    room = 0;
  const int desired =
      count * m_popup_item_height +
      static_cast<int>(std::lround(2.f * m_scale));
  int h = (std::min)(desired,
                     (std::min)(static_cast<int>(std::lround(252.f * m_scale)),
                                room));
  if (h < 0)
    h = 0;
  m_popup_rect.left = left;
  m_popup_rect.top = top;
  m_popup_rect.right = left + w;
  m_popup_rect.bottom = top + h;
  m_popup_max_scroll = (std::max)(0, desired - h);
  m_popup_scroll =
      bamboo_popup::ClampInt(m_popup_scroll, 0, m_popup_max_scroll);
}

void SymbolPanel::ComputeConfirmRects() {
  const float s = m_scale;
  const int w = (std::min)(static_cast<int>(std::lround(320.f * s)),
                           m_width - static_cast<int>(std::lround(16.f * s)));
  const int line_h = static_cast<int>(std::lround(19.f * s));
  const int btn_h = static_cast<int>(std::lround(36.f * s));
  const int h = static_cast<int>(std::lround(16.f * s)) +
                static_cast<int>(std::lround(24.f * s)) +
                static_cast<int>(std::lround(10.f * s)) + 2 * line_h +
                static_cast<int>(std::lround(16.f * s)) + btn_h +
                static_cast<int>(std::lround(10.f * s));
  const int left = (m_width - w) / 2;
  const int top = (m_height - h) / 2;
  m_confirm_rect.left = left;
  m_confirm_rect.top = top;
  m_confirm_rect.right = left + w;
  m_confirm_rect.bottom = top + h;
  const int font_px = static_cast<int>(std::lround(14.f * s));
  const int cancel_w =
      (std::max)(static_cast<int>(std::lround(64.f * s)),
                 MeasureTextGdi(L"\u53D6\u6D88", font_px, true) +
                     static_cast<int>(std::lround(24.f * s)));
  const int clear_w =
      (std::max)(static_cast<int>(std::lround(64.f * s)),
                 MeasureTextGdi(L"\u6E05\u7A7A", font_px, true) +
                     static_cast<int>(std::lround(24.f * s)));
  const int by_top = m_confirm_rect.bottom -
                     static_cast<int>(std::lround(10.f * s)) - btn_h;
  const int right = m_confirm_rect.right -
                    static_cast<int>(std::lround(10.f * s));
  m_confirm_clear.left = right - clear_w;
  m_confirm_clear.top = by_top;
  m_confirm_clear.right = right;
  m_confirm_clear.bottom = by_top + btn_h;
  m_confirm_cancel.left = m_confirm_clear.left - cancel_w;
  m_confirm_cancel.top = by_top;
  m_confirm_cancel.right = m_confirm_clear.left;
  m_confirm_cancel.bottom = by_top + btn_h;
}

void SymbolPanel::OpenClearConfirmInternal() {
  m_group_popup_open = false;
  m_confirm_open = true;
  m_confirm_hover = 0;
  m_confirm_pressed = 0;
  m_pressed_item = -1;
  m_hover_item = -1;
  ComputeConfirmRects();
  Paint();
}

bool SymbolPanel::OpenClearConfirm() {
  if (m_usage.Favorites().empty()) {
    ShowToast(L"\u5E38\u7528\u8BB0\u5F55\u5DF2\u7ECF\u662F\u7A7A\u7684");
    return false;
  }
  OpenClearConfirmInternal();
  return true;
}

void SymbolPanel::CancelClearConfirm() {
  if (!m_confirm_open)
    return;
  m_confirm_open = false;
  m_confirm_pressed = 0;
  m_confirm_hover = 0;
  Paint();
}

void SymbolPanel::ConfirmClearFavorites() {
  if (!m_confirm_open)
    return;
  m_confirm_open = false;
  m_confirm_pressed = 0;
  m_confirm_hover = 0;
  m_usage.Clear();
  if (m_page == bamboo_symbols::PAGE_FAVORITE) {
    RebuildItems();
    UpdateScrollRange();
  }
  ShowToast(L"\u5DF2\u6E05\u7A7A\u5E38\u7528\u8BB0\u5F55");
}

bool SymbolPanel::OpenGroupPopup(int page) {
  const auto& pages = bamboo_symbols::Pages();
  if (page < 0 || page >= static_cast<int>(pages.size()))
    return false;
  if (page == bamboo_symbols::PAGE_FAVORITE)
    return false;
  if (pages[page].groups.size() <= 1)
    return false;
  m_group_popup_open = true;
  m_popup_page = page;
  m_popup_scroll = 0;
  m_popup_hover = -1;
  m_popup_pressed = -1;
  ComputePopupRect();
  Paint();
  return true;
}

void SymbolPanel::CloseGroupPopup() {
  if (!m_group_popup_open)
    return;
  m_group_popup_open = false;
  m_popup_hover = -1;
  m_popup_pressed = -1;
  Paint();
}

bool SymbolPanel::SyncTheme() {
  const bamboo_statusbar_theme::ColorMode mode =
      bamboo_statusbar_theme::LoadColorMode(
          bamboo_statusbar_theme::ConfigFilePath());
  const bool follow = mode == bamboo_statusbar_theme::ColorMode::FollowTheme;
  const unsigned long long signature = bamboo_statusbar_theme::PaletteSignature(
      bamboo_statusbar_theme::ResolvePalette(m_ui.style(), mode));
  if (follow == m_follow_theme && signature == m_theme_signature)
    return false;
  m_follow_theme = follow;
  m_theme_signature = signature;
  return true;
}

void SymbolPanel::ShowAt(const RECT& anchor_screen_rect) {
  if (!m_hwnd)
    return;
  m_dpi = bamboo_popup::DpiForWindowCompat(m_hwnd);
  m_scale = m_dpi / 96.0f;
  const float s = m_scale;
  m_anchor = anchor_screen_rect;
  const RECT work = bamboo_popup::WorkAreaForRect(anchor_screen_rect);
  const int margin = static_cast<int>(std::lround(4.f * s));
  const int gap = static_cast<int>(std::lround(6.f * s));
  const int work_w = work.right - work.left;
  const int work_h = work.bottom - work.top;
  int width = static_cast<int>(std::lround(560.f * s));
  int height = static_cast<int>(std::lround(480.f * s));
  if (width > work_w - 2 * margin)
    width = work_w - 2 * margin;
  if (height > work_h - 2 * margin)
    height = work_h - 2 * margin;
  m_width = (std::max)(200, width);
  m_height = (std::max)(200, height);
  int x = anchor_screen_rect.right - m_width;
  int y = anchor_screen_rect.top - gap - m_height;
  x = bamboo_popup::ClampInt(x, work.left + margin,
                             work.right - margin - m_width);
  y = bamboo_popup::ClampInt(y, work.top + margin,
                             work.bottom - margin - m_height);
  m_group_popup_open = false;
  m_confirm_open = false;
  m_toast.clear();
  m_toast_until = 0;
  m_hover_tab = m_hover_arrow = m_hover_item = -1;
  m_pressed_item = m_pressed_tab = m_pressed_arrow = -1;
  m_hover_exit = false;
  m_pressed_exit = false;
  m_tab_pointer_down = false;
  m_tab_dragging = false;
  m_tab_drag_moved = false;
  m_long_press_fired = false;
  m_tracking_mouse = false;
  m_tab_scroll_x = 0;
  KillTimer(m_hwnd, kToastTimer);
  KillTimer(m_hwnd, kLongPressTimer);
  SyncTheme();
  SetTimer(m_hwnd, kThemeTimer, kThemePollMs, nullptr);
  m_page = m_ui.status().ascii_mode ? bamboo_symbols::PAGE_EN
                                    : bamboo_symbols::PAGE_CN;
  m_group = 0;
  m_scroll = 0;
  UpdateLayout();
  RebuildItems();
  RebuildTabs(true);
  EnsureSelectedTabVisible();
  UpdateScrollRange();
  SetWindowPos(m_hwnd, HWND_TOPMOST, x, y, m_width, m_height,
               SWP_NOACTIVATE | SWP_SHOWWINDOW);
  InstallHooks();
  Paint();
}

void SymbolPanel::Hide() {
  if (!m_hwnd)
    return;
  KillTimer(m_hwnd, kToastTimer);
  KillTimer(m_hwnd, kLongPressTimer);
  KillTimer(m_hwnd, kThemeTimer);
  RemoveHooks();
  m_group_popup_open = false;
  m_confirm_open = false;
  m_toast.clear();
  m_toast_until = 0;
  m_tab_pointer_down = false;
  m_tab_dragging = false;
  m_tab_drag_moved = false;
  m_pressed_tab = -1;
  m_pressed_arrow = -1;
  m_pressed_item = -1;
  m_hover_exit = false;
  m_pressed_exit = false;
  m_popup_pressed = -1;
  m_confirm_pressed = 0;
  if (IsWindowVisible(m_hwnd))
    ShowWindow(m_hwnd, SW_HIDE);
}

void SymbolPanel::GotoPage(int page, int group) {
  const auto& pages = bamboo_symbols::Pages();
  if (page < 0 || page >= static_cast<int>(pages.size()))
    return;
  m_page = page;
  const int group_count = static_cast<int>(pages[page].groups.size());
  if (page == bamboo_symbols::PAGE_FAVORITE || group_count <= 1)
    m_group = 0;
  else
    m_group = bamboo_popup::ClampInt(group, 0, group_count - 1);
  m_scroll = 0;
  m_hover_item = -1;
  m_pressed_item = -1;
  m_hover_exit = false;
  m_pressed_exit = false;
  m_group_popup_open = false;
  m_confirm_open = false;
  m_popup_hover = -1;
  m_confirm_hover = 0;
  UpdateLayout();
  RebuildItems();
  RebuildTabs(false);
  EnsureSelectedTabVisible();
  UpdateScrollRange();
  Paint();
}

bool SymbolPanel::SelectGroup(int index) {
  const auto& pages = bamboo_symbols::Pages();
  if (m_page < 0 || m_page >= static_cast<int>(pages.size()))
    return false;
  if (m_page == bamboo_symbols::PAGE_FAVORITE)
    return false;
  if (index < 0 ||
      index >= static_cast<int>(pages[m_page].groups.size()))
    return false;
  GotoPage(m_page, index);
  return true;
}

void SymbolPanel::ScrollBy(int delta_pixels) {
  m_scroll =
      bamboo_popup::ClampInt(m_scroll + delta_pixels, 0, m_max_scroll);
  Paint();
}

bool SymbolPanel::CommitItem(size_t index) {
  if (index >= m_items.size())
    return false;
  const std::wstring symbol = m_items[index];
  bool ok = false;
  if (m_injector)
    ok = m_injector(symbol);
  else
    ok = InjectUnicodeText(symbol);
  if (!ok) {
    ShowToast(L"\u8F93\u5165\u6846\u5DF2\u65AD\u5F00\uFF0C\u70B9\u4E00\u4E0B\u8F93"
              L"\u5165\u6846\u518D\u8BD5");
    return false;
  }
  m_usage.Record(symbol);
  if (m_page == bamboo_symbols::PAGE_FAVORITE) {
    RebuildItems();
    UpdateScrollRange();
  }
  Paint();
  return true;
}

void SymbolPanel::EnsureMouseLeaveTracking() {
  if (m_tracking_mouse || !m_hwnd)
    return;
  TRACKMOUSEEVENT track = {sizeof(track)};
  track.dwFlags = TME_LEAVE;
  track.hwndTrack = m_hwnd;
  if (TrackMouseEvent(&track))
    m_tracking_mouse = true;
}

void SymbolPanel::UpdateHover(POINT client) {
  EnsureMouseLeaveTracking();
  bool changed = false;
  if (m_confirm_open) {
    const int hov = PtInRect(&m_confirm_cancel, client)
                        ? 1
                        : (PtInRect(&m_confirm_clear, client) ? 2 : 0);
    if (hov != m_confirm_hover) {
      m_confirm_hover = hov;
      changed = true;
    }
    if (changed)
      Paint();
    return;
  }
  if (m_group_popup_open) {
    const int hov = PopupItemAt(client);
    if (hov != m_popup_hover) {
      m_popup_hover = hov;
      changed = true;
    }
    if (changed)
      Paint();
    return;
  }
  if (m_tab_pointer_down) {
    const int dx = client.x - m_tab_drag_down.x;
    if (!m_tab_drag_moved &&
        std::abs(dx) >= static_cast<int>(std::lround(4.f * m_scale))) {
      m_tab_drag_moved = true;
      m_tab_dragging = true;
      m_pressed_tab = -1;
      m_pressed_arrow = -1;
      KillTimer(m_hwnd, kLongPressTimer);
    }
    if (m_tab_dragging) {
      const int max_scroll =
          (std::max)(0, m_tab_content_width - m_tab_strip_width);
      const int next = bamboo_popup::ClampInt(m_tab_drag_origin - dx, 0,
                                              max_scroll);
      if (next != m_tab_scroll_x) {
        m_tab_scroll_x = next;
        changed = true;
      }
    }
  }
  const bool in_strip = client.y >= m_tab_bar.top &&
                        client.y < m_tab_bar.bottom &&
                        client.x >= m_tab_bar.left &&
                        client.x < m_tab_bar.right;
  int hover_tab = -1;
  int hover_arrow = -1;
  if (in_strip && !m_tab_dragging) {
    hover_arrow = ArrowAt(client);
    if (hover_arrow < 0)
      hover_tab = TabAt(client);
  }
  int hover_item = -1;
  if (!m_tab_pointer_down && !in_strip &&
      PtInRect(&m_grid_rect, client))
    hover_item = ItemAt(client);
  const bool hover_exit = PtInRect(&m_exit_rect, client) != FALSE;
  if (hover_exit != m_hover_exit) {
    m_hover_exit = hover_exit;
    changed = true;
  }
  if (hover_tab != m_hover_tab) {
    m_hover_tab = hover_tab;
    changed = true;
  }
  if (hover_arrow != m_hover_arrow) {
    m_hover_arrow = hover_arrow;
    changed = true;
  }
  if (hover_item != m_hover_item) {
    m_hover_item = hover_item;
    changed = true;
  }
  if (changed)
    Paint();
}

bool SymbolPanel::Paint() {
  if (!m_hwnd || !IsWindowVisible(m_hwnd))
    return false;
  return bamboo_popup::PushLayered(
      m_hwnd, [this](Gdiplus::Graphics& graphics, int width, int height) {
        Draw(graphics, width, height);
      });
}

void SymbolPanel::InstallHooks() {
  s_hook_owner = this;
  if (!s_key_hook)
    s_key_hook = SetWindowsHookExW(WH_KEYBOARD_LL, &SymbolPanel::KeyHookProc,
                                   GetModuleHandleW(nullptr), 0);
}

void SymbolPanel::RemoveHooks() {
  if (s_key_hook) {
    UnhookWindowsHookEx(s_key_hook);
    s_key_hook = nullptr;
  }
  if (s_hook_owner == this)
    s_hook_owner = nullptr;
}

LRESULT CALLBACK SymbolPanel::KeyHookProc(int code,
                                          WPARAM wparam,
                                          LPARAM lparam) {
  if (code == HC_ACTION && wparam == WM_KEYDOWN && s_hook_owner &&
      s_hook_owner->m_hwnd) {
    const KBDLLHOOKSTRUCT* info =
        reinterpret_cast<const KBDLLHOOKSTRUCT*>(lparam);
    if (info->vkCode == VK_ESCAPE) {
      PostMessageW(s_hook_owner->m_hwnd, WM_SYMBOL_ESCAPE, 0, 0);
      return 1;
    }
  }
  return CallNextHookEx(nullptr, code, wparam, lparam);
}

void SymbolPanel::Draw(Gdiplus::Graphics& g, int width, int height) {
  g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
  g.SetTextRenderingHint(Gdiplus::TextRenderingHintAntiAliasGridFit);
  g.SetPixelOffsetMode(Gdiplus::PixelOffsetModeHalf);
  g.Clear(Gdiplus::Color(0, 0, 0, 0));
  if (width <= 0 || height <= 0)
    return;
  if (width != m_width || height != m_height) {
    m_width = width;
    m_height = height;
    UpdateLayout();
    RebuildTabs(false);
    UpdateScrollRange();
  }
  const SymbolTheme theme =
      StatusBarPanelTheme(m_ui.style(), m_follow_theme);
  const float s = m_scale;

  Gdiplus::GraphicsPath panel_path;
  bamboo_popup::AddRoundRect(
      panel_path, Gdiplus::RectF(0.f, 0.f, (REAL)width, (REAL)height),
      12.f * s);
  {
    Gdiplus::SolidBrush background(bamboo_popup::ToColor(theme.back));
    g.FillPath(&background, &panel_path);
    Gdiplus::Pen border(bamboo_popup::ToColor(theme.sub, 0x55), 1.f);
    g.DrawPath(&border, &panel_path);
  }
  Gdiplus::GraphicsState panel_state = g.Save();
  g.SetClip(&panel_path, Gdiplus::CombineModeIntersect);

  {
    Gdiplus::FontFamily yahei(L"Microsoft YaHei UI");
    Gdiplus::FontFamily segoe(L"Segoe UI");
    const Gdiplus::FontFamily* family = PickUiFamily(yahei, segoe);
    for (int i = 0; i < static_cast<int>(m_tabs.size()); ++i) {
      const RECT rc = TabClientRect(i);
      if (rc.right <= m_tab_bar.left || rc.left >= m_tab_bar.right)
        continue;
      const bool selected = i == m_page;
      const bool hovered = i == m_hover_tab || i == m_hover_arrow;
      const bool pressed = i == m_pressed_tab || i == m_pressed_arrow;
      Gdiplus::GraphicsState state = g.Save();
      g.SetClip(
          Gdiplus::RectF((REAL)m_tab_bar.left, (REAL)m_tab_bar.top,
                         (REAL)(m_tab_bar.right - m_tab_bar.left),
                         (REAL)(m_tab_bar.bottom - m_tab_bar.top)),
          Gdiplus::CombineModeIntersect);
      if (hovered || pressed) {
        RECT highlight = rc;
        highlight.left += static_cast<int>(std::lround(1.f * s));
        highlight.right -= static_cast<int>(std::lround(1.f * s));
        highlight.top += static_cast<int>(std::lround(2.f * s));
        highlight.bottom -= static_cast<int>(std::lround(4.f * s));
        bamboo_popup::FillRoundRect(g, highlight, 6.f * s, theme.accent,
                                    pressed ? 0x30 : 0x1C);
      }
      Gdiplus::Font font(
          family, 14.f * s,
          selected ? Gdiplus::FontStyleBold : Gdiplus::FontStyleRegular,
          Gdiplus::UnitPixel);
      Gdiplus::SolidBrush text_brush(bamboo_popup::ToColor(
          (selected || hovered || pressed) ? theme.text : theme.sub));
      Gdiplus::StringFormat format;
      format.SetAlignment(Gdiplus::StringAlignmentNear);
      format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
      format.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
      Gdiplus::RectF label(
          (REAL)(rc.left + static_cast<int>(std::lround(8.f * s))),
          (REAL)rc.top, (REAL)(rc.right - rc.left),
          (REAL)(rc.bottom - rc.top));
      g.DrawString(m_tabs[i].text.c_str(),
                   static_cast<INT>(m_tabs[i].text.size()), &font, label,
                   &format, &text_brush);
      if (m_tabs[i].has_arrow) {
        const RECT arrow = TabArrowClientRect(i);
        FillTabArrow(g, arrow, selected ? theme.text : theme.sub,
                     selected ? 255 : 200, s);
      }
      if (selected) {
        RECT underline = {
            rc.left + static_cast<int>(std::lround(2.f * s)),
            rc.bottom - static_cast<int>(std::lround(2.f * s)),
            rc.right - static_cast<int>(std::lround(2.f * s)), rc.bottom};
        bamboo_popup::FillRoundRect(g, underline, 1.f * s, theme.accent);
      }
      g.Restore(state);
    }
  }
  DrawExitButton(g);
  {
    Gdiplus::SolidBrush divider(bamboo_popup::ToColor(theme.sub, 0x3C));
    g.FillRectangle(&divider, (REAL)m_grid_rect.left,
                    (REAL)m_tab_bar.bottom,
                    (REAL)(m_grid_rect.right - m_grid_rect.left), 1.f);
  }
  DrawGrid(g);
  g.Restore(panel_state);

  if (m_group_popup_open)
    DrawGroupPopup(g, width, height);
  if (m_confirm_open)
    DrawConfirmDialog(g);
  DrawToast(g);
}

void SymbolPanel::DrawExitButton(Gdiplus::Graphics& g) {
  const SymbolTheme theme =
      StatusBarPanelTheme(m_ui.style(), m_follow_theme);
  const float s = m_scale;
  const RECT rc = m_exit_rect;
  if (rc.right <= rc.left || rc.bottom <= rc.top)
    return;
  if (m_hover_exit || m_pressed_exit) {
    RECT highlight = rc;
    highlight.left += static_cast<int>(std::lround(1.f * s));
    highlight.right -= static_cast<int>(std::lround(1.f * s));
    highlight.top += static_cast<int>(std::lround(2.f * s));
    highlight.bottom -= static_cast<int>(std::lround(4.f * s));
    bamboo_popup::FillRoundRect(g, highlight, 6.f * s, theme.accent,
                                m_pressed_exit ? 0x38 : 0x22);
  }
  // A white X drawn with two round-capped strokes so it reads at any DPI.
  const float cx = (rc.left + rc.right) * 0.5f;
  const float cy = (rc.top + rc.bottom) * 0.5f;
  const float arm = 5.5f * s;
  Gdiplus::Pen pen(bamboo_popup::ToColor(theme.text),
                   (std::max)(1.8f, 1.8f * s));
  pen.SetStartCap(Gdiplus::LineCapRound);
  pen.SetEndCap(Gdiplus::LineCapRound);
  g.DrawLine(&pen, cx - arm, cy - arm, cx + arm, cy + arm);
  g.DrawLine(&pen, cx - arm, cy + arm, cx + arm, cy - arm);
}

void SymbolPanel::DrawGrid(Gdiplus::Graphics& g) {
  const SymbolTheme theme =
      StatusBarPanelTheme(m_ui.style(), m_follow_theme);
  const float s = m_scale;
  const RECT area = m_grid_rect;
  const int view_w = area.right - area.left;
  const int view_h = area.bottom - area.top;
  if (view_w <= 0 || view_h <= 0)
    return;
  Gdiplus::FontFamily yahei(L"Microsoft YaHei UI");
  Gdiplus::FontFamily segoe(L"Segoe UI");
  Gdiplus::FontFamily emoji_family(L"Segoe UI Emoji");
  Gdiplus::FontFamily symbol_family(L"Segoe UI Symbol");
  const Gdiplus::FontFamily* ui_family = PickUiFamily(yahei, segoe);

  Gdiplus::GraphicsState state = g.Save();
  g.SetClip(Gdiplus::RectF((REAL)area.left, (REAL)area.top, (REAL)view_w,
                           (REAL)view_h),
            Gdiplus::CombineModeIntersect);

  if (m_items.empty()) {
    if (m_page == bamboo_symbols::PAGE_FAVORITE) {
      const std::wstring hint =
          L"\u8FD8\u6CA1\u6709\u5E38\u7528\u8BB0\u5F55\n"
          L"\u70B9\u9009\u7B26\u53F7\u540E\uFF0C\u7528\u5F97\u591A\u7684\u4F1A"
          L"\u81EA\u52A8\u6392\u5230\u8FD9\u91CC";
      Gdiplus::Font font(ui_family, 13.f * s, Gdiplus::FontStyleRegular,
                         Gdiplus::UnitPixel);
      Gdiplus::SolidBrush brush(bamboo_popup::ToColor(theme.sub));
      Gdiplus::StringFormat format;
      format.SetAlignment(Gdiplus::StringAlignmentCenter);
      format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
      Gdiplus::RectF rect((REAL)area.left, (REAL)area.top, (REAL)view_w,
                          (REAL)view_h);
      g.DrawString(hint.c_str(), static_cast<INT>(hint.size()), &font, rect,
                   &format, &brush);
    }
    g.Restore(state);
    return;
  }

  const int cols = (std::max)(1, m_grid_columns);
  const int cell_w = CellWidth();
  const int row_h = m_row_height;
  const int rows = static_cast<int>(
      (m_items.size() + static_cast<size_t>(cols) - 1) /
      static_cast<size_t>(cols));

  {
    Gdiplus::Pen separator(bamboo_popup::ToColor(theme.sub, 0x30), 1.f);
    const int first_visible_row = (std::max)(0, m_scroll / row_h);
    const int last_visible_row =
        (std::min)(rows - 1, (m_scroll + view_h - 1) / row_h);
    if (last_visible_row >= first_visible_row) {
      const int line_top =
          area.top + first_visible_row * row_h - m_scroll;
      const int line_bottom = (std::min)(
          area.bottom, area.top + (last_visible_row + 1) * row_h - m_scroll);
      for (int col = 1; col < cols; ++col) {
        const int x = area.left + col * cell_w;
        g.DrawLine(&separator, (REAL)x, (REAL)line_top, (REAL)x,
                   (REAL)line_bottom);
      }
    }
  }

  const int first_row = (std::max)(0, m_scroll / row_h);
  const int last_row =
      (std::min)(rows - 1, (m_scroll + view_h - 1) / row_h);
  const float max_text_w = static_cast<float>(cell_w) - 8.f * s;
  const float max_text_h = static_cast<float>(row_h) - 4.f * s;
  const bool emoji_page = m_page == bamboo_symbols::PAGE_EMOJI;
  const bool favorite_page = m_page == bamboo_symbols::PAGE_FAVORITE;
  EmojiRenderer& color_emoji = EmojiRenderer::Instance();
  if (emoji_page || favorite_page)
    color_emoji.SyncFontSource();
  const float emoji_font_px = static_cast<float>(
      (std::max)(12, static_cast<int>(std::lround(row_h * 0.60f))));
  for (int row = first_row; row <= last_row; ++row) {
    for (int col = 0; col < cols; ++col) {
      const int index = row * cols + col;
      if (index >= static_cast<int>(m_items.size()))
        break;
      const std::wstring& text = m_items[index];
      RECT cell = {area.left + col * cell_w,
                   area.top + row * row_h - m_scroll,
                   area.left + (col + 1) * cell_w,
                   area.top + (row + 1) * row_h - m_scroll};
      if (cell.bottom <= area.top || cell.top >= area.bottom)
        continue;
      if (index == m_hover_item) {
        RECT highlight = cell;
        highlight.left += static_cast<int>(std::lround(3.f * s));
        highlight.right -= static_cast<int>(std::lround(3.f * s));
        highlight.top += static_cast<int>(std::lround(3.f * s));
        highlight.bottom -= static_cast<int>(std::lround(3.f * s));
        bamboo_popup::FillRoundRect(g, highlight, 6.f * s, theme.accent,
                                    0x28);
      }
      if (emoji_page || (favorite_page && IsEmojiColorText(text))) {
        const int cell_px_w = cell.right - cell.left;
        const int cell_px_h = cell.bottom - cell.top;
        Gdiplus::Bitmap* bitmap = color_emoji.Draw(
            text, cell_px_w, cell_px_h, emoji_font_px, theme.text);
        if (bitmap) {
          g.DrawImage(bitmap, cell.left, cell.top, cell_px_w, cell_px_h);
          continue;
        }
      }
      const ItemFontKind kind = PickItemFontKind(text);
      const Gdiplus::FontFamily* family = ui_family;
      if (kind == ItemFontKind::Emoji) {
        if (emoji_family.IsAvailable())
          family = &emoji_family;
        else if (symbol_family.IsAvailable())
          family = &symbol_family;
      } else if (kind == ItemFontKind::Symbol) {
        if (symbol_family.IsAvailable())
          family = &symbol_family;
      }
      float font_size = 20.f * s;
      const float min_size = 8.f * s;
      for (;;) {
        Gdiplus::Font probe(family, font_size, Gdiplus::FontStyleRegular,
                            Gdiplus::UnitPixel);
        Gdiplus::RectF bounds(0.f, 0.f, 0.f, 0.f);
        g.MeasureString(text.c_str(), static_cast<INT>(text.size()), &probe,
                        Gdiplus::PointF(0.f, 0.f), &bounds);
        if (bounds.Width <= max_text_w && bounds.Height <= max_text_h)
          break;
        if (font_size <= min_size)
          break;
        font_size -= 1.f;
      }
      Gdiplus::Font font(family, font_size, Gdiplus::FontStyleRegular,
                         Gdiplus::UnitPixel);
      Gdiplus::SolidBrush brush(bamboo_popup::ToColor(theme.text));
      Gdiplus::StringFormat format;
      format.SetAlignment(Gdiplus::StringAlignmentCenter);
      format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
      format.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
      Gdiplus::RectF cell_rect((REAL)cell.left, (REAL)cell.top,
                               (REAL)(cell.right - cell.left),
                               (REAL)(cell.bottom - cell.top));
      g.DrawString(text.c_str(), static_cast<INT>(text.size()), &font,
                   cell_rect, &format, &brush);
    }
  }

  if (m_max_scroll > 0) {
    const int content_h = rows * row_h;
    const int bar_w = (std::max)(3, static_cast<int>(std::lround(3.f * s)));
    const int inset = static_cast<int>(std::lround(2.f * s));
    const int x = m_width - bar_w - inset;
    const int track_top = area.top + static_cast<int>(std::lround(2.f * s));
    const int track_h = view_h - static_cast<int>(std::lround(4.f * s));
    if (track_h > 0 && content_h > 0) {
      const int thumb_h = (std::max)(
          static_cast<int>(std::lround(20.f * s)),
          static_cast<int>(static_cast<long long>(track_h) * view_h /
                           content_h));
      const int thumb_top = track_top + static_cast<int>(
                                           static_cast<long long>(track_h - thumb_h) *
                                           m_scroll / m_max_scroll);
      RECT thumb = {x, thumb_top, x + bar_w, thumb_top + thumb_h};
      bamboo_popup::FillRoundRect(g, thumb, bar_w / 2.f, theme.sub, 0x70);
    }
  }
  g.Restore(state);
}

void SymbolPanel::DrawGroupPopup(Gdiplus::Graphics& g,
                                 int width,
                                 int height) {
  const SymbolTheme theme =
      StatusBarPanelTheme(m_ui.style(), m_follow_theme);
  const float s = m_scale;
  Gdiplus::SolidBrush scrim(Gdiplus::Color(0x66, 0, 0, 0));
  g.FillRectangle(&scrim, 0, 0, width, height);
  if (m_popup_rect.right <= m_popup_rect.left ||
      m_popup_rect.bottom <= m_popup_rect.top)
    return;
  bamboo_popup::FillRoundRect(g, m_popup_rect, 8.f * s, theme.key_bg);
  Gdiplus::GraphicsPath popup_path;
  bamboo_popup::AddRoundRect(
      popup_path,
      Gdiplus::RectF((REAL)m_popup_rect.left + 0.5f,
                     (REAL)m_popup_rect.top + 0.5f,
                     (REAL)(m_popup_rect.right - m_popup_rect.left - 1),
                     (REAL)(m_popup_rect.bottom - m_popup_rect.top - 1)),
      8.f * s);
  Gdiplus::Pen border(bamboo_popup::ToColor(theme.key_sub, 0x55), 1.f);
  g.DrawPath(&border, &popup_path);

  const auto& pages = bamboo_symbols::Pages();
  if (m_popup_page < 0 || m_popup_page >= static_cast<int>(pages.size()))
    return;
  const auto& groups = pages[m_popup_page].groups;
  const int current_group =
      (m_popup_page == m_page) ? m_group : 0;
  Gdiplus::GraphicsState state = g.Save();
  Gdiplus::GraphicsPath clip_path;
  bamboo_popup::AddRoundRect(
      clip_path,
      Gdiplus::RectF((REAL)m_popup_rect.left, (REAL)m_popup_rect.top,
                     (REAL)(m_popup_rect.right - m_popup_rect.left),
                     (REAL)(m_popup_rect.bottom - m_popup_rect.top)),
      8.f * s);
  g.SetClip(&clip_path, Gdiplus::CombineModeIntersect);
  Gdiplus::FontFamily yahei(L"Microsoft YaHei UI");
  Gdiplus::FontFamily segoe(L"Segoe UI");
  const Gdiplus::FontFamily* family = PickUiFamily(yahei, segoe);
  const int pad_x = static_cast<int>(std::lround(14.f * s));
  const int item_h = m_popup_item_height;
  const int top_pad = static_cast<int>(std::lround(1.f * s));
  for (int i = 0; i < static_cast<int>(groups.size()); ++i) {
    const int y = m_popup_rect.top + top_pad + i * item_h - m_popup_scroll;
    RECT row = {m_popup_rect.left, y, m_popup_rect.right, y + item_h};
    if (row.bottom <= m_popup_rect.top || row.top >= m_popup_rect.bottom)
      continue;
    const bool selected = i == current_group;
    const bool hovered = i == m_popup_hover;
    const bool pressed = i == m_popup_pressed;
    if (hovered || pressed) {
      RECT highlight = row;
      highlight.left += static_cast<int>(std::lround(4.f * s));
      highlight.right -= static_cast<int>(std::lround(4.f * s));
      highlight.top += static_cast<int>(std::lround(3.f * s));
      highlight.bottom -= static_cast<int>(std::lround(3.f * s));
      bamboo_popup::FillRoundRect(g, highlight, 6.f * s, theme.accent,
                                  pressed ? 0x44 : 0x22);
    }
    std::wstring label =
        (selected ? std::wstring(L"\u2713 ") : std::wstring()) +
        groups[i].name;
    Gdiplus::Font font(family, 15.f * s,
                       selected ? Gdiplus::FontStyleBold
                                : Gdiplus::FontStyleRegular,
                       Gdiplus::UnitPixel);
    Gdiplus::SolidBrush brush(bamboo_popup::ToColor(
        selected ? theme.accent : theme.key_text));
    Gdiplus::StringFormat format;
    format.SetAlignment(Gdiplus::StringAlignmentNear);
    format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
    format.SetFormatFlags(Gdiplus::StringFormatFlagsNoWrap);
    Gdiplus::RectF label_rect((REAL)(m_popup_rect.left + pad_x),
                              (REAL)row.top,
                              (REAL)(m_popup_rect.right -
                                     m_popup_rect.left - 2 * pad_x),
                              (REAL)(row.bottom - row.top));
    g.DrawString(label.c_str(), static_cast<INT>(label.size()), &font,
                 label_rect, &format, &brush);
  }
  g.Restore(state);

  if (m_popup_max_scroll > 0) {
    const int view_h = m_popup_rect.bottom - m_popup_rect.top;
    const int desired =
        static_cast<int>(groups.size()) * item_h +
        static_cast<int>(std::lround(2.f * s));
    const int bar_w = (std::max)(3, static_cast<int>(std::lround(3.f * s)));
    const int inset = static_cast<int>(std::lround(3.f * s));
    const int x = m_popup_rect.right - bar_w - inset;
    const int track_top = m_popup_rect.top + inset;
    const int track_h = view_h - 2 * inset;
    if (track_h > 0 && desired > 0) {
      const int thumb_h = (std::max)(
          static_cast<int>(std::lround(20.f * s)),
          static_cast<int>(static_cast<long long>(track_h) * view_h /
                           desired));
      const int thumb_top = track_top + static_cast<int>(
                                             static_cast<long long>(track_h - thumb_h) *
                                             m_popup_scroll /
                                             m_popup_max_scroll);
      RECT thumb = {x, thumb_top, x + bar_w, thumb_top + thumb_h};
      bamboo_popup::FillRoundRect(g, thumb, bar_w / 2.f, theme.sub, 0x70);
    }
  }
}

void SymbolPanel::DrawConfirmDialog(Gdiplus::Graphics& g) {
  const SymbolTheme theme =
      StatusBarPanelTheme(m_ui.style(), m_follow_theme);
  const float s = m_scale;
  Gdiplus::SolidBrush scrim(Gdiplus::Color(0x66, 0, 0, 0));
  g.FillRectangle(&scrim, 0.f, 0.f, (REAL)m_width, (REAL)m_height);
  if (m_confirm_rect.right <= m_confirm_rect.left)
    return;
  bamboo_popup::FillRoundRect(g, m_confirm_rect, 12.f * s, theme.key_bg);
  Gdiplus::GraphicsPath path;
  bamboo_popup::AddRoundRect(
      path,
      Gdiplus::RectF((REAL)m_confirm_rect.left + 0.5f,
                     (REAL)m_confirm_rect.top + 0.5f,
                     (REAL)(m_confirm_rect.right - m_confirm_rect.left - 1),
                     (REAL)(m_confirm_rect.bottom - m_confirm_rect.top - 1)),
      12.f * s);
  Gdiplus::Pen border(bamboo_popup::ToColor(theme.sub, 0x55), 1.f);
  g.DrawPath(&border, &path);

  Gdiplus::FontFamily yahei(L"Microsoft YaHei UI");
  Gdiplus::FontFamily segoe(L"Segoe UI");
  const Gdiplus::FontFamily* family = PickUiFamily(yahei, segoe);
  const int pad = static_cast<int>(std::lround(18.f * s));
  const int title_top =
      m_confirm_rect.top + static_cast<int>(std::lround(16.f * s));
  Gdiplus::StringFormat format;
  format.SetAlignment(Gdiplus::StringAlignmentNear);
  format.SetLineAlignment(Gdiplus::StringAlignmentNear);
  {
    Gdiplus::Font title_font(family, 16.f * s, Gdiplus::FontStyleBold,
                             Gdiplus::UnitPixel);
    Gdiplus::SolidBrush brush(bamboo_popup::ToColor(theme.key_text));
    Gdiplus::RectF rect((REAL)(m_confirm_rect.left + pad), (REAL)title_top,
                        (REAL)(m_confirm_rect.right - m_confirm_rect.left -
                               2 * pad),
                        (REAL)(std::lround(24.f * s)));
    const std::wstring title = L"\u6E05\u7A7A\u5E38\u7528\u8BB0\u5F55\uFF1F";
    g.DrawString(title.c_str(), static_cast<INT>(title.size()), &title_font,
                 rect, &format, &brush);
  }
  {
    Gdiplus::Font body_font(family, 13.f * s, Gdiplus::FontStyleRegular,
                            Gdiplus::UnitPixel);
    Gdiplus::SolidBrush brush(bamboo_popup::ToColor(theme.key_sub));
    const std::wstring body =
        L"\u4F1A\u6E05\u6389\u6240\u6709\u7B26\u53F7\u7684\u4E0A\u5C4F\u6B21"
        L"\u6570\uFF0C\n"
        L"\u300C\u5E38\u7528\u300D\u9875\u7684\u6392\u5E8F\u4F1A\u56DE\u5230"
        L"\u9ED8\u8BA4\u3002";
    const int body_top =
        title_top + static_cast<int>(std::lround(30.f * s));
    Gdiplus::RectF rect((REAL)(m_confirm_rect.left + pad), (REAL)body_top,
                        (REAL)(m_confirm_rect.right - m_confirm_rect.left -
                               2 * pad),
                        (REAL)(std::lround(40.f * s)));
    g.DrawString(body.c_str(), static_cast<INT>(body.size()), &body_font,
                 rect, &format, &brush);
  }
  {
    Gdiplus::Font button_font(family, 14.f * s, Gdiplus::FontStyleBold,
                              Gdiplus::UnitPixel);
    Gdiplus::StringFormat center;
    center.SetAlignment(Gdiplus::StringAlignmentCenter);
    center.SetLineAlignment(Gdiplus::StringAlignmentCenter);
    struct ButtonView {
      RECT rect;
      const wchar_t* label;
      int id;
    } views[2] = {{m_confirm_cancel, L"\u53D6\u6D88", 1},
                  {m_confirm_clear, L"\u6E05\u7A7A", 2}};
    for (const ButtonView& view : views) {
      const bool hovered = m_confirm_hover == view.id;
      const bool pressed = m_confirm_pressed == view.id;
      if (hovered || pressed) {
        bamboo_popup::FillRoundRect(g, view.rect, 6.f * s, theme.accent,
                                    pressed ? 0x44 : 0x22);
      }
      Gdiplus::SolidBrush brush(bamboo_popup::ToColor(theme.accent));
      Gdiplus::RectF rect((REAL)view.rect.left, (REAL)view.rect.top,
                          (REAL)(view.rect.right - view.rect.left),
                          (REAL)(view.rect.bottom - view.rect.top));
      const std::wstring label(view.label);
      g.DrawString(label.c_str(), static_cast<INT>(label.size()),
                   &button_font, rect, &center, &brush);
    }
  }
}

void SymbolPanel::DrawToast(Gdiplus::Graphics& g) {
  if (m_toast.empty())
    return;
  const SymbolTheme theme =
      StatusBarPanelTheme(m_ui.style(), m_follow_theme);
  const float s = m_scale;
  Gdiplus::FontFamily yahei(L"Microsoft YaHei UI");
  Gdiplus::FontFamily segoe(L"Segoe UI");
  const Gdiplus::FontFamily* family = PickUiFamily(yahei, segoe);
  Gdiplus::Font font(family, 13.f * s, Gdiplus::FontStyleRegular,
                     Gdiplus::UnitPixel);
  Gdiplus::RectF bounds(0.f, 0.f, 0.f, 0.f);
  g.MeasureString(m_toast.c_str(), static_cast<INT>(m_toast.size()), &font,
                  Gdiplus::PointF(0.f, 0.f), &bounds);
  const int w = static_cast<int>(std::ceil(bounds.Width)) +
                static_cast<int>(std::lround(24.f * s));
  const int h = static_cast<int>(std::lround(32.f * s));
  const int x = (m_width - w) / 2;
  const int y = m_height - static_cast<int>(std::lround(44.f * s)) - h;
  (void)theme;
  bamboo_popup::FillRoundRect(g, RECT{x, y, x + w, y + h}, 8.f * s,
                              RGB(28, 28, 28), 0xE6);
  Gdiplus::SolidBrush brush(Gdiplus::Color(255, 255, 255, 255));
  Gdiplus::StringFormat format;
  format.SetAlignment(Gdiplus::StringAlignmentCenter);
  format.SetLineAlignment(Gdiplus::StringAlignmentCenter);
  Gdiplus::RectF rect((REAL)x, (REAL)y, (REAL)w, (REAL)h);
  g.DrawString(m_toast.c_str(), static_cast<INT>(m_toast.size()), &font, rect,
               &format, &brush);
}

LRESULT CALLBACK SymbolPanel::WindowProc(HWND hwnd,
                                         UINT message,
                                         WPARAM wparam,
                                         LPARAM lparam) {
  SymbolPanel* self = reinterpret_cast<SymbolPanel*>(
      GetWindowLongPtrW(hwnd, GWLP_USERDATA));
  if (message == WM_NCCREATE) {
    const CREATESTRUCTW* cs = reinterpret_cast<const CREATESTRUCTW*>(lparam);
    self = static_cast<SymbolPanel*>(cs->lpCreateParams);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
    if (self)
      self->m_hwnd = hwnd;
  }
  if (self)
    return self->HandleMessage(message, wparam, lparam);
  return DefWindowProcW(hwnd, message, wparam, lparam);
}

LRESULT SymbolPanel::HandleMessage(UINT message,
                                   WPARAM wparam,
                                   LPARAM lparam) {
  switch (message) {
    case WM_MOUSEACTIVATE:
      return MA_NOACTIVATE;
    case WM_ERASEBKGND:
      return 1;
    case WM_PAINT: {
      PAINTSTRUCT ps;
      BeginPaint(m_hwnd, &ps);
      EndPaint(m_hwnd, &ps);
      Paint();
      return 0;
    }
    case WM_MOUSEMOVE: {
      POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      UpdateHover(p);
      return 0;
    }
    case WM_MOUSELEAVE:
      m_tracking_mouse = false;
      if (m_hover_tab != -1 || m_hover_arrow != -1 || m_hover_item != -1 ||
          m_popup_hover != -1 || m_confirm_hover != 0 || m_hover_exit) {
        m_hover_tab = -1;
        m_hover_arrow = -1;
        m_hover_item = -1;
        m_popup_hover = -1;
        m_confirm_hover = 0;
        m_hover_exit = false;
        Paint();
      }
      return 0;
    case WM_LBUTTONDOWN: {
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (m_confirm_open) {
        m_confirm_pressed = PtInRect(&m_confirm_cancel, p)
                                ? 1
                                : (PtInRect(&m_confirm_clear, p) ? 2 : 0);
        return 0;
      }
      if (m_group_popup_open) {
        m_popup_pressed = PopupItemAt(p);
        return 0;
      }
      if (PtInRect(&m_exit_rect, p)) {
        m_pressed_exit = true;
        m_hover_exit = true;
        Paint();
        return 0;
      }
      if (p.y >= m_tab_bar.top && p.y < m_tab_bar.bottom &&
          p.x >= m_tab_bar.left && p.x < m_tab_bar.right) {
        m_tab_pointer_down = true;
        m_tab_dragging = false;
        m_tab_drag_moved = false;
        m_pressed_arrow = -1;
        m_pressed_tab = -1;
        m_tab_drag_down = p;
        m_tab_drag_origin = m_tab_scroll_x;
        m_long_press_fired = false;
        const int arrow = ArrowAt(p);
        if (arrow >= 0) {
          m_pressed_arrow = arrow;
        } else {
          const int tab = TabAt(p);
          if (tab >= 0) {
            m_pressed_tab = tab;
            if (tab == bamboo_symbols::PAGE_FAVORITE)
              SetTimer(m_hwnd, kLongPressTimer, kLongPressMs, nullptr);
          }
        }
        UpdateHover(p);
        return 0;
      }
      if (PtInRect(&m_grid_rect, p)) {
        m_pressed_item = ItemAt(p);
        UpdateHover(p);
      }
      return 0;
    }
    case WM_LBUTTONUP: {
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (m_confirm_open) {
        const int was = m_confirm_pressed;
        m_confirm_pressed = 0;
        const int hov = PtInRect(&m_confirm_cancel, p)
                            ? 1
                            : (PtInRect(&m_confirm_clear, p) ? 2 : 0);
        if (was == 1 && hov == 1)
          CancelClearConfirm();
        else if (was == 2 && hov == 2)
          ConfirmClearFavorites();
        else {
          m_confirm_hover = hov;
          Paint();
        }
        return 0;
      }
      if (m_group_popup_open) {
        const int was = m_popup_pressed;
        m_popup_pressed = -1;
        const int index = PopupItemAt(p);
        if (was >= 0 && index == was) {
          const int popup_page = m_popup_page;
          m_group_popup_open = false;
          m_popup_hover = -1;
          GotoPage(popup_page, index);
        } else if (was < 0) {
          // A press that starts outside the list only dismisses the popup;
          // the click is consumed and never reaches the grid underneath.
          m_group_popup_open = false;
          m_popup_hover = -1;
          Paint();
        } else {
          Paint();
        }
        return 0;
      }
      if (m_pressed_exit) {
        const bool inside = PtInRect(&m_exit_rect, p) != FALSE;
        m_pressed_exit = false;
        m_hover_exit = inside;
        Paint();
        if (inside)
          Hide();
        return 0;
      }
      if (m_tab_pointer_down) {
        m_tab_pointer_down = false;
        KillTimer(m_hwnd, kLongPressTimer);
        const bool moved = m_tab_drag_moved;
        m_tab_dragging = false;
        m_tab_drag_moved = false;
        const int pressed_tab = m_pressed_tab;
        const int pressed_arrow = m_pressed_arrow;
        m_pressed_tab = -1;
        m_pressed_arrow = -1;
        if (!moved && !m_long_press_fired) {
          if (pressed_arrow >= 0) {
            m_long_press_fired = false;
            if (ArrowAt(p) == pressed_arrow) {
              OpenGroupPopup(pressed_arrow);
              return 0;
            }
          } else if (pressed_tab >= 0) {
            m_long_press_fired = false;
            if (TabAt(p) == pressed_tab) {
              GotoPage(pressed_tab, 0);
              return 0;
            }
          }
        }
        m_long_press_fired = false;
        Paint();
        return 0;
      }
      if (m_pressed_item >= 0) {
        const int index = m_pressed_item;
        m_pressed_item = -1;
        if (index == ItemAt(p) && PtInRect(&m_grid_rect, p)) {
          CommitItem(static_cast<size_t>(index));
          return 0;
        }
        Paint();
        return 0;
      }
      return 0;
    }
    case WM_RBUTTONUP: {
      if (m_confirm_open || m_group_popup_open)
        return 0;
      const POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      if (p.y >= m_tab_bar.top && p.y < m_tab_bar.bottom) {
        const int tab = TabAt(p);
        if (tab == bamboo_symbols::PAGE_FAVORITE)
          OpenClearConfirm();
      }
      return 0;
    }
    case WM_MOUSEWHEEL: {
      if (m_confirm_open)
        return 0;
      const int delta = GET_WHEEL_DELTA_WPARAM(wparam);
      const int notches = delta / WHEEL_DELTA;
      if (notches == 0)
        return 0;
      POINT p = {GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
      ScreenToClient(m_hwnd, &p);
      if (m_group_popup_open) {
        m_popup_scroll = bamboo_popup::ClampInt(
            m_popup_scroll - notches * m_popup_item_height, 0,
            m_popup_max_scroll);
        m_popup_hover = PopupItemAt(p);
        Paint();
        return 0;
      }
      if (p.y >= m_tab_bar.top && p.y < m_tab_bar.bottom &&
          p.x >= m_tab_bar.left && p.x < m_tab_bar.right) {
        const int max_scroll =
            (std::max)(0, m_tab_content_width - m_tab_strip_width);
        m_tab_scroll_x = bamboo_popup::ClampInt(
            m_tab_scroll_x - notches *
                                 static_cast<int>(std::lround(48.f * m_scale)),
            0, max_scroll);
        Paint();
        UpdateHover(p);
        return 0;
      }
      ScrollBy(-notches * static_cast<int>(std::lround(60.f * m_scale)));
      UpdateHover(p);
      return 0;
    }
    case WM_TIMER: {
      if (wparam == kToastTimer) {
        KillTimer(m_hwnd, kToastTimer);
        m_toast.clear();
        m_toast_until = 0;
        Paint();
      } else if (wparam == kLongPressTimer) {
        KillTimer(m_hwnd, kLongPressTimer);
        if (m_tab_pointer_down &&
            m_pressed_tab == bamboo_symbols::PAGE_FAVORITE &&
            !m_tab_drag_moved) {
          m_tab_pointer_down = false;
          m_tab_dragging = false;
          m_tab_drag_moved = false;
          m_pressed_tab = -1;
          m_long_press_fired = true;
          OpenClearConfirm();
        }
      } else if (wparam == kThemeTimer) {
        if (SyncTheme())
          Paint();
      }
      return 0;
    }
    case WM_SYMBOL_DISMISS:
      Hide();
      return 0;
    case WM_SYMBOL_ESCAPE:
      if (m_confirm_open)
        CancelClearConfirm();
      else if (m_group_popup_open)
        CloseGroupPopup();
      else
        Hide();
      return 0;
    case WM_CAPTURECHANGED:
      m_tab_pointer_down = false;
      m_tab_dragging = false;
      m_tab_drag_moved = false;
      m_pressed_tab = -1;
      m_pressed_arrow = -1;
      m_pressed_item = -1;
      m_pressed_exit = false;
      m_popup_pressed = -1;
      m_confirm_pressed = 0;
      KillTimer(m_hwnd, kLongPressTimer);
      return 0;
    case WM_DESTROY:
      RemoveHooks();
      return 0;
  }
  return DefWindowProcW(m_hwnd, message, wparam, lparam);
}

namespace {

POINT CenterOf(const RECT& r) {
  POINT p = {(r.left + r.right) / 2, (r.top + r.bottom) / 2};
  return p;
}

}  // namespace

int SymbolPanel::RunSelfTest() {
  if (!bamboo_menu::GdiplusToken())
    return 1;
  std::wstring usage_env = EnvString(L"BAMBOOIME_SYMBOL_USAGE_FILE");
  bool temp_usage = false;
  if (usage_env.empty()) {
    usage_env = TempDir() + L"bambooime-symbolpanel-usage-selftest.txt";
    SetEnvironmentVariableW(L"BAMBOOIME_SYMBOL_USAGE_FILE", usage_env.c_str());
    temp_usage = true;
  }
  DeleteFileW(usage_env.c_str());

  TestLog log;
  UI ui;
  UI& ui_ref = ui;
  SymbolPanel panel(ui_ref);
  auto check = [&](bool ok, const std::wstring& name) {
    log.Check(ok, name);
  };

  // ---- data contract -------------------------------------------------------
  const auto& pages = bamboo_symbols::Pages();
  check(panel.PageCount() == 24, L"page count is 24");
  check(pages.size() == 24, L"Pages() has 24 entries");
  int total_items = 0;
  bool all_groups_ok = true;
  for (const auto& page : pages) {
    if (page.groups.empty() || page.columns < 1 || page.columns > 8)
      all_groups_ok = false;
    for (const auto& group : page.groups)
      total_items += static_cast<int>(group.items.size());
  }
  check(all_groups_ok, L"every page has groups and 1..8 columns");
  {
    bool digits[10] = {false, false, false, false, false,
                       false, false, false, false, false};
    for (const auto& group : pages[0].groups) {
      for (const auto& item : group.items) {
        if (item.size() == 1 && item[0] >= L'0' && item[0] <= L'9')
          digits[item[0] - L'0'] = true;
      }
    }
    bool all_digits = true;
    for (bool found : digits)
      all_digits = all_digits && found;
    check(all_digits, L"number page has 10 digits");
  }
  check(pages[bamboo_symbols::PAGE_CN].columns == 6,
        L"chinese page has 6 columns");
  check(pages[bamboo_symbols::PAGE_FAVORITE].groups.size() > 0,
        L"favorite page slots exist");
  log.Note(L"total items = " + std::to_wstring(total_items));
  check(wcscmp(pages[bamboo_symbols::PAGE_EMOJI].title, L"\u8868\u60C5") == 0,
        L"page 6 title is 表情");
  check(pages[bamboo_symbols::PAGE_EMOJI].groups.size() > 1,
        L"emoji page has sub groups");
  check(pages[bamboo_symbols::PAGE_FAVORITE].groups.size() == 1,
        L"favorite page has one slot group");

  // ---- theme contrast guards ----------------------------------------------
  {
    using namespace symbol_theme_detail;
    UIStyle blank = {};
    SymbolTheme dark = LoadSymbolTheme(blank);
    check(Contrast(dark.back, dark.text) >= 3.5,
          L"default text readable on back");
    check(Contrast(dark.back, dark.sub) >= 3.0,
          L"default sub readable on back");
    check(Contrast(dark.back, dark.accent) >= 1.25,
          L"default accent distinct from back");
    check(Contrast(dark.key_bg, dark.key_text) >= 3.5,
          L"default key text readable on key_bg");

    UIStyle light = {};
    light.back_color = RGB(250, 250, 250);
    light.candidate_back_color = RGB(235, 235, 235);
    light.candidate_text_color = RGB(246, 246, 246);
    light.comment_text_color = RGB(242, 242, 242);
    light.hilited_candidate_back_color = RGB(248, 248, 248);
    SymbolTheme light_theme = LoadSymbolTheme(light);
    check(Contrast(light_theme.back, light_theme.text) >= 3.5,
          L"light theme: near-white text falls back to readable");
    check(Contrast(light_theme.back, light_theme.sub) >= 3.0,
          L"light theme: sub text readable");
    check(Contrast(light_theme.back, light_theme.accent) >= 1.25,
          L"light theme: accent distinct from back");
    check(Contrast(light_theme.key_bg, light_theme.key_text) >= 3.5,
          L"light theme: key text readable");
    check(Luminance(light_theme.text) < Luminance(light_theme.back),
          L"light theme text is darker than background");

    UIStyle dark_styled = {};
    dark_styled.back_color = RGB(26, 26, 26);
    dark_styled.candidate_back_color = RGB(40, 40, 40);
    dark_styled.candidate_text_color = RGB(30, 30, 30);
    dark_styled.comment_text_color = RGB(70, 70, 70);
    dark_styled.hilited_candidate_back_color = RGB(34, 34, 34);
    SymbolTheme dark_theme = LoadSymbolTheme(dark_styled);
    check(Contrast(dark_theme.back, dark_theme.text) >= 3.5,
          L"dark theme: dark text falls back to readable");
    check(Contrast(dark_theme.back, dark_theme.accent) >= 1.25,
          L"dark theme: accent distinct from back");
    check(Contrast(dark_theme.key_bg, dark_theme.key_text) >= 3.5,
          L"dark theme: key text readable");
    check(Luminance(dark_theme.text) > Luminance(dark_theme.back),
          L"dark theme text is lighter than background");

    // The production popup path resolves the status-bar palette, not the
    // legacy LoadSymbolTheme helper above.  Opposing popup surfaces must get
    // separate secondary colours: the confirmation body is drawn on key_bg.
    UIStyle split_surfaces = {};
    split_surfaces.back_color = 0xff000000;            // opaque black
    split_surfaces.candidate_back_color = 0xffffffff;  // opaque white
    split_surfaces.candidate_text_color = 0xffffffff;  // opaque white
    split_surfaces.comment_text_color = 0xffffffff;    // opaque white
    const SymbolTheme split_theme =
        StatusBarPanelTheme(split_surfaces, true);
    check(Contrast(split_theme.back, split_theme.sub) >= 3.0,
          L"follow theme: secondary text readable on popup back");
    check(Contrast(split_theme.key_bg, split_theme.key_sub) >= 3.0,
          L"follow theme: confirm text readable on key_bg");
  }

  // ---- window / entry page ------------------------------------------------
  check(panel.Create(nullptr) != FALSE, L"window created");
  RECT anchor = {0, 0, 40, 40};
  anchor.left = GetSystemMetrics(SM_CXSCREEN) - 200;
  anchor.top = GetSystemMetrics(SM_CYSCREEN) - 100;
  anchor.right = anchor.left + 40;
  anchor.bottom = anchor.top + 40;
  ui.status().ascii_mode = false;
  panel.ShowAt(anchor);
  check(panel.IsVisible(), L"visible after ShowAt");
  check(panel.CurrentPage() == bamboo_symbols::PAGE_CN,
        L"Chinese mode opens the chinese page");
  panel.Hide();
  check(!panel.IsVisible(), L"hidden after Hide");
  ui.status().ascii_mode = true;
  panel.ShowAt(anchor);
  check(panel.CurrentPage() == bamboo_symbols::PAGE_EN,
        L"English mode opens the english page");
  panel.Hide();
  ui.status().ascii_mode = false;
  panel.ShowAt(anchor);
  check(panel.CurrentPage() == bamboo_symbols::PAGE_CN && panel.CurrentGroup() == 0,
        L"ShowAt resets to first tab / first group");
  check(panel.DisplayedItems() ==
            pages[bamboo_symbols::PAGE_CN].groups[0].items,
        L"chinese page items match the data");

  const float s = panel.m_scale;
  auto click = [&](POINT p) {
    panel.HandleMessage(WM_LBUTTONDOWN, MK_LBUTTON,
                        MAKELPARAM(p.x, p.y));
    panel.HandleMessage(WM_LBUTTONUP, 0, MAKELPARAM(p.x, p.y));
  };
  auto item_center = [&](int index) -> POINT {
    const int cols = panel.m_grid_columns;
    const int row = index / cols;
    const int col = index % cols;
    POINT p = {panel.m_grid_rect.left + col * panel.CellWidth() +
                   panel.CellWidth() / 2,
               panel.m_grid_rect.top + row * panel.m_row_height -
                   panel.m_scroll + panel.m_row_height / 2};
    return p;
  };
  auto send_wheel = [&](POINT client, int delta) {
    POINT screen = client;
    ClientToScreen(panel.m_hwnd, &screen);
    panel.HandleMessage(WM_MOUSEWHEEL,
                        MAKEWPARAM(0, static_cast<short>(delta)),
                        MAKELPARAM(screen.x, screen.y));
  };

  // ---- continuous clicking / usage ledger ---------------------------------
  std::vector<std::wstring> injected;
  bool injector_result = true;
  panel.SetInjector([&](const std::wstring& text) {
    if (!injector_result)
      return false;
    injected.push_back(text);
    return true;
  });
  const std::wstring first = panel.DisplayedItems()[0];
  const std::wstring second = panel.DisplayedItems()[1];
  click(item_center(0));
  check(injected.size() == 1 && injected[0] == first,
        L"click commits the first symbol");
  check(panel.IsVisible(), L"panel stays visible after the first click");
  click(item_center(1));
  check(injected.size() == 2 && injected[1] == second,
        L"second click on another symbol commits it");
  check(panel.IsVisible(), L"panel stays visible after the second click");
  click(item_center(0));
  check(injected.size() == 3 && injected[2] == first,
        L"third click on the first symbol commits it again");
  check(panel.m_usage.Count(first) == 2 && panel.m_usage.Count(second) == 1,
        L"usage counts recorded (2 and 1)");
  {
    SymbolUsage reread(panel.m_usage.Path());
    check(reread.Count(first) == 2 && reread.Count(second) == 1,
          L"usage ledger persisted to disk");
  }
  // clicking empty cell area commits nothing
  {
    POINT p = item_center(0);
    p.y += panel.m_row_height;
    // far below the last row is not in the grid rect; use an empty cell if possible
    const int cnt = static_cast<int>(panel.DisplayedItems().size());
    const int cols = panel.m_grid_columns;
    const int rows = (cnt + cols - 1) / cols;
    const int last_index = rows * cols - 1;
    if (last_index >= cnt) {
      POINT empty = item_center(last_index);
      if (PtInRect(&panel.m_grid_rect, empty)) {
        click(empty);
        check(injected.size() == 3,
              L"clicking an empty cell commits nothing");
      }
    }
  }

  // ---- favorites ordering --------------------------------------------------
  panel.GotoPage(bamboo_symbols::PAGE_FAVORITE);
  check(panel.CurrentPage() == bamboo_symbols::PAGE_FAVORITE,
        L"favorite page opened");
  {
    const auto favorites = panel.DisplayedItems();
    check(favorites.size() == 2 && favorites[0] == first &&
              favorites[1] == second,
          L"favorite page: higher count first");
  }
  {
    RECT label = panel.TabLabelClientRect(bamboo_symbols::PAGE_FAVORITE);
    check(!panel.TabArrowClientRect(bamboo_symbols::PAGE_FAVORITE).left ||
              panel.m_tabs[bamboo_symbols::PAGE_FAVORITE].has_arrow == false,
          L"favorite tab has no drop-down arrow");
    check(label.left >= panel.m_tab_bar.left &&
              label.right <= panel.m_tab_bar.right,
          L"favorite tab label visible after selecting it");
  }

  // ---- confirm dialog: cancel ---------------------------------------------
  {
    check(panel.OpenClearConfirm() && panel.ConfirmOpen(),
          L"clear confirmation opens");
    POINT p = CenterOf(panel.m_confirm_cancel);
    click(p);
    check(!panel.ConfirmOpen(), L"cancel closes the confirmation");
    check(panel.DisplayedItems().size() == 2,
          L"cancel keeps favorites intact");
  }

  // ---- long press opens the confirmation ----------------------------------
  {
    RECT label = panel.TabLabelClientRect(bamboo_symbols::PAGE_FAVORITE);
    POINT p = CenterOf(label);
    panel.HandleMessage(WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(p.x, p.y));
    // Deliver the timer callback directly. A real WM_TIMER can be delayed or
    // overtaken by a physical WM_MOUSEMOVE (which cancels a long press like a
    // drag), so waiting here makes the logic test depend on the test desktop.
    panel.HandleMessage(WM_TIMER, kLongPressTimer, 0);
    check(panel.ConfirmOpen(), L"long press on 常用 tab opens confirmation");
    panel.HandleMessage(WM_LBUTTONUP, 0, MAKELPARAM(p.x, p.y));
    check(panel.ConfirmOpen(), L"releasing after long press keeps dialog open");
    panel.HandleMessage(WM_SYMBOL_ESCAPE, 0, 0);
    check(!panel.ConfirmOpen() && panel.IsVisible(),
          L"Escape closes the dialog but keeps the panel");
    check(panel.DisplayedItems().size() == 2,
          L"Escape leaves favorites intact");
  }

  // ---- confirm dialog: clear ----------------------------------------------
  {
    check(panel.OpenClearConfirm(), L"reopen confirmation");
    click(CenterOf(panel.m_confirm_clear));
    check(!panel.ConfirmOpen(), L"clear closes the confirmation");
    check(panel.DisplayedItems().empty(), L"favorites empty after clearing");
    check(panel.m_usage.Empty(), L"usage ledger empty after clearing");
    check(panel.Toast() == L"\u5DF2\u6E05\u7A7A\u5E38\u7528\u8BB0\u5F55",
          L"toast 已清空常用记录 shown");
    SymbolUsage reread(panel.m_usage.Path());
    check(reread.Empty(), L"cleared ledger persisted to disk");
  }

  // ---- empty favorites state ----------------------------------------------
  {
    check(panel.CurrentPage() == bamboo_symbols::PAGE_FAVORITE &&
              panel.DisplayedItems().empty(),
          L"favorite page stays empty (hint state)");
    check(!panel.OpenClearConfirm(),
          L"clear on empty favorites does not open a dialog");
    check(!panel.ConfirmOpen(),
          L"confirmation stays closed for empty favorites");
  }

  // ---- injector failure ----------------------------------------------------
  {
    panel.GotoPage(bamboo_symbols::PAGE_CN);
    injector_result = false;
    const bool ok = panel.CommitItem(0);
    injector_result = true;
    check(!ok, L"failed injector reports failure");
    check(panel.m_usage.Empty(), L"failed injector records nothing");
    check(panel.Toast() ==
              L"\u8F93\u5165\u6846\u5DF2\u65AD\u5F00\uFF0C\u70B9\u4E00\u4E0B"
              L"\u8F93\u5165\u6846\u518D\u8BD5",
          L"toast 输入框已断开 shown");
    check(panel.IsVisible(), L"panel still visible after injector failure");
  }

  // ---- page switching through tab clicks ----------------------------------
  {
    panel.GotoPage(bamboo_symbols::PAGE_NUMBER);
    check(panel.CurrentPage() == bamboo_symbols::PAGE_NUMBER,
          L"goto number page");
    RECT label = panel.TabLabelClientRect(bamboo_symbols::PAGE_EN);
    if (label.left >= panel.m_tab_bar.left &&
        label.right <= panel.m_tab_bar.right) {
      click(CenterOf(label));
      check(panel.CurrentPage() == bamboo_symbols::PAGE_EN,
            L"clicking the english tab opens the english page");
    } else {
      check(false, L"english tab visible at initial scroll");
    }
  }

  // ---- group popup via arrow click ----------------------------------------
  {
    panel.GotoPage(bamboo_symbols::PAGE_EMOJI, 0);
    const RECT arrow =
        panel.TabArrowClientRect(bamboo_symbols::PAGE_EMOJI);
    check(panel.m_tabs[bamboo_symbols::PAGE_EMOJI].has_arrow &&
              arrow.left >= panel.m_tab_bar.left &&
              arrow.right <= panel.m_tab_bar.right,
          L"emoji arrow visible in strip");
    click(CenterOf(arrow));
    check(panel.GroupPopupOpen(), L"arrow click opens group popup");
    check(panel.GroupPopupPage() == bamboo_symbols::PAGE_EMOJI,
          L"popup belongs to the emoji tab");
    check(panel.m_popup_rect.bottom <= panel.m_height,
          L"popup fits inside the panel");
    // click outside the list (grid) closes the popup only
    {
      const int page_before = panel.CurrentPage();
      const int group_before = panel.CurrentGroup();
      POINT p = {panel.m_grid_rect.left + 10,
                 panel.m_popup_rect.bottom + 40};
      if (p.y >= panel.m_grid_rect.bottom)
        p.y = panel.m_grid_rect.top + 10;
      if (p.y < panel.m_popup_rect.bottom) {
        p.y = panel.m_grid_rect.bottom - 10;
      }
      click(p);
      check(!panel.GroupPopupOpen() && panel.IsVisible(),
            L"click outside list closes popup only");
      check(panel.CurrentPage() == page_before &&
                panel.CurrentGroup() == group_before,
          L"outside click does not change page/group");
    }
    // reopen and choose the second group
    check(panel.OpenGroupPopup(bamboo_symbols::PAGE_EMOJI),
          L"popup opens programmatically");
    {
      const int row = 1;
      POINT p = {(panel.m_popup_rect.left + panel.m_popup_rect.right) / 2,
                 panel.m_popup_rect.top +
                     static_cast<int>(std::lround(1.f * s)) +
                     row * panel.m_popup_item_height - panel.m_popup_scroll +
                     panel.m_popup_item_height / 2};
      click(p);
      check(!panel.GroupPopupOpen(), L"choosing a group closes popup");
      check(panel.CurrentPage() == bamboo_symbols::PAGE_EMOJI &&
                panel.CurrentGroup() == row,
            L"chosen group becomes current");
      check(panel.DisplayedItems() ==
                pages[bamboo_symbols::PAGE_EMOJI].groups[row].items,
            L"displayed items follow the chosen group");
      check(panel.m_tabs[bamboo_symbols::PAGE_EMOJI].text.find(L"\u00B7") !=
                std::wstring::npos,
            L"selected tab shows title·group");
    }
  }

  // ---- vertical scrolling on the longest page ------------------------------
  int kaomoji_index = -1;
  int many_groups_index = -1;
  for (int i = 0; i < static_cast<int>(pages.size()); ++i) {
    if (pages[i].groups.size() == 22)
      many_groups_index = i;
    if (wcscmp(pages[i].title, L"\u989C\u6587\u5B57") == 0)
      kaomoji_index = i;
  }
  log.Note(L"kaomoji index = " + std::to_wstring(kaomoji_index));
  check(kaomoji_index >= 0, L"颜文字 page found");
  if (kaomoji_index >= 0) {
    panel.GotoPage(kaomoji_index, 0);
    UpdateScrollRangeCheck:;
    check(panel.MaxScroll() > 0, L"long page has a scroll range");
    const int before = panel.ScrollOffset();
    POINT grid_center = {(panel.m_grid_rect.left + panel.m_grid_rect.right) /
                             2,
                         (panel.m_grid_rect.top + panel.m_grid_rect.bottom) /
                             2};
    send_wheel(grid_center, -WHEEL_DELTA);
    check(panel.ScrollOffset() > before, L"wheel down scrolls the grid");
    panel.ScrollBy(1000000);
    check(panel.ScrollOffset() == panel.MaxScroll() &&
              panel.ScrollOffset() > 0,
          L"scroll clamps at max");
    send_wheel(grid_center, WHEEL_DELTA);
    check(panel.ScrollOffset() < panel.MaxScroll(),
          L"wheel up scrolls back");
    panel.ScrollBy(-1000000);
    check(panel.ScrollOffset() == 0, L"scroll clamps at zero");
    // tab wheel over strip
    const int tab_before = panel.TabScrollOffset();
    POINT tab_pt = {(panel.m_tab_bar.left + panel.m_tab_bar.right) / 2,
                    (panel.m_tab_bar.top + panel.m_tab_bar.bottom) / 2};
    send_wheel(tab_pt, -WHEEL_DELTA);
    check(panel.TabScrollOffset() > tab_before,
          L"wheel over tab strip scrolls tabs");
    // selected tab stays visible after switching to the last page
    panel.GotoPage(static_cast<int>(pages.size()) - 1);
    RECT selected = panel.TabClientRect(panel.CurrentPage());
    check(selected.left >= panel.m_tab_bar.left &&
              selected.right <= panel.m_tab_bar.right,
          L"selected tab scrolled into view");
    check(panel.TabContentWidth() > panel.m_tab_strip_width,
          L"tab strip content is wider than the strip");
  }

  // ---- group popup with many groups: mouse wheel + last group + escape -----
  if (many_groups_index >= 0) {
    panel.GotoPage(many_groups_index, 0);
    check(panel.OpenGroupPopup(many_groups_index),
          L"open popup on 22-group page");
    check(panel.m_popup_max_scroll > 0,
          L"long group list is scrollable");
    POINT inside = {(panel.m_popup_rect.left + panel.m_popup_rect.right) /
                        2,
                    (panel.m_popup_rect.top + panel.m_popup_rect.bottom) / 2};
    const int before = panel.m_popup_scroll;
    send_wheel(inside, -WHEEL_DELTA);
    check(panel.m_popup_scroll > before, L"wheel scrolls the group list");
    const int last = static_cast<int>(pages[many_groups_index].groups.size()) - 1;
    panel.m_popup_scroll = panel.m_popup_max_scroll;
    POINT last_pt = {
        (panel.m_popup_rect.left + panel.m_popup_rect.right) / 2,
        panel.m_popup_rect.top + static_cast<int>(std::lround(1.f * s)) +
            last * panel.m_popup_item_height - panel.m_popup_scroll +
            panel.m_popup_item_height / 2};
    click(last_pt);
    check(panel.CurrentGroup() == last && !panel.GroupPopupOpen(),
          L"last group selectable after scrolling popup");
    check(panel.DisplayedItems() ==
              pages[many_groups_index].groups[last].items,
          L"last group items displayed");
    check(panel.OpenGroupPopup(many_groups_index),
          L"reopen popup for escape test");
    panel.HandleMessage(WM_SYMBOL_ESCAPE, 0, 0);
    check(!panel.GroupPopupOpen() && panel.IsVisible(),
          L"Escape closes the popup but keeps the panel");
    panel.HandleMessage(WM_SYMBOL_ESCAPE, 0, 0);
    check(!panel.IsVisible(), L"Escape without overlay hides the panel");
  }

  // ---- exit button (n16q) --------------------------------------------------
  {
    panel.ShowAt(anchor);
    check(panel.IsVisible(), L"panel shown for the exit button test");
    const RECT r = panel.m_exit_rect;
    const int pad = static_cast<int>(std::lround(8.f * s));
    check(r.right == panel.m_width - pad,
          L"exit button sits at the top-right corner");
    check(r.left > panel.m_tab_bar.right && r.bottom <= panel.m_tab_bar.bottom,
          L"exit button is outside the tab strip");
    check(r.right - r.left >= static_cast<int>(std::lround(24.f * s)) &&
              r.bottom - r.top >= static_cast<int>(std::lround(24.f * s)),
          L"exit button is large enough to hit");
    const POINT c = {(r.left + r.right) / 2, (r.top + r.bottom) / 2};
    const POINT outside = {r.left - static_cast<int>(std::lround(2.f * s)),
                           (r.top + r.bottom) / 2};
    panel.HandleMessage(WM_MOUSEMOVE, 0, MAKELPARAM(c.x, c.y));
    check(panel.m_hover_exit, L"hovering the exit button is tracked");
    panel.HandleMessage(WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(c.x, c.y));
    check(panel.m_pressed_exit, L"pressing the exit button is tracked");
    panel.HandleMessage(WM_LBUTTONUP, 0, MAKELPARAM(outside.x, outside.y));
    check(panel.IsVisible() && !panel.m_pressed_exit && !panel.m_hover_exit,
          L"releasing outside the exit button keeps the panel open");
    panel.HandleMessage(WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(outside.x, outside.y));
    panel.HandleMessage(WM_LBUTTONUP, 0, MAKELPARAM(outside.x, outside.y));
    check(panel.IsVisible(), L"clicking beside the exit button keeps the panel open");
    panel.HandleMessage(WM_MOUSEMOVE, 0, MAKELPARAM(c.x, c.y));
    panel.HandleMessage(WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(c.x, c.y));
    check(panel.m_pressed_exit, L"pressing the exit button again is tracked");
    panel.HandleMessage(WM_LBUTTONUP, 0, MAKELPARAM(c.x, c.y));
    check(!panel.m_pressed_exit && !panel.m_hover_exit && !panel.IsVisible(),
          L"clicking the exit button closes the panel");
  }

  // ---- dismissal from another thread path ---------------------------------
  {
    panel.ShowAt(anchor);
    check(panel.IsVisible(), L"shown again before RequestDismiss");
    panel.RequestDismiss();
    PumpFor(120);
    check(!panel.IsVisible(), L"RequestDismiss hides the panel");
  }

  panel.Destroy();
  check(panel.GetHwnd() == nullptr, L"Destroy clears the window handle");

  // ---- triangle menu command helpers --------------------------------------
  {
    panel.SetInjector(nullptr);
  }

  std::wstring log_path = EnvString(L"BAMBOOIME_SYMBOLPANEL_SELFTEST_LOG");
  if (log_path.empty())
    log_path = TempDir() + L"bambooime-symbolpanel-selftest.log";
  if (log.Save(log_path) != 0) {
    std::fwprintf(stderr, L"cannot write log %s\n", log_path.c_str());
    return 3;
  }
  log.Note(L"log saved to " + log_path);
  if (temp_usage)
    DeleteFileW(usage_env.c_str());
  return log.failures == 0 ? 0 : 1;
}

int SymbolPanel::RunInjectTest() {
  if (!bamboo_menu::GdiplusToken())
    return 1;
  wchar_t temp_path[MAX_PATH] = {0};
  GetTempPathW(MAX_PATH, temp_path);
  std::wstring log_path = EnvString(L"BAMBOOIME_SYMBOLPANEL_INJECT_LOG");
  if (log_path.empty())
    log_path = std::wstring(temp_path) + L"bambooime-symbolpanel-inject.log";

  struct Log {
    std::vector<std::wstring> lines;
    int failures = 0;
    void Check(bool ok, const std::wstring& name) {
      if (!ok)
        ++failures;
      lines.push_back((ok ? L"PASS " : L"FAIL ") + name);
    }
    void Save(const std::wstring& path, const wchar_t* result) const {
      std::string out = "\xEF\xBB\xBF";
      for (const auto& line : lines) {
        out += ToUtf8(line);
        out += "\r\n";
      }
      out += "RESULT: ";
      out += ToUtf8(result);
      out += "\r\n";
      std::ofstream file(path.c_str(), std::ios::binary | std::ios::trunc);
      if (file)
        file.write(out.data(), static_cast<std::streamsize>(out.size()));
    }
  } log;

  const wchar_t* class_name = L"BambooIMESymbolInjectTest";
  HINSTANCE instance = GetModuleHandleW(nullptr);
  WNDCLASSEXW wc = {sizeof(wc)};
  wc.style = CS_HREDRAW | CS_VREDRAW;
  wc.lpfnWndProc = &InjectTestWndProc;
  wc.hInstance = instance;
  wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
  wc.lpszClassName = class_name;
  RegisterClassExW(&wc);

  InjectTestState state;
  RECT work = bamboo_popup::WorkAreaForRect(RECT{0, 0, 100, 100});
  const int width = 320;
  const int height = 120;
  const int x = work.left + (work.right - work.left - width) / 2;
  const int y = work.top + (work.bottom - work.top - height) / 2;
  HWND hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, class_name,
                              L"BambooIME symbol inject test", WS_POPUP, x,
                              y, width, height, nullptr, nullptr, instance,
                              &state);
  if (!hwnd) {
    log.lines.push_back(L"FAIL create test window");
    log.Save(log_path, L"FAIL");
    return 1;
  }
  HWND previous_foreground = GetForegroundWindow();
  ShowWindow(hwnd, SW_SHOWNORMAL);
  UpdateWindow(hwnd);
  const DWORD previous_thread = previous_foreground
                                    ? GetWindowThreadProcessId(
                                          previous_foreground, nullptr)
                                    : 0;
  const DWORD current_thread = GetCurrentThreadId();
  if (previous_thread)
    AttachThreadInput(current_thread, previous_thread, TRUE);
  SetForegroundWindow(hwnd);
  BringWindowToTop(hwnd);
  SetFocus(hwnd);
  if (previous_thread)
    AttachThreadInput(current_thread, previous_thread, FALSE);
  PumpFor(80);
  const bool foreground = GetForegroundWindow() == hwnd;
  log.lines.push_back(foreground ? L"NOTE foreground acquired"
                                 : L"NOTE foreground not acquired");
  if (!foreground) {
    if (previous_foreground && IsWindow(previous_foreground))
      SetForegroundWindow(previous_foreground);
    DestroyWindow(hwnd);
    log.Save(log_path, L"SKIP");
    return 2;
  }
  const std::wstring first = L"\u4F60\u597D\U0001F600";
  const std::wstring second = L"\u7B26\u53F7\u2713";
  state.received.clear();
  const bool ok1 = InjectUnicodeText(first);
  PumpFor(120);
  const bool ok2 = InjectUnicodeText(second);
  PumpFor(120);
  const std::wstring expected = first + second;
  log.Check(ok1, L"SendInput accepted the first string (CJK + emoji)");
  log.Check(ok2, L"SendInput accepted the second string (symbol)");
  log.Check(state.received == expected,
            L"received WM_CHAR sequence matches both clicks");
  log.lines.push_back(L"NOTE received length = " +
                      std::to_wstring(state.received.size()) +
                      L" expected = " + std::to_wstring(expected.size()));
  DestroyWindow(hwnd);
  UnregisterClassW(class_name, instance);
  if (previous_foreground && IsWindow(previous_foreground))
    SetForegroundWindow(previous_foreground);
  log.Save(log_path, log.failures == 0 ? L"PASS" : L"FAIL");
  return log.failures == 0 ? 0 : 1;
}

int SymbolPanel::RunSnapshot(const std::wstring& dir) {
  if (dir.empty())
    return 2;
  if (!bamboo_menu::GdiplusToken())
    return 1;
  CreateDirectoryW(dir.c_str(), nullptr);
  UI ui;
  const std::wstring theme_name = EnvString(L"BAMBOOIME_SYMBOLPANEL_THEME");
  const bool light = _wcsicmp(theme_name.c_str(), L"light") == 0;
  if (light) {
    // UIStyle colour fields are 0xAABBGGRR: the alpha byte must be opaque or
    // FollowThemePalette treats the seeded light colours as absent.
    UIStyle& style = ui.style();
    style.back_color = 0xFF000000 | RGB(250, 249, 245);
    style.candidate_back_color = 0xFF000000 | RGB(255, 255, 255);
    style.text_color = 0xFF000000 | RGB(40, 40, 40);
    style.candidate_text_color = 0xFF000000 | RGB(30, 30, 30);
    style.comment_text_color = 0xFF000000 | RGB(130, 130, 130);
    style.hilited_candidate_back_color = 0xFF000000 | RGB(60, 140, 110);
  }
  SymbolPanel panel(ui);
  // The interactive panel resolves the color mode in ShowAt; the offline
  // snapshot bypasses ShowAt, so resolve it here from the isolated root's
  // bamboo-statusbar.ini (follow_theme for -light runs, default for dark).
  panel.SyncTheme();
  if (!panel.m_hwnd)
    panel.Create(nullptr);
  UI& ref = ui;
  (void)ref;
  panel.m_dpi = bamboo_popup::DpiForWindowCompat(panel.m_hwnd);
  panel.m_scale = panel.m_dpi / 96.0f;
  const float s = panel.m_scale;
  panel.m_width = static_cast<int>(std::lround(560.f * s));
  panel.m_height = static_cast<int>(std::lround(480.f * s));
  const std::wstring suffix = light ? L"-light" : L"";

  // Seed the favorite page with a few recorded symbols.
  {
    const auto& cn_items =
        bamboo_symbols::Pages()[bamboo_symbols::PAGE_CN].groups[0].items;
    if (cn_items.size() >= 3) {
      panel.m_usage.Record(cn_items[0]);
      panel.m_usage.Record(cn_items[1]);
      panel.m_usage.Record(cn_items[0]);
      panel.m_usage.Record(cn_items[2]);
      panel.m_usage.Record(cn_items[0]);
    }
  }

  auto prepare = [&](int page, int group) {
    panel.m_page = page;
    panel.m_group = group;
    panel.m_scroll = 0;
    panel.m_group_popup_open = false;
    panel.m_confirm_open = false;
    panel.m_toast.clear();
    panel.m_hover_tab = panel.m_hover_arrow = panel.m_hover_item = -1;
    panel.m_popup_hover = -1;
    panel.m_popup_pressed = -1;
    panel.m_confirm_hover = 0;
    panel.m_confirm_pressed = 0;
    panel.UpdateLayout();
    panel.RebuildItems();
    panel.RebuildTabs(true);
    panel.EnsureSelectedTabVisible();
    panel.UpdateScrollRange();
  };

  int saved = 0;
  int failed = 0;
  auto render = [&](const std::wstring& name) {
    Gdiplus::Bitmap bitmap(panel.m_width, panel.m_height,
                           PixelFormat32bppPARGB);
    {
      Gdiplus::Graphics graphics(&bitmap);
      panel.Draw(graphics, panel.m_width, panel.m_height);
      graphics.Flush(Gdiplus::FlushIntentionSync);
    }
    CLSID clsid;
    if (EncoderClsid(L"image/png", &clsid) < 0) {
      ++failed;
      return;
    }
    const std::wstring path = dir + L"\\" + name;
    if (bitmap.Save(path.c_str(), &clsid, nullptr) == Gdiplus::Ok)
      ++saved;
    else
      ++failed;
  };

  prepare(bamboo_symbols::PAGE_CN, 0);
  render(L"symbolpanel-cn" + suffix + L".png");

  prepare(bamboo_symbols::PAGE_EMOJI, 0);
  render(L"symbolpanel-emoji" + suffix + L".png");
  panel.OpenGroupPopup(bamboo_symbols::PAGE_EMOJI);
  panel.m_popup_hover = 2;
  render(L"symbolpanel-emoji-popup" + suffix + L".png");

  int kaomoji = -1;
  for (int i = 0; i < static_cast<int>(bamboo_symbols::Pages().size()); ++i) {
    if (wcscmp(bamboo_symbols::Pages()[i].title, L"\u989C\u6587\u5B57") == 0)
      kaomoji = i;
  }
  if (kaomoji < 0)
    ++failed;
  if (kaomoji >= 0) {
    prepare(kaomoji, 0);
    panel.m_scroll = static_cast<int>(std::lround(230.f * s));
    panel.m_hover_item = 2;
    render(L"symbolpanel-kaomoji-scrolled" + suffix + L".png");
  }

  prepare(bamboo_symbols::PAGE_SYMBOL, 0);
  render(L"symbolpanel-symbol" + suffix + L".png");

  prepare(bamboo_symbols::PAGE_EN, 0);
  render(L"symbolpanel-en" + suffix + L".png");

  prepare(bamboo_symbols::PAGE_FAVORITE, 0);
  render(L"symbolpanel-favorites" + suffix + L".png");
  panel.OpenClearConfirmInternal();
  panel.m_confirm_hover = 2;
  render(L"symbolpanel-favorites-confirm" + suffix + L".png");

  panel.Destroy();
  return failed == 0 ? 0 : 1;
}

// n52: offline proof for the colour emoji path.  Every item of the emoji page
// is shaped (glyph count / runs / advance) and rendered at the same cell size
// the live panel uses at 96 dpi (64x46, 28 px font), then measured for ink and
// chroma.  With Noto Color Emoji installed into the isolated root every item
// must paint coloured pixels; with the system fallback the items the machine
// cannot cover show up as monochrome tofu.  Output is CSV + a summary so the
// numbers can be diffed between the two font sources.
int SymbolPanel::RunEmojiTest(const std::wstring& dir) {
  if (dir.empty())
    return 2;
  const std::wstring root = EnvString(L"BAMBOOIME_ROOT");
  if (root.empty())
    return 3;  // isolation guard: never touch the real profile in this test
  if (!bamboo_menu::GdiplusToken())
    return 1;
  CreateDirectoryW(dir.c_str(), nullptr);
  EmojiRenderer& renderer = EmojiRenderer::Instance();
  renderer.SyncFontSource();
  const bool private_font = renderer.HasPrivateFont();
  const int kCellW = 64;
  const int kCellH = 46;
  const float kFontPx = 28.f;
  const auto& page = bamboo_symbols::Pages()[bamboo_symbols::PAGE_EMOJI];
  std::ofstream csv((dir + L"\\emojitest.csv").c_str(), std::ios::binary);
  std::ofstream summary((dir + L"\\emojitest-summary.txt").c_str(),
                        std::ios::binary);
  if (!csv || !summary)
    return 1;
  csv << "group,index,hex,alpha_px,color_px,bbox_w,bbox_h,glyphs,runs,advance_w\n";
  int total = 0, rendered = 0, empty = 0, colored = 0, mono_only = 0;
  int shaped = 0, single = 0, multi = 0, zero = 0;
  int zwj_total = 0, zwj_single = 0, flag_total = 0, flag_single = 0;
  int keycap_total = 0, keycap_single = 0;
  std::string multi_list;
  std::string special_list;
  for (size_t g = 0; g < page.groups.size(); ++g) {
    const auto& items = page.groups[g].items;
    for (size_t i = 0; i < items.size(); ++i) {
      const std::wstring& text = items[i];
      ++total;
      std::string hex;
      bool has_zwj = false, has_ri = false, has_keycap = false;
      bool is_special = false;
      for (size_t k = 0; k < text.size(); ++k) {
        unsigned cp = static_cast<unsigned>(text[k]);
        if (cp >= 0xD800 && cp <= 0xDBFF && k + 1 < text.size()) {
          const unsigned lo = static_cast<unsigned>(text[k + 1]);
          if (lo >= 0xDC00 && lo <= 0xDFFF) {
            cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
            ++k;
          }
        }
        if (cp == 0x200D)
          has_zwj = true;
        if (cp >= 0x1F1E6 && cp <= 0x1F1FF)
          has_ri = true;
        if (cp == 0x20E3)
          has_keycap = true;
        if (cp == 0x1F972 || cp == 0x1FAE0 || cp == 0x1FAF6)
          is_special = true;
        char buf[16];
        sprintf_s(buf, "%04X", cp);
        if (!hex.empty())
          hex += '-';
        hex += buf;
      }
      int glyphs = 0, runs = 0;
      float advance = 0.f;
      const bool shape_ok =
          renderer.ShapeStats(text, kFontPx, &glyphs, &runs, &advance);
      if (shape_ok) {
        ++shaped;
        if (glyphs == 1)
          ++single;
        else if (glyphs > 1)
          ++multi;
        else
          ++zero;
      }
      if (has_zwj) {
        ++zwj_total;
        if (glyphs == 1)
          ++zwj_single;
      }
      if (has_ri) {
        ++flag_total;
        if (glyphs == 1)
          ++flag_single;
      }
      if (has_keycap) {
        ++keycap_total;
        if (glyphs == 1)
          ++keycap_single;
      }
      int alpha_px = 0, color_px = 0, bbox_w = 0, bbox_h = 0;
      Gdiplus::Bitmap* bmp =
          renderer.Draw(text, kCellW, kCellH, kFontPx, RGB(255, 255, 255));
      if (bmp) {
        ++rendered;
        Gdiplus::Rect rect(0, 0, kCellW, kCellH);
        Gdiplus::BitmapData data = {};
        if (bmp->LockBits(&rect, Gdiplus::ImageLockModeRead,
                          PixelFormat32bppPARGB, &data) == Gdiplus::Ok) {
          int min_x = kCellW, min_y = kCellH, max_x = -1, max_y = -1;
          for (int y = 0; y < kCellH; ++y) {
            const BYTE* row = static_cast<const BYTE*>(data.Scan0) +
                              static_cast<size_t>(y) *
                                  static_cast<size_t>(data.Stride);
            for (int x = 0; x < kCellW; ++x) {
              const int b = row[x * 4], gg = row[x * 4 + 1],
                        r = row[x * 4 + 2], a = row[x * 4 + 3];
              if (a <= 8)
                continue;
              ++alpha_px;
              if (x < min_x)
                min_x = x;
              if (x > max_x)
                max_x = x;
              if (y < min_y)
                min_y = y;
              if (y > max_y)
                max_y = y;
              const int hi = (std::max)(r, (std::max)(gg, b));
              const int lo = (std::min)(r, (std::min)(gg, b));
              if (hi - lo > 24)
                ++color_px;
            }
          }
          bmp->UnlockBits(&data);
          if (max_x >= 0) {
            bbox_w = max_x - min_x + 1;
            bbox_h = max_y - min_y + 1;
          }
        }
      }
      if (alpha_px == 0)
        ++empty;
      if (color_px > 0)
        ++colored;
      else if (alpha_px > 0)
        ++mono_only;
      if (color_px == 0 && alpha_px > 0 && bmp) {
        // Keep the monochrome-looking cells for visual review.
        const std::wstring mono_dir = dir + L"\\mono";
        CreateDirectoryW(mono_dir.c_str(), nullptr);
        wchar_t mono_name[64];
        swprintf_s(mono_name, L"\\g%u-i%u.png", static_cast<unsigned>(g),
                   static_cast<unsigned>(i));
        CLSID clsid;
        if (EncoderClsid(L"image/png", &clsid) >= 0)
          bmp->Save((mono_dir + mono_name).c_str(), &clsid, nullptr);
      }
      char line[512];
      sprintf_s(line, "%u,%u,%s,%d,%d,%d,%d,%d,%d,%.2f\n",
                static_cast<unsigned>(g), static_cast<unsigned>(i),
                hex.c_str(), alpha_px, color_px, bbox_w, bbox_h, glyphs, runs,
                advance);
      csv << line;
      if (is_special)
        special_list += "item " + hex + " color_px=" + std::to_string(color_px) +
                        " glyphs=" + std::to_string(glyphs) +
                        " advance=" + std::to_string(advance) + "\n";
      if (glyphs > 1 && multi_list.size() < 4000)
        multi_list += "multi " + hex + " glyphs=" + std::to_string(glyphs) +
                      " runs=" + std::to_string(runs) +
                      " advance=" + std::to_string(advance) + "\n";
    }
  }
  summary << "private_font=" << (private_font ? 1 : 0) << "\n";
  summary << "glyph_family="
          << (private_font ? "Noto Color Emoji" : "Segoe UI Emoji") << "\n";
  summary << "cell=" << kCellW << "x" << kCellH << " font_px=" << kFontPx
          << "\n";
  summary << "groups=" << page.groups.size() << "\n";
  summary << "total=" << total << "\n";
  summary << "rendered=" << rendered << "\n";
  summary << "empty=" << empty << "\n";
  summary << "colored=" << colored << "\n";
  summary << "mono_only=" << mono_only << "\n";
  summary << "shaped=" << shaped << "\n";
  summary << "single_glyph=" << single << "\n";
  summary << "multi_glyph=" << multi << "\n";
  summary << "zero_glyph=" << zero << "\n";
  summary << "zwj_total=" << zwj_total << " zwj_single=" << zwj_single << "\n";
  summary << "flag_total=" << flag_total << " flag_single=" << flag_single
          << "\n";
  summary << "keycap_total=" << keycap_total << " keycap_single=" << keycap_single
          << "\n";
  summary << "-- new-emoji samples --\n" << special_list;
  summary << "-- multi-glyph items (first 4000 chars) --\n" << multi_list;
  return rendered == total ? 0 : 1;
}

int RunBambooSymbolCommand(const wchar_t* command) {
  if (!command)
    return -1;
  std::wstring text(command);
  const size_t start = text.find_first_not_of(L" \t");
  if (start == std::wstring::npos)
    return -1;
  const size_t end = text.find_last_not_of(L" \t");
  text = text.substr(start, end - start + 1);
  size_t space = text.find_first_of(L" \t");
  std::wstring verb =
      (space == std::wstring::npos) ? text : text.substr(0, space);
  std::wstring rest =
      (space == std::wstring::npos) ? std::wstring() : text.substr(space + 1);
  const size_t r0 = rest.find_first_not_of(L" \t");
  const size_t r1 = rest.find_last_not_of(L" \t");
  rest = (r0 == std::wstring::npos) ? std::wstring()
                                    : rest.substr(r0, r1 - r0 + 1);
  if (_wcsicmp(verb.c_str(), L"/symbolpanel-selftest") == 0)
    return SymbolPanel::RunSelfTest();
  if (_wcsicmp(verb.c_str(), L"/symbolpanel-injecttest") == 0)
    return SymbolPanel::RunInjectTest();
  if (_wcsicmp(verb.c_str(), L"/symbolpanel-snapshot") == 0)
    return SymbolPanel::RunSnapshot(rest);
  if (_wcsicmp(verb.c_str(), L"/symbolpanel-emojitest") == 0)
    return SymbolPanel::RunEmojiTest(rest);
  if (_wcsicmp(verb.c_str(), L"/trianglemenu-selftest") == 0)
    return TriangleMenu::RunSelfTest();
  return -1;
}

}  // namespace weasel
