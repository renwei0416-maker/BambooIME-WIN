#pragma once

#include <WeaselIPCData.h>
#include <WeaselUI.h>
#include <WeaselUtility.h>
#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cwctype>
#include <string>

#include "SymbolTheme.h"

// Colour contract shared by the status bar, the triangle menu and the symbol
// panel.  The settings centre stores the selected mode in
// bamboo-statusbar.ini as [statusbar] color_mode=default|follow_theme, the same
// file that carries the hidden button list.  Missing or unknown values select
// the fixed n16q dark look, so existing installations keep their appearance.
namespace bamboo_statusbar_theme {

using weasel::UIStyle;
using namespace weasel::symbol_theme_detail;

enum class ColorMode {
  Default,
  FollowTheme,
};

inline std::wstring TrimAndLower(const std::wstring& value) {
  size_t begin = 0;
  while (begin < value.size() && iswspace(value[begin]))
    ++begin;
  size_t end = value.size();
  while (end > begin && iswspace(value[end - 1]))
    --end;
  std::wstring result = value.substr(begin, end - begin);
  for (wchar_t& ch : result)
    ch = static_cast<wchar_t>(towlower(ch));
  return result;
}

inline ColorMode ParseColorMode(const std::wstring& value) {
  const std::wstring normalized = TrimAndLower(value);
  if (normalized == L"follow_theme" || normalized == L"follow-theme" ||
      normalized == L"follow" || normalized == L"theme") {
    return ColorMode::FollowTheme;
  }
  return ColorMode::Default;
}

inline const wchar_t* ColorModeValue(ColorMode mode) {
  return mode == ColorMode::FollowTheme ? L"follow_theme" : L"default";
}

inline std::wstring ConfigFilePath() {
  return (WeaselUserDataPath() / L"bamboo-statusbar.ini").wstring();
}

inline ColorMode LoadColorMode(const std::wstring& path) {
  if (path.empty())
    return ColorMode::Default;
  // Ask the profile API to reread a file the settings centre may have saved.
  WritePrivateProfileStringW(nullptr, nullptr, nullptr, path.c_str());
  wchar_t buffer[64] = {0};
  GetPrivateProfileStringW(L"statusbar", L"color_mode", L"", buffer,
                           static_cast<DWORD>(_countof(buffer)), path.c_str());
  return ParseColorMode(buffer);
}

inline int AlphaOf(int value) {
  return static_cast<int>(
      (static_cast<unsigned int>(value) >> 24) & 0xffu);
}

inline COLORREF RgbOf(int value) {
  const unsigned int v = static_cast<unsigned int>(value);
  return RGB(static_cast<int>(v & 0xffu),
             static_cast<int>((v >> 8) & 0xffu),
             static_cast<int>((v >> 16) & 0xffu));
}

inline bool HasVisibleColor(int value) {
  return value != 0 && AlphaOf(value) != 0;
}

// Paints a theme field over an opaque surface and returns the opaque result.
// The alpha byte is the high byte of the 0xAABBGGRR value used by UIStyle.
inline COLORREF BlendOver(COLORREF under, int value) {
  const int alpha = AlphaOf(value);
  if (alpha <= 0)
    return under;
  const COLORREF over = RgbOf(value);
  if (alpha >= 255)
    return over;
  return Mix(under, over, alpha / 255.0);
}

inline bool HasTheme(const UIStyle& style) {
  return style.back_color != 0 || style.text_color != 0 ||
         style.candidate_back_color != 0 ||
         style.candidate_text_color != 0 ||
         style.comment_text_color != 0 || style.border_color != 0 ||
         style.hilited_back_color != 0 || style.hilited_text_color != 0 ||
         style.hilited_candidate_back_color != 0 ||
         style.hilited_candidate_text_color != 0;
}

inline COLORREF DarkFallbackBase() {
  return RGB(24, 24, 28);
}

inline COLORREF LightFallbackBase() {
  return RGB(248, 248, 250);
}

// Resolves a background to an opaque RGB value.  A fully transparent or
// missing field uses an opaque base chosen from the text polarity so light
// text keeps a dark surface and dark text keeps a light one.  A partially
// transparent field is composited over that base.
inline COLORREF ResolveOpaqueBackground(int value,
                                        int reference_text,
                                        COLORREF dark_base,
                                        COLORREF light_base) {
  COLORREF base = dark_base;
  if (HasVisibleColor(reference_text)) {
    base = Luminance(RgbOf(reference_text)) > 0.5 ? dark_base : light_base;
  } else if (HasVisibleColor(value) && Luminance(RgbOf(value)) > 0.45) {
    base = light_base;
  }
  if (AlphaOf(value) == 0)
    return base;
  return BlendOver(base, value);
}

// Composites `value` over `background` and applies the contrast guard.  A
// missing, transparent or low-contrast foreground becomes black or white,
// whichever contrasts more with the background.
inline COLORREF ForegroundOn(COLORREF background,
                             int value,
                             COLORREF fallback,
                             double min_ratio) {
  COLORREF foreground = fallback;
  if (HasVisibleColor(value))
    foreground = BlendOver(background, value);
  return ReadableOn(background, foreground, min_ratio);
}

// Derives a hover or pressed fill from a surface.  The preferred direction
// moves the surface away from its text polarisation; the opposite direction is
// tried when that would drop the text below `min_ratio`.  The original surface
// is returned when neither direction keeps the foreground readable.
inline COLORREF StateFill(COLORREF surface,
                          COLORREF foreground,
                          double step,
                          double min_ratio) {
  const COLORREF toward_contrast =
      Luminance(surface) > 0.45 ? RGB(0, 0, 0) : RGB(255, 255, 255);
  const COLORREF away_from_contrast =
      Luminance(surface) > 0.45 ? RGB(255, 255, 255) : RGB(0, 0, 0);
  const COLORREF preferred = Mix(surface, toward_contrast, step);
  if (preferred != surface &&
      Contrast(preferred, foreground) >= min_ratio) {
    return preferred;
  }
  const COLORREF alternate = Mix(surface, away_from_contrast, step);
  if (alternate != surface && Contrast(alternate, foreground) >= min_ratio)
    return alternate;
  return surface;
}

// Accent colours are also painted as text (selected group label, confirm
// dialog buttons) on both the popup background and the key surface.  Keep the
// highlight-derived seed while it is readable on both, otherwise step it away
// from the surfaces, then fall back to the neutral colour with the best
// worst-case contrast (black, white, or a mid grey for opposing surfaces).
inline COLORREF AccentOn(COLORREF seed,
                         COLORREF popup_back,
                         COLORREF key_surface,
                         double min_ratio) {
  COLORREF accent = seed;
  if (Contrast(popup_back, accent) < min_ratio)
    accent = DistinctFrom(popup_back, accent, min_ratio);
  if (Contrast(key_surface, accent) < min_ratio)
    accent = DistinctFrom(key_surface, accent, min_ratio);
  if (Contrast(popup_back, accent) >= min_ratio &&
      Contrast(key_surface, accent) >= min_ratio) {
    return accent;
  }
  const COLORREF black = RGB(0, 0, 0);
  const COLORREF white = RGB(255, 255, 255);
  const double black_min = (std::min)(Contrast(popup_back, black),
                                      Contrast(key_surface, black));
  const double white_min = (std::min)(Contrast(popup_back, white),
                                      Contrast(key_surface, white));
  const COLORREF neutral = white_min >= black_min ? white : black;
  const double neutral_min =
      (std::min)(Contrast(popup_back, neutral), Contrast(key_surface, neutral));
  if (neutral_min >= min_ratio)
    return neutral;
  COLORREF best = neutral;
  double best_min = neutral_min;
  for (int level = 1; level < 255; ++level) {
    const COLORREF grey = RGB(level, level, level);
    const double grey_min =
        (std::min)(Contrast(popup_back, grey), Contrast(key_surface, grey));
    if (grey_min > best_min) {
      best = grey;
      best_min = grey_min;
    }
  }
  return best;
}

struct Palette {
  COLORREF background;
  COLORREF border;
  COLORREF hover;
  COLORREF pressed;
  COLORREF active;
  COLORREF active_hover;
  COLORREF active_pressed;
  COLORREF text;
  COLORREF text_active;
  COLORREF text_disabled;
  weasel::SymbolTheme popup;

