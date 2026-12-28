#pragma once

// BambooIME 扩展功能（n16b AI 助手）——纯逻辑，不依赖 Rime / WinHTTP / Win32。
// 语义对照安卓版 BambooActions.kt 的 AI 分支与 AiPrompts.kt：
//   * 模式触发码（如 ai;）在拼写过程中命中 → 进入 / 退出 AI 模式；
//   * 组合键（默认 Ctrl+;）或剪贴板组合键（Ctrl+Alt+;）发送；
//   * 发送内容来源 auto / composition / committed，非拼写状态取「光标前最后一句」或最近一笔上屏；
//   * 提示词是 9 套内置模式，可改可增删。

#include <algorithm>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include "BambooTriggerText.h"

namespace weasel {
namespace bamboo {

inline const wchar_t* const kAiDefaultBaseUrl =
    L"https://api.deepseek.com/v1/chat/completions";
inline const wchar_t* const kAiDefaultModel = L"deepseek-flash";
inline const wchar_t* const kAiDefaultCombo = L"ctrl+;";
inline const wchar_t* const kAiDefaultClipCombo = L"ctrl+alt+;";
inline const wchar_t* const kAiDefaultClipCode = L"jt;";
inline const wchar_t* const kAiDefaultExitCode = L"tc;";
inline const wchar_t* const kAiDefaultSendKey = L"/";
inline const wchar_t* const kAiDefaultSentenceMarks = L"。？！!?";

// ibus 修饰位（与 src/weasel/include/KeyEvent.h 的 ibus::Modifier 一致）。
inline const unsigned kAiMaskShift = 1u << 0;
inline const unsigned kAiMaskControl = 1u << 2;
inline const unsigned kAiMaskAlt = 1u << 3;
inline const unsigned kAiMaskSuper = 1u << 10;
inline const unsigned kAiMaskMeta = 1u << 12;
inline const unsigned kAiMaskRelease = 1u << 14;
inline const unsigned kAiMaskLock = 1u << 1;

inline bool AiIsSpace(wchar_t c) {
  return c == L' ' || c == L'\t' || c == L'\n' || c == L'\r' || c == L'\f' ||
         c == L'\v';
}

inline std::wstring AiTrim(const std::wstring& s) {
  size_t a = 0, b = s.size();
  while (a < b && AiIsSpace(s[a])) ++a;
  while (b > a && AiIsSpace(s[b - 1])) --b;
  return s.substr(a, b - a);
}

inline std::wstring AiLower(std::wstring s) {
  for (size_t i = 0; i < s.size(); ++i)
    if (s[i] >= L'A' && s[i] <= L'Z') s[i] = static_cast<wchar_t>(s[i] - L'A' + L'a');
  return s;
}

inline std::wstring AiLowerAscii(const std::wstring& s) { return AiLower(s); }

inline bool AiIsPrintableAscii(wchar_t c) { return c >= 0x21 && c <= 0x7e; }

inline bool AiIsAsciiText(const std::wstring& s) {
  for (size_t i = 0; i < s.size(); ++i)
    if (!AiIsPrintableAscii(s[i])) return false;
  return true;
}

struct AiMode {
  std::wstring id;      // 稳定标识，小写 ascii，如 "default"
  std::wstring name;    // 显示名，如 "默认"
  std::wstring code;    // 触发码，如 "ai;"
  std::wstring prompt;  // 提示词（原样，可空 → 用内置）
};

inline std::vector<AiMode> DefaultAiModes() {
  std::vector<AiMode> m;
  m.push_back({L"default", L"默认", L"ai;",
               L"你是中文输入助手。如果是问题就进行精准简短的回复，如果是诗词或名句就回复原文和作者等。"
               L"只输出结果正文，不要解释、不要提问、不加引号。每一次接收到的内容，单独回复不要理会之前提交的内容。"});
  m.push_back({L"eng", L"英文翻译", L"eg;",
               L"Translate the user's Chinese text into natural, idiomatic English. "
               L"Output only the translation, no explanations, no quotes."});
  m.push_back({L"jp", L"日文翻译", L"jp;",
               L"把用户的中文翻译成自然、地道的日语。只输出译文，不要解释，不要加引号。"});
  m.push_back({L"polish", L"润色", L"rs;",
               L"你是中文润色助手。把用户给你的文字改得更通顺自然，保留原意和语气，不增删信息。"
               L"只输出改写后的正文，不要解释、不要加引号。"});
  m.push_back({L"zh", L"中文翻译", L"fy;",
               L"把用户给你的外文翻译成自然、通顺的简体中文。只输出译文，不要解释，不要加引号。"});
  m.push_back({L"proofread", L"校对", L"jd;",
               L"你是中文校对。只改错别字、标点和语病，尽量保留原句，不要改写风格。原文没有问题时原样输出。"
               L"只输出校正后的正文，不要解释、不要列出改动。"});
  m.push_back({L"expand", L"扩写", L"kx;",
               L"把用户给你的文字扩写到原来的两倍左右，可以补充合理的细节和过渡，但不要编造事实、不要改变原意。"
               L"只输出扩写后的正文，不要解释、不要加引号。"});
  m.push_back({L"reply", L"回复", L"hf;",
               L"用户会给你别人说过的一段话。结合上文写一条得体的回复，语气按原话的场合来定，简短直接，不要客套堆砌。"
               L"只输出回复正文，不要解释、不要加引号。"});
  m.push_back({L"chat", L"聊天", L"lt;",
               L"你是一个专业贴心的聊天机器人，根据用户给你发的内容进行彼此对聊。不管用户给你发什么都要进行回复，"
               L"哪怕是你无法理解的或者太发散的和上文无关的，你都要能延伸话题。将对话愉快的延续下去。"
               L"本模式下尽量读取上文，结合上文综合思考后回复。"});
  return m;
}

inline bool AiIsValidModeId(const std::wstring& id) {
  if (id.empty() || id.size() > 24) return false;
  for (size_t i = 0; i < id.size(); ++i) {
    const wchar_t c = id[i];
    if (!((c >= L'a' && c <= L'z') || (c >= L'0' && c <= L'9') || c == L'_' ||
          c == L'-'))
      return false;
  }
  return true;
}

inline bool AiIsValidTriggerCode(const std::wstring& code) {
  if (code.size() < 2 || code.size() > 24) return false;
    if (IsReservedToggleTrigger(code)) return false;
  return AiIsAsciiText(code);
}

inline std::vector<AiMode> NormalizeAiModes(const std::vector<AiMode>& modes) {
  const std::vector<AiMode> defs = DefaultAiModes();
  std::vector<AiMode> out;
  for (size_t i = 0; i < modes.size(); ++i) {
    AiMode n;
    n.id = AiLower(AiTrim(modes[i].id));
    n.name = AiTrim(modes[i].name);
    n.code = AiTrim(modes[i].code);
    n.prompt = AiTrim(modes[i].prompt);
    if (!AiIsValidModeId(n.id)) continue;
    bool dup = false;
    for (size_t j = 0; j < out.size(); ++j)
      if (out[j].id == n.id) dup = true;
    if (dup) continue;
    if (n.name.empty()) n.name = n.id;
    if (!AiIsValidTriggerCode(n.code)) {
      n.code.clear();
      for (size_t j = 0; j < defs.size(); ++j)
        if (defs[j].id == n.id) n.code = defs[j].code;
      if (!AiIsValidTriggerCode(n.code))
        n.code = n.id.substr(0, 2) + L";";
      if (!AiIsValidTriggerCode(n.code)) continue;
    }
    if (n.prompt.empty()) {
      for (size_t j = 0; j < defs.size(); ++j)
        if (defs[j].id == n.id) n.prompt = defs[j].prompt;
      if (n.prompt.empty()) n.prompt = defs[0].prompt;
    }
    out.push_back(n);
  }
  if (out.empty()) return defs;
  return out;
}

struct KeyCombo {
  bool ctrl = false;
  bool alt = false;
  bool shift = false;
  bool super = false;
  wchar_t key = 0;
  bool valid = false;
};

// 形如 "ctrl+;"、"ctrl+alt+;"、"ctrl+shift+z"。修饰键至少一个，主键是单个可打印 ASCII 字符。
inline KeyCombo ParseKeyCombo(const std::wstring& text) {
  KeyCombo c;
  const std::wstring s = AiTrim(text);
  if (s.empty()) return c;
  std::vector<std::wstring> parts;
  size_t start = 0;
  for (;;) {
    size_t p = s.find(L'+', start);
    if (p == std::wstring::npos) {
      parts.push_back(AiTrim(s.substr(start)));
      break;
    }
    parts.push_back(AiTrim(s.substr(start, p - start)));
    start = p + 1;
  }
  if (parts.size() < 2) return c;
  const std::wstring key = parts.back();
  if (key.size() != 1 || !AiIsPrintableAscii(key[0])) return c;
  c.key = key[0];
  if (c.key >= L'A' && c.key <= L'Z') c.key = static_cast<wchar_t>(c.key - L'A' + L'a');
  for (size_t i = 0; i + 1 < parts.size(); ++i) {
    const std::wstring m = AiLower(AiTrim(parts[i]));
    if (m == L"ctrl" || m == L"control") c.ctrl = true;
    else if (m == L"alt") c.alt = true;
    else if (m == L"shift") c.shift = true;
    else if (m == L"win" || m == L"super" || m == L"meta") c.super = true;
    else return c;  // 未知修饰键
  }
  c.valid = c.ctrl || c.alt || c.shift || c.super;
  return c;
}

inline bool ComboMatches(const KeyCombo& combo, unsigned keycode, unsigned mask) {
  if (!combo.valid) return false;
  if (mask & (kAiMaskRelease | kAiMaskMeta | kAiMaskLock)) return false;
  if (keycode > 0xFFFF) return false;
  wchar_t k = static_cast<wchar_t>(keycode);
  if (k >= L'A' && k <= L'Z') k = static_cast<wchar_t>(k - L'A' + L'a');
  if (k != combo.key) return false;
  if (combo.ctrl != ((mask & kAiMaskControl) != 0)) return false;
  if (combo.alt != ((mask & kAiMaskAlt) != 0)) return false;
  if (combo.shift != ((mask & kAiMaskShift) != 0)) return false;
  if (combo.super != ((mask & kAiMaskSuper) != 0)) return false;
  return true;
}

// 触发码匹配：typed 是本次键入的字符，raw 是 Rime 当前拼写（不含这一下的字符）。
inline bool MatchesAiCode(const std::wstring& code, const std::wstring& raw,
                          wchar_t typed) {
  if (code.size() < 2) return false;
  const std::wstring lower_code = AiLower(code);
  std::wstring t(1, typed);
  t = AiLower(t);
  if (t.empty() || lower_code[lower_code.size() - 1] != t[0]) return false;
  return AiLower(raw) == lower_code.substr(0, lower_code.size() - 1);
}

struct AiConfig {
  bool enabled = true;
  std::wstring base_url;  // 空 = 用默认（归一化后）
  std::wstring model;     // 空 = 默认
  std::wstring api_key;   // 文件里读到的原值（dpapi:… 或空）
  double temperature = 0.7;
  int max_tokens = 1024;
  int timeout_ms = 10000;

