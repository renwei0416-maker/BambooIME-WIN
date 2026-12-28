#pragma once

// BambooIME 扩展功能（n16a 输入回退、n16b AI 助手）——Windows 端共享配置。
// 设置中心（BambooSettings）保存扩展设置时把配置镜像到
//   <数据根>\bamboo-ext.conf （UTF-8，key=value，一行一项）
// 服务端（RimeWithWeasel）按需读取。数据根规则与 DataStore.Root 一致：
//   BAMBOOIME_ROOT 环境变量 → HKCU\Software\BambooIME\BambooRoot → %APPDATA%\BambooIME。

#include <windows.h>
#include <shlobj.h>
#ifdef _MSC_VER
#pragma comment(lib, "shell32.lib")
#endif
#include <algorithm>
#include <string>
#include <vector>

#include <BambooRevert.h>
#include <BambooAi.h>
#include <BambooActions.h>
#include <BambooTriggerText.h>
#include <BambooGlossary.h>
#include <BambooWenquxing.h>

namespace weasel {
namespace bamboo {

inline std::wstring Trim(const std::wstring& s) {
  size_t a = 0, b = s.size();
  while (a < b && (s[a] == L' ' || s[a] == L'\t' || s[a] == L'\r' ||
                   s[a] == L'\n'))
    ++a;
  while (b > a && (s[b - 1] == L' ' || s[b - 1] == L'\t' ||
                   s[b - 1] == L'\r' || s[b - 1] == L'\n'))
    --b;
  return s.substr(a, b - a);
}

inline std::wstring AsciiLower(std::wstring s) {
  for (size_t i = 0; i < s.size(); ++i) {
    if (s[i] >= L'A' && s[i] <= L'Z')
      s[i] = static_cast<wchar_t>(s[i] - L'A' + L'a');
  }
  return s;
}

inline std::wstring ExpandAndTrim(const std::wstring& value) {
  std::wstring v = Trim(value);
  while (v.size() >= 2 && v.front() == L'"' && v.back() == L'"')
    v = Trim(v.substr(1, v.size() - 2));
  if (!v.empty() && v.find(L'%') != std::wstring::npos) {
    wchar_t buf[32768];
    DWORD n = ExpandEnvironmentStringsW(v.c_str(), buf, 32768);
    if (n > 0 && n <= 32768) v = std::wstring(buf, n > 0 ? n - 1 : 0);
  }
  return v;
}

inline std::wstring FullPathOf(const std::wstring& path) {
  if (path.empty()) return path;
  wchar_t full[32768];
  DWORD n = GetFullPathNameW(path.c_str(), 32768, full, NULL);
  if (n > 0 && n < 32768) return std::wstring(full, n);
  return path;
}

inline std::wstring BambooDataRoot() {
  wchar_t buf[32768];
  std::wstring value;

  DWORD n = GetEnvironmentVariableW(L"BAMBOOIME_ROOT", buf, 32768);
  if (n > 0 && n < 32768) value = std::wstring(buf, n);
  value = ExpandAndTrim(value);
  if (!value.empty()) return FullPathOf(value);

  value.clear();
  HKEY key = NULL;
  if (RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\BambooIME", 0, KEY_READ,
                    &key) == ERROR_SUCCESS) {
    DWORD type = 0;
    DWORD size = sizeof(buf);
    if (RegQueryValueExW(key, L"BambooRoot", NULL, &type,
                         reinterpret_cast<LPBYTE>(buf),
                         &size) == ERROR_SUCCESS &&
        (type == REG_SZ || type == REG_EXPAND_SZ)) {
      size_t chars = size / sizeof(wchar_t);
      while (chars > 0 && buf[chars - 1] == 0) --chars;
      value.assign(buf, chars);
    }
    RegCloseKey(key);
  }
  value = ExpandAndTrim(value);
  if (!value.empty()) return FullPathOf(value);

