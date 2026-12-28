#pragma once

// BambooIME 扩展功能（n16c 快捷动作）——纯逻辑，不依赖 Windows / Rime 运行时。
// 语义对照 rime-actions（actions.lua + actions.c），适配 Windows / 本实现：
//   * 26 项预置动作表（默认不启用；设置中心勾选"启用快捷动作"并保存后生效）
//   * 触发码：process_key 之前 raw 以触发码前缀结尾 且 本次键入 == 触发码末字符
//     （大小写不敏感，触发码至少 2 个可打印 ASCII 字符；n16e 起按后缀匹配，
//     这样"正常打字/拼写中直接接着键入触发码"才和设置页说明一致；
//     全角/中文标点先归一化为英文按键字符）
//   * 动作：按键序列、@to-symbol、@to-symbol-include、@delete、@search、
//     @ai、@ai:<名字>
//   * n16f 起语义对齐 rime-actions：按键序列与删除都由 WeaselServer 的后台
//     注入线程 SendInput 到前台窗口（按键序列按 key_gap_ms 间隔；删除按
//     kInjectBackspaceBatch 一批批发 VK_BACK）。n16a~n16e 曾把
//     bamboo.revert=<base64>.<codePoints> / bamboo.keys=... 交给 TSF 的
//     文本编辑会话/定时器，真机上 TSF 侧这些回调没有触发（无日志），所以
//     改成服务端注入；注入计划（分批/修饰键顺序）在 BambooInject.h 里。

#include <string>
#include <vector>
#include <algorithm>

#include "BambooRevert.h"
#include "BambooTriggerText.h"