  std::wstring send_key = kAiDefaultSendKey;
  bool double_tap_enabled = false;
  int double_tap_ms = 1000;

  bool combo_enabled = true;
  std::wstring combo = kAiDefaultCombo;
  bool clip_enabled = true;
  std::wstring clip_code = kAiDefaultClipCode;
  bool clip_combo_enabled = true;
  std::wstring clip_combo = kAiDefaultClipCombo;
  bool fallback_default = true;
  std::wstring exit_code = kAiDefaultExitCode;

  bool discard_composition = true;
  bool sentence_only = true;
  bool send_after = false;
  std::wstring source = L"auto";
  std::wstring sentence_marks = kAiDefaultSentenceMarks;

  std::vector<AiMode> modes = DefaultAiModes();

  void Sanitize() {
    base_url = AiTrim(base_url);
    model = AiTrim(model);
    if (model.empty()) model = kAiDefaultModel;
    if (!(temperature >= 0.0 && temperature <= 2.0)) {
      if (temperature < 0.0) temperature = 0.0;
      else if (temperature > 2.0) temperature = 2.0;
      else temperature = 0.7;  // NaN / 非数字
    }
    if (max_tokens < 1) max_tokens = 1;
    if (max_tokens > 32768) max_tokens = 32768;
    if (timeout_ms < 5000) timeout_ms = 5000;
    if (timeout_ms > 300000) timeout_ms = 300000;

    send_key = AiTrim(send_key);
    if (send_key.size() != 1 || !AiIsPrintableAscii(send_key[0])) send_key = kAiDefaultSendKey;
    if (double_tap_ms < 200) double_tap_ms = 200;
    if (double_tap_ms > 3000) double_tap_ms = 3000;

    exit_code = AiTrim(exit_code);
    if (!AiIsValidTriggerCode(exit_code)) exit_code = kAiDefaultExitCode;
    clip_code = AiTrim(clip_code);
    if (!AiIsValidTriggerCode(clip_code)) clip_code = kAiDefaultClipCode;

    combo = AiTrim(combo);
    if (!ParseKeyCombo(combo).valid) combo = kAiDefaultCombo;
    clip_combo = AiTrim(clip_combo);
    if (!ParseKeyCombo(clip_combo).valid) clip_combo = kAiDefaultClipCombo;

    source = AiLower(AiTrim(source));
    if (source != L"auto" && source != L"composition" && source != L"committed")
      source = L"auto";

    if (sentence_marks.empty()) sentence_marks = kAiDefaultSentenceMarks;
    modes = NormalizeAiModes(modes);
  }