  std::wstring appdata;
  n = GetEnvironmentVariableW(L"APPDATA", buf, 32768);
  if (n > 0 && n < 32768) appdata = std::wstring(buf, n);
  if (appdata.empty()) {
    wchar_t path[MAX_PATH] = {0};
    if (SUCCEEDED(SHGetFolderPathW(NULL, CSIDL_APPDATA, NULL, 0, path)))
      appdata = path;
  }
  return FullPathOf(appdata + L"\\BambooIME");
}

inline std::wstring ExtConfigPath() {
  return BambooDataRoot() + L"\\bamboo-ext.conf";
}

// 输入回退的共享配置（bamboo-ext.conf 里 revert.* 这几项）。
// 默认值与设置中心 ExtConfig.cs 保持一致；设置中心负责规范化并写文件，
// 这里再校验一遍，避免手工改坏配置文件把服务端弄崩。
struct ExtConfig {
  bool revert_enabled = true;
  // n50: 任意方案的自定义短语。独立于方案启用，仅由设置中心写入。
  bool phrase_enabled = true;
  std::vector<std::wstring> revert_triggers;
  int revert_max_code_points = 500;
  AiConfig ai;
  ActionsConfig actions;
  GlossaryConfig glossary;
  WenquxingConfig wenquxing;

  static const int kDefaultMaxCodePoints = 500;
  static const int kMinMaxCodePoints = 1;
  static const int kMaxMaxCodePoints = 2000;
  static const size_t kMinTriggerUnits = 2;

  ExtConfig() { revert_triggers.push_back(L"qq/"); }

  // 触发码：2–24 个可打印 ASCII 字符，不含 | # =。
  // 全角/中文标点先归一化为对应的英文按键字符（如 "aa，" → "aa,"），再校验。
  static bool IsValidTrigger(const std::wstring& raw) {
    if (IsReservedToggleTrigger(raw)) return false;
    const std::wstring trigger = NormalizeTriggerText(raw);
    if (trigger.size() < kMinTriggerUnits || trigger.size() > 24) return false;
    for (size_t i = 0; i < trigger.size(); ++i) {
      wchar_t c = trigger[i];
      if (c < 0x21 || c > 0x7e) return false;
      if (c == L'|' || c == L'#' || c == L'=') return false;
    }
    return true;
  }