  bool operator==(const Palette& other) const {
    return background == other.background && border == other.border &&
           hover == other.hover && pressed == other.pressed &&
           active == other.active && active_hover == other.active_hover &&
           active_pressed == other.active_pressed && text == other.text &&
           text_active == other.text_active &&
           text_disabled == other.text_disabled &&
           popup.back == other.popup.back &&
           popup.key_bg == other.popup.key_bg &&
           popup.text == other.popup.text &&
           popup.key_text == other.popup.key_text &&
           popup.sub == other.popup.sub &&
           popup.key_sub == other.popup.key_sub &&
           popup.accent == other.popup.accent;
  }
  bool operator!=(const Palette& other) const { return !(*this == other); }
};

inline unsigned long long PaletteSignature(const Palette& palette) {
  unsigned long long hash = 1469598103934665603ull;
  auto add = [&hash](COLORREF color) {
    hash ^= static_cast<unsigned long long>(color & 0x00ffffffu);
    hash *= 1099511628211ull;
  };
  add(palette.background);
  add(palette.border);
  add(palette.hover);
  add(palette.pressed);
  add(palette.active);
  add(palette.active_hover);
  add(palette.active_pressed);
  add(palette.text);
  add(palette.text_active);
  add(palette.text_disabled);
  add(palette.popup.back);
  add(palette.popup.key_bg);
  add(palette.popup.text);
  add(palette.popup.key_text);
  add(palette.popup.sub);
  add(palette.popup.key_sub);
  add(palette.popup.accent);
  return hash;
}

// Fixed n16q appearance: dark status bar, white glyphs, tender-green active
// fill, and the dark symbol panel/menu.  Kept independent of the active
// Weasel theme.
inline Palette DefaultPalette() {
  Palette palette;
  palette.background = RGB(35, 35, 39);
  palette.border = RGB(72, 72, 79);
  palette.hover = RGB(58, 58, 64);
  palette.pressed = RGB(75, 75, 82);
  palette.active = RGB(76, 175, 80);
  palette.active_hover = RGB(102, 187, 106);
  palette.active_pressed = RGB(56, 142, 60);
  palette.text = RGB(232, 232, 236);
  palette.text_active = RGB(255, 255, 255);
  palette.text_disabled = RGB(126, 126, 134);
  palette.popup.back = RGB(35, 35, 39);
  palette.popup.key_bg = RGB(47, 47, 53);
  palette.popup.text = RGB(255, 255, 255);
  palette.popup.key_text = RGB(255, 255, 255);
  palette.popup.sub = RGB(166, 166, 174);
  palette.popup.key_sub = RGB(166, 166, 174);
  palette.popup.accent = RGB(76, 175, 80);
  return palette;
}

// Mapping from the effective UIStyle:
//   bar/panel background   back_color
//   normal text/icons      candidate_text_color (text_color when unset)
//   highlight background   hilited_candidate_back_color
//                          (hilited_back_color when unset)
//   highlight text         hilited_candidate_text_color (normal text when unset)
//   key/popup surface      candidate_back_color, derived from the background
//                          when absent or transparent
//   secondary text         comment_text_color, derived when absent
//   hover/pressed          mixed from the background and the text/highlight
// Text needs 4.5:1 against its surface, secondary text 3.0:1, and the
// highlight needs 1.25:1 against the panel background.  A low-contrast
// highlight is stepped away from the background; a low-contrast text colour
// is replaced by black or white.
inline Palette FollowThemePalette(const UIStyle& style) {
  if (!HasTheme(style))
    return DefaultPalette();

  Palette palette;
  const int raw_text = style.candidate_text_color != 0
                           ? style.candidate_text_color
                           : style.text_color;
  const int raw_highlight_bg =
      style.hilited_candidate_back_color != 0
          ? style.hilited_candidate_back_color
          : style.hilited_back_color;
  const int raw_highlight_text =
      style.hilited_candidate_text_color != 0
          ? style.hilited_candidate_text_color
          : (style.hilited_text_color != 0 ? style.hilited_text_color
                                           : raw_text);

  palette.background =
      ResolveOpaqueBackground(style.back_color, raw_text, DarkFallbackBase(),
                              LightFallbackBase());
  if (HasVisibleColor(raw_text)) {
    palette.text = ReadableOn(palette.background,
                              BlendOver(palette.background, raw_text), 4.5);
  } else {
    palette.text = BlackOrWhite(palette.background);
  }

  palette.border = Mix(palette.background, palette.text, 0.22);
  palette.hover = StateFill(palette.background, palette.text, 0.12, 4.5);
  palette.pressed = StateFill(palette.background, palette.text, 0.20, 4.5);
  palette.text_disabled =
      ReadableOn(palette.background,
                 Mix(palette.text, palette.background, 0.45), 3.0);

  COLORREF highlight = 0;
  if (HasVisibleColor(raw_highlight_bg)) {
    // A semi-transparent highlight is painted over the panel surface.
    highlight = BlendOver(palette.background, raw_highlight_bg);
  } else {
    highlight = Mix(palette.background, palette.text, 0.22);
  }
  palette.active = DistinctFrom(palette.background, highlight, 1.25);

  if (HasVisibleColor(raw_highlight_text)) {
    palette.text_active =
        ReadableOn(palette.active,
                   BlendOver(palette.active, raw_highlight_text), 4.5);
  } else {
    palette.text_active = ReadableOn(palette.active, palette.text, 4.5);
  }
  palette.active_hover =
      StateFill(palette.active, palette.text_active, 0.14, 4.5);
  palette.active_pressed =
      StateFill(palette.active, palette.text_active, 0.20, 4.5);

  if (HasVisibleColor(style.candidate_back_color)) {
    palette.popup.key_bg =
        BlendOver(palette.background, style.candidate_back_color);
  } else {
    palette.popup.key_bg =
        Luminance(palette.background) > 0.45
            ? Mix(palette.background, RGB(0, 0, 0), 0.12)
            : Mix(palette.background, RGB(255, 255, 255), 0.10);
  }

  palette.popup.back = palette.background;
  palette.popup.text = palette.text;
  if (HasVisibleColor(raw_text)) {
    palette.popup.key_text =
        ReadableOn(palette.popup.key_bg,
                   BlendOver(palette.popup.key_bg, raw_text), 4.5);
  } else {
    palette.popup.key_text = BlackOrWhite(palette.popup.key_bg);
  }
  if (HasVisibleColor(style.comment_text_color)) {
    palette.popup.sub =
        ReadableOn(palette.background,
                   BlendOver(palette.background, style.comment_text_color),
                   3.0);
    palette.popup.key_sub =
        ReadableOn(palette.popup.key_bg,
                   BlendOver(palette.popup.key_bg, style.comment_text_color),
                   3.0);
  } else {
    palette.popup.sub =
        ReadableOn(palette.background,
                   Mix(palette.text, palette.background, 0.30), 3.0);
    palette.popup.key_sub =
        ReadableOn(palette.popup.key_bg,
                   Mix(palette.popup.key_text, palette.popup.key_bg, 0.30),
                   3.0);
  }
  // The highlight fill keeps its contrast duty against the bar background;
  // accent text is derived separately so it stays readable on both popup
  // surfaces.
  palette.popup.accent =
      AccentOn(palette.active, palette.popup.back, palette.popup.key_bg, 4.5);
  return palette;
}

inline Palette ResolvePalette(const UIStyle& style, ColorMode mode) {
  return mode == ColorMode::FollowTheme ? FollowThemePalette(style)
                                        : DefaultPalette();
}

}  // namespace bamboo_statusbar_theme