  const AiMode* FindMode(const std::wstring& id) const {
    for (size_t i = 0; i < modes.size(); ++i)
      if (modes[i].id == id) return &modes[i];
    return nullptr;
  }
  const AiMode* DefaultMode() const {
    const AiMode* m = FindMode(L"default");
    if (m) return m;
    return modes.empty() ? nullptr : &modes[0];
  }
  const AiMode* ResolveMode(const std::wstring& armed) const {
    if (!armed.empty()) {
      const AiMode* m = FindMode(armed);
      if (m) return m;
    }
    if (fallback_default) return DefaultMode();
    return nullptr;
  }
};

// 取「最后一句」：先去掉结尾空白（保留标点）；跳过结尾连续的结束符号找到最后一个文字字符；
// 从该字符往前找最近的结束符号，其后（含结尾标点）即这一段。全无文字则返回空串。
inline std::wstring LastSentenceSegment(const std::wstring& text,
                                        const std::wstring& marks) {
  size_t end = text.size();
  while (end > 0 && AiIsSpace(text[end - 1])) --end;
  if (end == 0) return std::wstring();
  const std::wstring trimmed = text.substr(0, end);
  long long last_text = static_cast<long long>(trimmed.size()) - 1;
  while (last_text >= 0 &&
         marks.find(trimmed[static_cast<size_t>(last_text)]) != std::wstring::npos)
    --last_text;
  if (last_text < 0) return std::wstring();
  long long cut = -1;
  for (long long i = 0; i <= last_text; ++i)
    if (marks.find(trimmed[static_cast<size_t>(i)]) != std::wstring::npos) cut = i;
  std::wstring segment =
      cut >= 0 ? trimmed.substr(static_cast<size_t>(cut + 1)) : trimmed;
  size_t s = 0;
  while (s < segment.size() && AiIsSpace(segment[s])) ++s;
  return segment.substr(s);
}

// 归一化接口地址：留空用默认；去掉尾部 '/'；
// 没写 /chat/completions 时按常见习惯补上（以 /v1 结尾只补 ,chat/completions"）。
inline std::wstring NormalizeAiUrl(const std::wstring& raw) {
  std::wstring url = AiTrim(raw);
  if (url.empty()) url = kAiDefaultBaseUrl;
  while (!url.empty() && url[url.size() - 1] == L'/') url.erase(url.size() - 1);
  const std::wstring suffix = L"/chat/completions";
  if (url.size() < suffix.size() ||
      AiLower(url.substr(url.size() - suffix.size())) != suffix) {
    if (url.size() >= 3 && AiLower(url.substr(url.size() - 3)) == L"/v1")
      url += suffix;
    else
      url += L"/v1" + suffix;
  }
  return url;
}

inline char AiHexDigit(unsigned v) {
  return static_cast<char>(v < 10 ? '0' + v : 'a' + (v - 10));
}

// 把一个 UTF-16 字符串转成 JSON 字符串字面量内容（不含两侧引号），非 ASCII 输出 UTF-8。
inline std::string JsonEscapeUtf8(const std::wstring& w) {
  std::string out;
  out.reserve(w.size() + 16);
  for (size_t i = 0; i < w.size();) {
    unsigned cp = 0;
    const wchar_t c = w[i];
    if (c >= 0xD800 && c <= 0xDBFF && i + 1 < w.size() && w[i + 1] >= 0xDC00 &&
        w[i + 1] <= 0xDFFF) {
      cp = 0x10000u + ((static_cast<unsigned>(c) - 0xD800u) << 10) +
           (static_cast<unsigned>(w[i + 1]) - 0xDC00u);
      i += 2;
    } else {
      cp = static_cast<unsigned>(c) & 0xFFFFu;
      i += 1;
      if (cp >= 0xD800 && cp <= 0xDFFF) cp = 0xFFFD;  // 孤立代理项
    }
    if (cp == '"') {
      out += "\\\"";
    } else if (cp == '\\') {
      out += "\\\\";
    } else if (cp == '\n') {
      out += "\\n";
    } else if (cp == '\r') {
      out += "\\r";
    } else if (cp == '\t') {
      out += "\\t";
    } else if (cp == '\b') {
      out += "\\b";
    } else if (cp == '\f') {
      out += "\\f";
    } else if (cp < 0x20) {
      out += "\\u";
      out += AiHexDigit((cp >> 12) & 0xF);
      out += AiHexDigit((cp >> 8) & 0xF);
      out += AiHexDigit((cp >> 4) & 0xF);
      out += AiHexDigit(cp & 0xF);
    } else if (cp < 0x80) {
      out += static_cast<char>(cp);
    } else if (cp < 0x800) {
      out += static_cast<char>(0xC0 | (cp >> 6));
      out += static_cast<char>(0x80 | (cp & 0x3F));
    } else if (cp < 0x10000) {
      out += static_cast<char>(0xE0 | (cp >> 12));
      out += static_cast<char>(0x80 | ((cp >> 6) & 0x3F));
      out += static_cast<char>(0x80 | (cp & 0x3F));
    } else {
      out += static_cast<char>(0xF0 | (cp >> 18));
      out += static_cast<char>(0x80 | ((cp >> 12) & 0x3F));
      out += static_cast<char>(0x80 | ((cp >> 6) & 0x3F));
      out += static_cast<char>(0x80 | (cp & 0x3F));
    }
  }
  return out;
}

inline std::string BuildChatRequestJson(const std::wstring& model,
                                        const std::wstring& system_prompt,
                                        const std::wstring& user_text,
                                        double temperature, int max_tokens) {
  char num[64];
  std::string body = "{\"model\":\"";
  body += JsonEscapeUtf8(model);
  body += "\",\"stream\":false,\"temperature\":";
  _snprintf_s(num, sizeof(num), _TRUNCATE, "%.2f", temperature);
  body += num;
  body += ",\"max_tokens\":";
  _snprintf_s(num, sizeof(num), _TRUNCATE, "%d", max_tokens);
  body += num;
  body += ",\"messages\":[{\"role\":\"system\",\"content\":\"";
  body += JsonEscapeUtf8(system_prompt);
  body += "\"},{\"role\":\"user\",\"content\":\"";
  body += JsonEscapeUtf8(user_text);
  body += "\"}]}";
  return body;
}

inline std::wstring Utf8ToWide(const std::string& s) {
  std::wstring out;
  out.reserve(s.size());
  for (size_t i = 0; i < s.size();) {
    const unsigned char c = static_cast<unsigned char>(s[i]);
    unsigned cp = 0;
    size_t n = 0;
    if (c < 0x80) {
      cp = c;
      n = 1;
    } else if ((c & 0xE0) == 0xC0) {
      cp = c & 0x1F;
      n = 2;
    } else if ((c & 0xF0) == 0xE0) {
      cp = c & 0x0F;
      n = 3;
    } else if ((c & 0xF8) == 0xF0) {
      cp = c & 0x07;
      n = 4;
    } else {
      out += 0xFFFD;
      ++i;
      continue;
    }
    if (i + n > s.size()) {
      out += 0xFFFD;
      break;
    }
    bool ok = true;
    for (size_t k = 1; k < n; ++k) {
      const unsigned char cc = static_cast<unsigned char>(s[i + k]);
      if ((cc & 0xC0) != 0x80) {
        ok = false;
        break;
      }
      cp = (cp << 6) | (cc & 0x3F);
    }
    if (!ok) {
      out += 0xFFFD;
      ++i;
      continue;
    }
    i += n;
    if (cp <= 0xFFFF) {
      if (cp >= 0xD800 && cp <= 0xDFFF) cp = 0xFFFD;
      out += static_cast<wchar_t>(cp);
    } else if (cp <= 0x10FFFF) {
      cp -= 0x10000;
      out += static_cast<wchar_t>(0xD800 + (cp >> 10));
      out += static_cast<wchar_t>(0xDC00 + (cp & 0x3FF));
    } else {
      out += 0xFFFD;
    }
  }
  return out;
}

namespace ai_detail {

inline void SkipWs(const std::string& s, size_t& i) {
  while (i < s.size() && (s[i] == ' ' || s[i] == '\n' || s[i] == '\r' || s[i] == '\t'))
    ++i;
}

inline unsigned HexVal(char c) {
  if (c >= '0' && c <= '9') return static_cast<unsigned>(c - '0');
  if (c >= 'a' && c <= 'f') return static_cast<unsigned>(c - 'a' + 10);
  if (c >= 'A' && c <= 'F') return static_cast<unsigned>(c - 'A' + 10);
  return 0xFFFFFFFFu;
}

// 在 i 处解析一个 JSON 字符串（i 必须指向 '"'）；成功后 i 指向结束引号之后。
inline bool ParseJsonString(const std::string& s, size_t& i, std::wstring* out) {
  if (i >= s.size() || s[i] != '"') return false;
  ++i;
  std::wstring w;
  while (i < s.size()) {
    const unsigned char c = static_cast<unsigned char>(s[i]);
    if (c == '"') {
      ++i;
      if (out) *out = w;
      return true;
    }
    if (c == '\\') {
      if (i + 1 >= s.size()) return false;
      const char e = s[i + 1];
      i += 2;
      switch (e) {
        case '"': w += L'"'; break;
        case '\\': w += L'\\'; break;
        case '/': w += L'/'; break;
        case 'b': w += L'\b'; break;
        case 'f': w += L'\f'; break;
        case 'n': w += L'\n'; break;
        case 'r': w += L'\r'; break;
        case 't': w += L'\t'; break;
        case 'u': {
          if (i + 4 > s.size()) return false;
          unsigned cp = 0;
          for (int k = 0; k < 4; ++k) {
            const unsigned v = HexVal(s[i + k]);
            if (v == 0xFFFFFFFFu) return false;
            cp = (cp << 4) | v;
          }
          i += 4;
          if (cp >= 0xD800 && cp <= 0xDBFF && i + 6 <= s.size() && s[i] == '\\' &&
              s[i + 1] == 'u') {
            unsigned lo = 0;
            bool ok = true;
            for (int k = 0; k < 4; ++k) {
              const unsigned v = HexVal(s[i + 2 + k]);
              if (v == 0xFFFFFFFFu) {
                ok = false;
                break;
              }
              lo = (lo << 4) | v;
            }
            if (ok && lo >= 0xDC00 && lo <= 0xDFFF) {
              cp = 0x10000u + ((cp - 0xD800u) << 10) + (lo - 0xDC00u);
              i += 6;
            }
          }
          if (cp >= 0x10000) {
            cp -= 0x10000;
            w += static_cast<wchar_t>(0xD800 + (cp >> 10));
            w += static_cast<wchar_t>(0xDC00 + (cp & 0x3FF));
          } else {
            w += static_cast<wchar_t>(cp);
          }
          break;
        }
        default: return false;
      }
      continue;
    }
    if (c < 0x80) {
      w += static_cast<wchar_t>(c);
      ++i;
      continue;
    }
    // 非 ASCII：交给 Utf8ToWide 的逐字节处理会让中文被拆开，这里按 UTF-8 整段解码。
    size_t n = (c & 0xE0) == 0xC0 ? 2 : ((c & 0xF0) == 0xE0 ? 3 : 4);
    if (i + n > s.size()) return false;
    w += Utf8ToWide(s.substr(i, n));
    i += n;
  }
  return false;
}

// 从 from 开始找首个名为 key 的 JSON 字符串字段；命中返回 true，i 指向值起始。
inline bool FindStringField(const std::string& s, size_t from, const std::string& key,
                            size_t* value_pos) {
  const std::string needle = "\"" + key + "\"";
  size_t pos = from;
  while (pos < s.size()) {
    pos = s.find(needle, pos);
    if (pos == std::string::npos) return false;
    size_t i = pos + needle.size();
    SkipWs(s, i);
    if (i >= s.size() || s[i] != ':') {
      pos += needle.size();
      continue;
    }
    ++i;
    SkipWs(s, i);
    if (value_pos) *value_pos = i;
    return true;
  }
  return false;
}

}  // namespace ai_detail

// 解析 OpenAI 风格响应：取 choices[0].message.content（或 choices[0].text）。
// 错误时 out_error 为可展示文案（取 error.message 或通用描述）。
inline bool ExtractAiContent(const std::string& json, std::wstring* out,
                             std::wstring* out_error) {
  if (out) out->clear();
  if (out_error) out_error->clear();
  const size_t msg_pos = json.find("\"message\"");
  size_t after_msg = msg_pos == std::string::npos ? 0 : msg_pos;
  size_t value = 0;
  if (ai_detail::FindStringField(json, after_msg, "content", &value)) {
    std::wstring content;
    size_t i = value;
    if (i < json.size() && json[i] == '"' && ai_detail::ParseJsonString(json, i, &content)) {
      content = AiTrim(content);
      if (!content.empty()) {
        if (out) *out = content;
        return true;
      }
    }
  }
  size_t text_pos = 0;
  if (json.find("\"text\"") != std::string::npos &&
      ai_detail::FindStringField(json, 0, "text", &text_pos)) {
    std::wstring text;
    size_t i = text_pos;
    if (i < json.size() && json[i] == '"' && ai_detail::ParseJsonString(json, i, &text)) {
      text = AiTrim(text);
      if (!text.empty()) {
        if (out) *out = text;
        return true;
      }
    }
  }
  // 没有可用的正文 → 看看是不是错误响应。
  if (json.find("\"error\"") != std::string::npos) {
    if (ai_detail::FindStringField(json, 0, "message", &value)) {
      std::wstring message;
      size_t i = value;
      if (i < json.size() && json[i] == '"' &&
          ai_detail::ParseJsonString(json, i, &message) && !message.empty()) {
        if (out_error) *out_error = AiTrim(message);
        return false;
      }
    }
    if (out_error) *out_error = L"接口返回了错误";
    return false;
  }
  if (out_error) *out_error = L"接口没有返回可用内容";
  return false;
}

}  // namespace bamboo
}  // namespace weasel