namespace weasel {
namespace bamboo {

inline const wchar_t* const kActionsDefaultSearchUrl =
    L"https://www.baidu.com/s?wd=%s";

// rime-actions actions.lua DEFAULTS.symbols 的运行时内容（Lua 反转义后）。
// 这里用 \uXXXX 转义书写，避免源文件编码歧义。
inline const wchar_t* const kActionsDefaultSymbols =
    L"\uff0c\u3002\uff01\uff1f\uff1b\uff1a\u3001,.!?;:\u005c\u005c\u0022"
    L"\u201c\u201d\u2018\u2019\u2026\u2014\uff5e\u300c\u300d\u300e\u300f"
    L"\u3010\u3011\u300a\u300b\u3008\u3009\uff08\uff09()\uff3b\uff3d[]"
    L"\uff5b\uff5d{}<>+*/\u005c|&^%$#@~`\u00b7\u00b0\u00b1\u00d7\u00f7";

inline const int kActionsDefaultKeyGapMs = 30;
inline const int kActionsMinKeyGapMs = 0;
inline const int kActionsMaxKeyGapMs = 500;
inline const int kActionsDefaultMaxCodePoints = 500;
inline const int kActionsMinMaxCodePoints = 1;
inline const int kActionsMaxMaxCodePoints = 2000;
inline const size_t kActionsMaxKeySteps = 12;

enum ActionKind {
  kActionKeys = 1,
  kActionSymbol = 2,
  kActionSymbolInclude = 3,
  kActionDelete = 4,
  kActionAi = 5,
  kActionSearch = 6,
};

struct ActionEntry {
  std::wstring trigger;    // 小写触发码，例如 "z;" / "ff;"
  int kind = 0;            // ActionKind
  std::wstring spec;       // kind==Keys：规范化后的按键序列 "ctrl+a,ctrl+c"
  std::wstring ai_target;  // kind==Ai："" = 用 AI 默认模式；否则 "@ai:" 后面的名字
};

// 26 项预置动作表。真正生效需要 actions.enabled=true（设置页"启用快捷动作"）。
inline std::vector<std::pair<std::wstring, std::wstring>>
DefaultShortcutTable() {
  return {
      {L"z;", L"ctrl+z"},      {L"y;", L"ctrl+y"},
      {L"a;", L"ctrl+a"},      {L"c;", L"ctrl+c"},
      {L"v;", L"ctrl+v"},      {L"xx;", L"ctrl+x"},
      {L"s;", L"up"},          {L"x;", L"down"},
      {L"g;", L"end"},         {L"t;", L"home"},
      {L"w;", L"ctrl+shift+left"}, {L"b;", L"ctrl+backspace"},
      {L"r;", L"ctrl+delete"}, {L"h;", L"ctrl+home"},
      {L"e;", L"ctrl+end"},    {L"d;", L"delete"},
      {L"kk;", L"ctrl+shift+k"}, {L"aa;", L"ctrl+a-ctrl+c"},
      {L"dd;", L"ctrl+shift+backspace"}, {L"ww;", L"ctrl+shift+left-ctrl+c"},
      {L"hh;", L"shift+home-ctrl+c"}, {L"tt;", L"ctrl+shift+home-ctrl+c"},
      {L"gg;", L"ctrl+shift+end-ctrl+c"}, {L"ss;", L"shift+home"},
      {L"ff;", L"@to-symbol"}, {L"f;", L"@search"},
  };
}

inline std::wstring ActionTrim(const std::wstring& s) {
  size_t a = 0, b = s.size();
  while (a < b && (s[a] == L' ' || s[a] == L'\t' || s[a] == L'\r' ||
                   s[a] == L'\n'))
    ++a;
  while (b > a && (s[b - 1] == L' ' || s[b - 1] == L'\t' ||
                   s[b - 1] == L'\r' || s[b - 1] == L'\n'))
    --b;
  return s.substr(a, b - a);
}

inline std::wstring ActionLower(std::wstring s) {
  for (size_t i = 0; i < s.size(); ++i)
    if (s[i] >= L'A' && s[i] <= L'Z')
      s[i] = static_cast<wchar_t>(s[i] - L'A' + L'a');
  return s;
}

// 合法触发码：2..24 个可打印 ASCII 字符（不能含 '='，否则没法写 trigger=action）。
// 全角/中文标点先归一化为对应的英文按键字符（如 "aa，" → "aa,"），再校验。
inline bool IsValidActionTrigger(const std::wstring& raw) {
    if (IsReservedToggleTrigger(raw)) return false;
  const std::wstring trigger = NormalizeTriggerText(raw);
  if (trigger.size() < 2 || trigger.size() > 24) return false;
  for (size_t i = 0; i < trigger.size(); ++i) {
    const wchar_t c = trigger[i];
    if (c < 0x21 || c > 0x7e || c == L'=') return false;
  }
  return true;
}

// 命名的非字符键（与 rime-actions actions.lua 的 KEYS_FOR_SPEC 对应）。
inline bool IsNamedActionKey(const std::wstring& key) {
  static const wchar_t* const kNames[] = {
      L"backspace", L"tab",     L"return", L"enter",    L"escape",
      L"esc",       L"space",   L"pageup", L"pagedown", L"end",
      L"home",      L"left",    L"up",     L"right",    L"down",
      L"insert",    L"delete",  L"del",    L"capslock", L"minus",
      L"equal",     L"comma",   L"period", L"slash",    L"semicolon",
      L"quote",     L"grave",   L"bracketleft", L"bracketright", L"backslash",
  };
  for (size_t i = 0; i < sizeof(kNames) / sizeof(kNames[0]); ++i)
    if (key == kNames[i]) return true;
  if (key.size() >= 2 && key[0] == L'f') {
    int n = 0;
    for (size_t i = 1; i < key.size(); ++i) {
      if (key[i] < L'0' || key[i] > L'9') return false;
      n = n * 10 + (key[i] - L'0');
    }
    return key.size() <= 3 && n >= 1 && n <= 12;
  }
  if (key.compare(0, 6, L"numpad") == 0 && key.size() == 7 &&
      key[6] >= L'0' && key[6] <= L'9')
    return true;
  return false;
}

// 一步按键：修饰键（小写规范名，'+' 连接，如 "ctrl+shift"）+ 一个键。
// 成功返回 true 并写入 spec / vk（vk 只在 Windows 侧有意义，见 BambooKeys.h）。
inline bool NormalizeActionKeyStep(const std::wstring& step,
                                   std::wstring* spec_out,
                                   unsigned* vk_out) {
  if (vk_out) *vk_out = 0;
  const std::wstring s = ActionLower(ActionTrim(step));
  if (s.empty()) return false;
  std::vector<std::wstring> parts;
  size_t start = 0;
  while (start <= s.size()) {
    size_t plus = s.find(L'+', start);
    if (plus == std::wstring::npos) plus = s.size();
    parts.push_back(s.substr(start, plus - start));
    start = plus + 1;
  }
  if (parts.size() < 1 || parts.size() > 5) return false;
  const std::wstring key = parts.back();
  if (key.empty()) return false;
  bool is_char = key.size() == 1 &&
                 ((key[0] >= L'a' && key[0] <= L'z') ||
                  (key[0] >= L'0' && key[0] <= L'9'));
  if (!is_char && !IsNamedActionKey(key)) return false;

  bool ctrl = false, shift = false, alt = false, win = false;
  for (size_t i = 0; i + 1 < parts.size(); ++i) {
    const std::wstring& m = parts[i];
    if (m == L"ctrl" || m == L"control")
      ctrl = true;
    else if (m == L"shift")
      shift = true;
    else if (m == L"alt")
      alt = true;
    else if (m == L"win" || m == L"super" || m == L"cmd" || m == L"meta")
      win = true;
    else
      return false;
  }

  std::wstring spec;
  if (ctrl) spec += L"ctrl+";
  if (shift) spec += L"shift+";
  if (alt) spec += L"alt+";
  if (win) spec += L"win+";
  spec += key;
  if (spec_out) *spec_out = spec;
  return true;
}

// 多步按键序列：步骤之间用 '-' 或 ',' 分隔（与 rime-actions 一致）。
// 合法返回规范化后的 "步1,步2,..."（小写），否则返回空串。
inline std::wstring NormalizeActionKeySpec(const std::wstring& raw) {
  std::wstring text = ActionTrim(raw);
  if (text.empty() || text.size() > 300) return std::wstring();
  for (size_t i = 0; i < text.size(); ++i)
    if (text[i] == L'-') text[i] = L',';
  std::wstring out;
  size_t start = 0;
  size_t steps = 0;
  while (start <= text.size()) {
    size_t comma = text.find(L',', start);
    if (comma == std::wstring::npos) comma = text.size();
    std::wstring step = ActionTrim(text.substr(start, comma - start));
    if (step.empty()) {
      // 允许前后空白，但出现空步（如 "ctrl+a,,ctrl+c"）视为写错。
      if (start == text.size() && out.empty()) return std::wstring();
      return std::wstring();
    }
    std::wstring spec;
    if (!NormalizeActionKeyStep(step, &spec, NULL)) return std::wstring();
    if (!out.empty()) out += L',';
    out += spec;
    if (++steps > kActionsMaxKeySteps) return std::wstring();
    start = comma + 1;
  }
  return out;
}

// 解析 "@..." 动作。
inline bool ParseSpecialAction(const std::wstring& action, ActionEntry* out) {
  if (action == L"@search") {
    out->kind = kActionSearch;
    return true;
  }
  if (action == L"@to-symbol") {
    out->kind = kActionSymbol;
    return true;
  }
  if (action == L"@to-symbol-include") {
    out->kind = kActionSymbolInclude;
    return true;
  }
  if (action == L"@delete") {
    out->kind = kActionDelete;
    return true;
  }
  if (action == L"@ai") {
    out->kind = kActionAi;
    out->ai_target.clear();
    return true;
  }
  if (action.compare(0, 4, L"@ai:") == 0) {
    std::wstring target = ActionTrim(action.substr(4));
    if (target.empty()) return false;
    out->kind = kActionAi;
    out->ai_target = target;
    return true;
  }
  return false;
}

// 解析快捷动作表：可选内置 26 项 + 自定义 spec（空白分隔的 "触发码=动作"，
// 也可在 spec 里写 "@defaults"）。
// n16g：自定义（显式）条目优先于内置条目。设置页「填入默认 26 项」会把内置表
// 原样填进自定义框；若「使用内置 26 项」还勾着，同一触发码就会同时出现在内置
// 与显式两份里。n16f 及之前「同一触发码出现两次就两份都丢」会让 26 项全部失效。
// 现在的规则：
//   - 显式条目与内置条目同触发码：内置那份被取代，只解析显式（显式无效则
//     该触发码没有动作）；
//   - 显式表内部重复（含无效项）仍两份都丢（保持 rime-actions 的行为）；
//   - 内置表重复（include_defaults 与 "@defaults" 同时给出）只算一份；
//   - 与回退触发码冲突的条目仍丢弃。
inline std::vector<ActionEntry> ParseActionShortcuts(
    const std::wstring& spec,
    bool include_defaults,
    const std::vector<std::wstring>& revert_triggers) {
  std::vector<std::wstring> builtin_tokens;
  std::vector<std::wstring> explicit_tokens;
  auto append_defaults = [&builtin_tokens]() {
    const auto defs = DefaultShortcutTable();
    for (size_t i = 0; i < defs.size(); ++i)
      builtin_tokens.push_back(defs[i].first + L"=" + defs[i].second);
  };
  if (include_defaults) append_defaults();
  // spec 按空白切分；"@defaults" 展开内置表（算内置，不算显式）。
  std::wstring cur;
  for (size_t i = 0; i <= spec.size(); ++i) {
    const wchar_t c = i < spec.size() ? spec[i] : L' ';
    if (c == L' ' || c == L'\t' || c == L'\r' || c == L'\n') {
      if (!cur.empty()) {
        if (cur == L"@defaults") {
          append_defaults();
        } else {
          explicit_tokens.push_back(cur);
        }
        cur.clear();
      }
    } else {
      cur.push_back(c);
    }
  }

  // 显式条目（含无效项）：统计触发码出现次数——显式内部重复的都丢弃。
  std::vector<std::wstring> explicit_triggers;
  std::vector<std::wstring> explicit_actions;
  for (size_t i = 0; i < explicit_tokens.size(); ++i) {
    const size_t eq = explicit_tokens[i].find(L'=');
    if (eq == std::wstring::npos || eq == 0 ||
        eq + 1 >= explicit_tokens[i].size())
      continue;
    explicit_triggers.push_back(
        ActionLower(NormalizeTriggerText(explicit_tokens[i].substr(0, eq))));
    explicit_actions.push_back(explicit_tokens[i].substr(eq + 1));
  }

  auto conflicts_revert = [&revert_triggers](const std::wstring& trigger) {
    for (size_t k = 0; k < revert_triggers.size(); ++k)
      if (ActionLower(NormalizeTriggerText(revert_triggers[k])) == trigger)
        return true;
    return false;
  };
  auto build_entry = [](const std::wstring& trigger, const std::wstring& action,
                        ActionEntry* entry) {
    entry->trigger = trigger;
    if (!action.empty() && action[0] == L'@')
      return ParseSpecialAction(action, entry);
    const std::wstring spec_norm = NormalizeActionKeySpec(action);
    if (spec_norm.empty()) return false;
    entry->kind = kActionKeys;
    entry->spec = spec_norm;
    return true;
  };

  std::vector<ActionEntry> out;
  // 内置表：被任何显式触发码占用的丢掉；内置内部同名只保留第一份。
  for (size_t i = 0; i < builtin_tokens.size(); ++i) {
    const size_t eq = builtin_tokens[i].find(L'=');
    if (eq == std::wstring::npos || eq == 0) continue;
    const std::wstring trigger = ActionLower(
        NormalizeTriggerText(builtin_tokens[i].substr(0, eq)));
    if (!IsValidActionTrigger(trigger)) continue;
    bool claimed = false;
    for (size_t k = 0; k < explicit_triggers.size(); ++k)
      if (explicit_triggers[k] == trigger) {
        claimed = true;
        break;
      }
    if (claimed) continue;
    bool seen = false;
    for (size_t k = 0; k < i; ++k) {
      const size_t peq = builtin_tokens[k].find(L'=');
      if (peq == std::wstring::npos || peq == 0) continue;
      if (ActionLower(NormalizeTriggerText(
              builtin_tokens[k].substr(0, peq))) == trigger) {
        seen = true;
        break;
      }
    }
    if (seen) continue;
    if (conflicts_revert(trigger)) continue;
    ActionEntry entry;
    if (build_entry(trigger, builtin_tokens[i].substr(eq + 1), &entry))
      out.push_back(entry);
  }
  // 显式条目：内部重复（含无效项）两份都丢；与回退冲突丢；有效才入表。
  for (size_t i = 0; i < explicit_triggers.size(); ++i) {
    const std::wstring& trigger = explicit_triggers[i];
    if (!IsValidActionTrigger(trigger)) continue;
    bool duplicate = false;
    for (size_t k = 0; k < explicit_triggers.size(); ++k)
      if (k != i && explicit_triggers[k] == trigger) {
        duplicate = true;
        break;
      }
    if (duplicate) continue;
    if (conflicts_revert(trigger)) continue;
    ActionEntry entry;
    if (build_entry(trigger, explicit_actions[i], &entry))
      out.push_back(entry);
  }
  return out;
}

// 触发码匹配：raw（process_key 之前的 Rime 原始输入）以触发码前缀结尾，
// 本次键入的字符恰好是触发码末字符。大小写不敏感。
// n16e：后缀匹配，raw 前面可以还有别的拼写（如 "nihao" + "z" + ";"）。
// 多个触发码同时命中时取最长的一个（如 raw "aa" + ';' 命中 aa; 而不是 a;）。
inline int MatchActionTrigger(const std::vector<ActionEntry>& entries,
                              const std::wstring& raw,
                              wchar_t typed) {
  if (entries.empty()) return -1;
  wchar_t t = AsciiPunctuationForTrigger(typed);
  if (t >= L'A' && t <= L'Z') t = static_cast<wchar_t>(t - L'A' + L'a');
  const std::wstring lower_raw = ActionLower(NormalizeTriggerText(raw));
  int best = -1;
  size_t best_len = 0;
  for (size_t i = 0; i < entries.size(); ++i) {
    const std::wstring trigger =
        ActionLower(NormalizeTriggerText(entries[i].trigger));
    if (trigger.size() < 2 || trigger.back() != t) continue;
    const size_t prefix_len = trigger.size() - 1;
    if (lower_raw.size() < prefix_len) continue;
    if (lower_raw.compare(lower_raw.size() - prefix_len, prefix_len, trigger, 0,
                          prefix_len) == 0 &&
        prefix_len > best_len) {
      best_len = prefix_len;
      best = (int)i;
    }
  }
  return best;
}

// 把 "\\n" "\\t" "\\\\" 转义还原（actions.symbols 配置用）。
inline std::wstring UnescapeActionSymbols(const std::wstring& text) {
  std::wstring out;
  for (size_t i = 0; i < text.size(); ++i) {
    if (text[i] == L'\\' && i + 1 < text.size()) {
      const wchar_t n = text[i + 1];
      if (n == L'n') {
        out.push_back(L'\n');
        ++i;
        continue;
      }
      if (n == L't') {
        out.push_back(L'\t');
        ++i;
        continue;
      }
      if (n == L'\\') {
        out.push_back(L'\\');
        ++i;
        continue;
      }
    }
    out.push_back(text[i]);
  }
  return out;
}

// 从账本尾部（已经按码点截好、可能跨多笔）倒着数，找到第一个属于 symbols
// 的字符为止；返回要从光标前删掉的码点数（0 = 不删）。
// 找不到符号时返回整段 tail 的码点数（和 rime-actions 一样删到账本用尽）。
inline int SymbolDeleteCount(const std::wstring& tail,
                             const std::wstring& symbols,
                             bool include_symbol) {
  if (tail.empty() || symbols.empty()) return 0;
  std::vector<std::wstring> set;
  for (size_t i = 0; i < symbols.size();) {
    const size_t n = CodePointUnits(symbols, i);
    if (n == 0) break;
    set.push_back(symbols.substr(i, n));
    i += n;
  }
  int need = 0;
  size_t end = tail.size();
  while (end > 0) {
    size_t start = end - 1;
    if (start > 0 && IsLowSurrogate(tail[start]) &&
        IsHighSurrogate(tail[start - 1]))
      --start;
    const std::wstring cp = tail.substr(start, end - start);
    if (std::find(set.begin(), set.end(), cp) != set.end()) {
      if (include_symbol) ++need;
      return need;
    }
    ++need;
    end = start;
  }
  return need;
}

// UTF-16 → UTF-8（孤立代理项替换为 U+FFFD）。
inline std::string WideToUtf8(const std::wstring& w) {
  std::string out;
  out.reserve(w.size());
  for (size_t i = 0; i < w.size();) {
    unsigned cp = 0;
    const wchar_t c = w[i];
    if (c >= 0xD800 && c <= 0xDBFF && i + 1 < w.size() &&
        w[i + 1] >= 0xDC00 && w[i + 1] <= 0xDFFF) {
      cp = 0x10000u + ((static_cast<unsigned>(c) - 0xD800u) << 10) +
           (static_cast<unsigned>(w[i + 1]) - 0xDC00u);
      i += 2;
    } else {
      cp = static_cast<unsigned>(c) & 0xFFFFu;
      i += 1;
      if (cp >= 0xD800 && cp <= 0xDFFF) cp = 0xFFFD;
    }
    if (cp < 0x80) {
      out.push_back(static_cast<char>(cp));
    } else if (cp < 0x800) {
      out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
      out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp < 0x10000) {
      out.push_back(static_cast<char>(0xE0 | (cp >> 12)));
      out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
      out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else {
      out.push_back(static_cast<char>(0xF0 | (cp >> 18)));
      out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
      out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
      out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
  }
  return out;
}

// 搜索词的 URL percent-encoding（UTF-8 字节；保留 A-Z a-z 0-9 - _ . ~ %）。
inline std::wstring PercentEncodeUrl(const std::wstring& text) {
  static const char kHex[] = "0123456789ABCDEF";
  const std::string bytes = WideToUtf8(text);
  std::wstring out;
  for (size_t i = 0; i < bytes.size(); ++i) {
    const unsigned char c = static_cast<unsigned char>(bytes[i]);
    const bool keep = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                      (c >= '0' && c <= '9') || c == '%' || c == '-' ||
                      c == '_' || c == '.' || c == '~';
    if (keep) {
      out.push_back(static_cast<wchar_t>(c));
    } else {
      out.push_back(L'%');
      out.push_back(static_cast<wchar_t>(kHex[c >> 4]));
      out.push_back(static_cast<wchar_t>(kHex[c & 0x0F]));
    }
  }
  return out;
}

// 把搜索词代入模板：%s 替换成编码后的词；没有 %s 就直接接在末尾。
inline std::wstring BuildSearchUrl(const std::wstring& url_template,
                                   const std::wstring& text) {
  const std::wstring enc = PercentEncodeUrl(text);
  const std::wstring tpl = url_template.empty() ? kActionsDefaultSearchUrl
                                                : url_template;
  const size_t pos = tpl.find(L"%s");
  if (pos == std::wstring::npos) return tpl + enc;
  return tpl.substr(0, pos) + enc + tpl.substr(pos + 2);
}

// 快捷动作的共享配置（bamboo-ext.conf 里 actions.* 这几项）。
struct ActionsConfig {
  bool enabled = false;
  bool defaults = true;
  std::wstring shortcuts;  // 自定义表："触发码=动作 ..."（空白分隔）
  int key_gap_ms = kActionsDefaultKeyGapMs;
  std::wstring search_url = kActionsDefaultSearchUrl;
  std::wstring symbols = kActionsDefaultSymbols;
  int max_code_points = kActionsDefaultMaxCodePoints;
  std::vector<ActionEntry> entries;  // 解析结果（Sanitize 后）

  void Sanitize(const std::vector<std::wstring>& revert_triggers) {
    if (key_gap_ms < kActionsMinKeyGapMs) key_gap_ms = kActionsMinKeyGapMs;
    if (key_gap_ms > kActionsMaxKeyGapMs) key_gap_ms = kActionsMaxKeyGapMs;
    if (max_code_points < kActionsMinMaxCodePoints)
      max_code_points = kActionsMinMaxCodePoints;
    if (max_code_points > kActionsMaxMaxCodePoints)
      max_code_points = kActionsMaxMaxCodePoints;
    if (search_url.empty()) search_url = kActionsDefaultSearchUrl;
    if (symbols.empty()) symbols = kActionsDefaultSymbols;
    if (shortcuts.size() > 4096) shortcuts.resize(4096);
    entries = ParseActionShortcuts(shortcuts, defaults, revert_triggers);
  }
};

}  // namespace bamboo
}  // namespace weasel
