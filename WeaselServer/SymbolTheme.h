#pragma once

#include <WeaselUI.h>
#include <windows.h>

#include <algorithm>
#include <cmath>

namespace weasel {

// Colours used by the symbol panel popup and the triangle menu.  Derived from
// the active Weasel colour scheme where one is loaded, otherwise from the
// Android build's dark defaults.  The contrast guards mirror Android's
// ThemeContrast.kt so text never becomes unreadable on light themes.
struct SymbolTheme {
  COLORREF back = RGB(32, 36, 32);          // #202420
  COLORREF key_bg = RGB(43, 48, 43);        // #2B302B
  COLORREF text = RGB(242, 240, 232);       // #F2F0E8 on `back`
  COLORREF key_text = RGB(242, 240, 232);   // #F2F0E8 on `key_bg`
  COLORREF sub = RGB(138, 138, 128);        // #8A8A80
  COLORREF key_sub = RGB(166, 166, 174);    // secondary text on `key_bg`
  COLORREF accent = RGB(111, 174, 143);     // #6FAE8F
};

namespace symbol_theme_detail {

inline double ChannelToLinear(double value) {
  const double v = value / 255.0;
  return v <= 0.03928 ? v / 12.92 : std::pow((v + 0.055) / 1.055, 2.4);
}

inline double Luminance(COLORREF color) {
  return 0.2126 * ChannelToLinear(GetRValue(color)) +
         0.7152 * ChannelToLinear(GetGValue(color)) +
         0.0722 * ChannelToLinear(GetBValue(color));
}

inline double Contrast(COLORREF a, COLORREF b) {
  const double la = Luminance(a);
  const double lb = Luminance(b);
  const double hi = (std::max)(la, lb);
  const double lo = (std::min)(la, lb);
  return (hi + 0.05) / (lo + 0.05);
}

inline COLORREF BlackOrWhite(COLORREF background, double* ratio = nullptr) {
  const double with_black = Contrast(background, RGB(0, 0, 0));
  const double with_white = Contrast(background, RGB(255, 255, 255));
  if (with_white >= with_black) {
    if (ratio)
      *ratio = with_white;
    return RGB(255, 255, 255);
  }
  if (ratio)
    *ratio = with_black;
  return RGB(0, 0, 0);
}

// Android ThemeContrast.readableOn: keep `foreground` when it already has
// enough contrast against `background`, otherwise fall back to whichever of
// black/white contrasts more.
inline COLORREF ReadableOn(COLORREF background,
                           COLORREF foreground,
                           double min_ratio) {
  if (Contrast(background, foreground) >= min_ratio)
    return foreground;
  return BlackOrWhite(background);
}

// Android ThemeContrast.distinctFrom: keep `candidate` when it is visibly
// different from `background`, otherwise step it away in up to 16 small
// increments (darker on light backgrounds, lighter on dark ones).
inline COLORREF DistinctFrom(COLORREF background,
                             COLORREF candidate,
                             double min_ratio) {
  if (Contrast(background, candidate) >= min_ratio)
    return candidate;
  COLORREF current = candidate;
  const bool light_background = Luminance(background) > 0.45;
  for (int i = 0; i < 16; ++i) {
    int r = GetRValue(current);
    int g = GetGValue(current);
    int b = GetBValue(current);
    if (light_background) {
      r = static_cast<int>(r * 0.90);
      g = static_cast<int>(g * 0.90);
      b = static_cast<int>(b * 0.90);
    } else {
      r = static_cast<int>(r + (255 - r) * 0.10);
      g = static_cast<int>(g + (255 - g) * 0.10);
      b = static_cast<int>(b + (255 - b) * 0.10);
    }
    current = RGB((std::min)(255, (std::max)(0, r)),
                  (std::min)(255, (std::max)(0, g)),
                  (std::min)(255, (std::max)(0, b)));
    if (Contrast(background, current) >= min_ratio)
      return current;
  }
  return BlackOrWhite(background);
}

inline COLORREF Mix(COLORREF a, COLORREF b, double t) {
  auto blend = [t](int x, int y) {
    return static_cast<int>(std::lround(x + (y - x) * t));
  };
  return RGB(blend(GetRValue(a), GetRValue(b)),
             blend(GetGValue(a), GetGValue(b)),
             blend(GetBValue(a), GetBValue(b)));
}

}  // namespace symbol_theme_detail

// Android constants: MIN_TEXT = 3.5, MIN_SUB = 3.0, accent separation 1.25.
inline SymbolTheme LoadSymbolTheme(const UIStyle& style) {
  using namespace symbol_theme_detail;
  SymbolTheme theme;
  const bool themed = style.back_color != 0 || style.candidate_back_color != 0 ||
                      style.text_color != 0 ||
                      style.candidate_text_color != 0 ||
                      style.comment_text_color != 0 ||
                      style.hilited_candidate_back_color != 0;
  if (!themed) {
    theme.text = ReadableOn(theme.back, theme.text, 3.5);
    theme.key_text = ReadableOn(theme.key_bg, theme.key_text, 3.5);
    theme.sub = ReadableOn(theme.back, theme.sub, 3.0);
    theme.key_sub = ReadableOn(theme.key_bg, theme.key_sub, 3.0);
    theme.accent = DistinctFrom(theme.back, theme.accent, 1.25);
    return theme;
  }

  theme.back = style.back_color;  // COLORREF is already 0x00BBGGRR
  if (style.candidate_back_color != 0) {
    theme.key_bg = style.candidate_back_color;
  } else {
    // UIStyle has no key_back_color.  candidate_back_color is the closest
    // analogue; when the scheme leaves it unset derive a key surface from
    // back_color (slightly lighter on dark themes, darker on light ones).
    theme.key_bg = Luminance(theme.back) > 0.45
                       ? Mix(theme.back, RGB(0, 0, 0), 0.12)
                       : Mix(theme.back, RGB(255, 255, 255), 0.10);
  }

  const bool has_raw_text = style.candidate_text_color != 0 ||
                            style.text_color != 0;
  const COLORREF raw_text = style.candidate_text_color != 0
                                ? style.candidate_text_color
                                : style.text_color;
  const COLORREF raw_sub = style.comment_text_color != 0
                               ? style.comment_text_color
                               : RGB(138, 138, 128);
  const COLORREF raw_accent = style.hilited_candidate_back_color != 0
                                  ? style.hilited_candidate_back_color
                                  : RGB(111, 174, 143);

  theme.text = has_raw_text ? ReadableOn(theme.back, raw_text, 3.5)
                            : BlackOrWhite(theme.back);
  theme.key_text = has_raw_text ? ReadableOn(theme.key_bg, raw_text, 3.5)
                                : BlackOrWhite(theme.key_bg);
  theme.sub = ReadableOn(theme.back, raw_sub, 3.0);
  theme.key_sub = ReadableOn(theme.key_bg, raw_sub, 3.0);
  theme.accent = DistinctFrom(theme.back, raw_accent, 1.25);
  return theme;
}

}  // namespace weasel