  void Sanitize() {
    std::vector<std::wstring> clean;
    for (size_t i = 0; i < revert_triggers.size(); ++i) {
      std::wstring t = AsciiLower(NormalizeTriggerText(Trim(revert_triggers[i])));
      if (!IsValidTrigger(t)) continue;
      if (std::find(clean.begin(), clean.end(), t) == clean.end())
        clean.push_back(t);
    }
    if (clean.empty()) clean.push_back(L"qq/");
    revert_triggers.swap(clean);
    if (revert_max_code_points < kMinMaxCodePoints)
      revert_max_code_points = kMinMaxCodePoints;
    if (revert_max_code_points > kMaxMaxCodePoints)
      revert_max_code_points = kMaxMaxCodePoints;
    ai.Sanitize();
    actions.Sanitize(revert_triggers);
    glossary.Sanitize();
    wenquxing.Sanitize();
    // 「文曲星」与「外语学习」互斥：配置里两者同时为开时，以文曲星优先。
    if (wenquxing.enabled) glossary.enabled = false;
  }
};

inline bool ParseExtBool(const std::wstring& value, bool fallback) {
  std::wstring s = AsciiLower(Trim(value));
  if (s == L"1" || s == L"true" || s == L"yes" || s == L"on") return true;
  if (s == L"0" || s == L"false" || s == L"no" || s == L"off") return false;
  return fallback;
}

inline int ParseExtInt(const std::wstring& value, int fallback) {
  std::wstring s = Trim(value);
  if (s.empty()) return fallback;
  wchar_t* end = NULL;
  long v = wcstol(s.c_str(), &end, 10);
  if (end == s.c_str()) return fallback;
  return static_cast<int>(v);
}

inline double ParseExtDouble(const std::wstring& value, double fallback) {
  std::wstring s = Trim(value);
  if (s.empty()) return fallback;
  wchar_t* end = NULL;
  double v = wcstod(s.c_str(), &end);
  if (end == s.c_str()) return fallback;
  return v;
}

// 解析配置文本（UTF-16，已去 BOM）。未知项忽略，方便后续 AI / 快捷动作复用同一文件。
inline void ParseExtConfig(const std::wstring& text, ExtConfig* cfg) {
  if (!cfg) return;
  ExtConfig c;
  std::wstring mode_order;
  bool modes_from_file = false;
  size_t pos = 0;
  while (pos <= text.size()) {
    size_t end = text.find(L'\n', pos);
    if (end == std::wstring::npos) end = text.size();
    std::wstring line = Trim(text.substr(pos, end - pos));
    pos = end + 1;
    if (line.empty() || line[0] == L'#') continue;
    size_t eq = line.find(L'=');
    if (eq == std::wstring::npos) continue;
    std::wstring key = AsciiLower(Trim(line.substr(0, eq)));
    std::wstring value = Trim(line.substr(eq + 1));
    if (key == L"revert.enabled") {
      c.revert_enabled = ParseExtBool(value, c.revert_enabled);
    } else if (key == L"phrase.enabled") {
      c.phrase_enabled = ParseExtBool(value, c.phrase_enabled);
    } else if (key == L"revert.triggers") {
      c.revert_triggers.clear();
      size_t start = 0;
      while (start <= value.size()) {
        size_t bar = value.find(L'|', start);
        if (bar == std::wstring::npos) bar = value.size();
        std::wstring t = Trim(value.substr(start, bar - start));
        if (!t.empty()) c.revert_triggers.push_back(t);
        start = bar + 1;
      }
    } else if (key == L"revert.max_code_points") {
      c.revert_max_code_points =
          ParseExtInt(value, c.revert_max_code_points);
    } else if (key == L"ai.enabled") {
      c.ai.enabled = ParseExtBool(value, c.ai.enabled);
    } else if (key == L"ai.base_url") {
      c.ai.base_url = value;
    } else if (key == L"ai.model") {
      c.ai.model = value;
    } else if (key == L"ai.api_key") {
      c.ai.api_key = value;
    } else if (key == L"ai.temperature") {
      c.ai.temperature = ParseExtDouble(value, c.ai.temperature);
    } else if (key == L"ai.max_tokens") {
      c.ai.max_tokens = ParseExtInt(value, c.ai.max_tokens);
    } else if (key == L"ai.timeout_ms") {
      c.ai.timeout_ms = ParseExtInt(value, c.ai.timeout_ms);
    } else if (key == L"ai.send_key") {
      c.ai.send_key = value;
    } else if (key == L"ai.double_tap_enabled") {
      c.ai.double_tap_enabled = ParseExtBool(value, c.ai.double_tap_enabled);
    } else if (key == L"ai.double_tap_ms") {
      c.ai.double_tap_ms = ParseExtInt(value, c.ai.double_tap_ms);
    } else if (key == L"ai.combo_enabled") {
      c.ai.combo_enabled = ParseExtBool(value, c.ai.combo_enabled);
    } else if (key == L"ai.combo") {
      c.ai.combo = value;
    } else if (key == L"ai.clip_enabled") {
      c.ai.clip_enabled = ParseExtBool(value, c.ai.clip_enabled);
    } else if (key == L"ai.clip_code") {
      c.ai.clip_code = value;
    } else if (key == L"ai.clip_combo_enabled") {
      c.ai.clip_combo_enabled = ParseExtBool(value, c.ai.clip_combo_enabled);
    } else if (key == L"ai.clip_combo") {
      c.ai.clip_combo = value;
    } else if (key == L"ai.fallback_default") {
      c.ai.fallback_default = ParseExtBool(value, c.ai.fallback_default);
    } else if (key == L"ai.exit_code") {
      c.ai.exit_code = value;
    } else if (key == L"ai.discard_composition") {
      c.ai.discard_composition =
          ParseExtBool(value, c.ai.discard_composition);
    } else if (key == L"ai.sentence_only") {
      c.ai.sentence_only = ParseExtBool(value, c.ai.sentence_only);
    } else if (key == L"ai.send_after") {
      c.ai.send_after = ParseExtBool(value, c.ai.send_after);
    } else if (key == L"ai.source") {
      c.ai.source = value;
    } else if (key == L"ai.sentence_marks") {
      c.ai.sentence_marks = value;
    } else if (key == L"actions.enabled") {
      c.actions.enabled = ParseExtBool(value, c.actions.enabled);
    } else if (key == L"actions.defaults") {
      c.actions.defaults = ParseExtBool(value, c.actions.defaults);
    } else if (key == L"actions.shortcuts") {
      c.actions.shortcuts = value;
    } else if (key == L"actions.key_gap_ms") {
      c.actions.key_gap_ms = ParseExtInt(value, c.actions.key_gap_ms);
    } else if (key == L"actions.search_url") {
      c.actions.search_url = value;
    } else if (key == L"actions.symbols") {
      c.actions.symbols = UnescapeActionSymbols(value);
    } else if (key == L"actions.max_code_points") {
      c.actions.max_code_points = ParseExtInt(value, c.actions.max_code_points);
    } else if (key == L"ai.mode_order") {
      mode_order = value;
    } else if (key == L"glossary.enabled") {
      c.glossary.enabled = ParseExtBool(value, c.glossary.enabled);
    } else if (key == L"glossary.language") {
      c.glossary.language = value;
    } else if (key == L"glossary.display_mode") {
      c.glossary.display_mode =
          ParseExtInt(value, c.glossary.display_mode);
    } else if (key == L"glossary.max_rows") {
      c.glossary.max_rows = ParseExtInt(value, c.glossary.max_rows);
    } else if (key == L"glossary.scan_count") {
      c.glossary.scan_count = ParseExtInt(value, c.glossary.scan_count);
    } else if (key == L"glossary.sense_count") {
      c.glossary.sense_count = ParseExtInt(value, c.glossary.sense_count);
    } else if (key == L"glossary.max_chars") {
      c.glossary.max_chars = ParseExtInt(value, c.glossary.max_chars);
    } else if (key == L"glossary.show_pos") {
      c.glossary.show_pos = ParseExtBool(value, c.glossary.show_pos);
    } else if (key == L"glossary.show_style") {
      c.glossary.show_style = ParseExtBool(value, c.glossary.show_style);
    } else if (key == L"glossary.show_domain") {
      c.glossary.show_domain = ParseExtBool(value, c.glossary.show_domain);
    } else if (key == L"glossary.show_cl") {
      c.glossary.show_cl = ParseExtBool(value, c.glossary.show_cl);
    } else if (key == L"glossary.font_size") {
      c.glossary.font_size = ParseExtInt(value, c.glossary.font_size);
    } else if (key == L"glossary.min_width") {
      c.glossary.min_width = ParseExtInt(value, c.glossary.min_width);
    } else if (key == L"glossary.max_width") {
      c.glossary.max_width = ParseExtInt(value, c.glossary.max_width);
    } else if (key == L"glossary.background") {
      c.glossary.background = value;
    } else if (key == L"glossary.continuous") {
      c.glossary.continuous = ParseExtBool(value, c.glossary.continuous);
    } else if (key == L"wenquxing.enabled") {
      c.wenquxing.enabled = ParseExtBool(value, c.wenquxing.enabled);
    } else if (key == L"wenquxing.enabled_packs") {
      c.wenquxing.enabled_packs = value;
    } else if (key == L"wenquxing.max_rows") {
      c.wenquxing.max_rows = ParseExtInt(value, c.wenquxing.max_rows);
    } else if (key == L"wenquxing.max_chars") {
      c.wenquxing.max_chars = ParseExtInt(value, c.wenquxing.max_chars);
    } else if (key == L"wenquxing.min_title_len") {
      c.wenquxing.min_title_len = ParseExtInt(value, c.wenquxing.min_title_len);
    } else if (key == L"wenquxing.min_seg_len") {
      c.wenquxing.min_seg_len = ParseExtInt(value, c.wenquxing.min_seg_len);
    } else if (key == L"wenquxing.font_size") {
      c.wenquxing.font_size = ParseExtInt(value, c.wenquxing.font_size);
    } else if (key == L"wenquxing.min_width") {
      c.wenquxing.min_width = ParseExtInt(value, c.wenquxing.min_width);
    } else if (key == L"wenquxing.max_width") {
      c.wenquxing.max_width = ParseExtInt(value, c.wenquxing.max_width);
    } else if (key == L"wenquxing.background") {
      c.wenquxing.background = value;
    } else if (key == L"wenquxing.continuous") {
      c.wenquxing.continuous = ParseExtBool(value, c.wenquxing.continuous);
    } else if (key == L"wenquxing.show_source") {
      c.wenquxing.show_source = ParseExtBool(value, c.wenquxing.show_source);
    } else if (key.compare(0, 8, L"ai.mode.") == 0) {
      const std::wstring rest = key.substr(8);
      const size_t dot = rest.rfind(L'.');
      if (dot == std::wstring::npos) continue;
      const std::wstring id = rest.substr(0, dot);
      const std::wstring field = rest.substr(dot + 1);
      if (id.empty()) continue;
      if (!modes_from_file) {
        c.ai.modes.clear();
        modes_from_file = true;
      }
      AiMode* target = NULL;
      for (size_t i = 0; i < c.ai.modes.size(); ++i)
        if (c.ai.modes[i].id == id) {
          target = &c.ai.modes[i];
          break;
        }
      if (!target) {
        AiMode fresh;
        fresh.id = id;
        c.ai.modes.push_back(fresh);
        target = &c.ai.modes.back();
      }
      if (field == L"name")
        target->name = value;
      else if (field == L"code")
        target->code = value;
      else if (field == L"prompt")
        target->prompt = value;
    }
  }
  if (modes_from_file && !mode_order.empty()) {
    std::vector<AiMode> ordered;
    std::vector<bool> used(c.ai.modes.size(), false);
    size_t start = 0;
    while (start <= mode_order.size()) {
      size_t comma = mode_order.find(L',', start);
      if (comma == std::wstring::npos) comma = mode_order.size();
      const std::wstring id = Trim(mode_order.substr(start, comma - start));
      for (size_t i = 0; i < c.ai.modes.size(); ++i) {
        if (!used[i] && c.ai.modes[i].id == id) {
          ordered.push_back(c.ai.modes[i]);
          used[i] = true;
          break;
        }
      }
      start = comma + 1;
    }
    for (size_t i = 0; i < c.ai.modes.size(); ++i)
      if (!used[i]) ordered.push_back(c.ai.modes[i]);
    c.ai.modes.swap(ordered);
  }
  c.Sanitize();
  *cfg = c;
}

inline bool ReadTextFileUtf8(const std::wstring& path, std::wstring* out) {
  if (out) out->clear();
  HANDLE h = CreateFileW(path.c_str(), GENERIC_READ,
                         FILE_SHARE_READ | FILE_SHARE_WRITE |
                             FILE_SHARE_DELETE,
                         NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
  if (h == INVALID_HANDLE_VALUE) return false;
  LARGE_INTEGER size;
  bool ok = GetFileSizeEx(h, &size) != FALSE && size.QuadPart >= 0 &&
            size.QuadPart <= 4 * 1024 * 1024;
  std::string bytes;
  if (ok && size.QuadPart > 0) {
    bytes.resize(static_cast<size_t>(size.QuadPart));
    DWORD read = 0;
    if (!ReadFile(h, &bytes[0], static_cast<DWORD>(bytes.size()), &read, NULL))
      ok = false;
    else
      bytes.resize(read);
  }
  CloseHandle(h);
  if (!ok) return false;
  if (bytes.size() >= 3 &&
      static_cast<unsigned char>(bytes[0]) == 0xEF &&
      static_cast<unsigned char>(bytes[1]) == 0xBB &&
      static_cast<unsigned char>(bytes[2]) == 0xBF)
    bytes.erase(0, 3);
  if (bytes.empty() || out == NULL) return true;
  int n = MultiByteToWideChar(CP_UTF8, 0, bytes.data(),
                              static_cast<int>(bytes.size()), NULL, 0);
  if (n <= 0) return false;
  out->resize(static_cast<size_t>(n));
  MultiByteToWideChar(CP_UTF8, 0, bytes.data(), static_cast<int>(bytes.size()),
                      &(*out)[0], n);
  return true;
}

// n38：写入 UTF-8 文本（不带 BOM）。
inline bool WriteTextFileUtf8(const std::wstring& path, const std::wstring& text) {
  int n = WideCharToMultiByte(CP_UTF8, 0, text.data(),
                              static_cast<int>(text.size()), NULL, 0, NULL, NULL);
  if (n < 0) return false;
  std::string bytes(static_cast<size_t>(n), '\0');
  if (n > 0 &&
      WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                          &bytes[0], n, NULL, NULL) != n)
    return false;
  HANDLE h = CreateFileW(path.c_str(), GENERIC_WRITE,
                         FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                         NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
  if (h == INVALID_HANDLE_VALUE) return false;
  DWORD written = 0;
  bool ok = bytes.empty() ||
            WriteFile(h, bytes.data(), static_cast<DWORD>(bytes.size()), &written,
                      NULL) != FALSE;
  if (ok && written != bytes.size()) ok = false;
  FlushFileBuffers(h);
  CloseHandle(h);
  return ok;
}

// n38：按行改写 bamboo-ext.conf 里的一个键，其余行（含注释与行尾符）原样保留；
// 键不存在时追加到末尾。服务端用它持久化「外语学习」开关，设置中心下一次
// Load 就会读到新值。
inline bool WriteExtConfigValue(const std::wstring& key,
                               const std::wstring& value) {
  const std::wstring path = ExtConfigPath();
  std::wstring text;
  if (!ReadTextFileUtf8(path, &text)) text.clear();
  const std::wstring target = AsciiLower(Trim(key));
  std::wstring out;
  out.reserve(text.size() + key.size() + value.size() + 8);
  bool written = false;
  size_t pos = 0;
  while (pos < text.size()) {
    const size_t nl = text.find(L'\n', pos);
    std::wstring line = (nl == std::wstring::npos) ? text.substr(pos)
                                                   : text.substr(pos, nl - pos);
    bool has_cr = !line.empty() && line.back() == L'\r';
    if (has_cr) line.pop_back();
    bool skip = false;
    const std::wstring trimmed = Trim(line);
    if (!trimmed.empty() && trimmed[0] != L'#') {
      const size_t eq = trimmed.find(L'=');
      if (eq != std::wstring::npos &&
          AsciiLower(Trim(trimmed.substr(0, eq))) == target) {
        if (written) {
          skip = true;
        } else {
          line = key + L"=" + value;
          written = true;
        }
      }
    }
    if (!skip) {
      out += line;
      if (has_cr) out += L'\r';
      if (nl != std::wstring::npos) out += L'\n';
    }
    if (nl == std::wstring::npos) break;
    pos = nl + 1;
  }
  if (!written) {
    if (!out.empty() && out.back() != L'\n') out += L'\n';
    out += key + L"=" + value + L"\n";
  }
  CreateDirectoryW(BambooDataRoot().c_str(), NULL);
  return WriteTextFileUtf8(path, out);
}

// n38：「外语学习」开关（glossary.enabled）的持久化写入。
inline bool WriteGlossaryEnabled(bool enabled) {
  return WriteExtConfigValue(L"glossary.enabled", enabled ? L"1" : L"0");
}

// n39：「文曲星」开关（wenquxing.enabled）的持久化写入。
inline bool WriteWenquxingEnabled(bool enabled) {
  return WriteExtConfigValue(L"wenquxing.enabled", enabled ? L"1" : L"0");
}

// 文件变更（mtime / 大小变化）时重新读取；文件不存在时用默认值。
class ExtConfigStore {
 public:
  ExtConfigStore() : path_(ExtConfigPath()) {}

  const ExtConfig& Get() {
    WIN32_FILE_ATTRIBUTE_DATA d;
    bool exists =
        GetFileAttributesExW(path_.c_str(), GetFileExInfoStandard, &d) !=
        FALSE;
    uint64_t mtime = 0, fsize = 0;
    if (exists) {
      mtime = (static_cast<uint64_t>(d.ftLastWriteTime.dwHighDateTime) << 32) |
              d.ftLastWriteTime.dwLowDateTime;
      fsize = (static_cast<uint64_t>(d.nFileSizeHigh) << 32) | d.nFileSizeLow;
    }
    if (!loaded_ || exists != exists_ ||
        (exists && (mtime != mtime_ || fsize != size_))) {
      loaded_ = true;
      exists_ = exists;
      mtime_ = mtime;
      size_ = fsize;
      ExtConfig fresh;
      std::wstring text;
      if (exists && ReadTextFileUtf8(path_, &text))
        ParseExtConfig(text, &fresh);
      else
        fresh.Sanitize();
      config_ = fresh;
    }
    return config_;
  }

  void Invalidate() { loaded_ = false; }
  const std::wstring& Path() const { return path_; }

 private:
  std::wstring path_;
  ExtConfig config_;
  bool loaded_ = false;
  bool exists_ = false;
  uint64_t mtime_ = 0;
  uint64_t size_ = 0;
};

// 回退触发码匹配：raw 为按键进入 Rime 之前的原始输入（process_key 之前
// get_input 的结果），typed 为即将键入的字符（键码）。触发码长度至少 2。
// n16e：按“后缀”匹配——raw 以触发码前缀结尾且本次键入为触发码末字符即命中。
// 例如 qq/：raw 为 "qq"、"nihaoqq" 都可以（设置页说明就是"直接接着键入
// 触发码"）；命中后调用方会 clear_composition，整段 raw 都不会上屏。
// 比较时 raw / typed / 触发码里的中文标点先归一化为英文按键字符。
inline bool MatchRevertTrigger(const ExtConfig& cfg,
                               const std::wstring& raw,
                               wchar_t typed) {
  if (!cfg.revert_enabled || cfg.revert_triggers.empty()) return false;
  const std::wstring lower_raw = AsciiLower(NormalizeTriggerText(raw));
  wchar_t t = AsciiPunctuationForTrigger(typed);
  if (t >= L'A' && t <= L'Z') t = static_cast<wchar_t>(t - L'A' + L'a');
  for (size_t i = 0; i < cfg.revert_triggers.size(); ++i) {
    const std::wstring trigger =
        AsciiLower(NormalizeTriggerText(cfg.revert_triggers[i]));
    if (trigger.size() < 2 || trigger.back() != t) continue;
    const size_t prefix_len = trigger.size() - 1;
    if (lower_raw.size() < prefix_len) continue;
    if (lower_raw.compare(lower_raw.size() - prefix_len, prefix_len, trigger, 0,
                          prefix_len) == 0)
      return true;
  }
  return false;
}

}  // namespace bamboo
}  // namespace weasel
