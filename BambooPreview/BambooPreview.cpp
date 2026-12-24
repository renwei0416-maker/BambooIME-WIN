// BambooIME 原生主题预览后端。
// 使用与 Weasel 候选窗完全相同的 Layout、WeaselPanel::DoPaint 和
// Direct2D/DirectWrite 管线生成位图。这里只负责把设置中心传入的扁平
// style 文档解析成 UIStyle；不运行 Rime 组词，也不显示窗口。
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <WeaselStyleColor.h>
#include <WeaselUI.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <map>
#include <memory>
#include <regex>
#include <sstream>
#include <string>
#include <vector>

using namespace weasel;

namespace {

std::wstring Widen(const std::string& value) {
  if (value.empty())
    return L"";
  int length = MultiByteToWideChar(CP_UTF8, 0, value.c_str(), -1, nullptr, 0);
  if (length <= 0)
    return L"";
  std::wstring out(static_cast<size_t>(length), L'\0');
  MultiByteToWideChar(CP_UTF8, 0, value.c_str(), -1, &out[0], length);
  out.resize(static_cast<size_t>(length - 1));
  return out;
}

class SpecMap {
 public:
  std::map<std::string, std::string> values;

  bool Has(const std::string& key) const {
    return values.find(key) != values.end();
  }
  std::string Get(const std::string& key,
                  const std::string& fallback = "") const {
    auto it = values.find(key);
    return it == values.end() ? fallback : it->second;
  }
  int Int(const std::string& key, int fallback = 0) const {
    auto it = values.find(key);
    if (it == values.end())
      return fallback;
    try {
      size_t consumed = 0;
      int value = std::stoi(it->second, &consumed);
      return consumed == it->second.size() ? value : fallback;
    } catch (...) {
      return fallback;
    }
  }
  int IntOr(const std::string& key, const std::string& alias,
            int fallback = 0) const {
    return Has(key) ? Int(key, fallback) : Int(alias, fallback);
  }
  bool Bool(const std::string& key, bool fallback = false) const {
    auto it = values.find(key);
    if (it == values.end())
      return fallback;
    std::string v = it->second;
    std::transform(v.begin(), v.end(), v.begin(),
                   [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    if (v == "true" || v == "1" || v == "yes" || v == "on")
      return true;
    if (v == "false" || v == "0" || v == "no" || v == "off")
      return false;
    return fallback;
  }
  std::wstring Text(const std::string& key,
                    const std::wstring& fallback = L"") const {
    auto it = values.find(key);
    if (it == values.end())
      return fallback;
    return Widen(it->second);
  }
};

SpecMap ParseSpec(const std::string& input) {
  SpecMap spec;
  std::istringstream in(input);
  std::string line;
  while (std::getline(in, line)) {
    if (!line.empty() && line.back() == '\r')
      line.pop_back();
    size_t eq = line.find('=');
    if (eq == std::string::npos || eq == 0)
      continue;
    const std::string key = line.substr(0, eq);
    std::string value = line.substr(eq + 1);
    if (value == "\\n")
      value = "\n";
    spec.values[key] = value;
  }
  return spec;
}

std::wstring CleanFontList(std::wstring value) {
  static const std::wregex pattern(L"\\s*(,|:|^|$)\\s*");
  return std::regex_replace(value, pattern, L"$1");
}

int Abs(int value) {
  return value < 0 ? -value : value;
}

COLORREF BlendColors(COLORREF fcolor, COLORREF bcolor) {
  BYTE fA = (fcolor >> 24) & 0xFF;
  BYTE fB = (fcolor >> 16) & 0xFF;
  BYTE fG = (fcolor >> 8) & 0xFF;
  BYTE fR = fcolor & 0xFF;
  BYTE bA = (bcolor >> 24) & 0xFF;
  BYTE bB = (bcolor >> 16) & 0xFF;
  BYTE bG = (bcolor >> 8) & 0xFF;
  BYTE bR = bcolor & 0xFF;
  float fAlpha = fA / 255.0f;
  float bAlpha = bA / 255.0f;
  float retAlpha = fAlpha + (1 - fAlpha) * bAlpha;
  if (retAlpha <= 1e-6f)
    return bcolor;
  auto mix = [&](float fc, float bc) -> BYTE {
    return static_cast<BYTE>((fc * fAlpha + bc * bAlpha * (1 - fAlpha)) /
                             retAlpha);
  };
  BYTE retR = mix(fR, bR);
  BYTE retG = mix(fG, bG);
  BYTE retB = mix(fB, bB);
  BYTE outA = static_cast<BYTE>(retAlpha * 255.0f);
  return (static_cast<COLORREF>(outA) << 24) | (retB << 16) | (retG << 8) |
         retR;
}

void LoadColor(const SpecMap& spec,
               const std::string& prefix,
               const std::string& key,
               int& value,
               ColorFormat fmt,
               unsigned int fallback) {
  value = static_cast<int>(fallback);
  const std::string full = prefix + "/" + key;
  if (!spec.Has(full))
    return;
  unsigned int parsed = 0;
  if (ParseColorValue(spec.Get(full), fmt, &parsed))
    value = static_cast<int>(parsed);
}

// 与 RimeWithWeasel.cpp 的 LoadWeaselUIStyle/_UpdateUIStyleColor 保持同样的
// 默认值、别名、布局修正规则。设置中心传入的始终是已解析的单一 scheme。
UIStyle BuildStyle(const SpecMap& spec) {
  UIStyle style;
  const bool initialize = true;

  std::wstring font = CleanFontList(spec.Text("style/font_face"));
  style.font_face = font;
  style.label_font_face =
      CleanFontList(spec.Text("style/label_font_face", font));
  style.comment_font_face =
      CleanFontList(spec.Text("style/comment_font_face", font));
  if (style.label_font_face.empty())
    style.label_font_face = style.font_face;
  if (style.comment_font_face.empty())
    style.comment_font_face = style.font_face;

  style.font_point = spec.Int("style/font_point", 0);
  if (style.font_point <= 0)
    style.font_point = 12;
  style.label_font_point =
      Abs(spec.IntOr("style/label_font_point", "style/font_point",
                     style.font_point));
  style.comment_font_point =
      Abs(spec.IntOr("style/comment_font_point", "style/font_point",
                     style.font_point));
  style.candidate_abbreviate_length =
      Abs(spec.Int("style/candidate_abbreviate_length", 0));

  style.inline_preedit = spec.Bool("style/inline_preedit", false);
  style.vertical_auto_reverse =
      spec.Bool("style/vertical_auto_reverse", false);
  const std::string preedit = spec.Get("style/preedit_type", "composition");
  style.preedit_type = preedit == "preview"
                           ? UIStyle::PREVIEW
                           : (preedit == "preview_all" ? UIStyle::PREVIEW_ALL
                                                       : UIStyle::COMPOSITION);
  const std::string aa = spec.Get("style/antialias_mode", "default");
  style.antialias_mode =
      aa == "cleartype"
          ? UIStyle::CLEARTYPE
          : (aa == "grayscale"
                 ? UIStyle::GRAYSCALE
                 : (aa == "aliased"
                        ? UIStyle::ALIASED
                        : (aa == "force_dword" ? UIStyle::FORCE_DWORD
                                               : UIStyle::DEFAULT)));
  const std::string hover = spec.Get("style/hover_type", "none");
  style.hover_type = hover == "semi_hilite"
                         ? UIStyle::SEMI_HILITE
                         : (hover == "hilite" ? UIStyle::HILITE
                                              : UIStyle::NONE);
  const std::string align = spec.Get("style/layout/align_type", "bottom");
  style.align_type = align == "top"
                         ? UIStyle::ALIGN_TOP
                         : (align == "center" ? UIStyle::ALIGN_CENTER
                                              : UIStyle::ALIGN_BOTTOM);

  style.display_tray_icon = spec.Bool("style/display_tray_icon", false);
  style.ascii_tip_follow_cursor =
      spec.Bool("style/ascii_tip_follow_cursor", false);
  const bool horizontal = spec.Bool("style/horizontal", false);
  style.layout_type =
      horizontal ? UIStyle::LAYOUT_HORIZONTAL : UIStyle::LAYOUT_VERTICAL;
  style.paging_on_scroll = spec.Bool("style/paging_on_scroll", false);
  style.click_to_capture = spec.Bool("style/click_to_capture", false);

  const bool fullscreen = spec.Bool("style/fullscreen", false);
  const bool vertical_text = spec.Bool("style/vertical_text", false);
  if (vertical_text) {
    style.layout_type = fullscreen ? UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN
                                   : UIStyle::LAYOUT_VERTICAL_TEXT;
  } else if (fullscreen) {
    style.layout_type = horizontal ? UIStyle::LAYOUT_HORIZONTAL_FULLSCREEN
                                   : UIStyle::LAYOUT_VERTICAL_FULLSCREEN;
  }
  style.vertical_text_left_to_right =
      spec.Bool("style/vertical_text_left_to_right", false);
  style.vertical_text_with_wrap =
      spec.Bool("style/vertical_text_with_wrap", false);
  style.vertical_right_to_left =
      spec.Bool("style/vertical_right_to_left", false);
  const bool text_vertical =
      spec.Get("style/text_orientation", "horizontal") == "vertical";
  if (text_vertical) {
    style.layout_type = fullscreen ? UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN
                                   : UIStyle::LAYOUT_VERTICAL_TEXT;
  }
  if (spec.Has("style/label_format"))
    style.label_text_format = spec.Text("style/label_format");
  if (spec.Has("style/mark_text"))
    style.mark_text = spec.Text("style/mark_text");
  style.baseline = Abs(spec.Int("style/layout/baseline", 0));
  style.linespacing = Abs(spec.Int("style/layout/linespacing", 0));
  style.min_width = Abs(spec.Int("style/layout/min_width", 0));
  style.max_width = Abs(spec.Int("style/layout/max_width", 0));
  style.min_height = Abs(spec.Int("style/layout/min_height", 0));
  style.max_height = Abs(spec.Int("style/layout/max_height", 0));

  const std::string layoutType = spec.Get("style/layout/type", "");
  if (layoutType == "vertical")
    style.layout_type = UIStyle::LAYOUT_VERTICAL;
  else if (layoutType == "horizontal")
    style.layout_type = UIStyle::LAYOUT_HORIZONTAL;
  else if (layoutType == "vertical_text")
    style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT;
  else if (layoutType == "vertical+fullscreen")
    style.layout_type = UIStyle::LAYOUT_VERTICAL_FULLSCREEN;
  else if (layoutType == "horizontal+fullscreen")
    style.layout_type = UIStyle::LAYOUT_HORIZONTAL_FULLSCREEN;
  else if (layoutType == "vertical_text+fullscreen")
    style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN;
  if (fullscreen && (vertical_text || text_vertical))
    style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN;
  if (style.layout_type == UIStyle::LAYOUT_HORIZONTAL_FULLSCREEN ||
      style.layout_type == UIStyle::LAYOUT_VERTICAL_FULLSCREEN) {
    style.max_width = 0;
    style.inline_preedit = false;
  }

  style.border =
      Abs(spec.IntOr("style/layout/border", "style/layout/border_width", 0));
  style.margin_x = spec.Int("style/layout/margin_x", 0);
  style.margin_y = spec.Int("style/layout/margin_y", 0);
  style.spacing = Abs(spec.Int("style/layout/spacing", 0));
  style.candidate_spacing =
      Abs(spec.Int("style/layout/candidate_spacing", 0));
  style.hilite_spacing = Abs(spec.Int("style/layout/hilite_spacing", 0));
  style.hilite_padding_x =
      Abs(spec.IntOr("style/layout/hilite_padding_x",
                     "style/layout/hilite_padding", 0));
  style.hilite_padding_y =
      Abs(spec.IntOr("style/layout/hilite_padding_y",
                     "style/layout/hilite_padding", 0));
  style.shadow_radius = Abs(spec.Int("style/layout/shadow_radius", 0));
  style.shadow_offset_x = spec.Int("style/layout/shadow_offset_x", 0);
  style.shadow_offset_y = spec.Int("style/layout/shadow_offset_y", 0);
  style.round_corner =
      Abs(spec.IntOr("style/layout/hilited_corner_radius",
                     "style/layout/round_corner", 0));
  style.round_corner_ex =
      Abs(spec.IntOr("style/layout/corner_radius", "style/layout/round_corner",
                     0));

  if (style.layout_type != UIStyle::LAYOUT_VERTICAL_TEXT) {
    style.spacing = std::max(style.spacing, style.hilite_padding_y * 2);
    if (style.layout_type == UIStyle::LAYOUT_VERTICAL_FULLSCREEN ||
        style.layout_type == UIStyle::LAYOUT_VERTICAL) {
      style.candidate_spacing =
          std::max(style.candidate_spacing, style.hilite_padding_y * 2);
    } else {
      style.candidate_spacing =
          std::max(style.candidate_spacing, style.hilite_padding_x * 2);
    }
    if (!style.inline_preedit)
      style.hilite_spacing =
          std::max(style.hilite_spacing, style.hilite_padding_x);
  } else {
    style.spacing = std::max(style.spacing, style.hilite_padding_x * 2);
    style.candidate_spacing =
        std::max(style.candidate_spacing, style.hilite_padding_x * 2);
    if (style.vertical_text_with_wrap)
      style.candidate_spacing =
          std::max(style.candidate_spacing, style.hilite_padding_y * 2);
    if (!style.inline_preedit)
      style.hilite_spacing =
          std::max(style.hilite_spacing, style.hilite_padding_y);
  }
  if (style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN)
    style.max_height = 0;

  int scale = style.margin_x < 0 ? -1 : 1;
  style.margin_x = scale * std::max(style.hilite_padding_x, Abs(style.margin_x));
  scale = style.margin_y < 0 ? -1 : 1;
  style.margin_y = scale * std::max(style.hilite_padding_y, Abs(style.margin_y));
  style.enhanced_position = spec.Bool("style/enhanced_position", false);

  const std::string prefix = "preset_color_schemes/__bamboo_preview__";
  ColorFormat format = COLOR_ABGR;
  const std::string fmt = spec.Get(prefix + "/color_format", "abgr");
  if (fmt == "argb")
    format = COLOR_ARGB;
  else if (fmt == "rgba")
    format = COLOR_RGBA;
  LoadColor(spec, prefix, "back_color", style.back_color, format, 0xffffffff);
  LoadColor(spec, prefix, "shadow_color", style.shadow_color, format, 0);
  LoadColor(spec, prefix, "prevpage_color", style.prevpage_color, format, 0);
  LoadColor(spec, prefix, "nextpage_color", style.nextpage_color, format, 0);
  LoadColor(spec, prefix, "text_color", style.text_color, format, 0xff000000);
  LoadColor(spec, prefix, "candidate_text_color", style.candidate_text_color,
            format, static_cast<unsigned int>(style.text_color));
  LoadColor(spec, prefix, "candidate_back_color", style.candidate_back_color,
            format, 0);
  LoadColor(spec, prefix, "border_color", style.border_color, format,
            static_cast<unsigned int>(style.text_color));
  LoadColor(spec, prefix, "hilited_text_color", style.hilited_text_color,
            format, static_cast<unsigned int>(style.text_color));
  LoadColor(spec, prefix, "hilited_back_color", style.hilited_back_color,
            format, static_cast<unsigned int>(style.back_color));
  LoadColor(spec, prefix, "hilited_candidate_text_color",
            style.hilited_candidate_text_color, format,
            static_cast<unsigned int>(style.hilited_text_color));
  LoadColor(spec, prefix, "hilited_candidate_back_color",
            style.hilited_candidate_back_color, format,
            static_cast<unsigned int>(style.hilited_back_color));
  LoadColor(spec, prefix, "hilited_candidate_shadow_color",
            style.hilited_candidate_shadow_color, format, 0);
  LoadColor(spec, prefix, "hilited_shadow_color", style.hilited_shadow_color,
            format, 0);
  LoadColor(spec, prefix, "candidate_shadow_color",
            style.candidate_shadow_color, format, 0);
  LoadColor(spec, prefix, "candidate_border_color",
            style.candidate_border_color, format, 0);
  LoadColor(spec, prefix, "hilited_candidate_border_color",
            style.hilited_candidate_border_color, format, 0);
  LoadColor(spec, prefix, "label_color", style.label_text_color, format,
            static_cast<unsigned int>(BlendColors(
                static_cast<COLORREF>(style.candidate_text_color),
                static_cast<COLORREF>(style.candidate_back_color))));
  LoadColor(spec, prefix, "hilited_label_color",
            style.hilited_label_text_color, format,
            static_cast<unsigned int>(BlendColors(
                static_cast<COLORREF>(style.hilited_candidate_text_color),
                static_cast<COLORREF>(style.hilited_candidate_back_color))));
  LoadColor(spec, prefix, "comment_text_color", style.comment_text_color,
            format, static_cast<unsigned int>(style.label_text_color));
  LoadColor(spec, prefix, "hilited_comment_text_color",
            style.hilited_comment_text_color, format,
            static_cast<unsigned int>(style.hilited_label_text_color));
  LoadColor(spec, prefix, "hilited_mark_color", style.hilited_mark_color,
            format, 0);
  return style;
}

Context BuildContext(int candidateCount) {
  Context ctx;
  ctx.preedit.str = L"bamboo'cang'zhu";
  ctx.preedit.attributes.push_back(TextAttribute(12, 15, HIGHLIGHTED));
  static const wchar_t* kCandies[] = {L"苍竹", L"仓竹", L"沧竹",
                                      L"藏竹", L"bamboo", L"bamboo shoot"};
  static const wchar_t* kComments[] = {L"cāng zhú", L"cāng zhú", L"cāng zhú",
                                       L"cáng zhú", L"n. 竹；竹竿",
                                       L"n. 竹笋"};
  static const wchar_t* kLabels[] = {L"1", L"2", L"3", L"4", L"5", L"6"};
  const int count = std::max(1, std::min(6, candidateCount));
  for (int i = 0; i < count; ++i) {
    ctx.cinfo.candies.push_back(Text(kCandies[i]));
    ctx.cinfo.comments.push_back(Text(kComments[i]));
    ctx.cinfo.labels.push_back(Text(kLabels[i]));
  }
  ctx.cinfo.highlighted = 0;
  ctx.cinfo.currentPage = 0;
  ctx.cinfo.totalPages = 4;
  ctx.cinfo.is_last_page = false;
  return ctx;
}

struct Session {
  UI ui;
  bool created = false;
};

std::unique_ptr<Session>& GetSession() {
  static std::unique_ptr<Session> session;
  if (!session)
    session.reset(new Session());
  return session;
}

}  // namespace

extern "C" __declspec(dllexport) int __cdecl
BambooPreviewRender(const char* specUtf8,
                    int candidateCount,
                    void** output,
                    int* width,
                    int* height) {
  if (!specUtf8 || !output || !width || !height)
    return 1;
  *output = nullptr;
  *width = 0;
  *height = 0;
  HRESULT com = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
  const bool uninitialize = SUCCEEDED(com);

  std::unique_ptr<Session>& holder = GetSession();
  Session* session = holder.get();
  Context ctx = BuildContext(candidateCount);
  Status status;
  status.schema_name = L"万象拼音";
  status.schema_id = L"wanxiang";
  status.composing = true;
  status.type = SCHEMA;

  UIStyle style;
  try {
    SpecMap spec = ParseSpec(specUtf8);
    style = BuildStyle(spec);
  } catch (...) {
    if (uninitialize)
      CoUninitialize();
    return 2;
  }

  session->ui.style() = style;
  session->ui.ctx() = ctx;
  session->ui.status() = status;
  if (!session->created) {
    session->ui.InServer() = false;
    // The message-only owner keeps the native window alive without showing it.
    session->created = session->ui.Create(nullptr, true);
  }
  if (!session->created) {
    if (uninitialize)
      CoUninitialize();
    return 3;
  }
  session->ui.Refresh();
  std::vector<uint8_t> pixels;
  int w = 0, h = 0;
  if (!session->ui.RenderPreviewToPixels(pixels, w, h) || pixels.empty()) {
    if (uninitialize)
      CoUninitialize();
    return 4;
  }
  void* out = std::malloc(pixels.size());
  if (!out) {
    if (uninitialize)
      CoUninitialize();
    return 5;
  }
  std::memcpy(out, pixels.data(), pixels.size());
  *output = out;
  *width = w;
  *height = h;
  if (uninitialize)
    CoUninitialize();
  return 0;
}

extern "C" __declspec(dllexport) void __cdecl BambooPreviewFree(void* p) {
  std::free(p);
}

extern "C" __declspec(dllexport) void __cdecl BambooPreviewShutdown() {
  std::unique_ptr<Session>& holder = GetSession();
  if (holder && holder->created)
    holder->ui.Destroy(true);
  holder.reset();
}
