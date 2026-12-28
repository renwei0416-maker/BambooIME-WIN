#pragma once

// BambooIME n51: 打字练习（双拼 / 辅码）的共享实现。
//
// 本头文件只依赖 C++ 标准库：题库读取、会话状态机、practice.ini 读写以及
// 服务端按键门控的共享槽都放在这里，方便 WeaselServer / RimeWithWeasel 以及
// 离线自检（/practice-selftest）使用同一份语义。数据的权威来源是 Android 的
// research/upstreams/BambooIME/app/src/main/assets/practice，经
// tools/practice/convert-practice-data.py 转成 UTF-8/LF 的 TSV 放到
// <install>\bamboo\practice\ 下。
//
// 语义对齐 Android 的 PracticeData / PracticeSession / PracticeGate：
//   - 双拼方案 8 种、辅码方案 9 种（默认顺序见 kDpOrder / kAuxOrder）。
//   - 每题最多输入 2 个字母；答对后由面板 300ms 自动进入下一题；
//     答错只标红、停在原地，退格只删练习输入。
//   - 判定与显示用同一份 session.auxMode；切模式/重置输入时不改题号。
//   - 不做错题队列（Android n50 的 PracticeSession 已经移除重练）。
//
// 配置 practice.ini 位于数据根目录（BambooDataRoot()），UTF-8 无 BOM、LF：
//   [practice]
//   enabled=0
//   mode=dp
//   scheme=flypy
//   aux_variant=flypy
//   show_hint=0
//   order=freq

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <random>
#include <sstream>
#include <string>
#include <utility>
#include <vector>

namespace weasel {
namespace bamboo {
namespace practice {

// ---------------------------------------------------------------- 常量

inline const std::vector<std::wstring>& DpOrder() {
  static const std::vector<std::wstring> order = {
      L"flypy", L"zrm", L"sogou", L"mspy", L"znabc", L"ziguang", L"gbpy", L"sdpy"};
  return order;
}

inline const std::vector<std::wstring>& AuxOrder() {
  static const std::vector<std::wstring> order = {L"flypy", L"zrm", L"wx",
                                                 L"shouyou", L"shyplus", L"tiger",
                                                 L"moqi", L"wubi", L"hanxin"};
  return order;
}

inline const wchar_t* const kModeDp = L"dp";
inline const wchar_t* const kModeAux = L"aux";
inline const wchar_t* const kOrderFreq = L"freq";
inline const wchar_t* const kOrderRandom = L"random";
inline const wchar_t* const kConfigFileName = L"practice.ini";
inline const wchar_t* const kDataSubDir = L"practice";

// 自动进入下一题的延时（Android PracticeGate.AUTO_NEXT_MS）。
constexpr unsigned kPracticeAutoNextMs = 300;

// ---------------------------------------------------------------- UTF-8

// 手动实现 UTF-8 <-> UTF-16，避免依赖代码页；非法字节按 '?' 处理。
inline std::wstring Utf8ToWide(const std::string& text) {
  std::wstring out;
  out.reserve(text.size());
  size_t i = 0;
  while (i < text.size()) {
    const unsigned char c = static_cast<unsigned char>(text[i]);
    uint32_t cp = 0;
    size_t extra = 0;
    if (c < 0x80) {
      cp = c;
    } else if ((c & 0xE0) == 0xC0) {
      cp = c & 0x1F;
      extra = 1;
    } else if ((c & 0xF0) == 0xE0) {
      cp = c & 0x0F;
      extra = 2;
    } else if ((c & 0xF8) == 0xF0) {
      cp = c & 0x07;
      extra = 3;
    } else {
      out.push_back(L'?');
      ++i;
      continue;
    }
    if (i + extra >= text.size()) {
      out.push_back(L'?');
      break;
    }
    bool ok = true;
    for (size_t k = 1; k <= extra; ++k) {
      const unsigned char cc = static_cast<unsigned char>(text[i + k]);
      if ((cc & 0xC0) != 0x80) {
        ok = false;
        break;
      }
      cp = (cp << 6) | (cc & 0x3F);
    }
    if (!ok) {
      out.push_back(L'?');
      ++i;
      continue;
    }
    i += extra + 1;
    if (cp <= 0xFFFF) {
      out.push_back(static_cast<wchar_t>(cp));
    } else if (cp <= 0x10FFFF) {
      cp -= 0x10000;
      out.push_back(static_cast<wchar_t>(0xD800 + (cp >> 10)));
      out.push_back(static_cast<wchar_t>(0xDC00 + (cp & 0x3FF)));
    } else {
      out.push_back(L'?');
    }
  }
  return out;
}

inline std::string WideToUtf8(const std::wstring& text) {
  std::string out;
  out.reserve(text.size());
  for (size_t i = 0; i < text.size(); ++i) {
    uint32_t cp = static_cast<uint32_t>(text[i]);
    if (cp >= 0xD800 && cp <= 0xDBFF) {
      if (i + 1 < text.size()) {
        const uint32_t low = static_cast<uint32_t>(text[i + 1]);
        if (low >= 0xDC00 && low <= 0xDFFF) {
          cp = 0x10000 + ((cp & 0x3FF) << 10) + (low & 0x3FF);
          ++i;
        } else {
          cp = 0xFFFD;
        }
      } else {
        cp = 0xFFFD;
      }
    } else if (cp >= 0xDC00 && cp <= 0xDFFF) {
      cp = 0xFFFD;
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

// ---------------------------------------------------------------- 文本工具

inline std::wstring Trim(const std::wstring& text) {
  size_t a = 0;
  size_t b = text.size();
  auto is_space = [](wchar_t ch) {
    return ch == L' ' || ch == L'\t' || ch == L'\r' || ch == L'\n';
  };
  while (a < b && is_space(text[a])) ++a;
  while (b > a && is_space(text[b - 1])) --b;
  return text.substr(a, b - a);
}

inline std::wstring ToLowerAscii(const std::wstring& text) {
  std::wstring out = text;
  for (wchar_t& ch : out) {
    if (ch >= L'A' && ch <= L'Z') ch = static_cast<wchar_t>(ch - L'A' + L'a');
  }
  return out;
}

inline std::wstring EscapeField(const std::wstring& text) {
  std::wstring out;
  out.reserve(text.size() + 8);
  for (wchar_t ch : text) {
    if (ch == L'\\') {
      out += L"\\\\";
    } else if (ch == L'\t') {
      out += L"\\t";
    } else if (ch == L'\n') {
      out += L"\\n";
    } else if (ch == L'\r') {
      out += L"\\r";
    } else {
      out.push_back(ch);
    }
  }
  return out;
}

inline std::wstring UnescapeField(const std::wstring& text) {
  std::wstring out;
  out.reserve(text.size());
  for (size_t i = 0; i < text.size(); ++i) {
    const wchar_t ch = text[i];
    if (ch != L'\\' || i + 1 >= text.size()) {
      out.push_back(ch);
      continue;
    }
    const wchar_t next = text[++i];
    switch (next) {
      case L't': out.push_back(L'\t'); break;
      case L'n': out.push_back(L'\n'); break;
      case L'r': out.push_back(L'\r'); break;
      case L'\\': out.push_back(L'\\'); break;
      default:
        out.push_back(L'\\');
        out.push_back(next);
        break;
    }
  }
  return out;
}

inline std::vector<std::wstring> SplitFields(const std::wstring& line) {
  std::vector<std::wstring> fields;
  size_t start = 0;
  while (true) {
    const size_t tab = line.find(L'\t', start);
    if (tab == std::wstring::npos) {
      fields.push_back(UnescapeField(line.substr(start)));
      break;
    }
    fields.push_back(UnescapeField(line.substr(start, tab - start)));
    start = tab + 1;
  }
  return fields;
}

inline std::vector<std::wstring> SplitCodes(const std::wstring& field) {
  std::vector<std::wstring> out;
  size_t start = 0;
  while (start <= field.size()) {
    const size_t bar = field.find(L'|', start);
    const std::wstring item =
        bar == std::wstring::npos ? field.substr(start)
                                  : field.substr(start, bar - start);
    if (!item.empty()) out.push_back(item);
    if (bar == std::wstring::npos) break;
    start = bar + 1;
  }
  return out;
}

inline bool ReadTextFile(const std::wstring& path, std::string* out) {
  std::ifstream in(std::filesystem::path(path), std::ios::binary);
  if (!in) return false;
  std::ostringstream buffer;
  buffer << in.rdbuf();
  if (out) *out = buffer.str();
  return true;
}

// 读 UTF-8 文本并按行切分；去掉 UTF-8 BOM 与行尾 CR。失败返回 false。
inline bool ReadUtf8Lines(const std::wstring& path,
                          std::vector<std::wstring>* lines) {
  std::string bytes;
  if (!ReadTextFile(path, &bytes)) return false;
  if (bytes.size() >= 3 && static_cast<unsigned char>(bytes[0]) == 0xEF &&
      static_cast<unsigned char>(bytes[1]) == 0xBB &&
      static_cast<unsigned char>(bytes[2]) == 0xBF) {
    bytes.erase(0, 3);
  }
  std::vector<std::wstring> result;
  std::string line;
  for (size_t i = 0; i <= bytes.size(); ++i) {
    const bool end = i == bytes.size();
    const char ch = end ? '\n' : bytes[i];
    if (ch == '\n') {
      if (!line.empty() && line.back() == '\r') line.pop_back();
      result.push_back(Utf8ToWide(line));
      line.clear();
    } else {
      line.push_back(ch);
    }
  }
  if (!result.empty() && result.back().empty()) result.pop_back();
  if (lines) *lines = std::move(result);
  return true;
}

inline bool WriteUtf8File(const std::wstring& path,
                          const std::string& bytes,
                          std::wstring* error = nullptr) {
  namespace fs = std::filesystem;
  const fs::path target(path);
  std::error_code ec;
  if (target.has_parent_path()) {
    fs::create_directories(target.parent_path(), ec);
    ec.clear();
  }
  const fs::path temp = path + L".tmp";
  {
    std::ofstream out(temp, std::ios::binary | std::ios::trunc);
    if (!out) {
      if (error) *error = L"无法写入临时文件：" + temp.wstring();
      return false;
    }
    out.write(bytes.data(), static_cast<std::streamsize>(bytes.size()));
    out.flush();
    if (!out) {
      if (error) *error = L"写入失败：" + temp.wstring();
      out.close();
      std::error_code remove_ec;
      fs::remove(temp, remove_ec);
      return false;
    }
  }
  fs::rename(temp, target, ec);
  if (ec) {
    // Windows 上目标已存在时部分实现不会覆盖；退一步：删旧文件再重命名。
    std::error_code remove_ec;
    fs::remove(target, remove_ec);
    ec.clear();
    fs::rename(temp, target, ec);
    if (ec) {
      if (error) *error = L"替换失败：" + target.wstring();
      std::error_code cleanup_ec;
      fs::remove(temp, cleanup_ec);
      return false;
    }
  }
  return true;
}

// ---------------------------------------------------------------- 配置

struct PracticePrefs {
  bool enabled = false;
  std::wstring mode = L"dp";          // dp / aux
  std::wstring scheme = L"flypy";     // 双拼方案
  std::wstring aux_variant = L"flypy";// 辅码方案
  bool show_hint = false;
  std::wstring order = L"freq";       // freq / random

  bool AuxMode() const { return mode == L"aux"; }
};

inline bool ContainsId(const std::vector<std::wstring>& ids,
                       const std::wstring& id) {
  return std::find(ids.begin(), ids.end(), id) != ids.end();
}

inline bool ParseBoolValue(const std::wstring& raw, bool fallback) {
  const std::wstring v = ToLowerAscii(Trim(raw));
  if (v == L"1" || v == L"true" || v == L"yes" || v == L"on") return true;
  if (v == L"0" || v == L"false" || v == L"no" || v == L"off") return false;
  return fallback;
}

// 把任意来源（文件 / 设置页）的值规范化到已知枚举；未知值回落到默认。
inline void NormalizePracticePrefs(PracticePrefs* prefs) {
  if (!prefs) return;
  if (prefs->mode != kModeDp && prefs->mode != kModeAux) prefs->mode = kModeDp;
  if (!ContainsId(DpOrder(), prefs->scheme)) prefs->scheme = L"flypy";
  if (!ContainsId(AuxOrder(), prefs->aux_variant)) prefs->aux_variant = L"flypy";
  if (prefs->order != kOrderFreq && prefs->order != kOrderRandom)
    prefs->order = kOrderFreq;
}

inline std::wstring PracticeConfigPath(const std::wstring& data_root) {
  if (data_root.empty()) return kConfigFileName;
  const wchar_t back = data_root.back();
  if (back == L'\\' || back == L'/') return data_root + kConfigFileName;
  return data_root + L"\\" + kConfigFileName;
}

// 读取 practice.ini（缺少文件 / 损坏都回落默认；未知键忽略）。
inline PracticePrefs LoadPracticePrefs(const std::wstring& data_root) {
  PracticePrefs prefs;
  std::vector<std::wstring> lines;
  if (!ReadUtf8Lines(PracticeConfigPath(data_root), &lines)) return prefs;
  std::wstring section;
  for (const std::wstring& raw : lines) {
    std::wstring line = Trim(raw);
    if (line.empty() || line[0] == L'#' || line[0] == L';') continue;
    if (line.front() == L'[' && line.back() == L']') {
      section = ToLowerAscii(Trim(line.substr(1, line.size() - 2)));
      continue;
    }
    const size_t eq = line.find(L'=');
    if (eq == std::wstring::npos) continue;
    const std::wstring key = ToLowerAscii(Trim(line.substr(0, eq)));
    const std::wstring value = Trim(line.substr(eq + 1));
    if (!section.empty() && section != L"practice") continue;
    if (key == L"enabled") {
      prefs.enabled = ParseBoolValue(value, prefs.enabled);
    } else if (key == L"mode") {
      prefs.mode = value;
    } else if (key == L"scheme") {
      prefs.scheme = value;
    } else if (key == L"aux_variant") {
      prefs.aux_variant = value;
    } else if (key == L"show_hint") {
      prefs.show_hint = ParseBoolValue(value, prefs.show_hint);
    } else if (key == L"order") {
      prefs.order = value;
    }
  }
  NormalizePracticePrefs(&prefs);
  return prefs;
}

inline std::string FormatPracticePrefs(const PracticePrefs& prefs) {
  std::wstring text;
  text += L"# BambooIME 打字练习设置（由设置页 / 练习面板写入）\r\n";
  text += L"[practice]\r\n";
  text += L"enabled=" + std::wstring(prefs.enabled ? L"1" : L"0") + L"\r\n";
  text += L"mode=" + prefs.mode + L"\r\n";
  text += L"scheme=" + prefs.scheme + L"\r\n";
  text += L"aux_variant=" + prefs.aux_variant + L"\r\n";
  text += L"show_hint=" + std::wstring(prefs.show_hint ? L"1" : L"0") + L"\r\n";
  text += L"order=" + prefs.order + L"\r\n";
  return WideToUtf8(text);
}

// 规范化后写回（UTF-8 无 BOM、LF、临时文件后替换）。
inline bool SavePracticePrefs(const std::wstring& data_root,
                              const PracticePrefs& input,
                              std::wstring* error = nullptr) {
  PracticePrefs prefs = input;
  NormalizePracticePrefs(&prefs);
  const std::string text = FormatPracticePrefs(prefs);
  std::string bytes;
  bytes.reserve(text.size());
  for (char ch : text) {
    if (ch != '\r') bytes.push_back(ch);
  }
  return WriteUtf8File(PracticeConfigPath(data_root), bytes, error);
}

// ---------------------------------------------------------------- 题库

struct PracticeOption {
  std::wstring id;
  std::wstring name;
  bool verified = false;
};

struct PracticeCatalog {
  std::vector<PracticeOption> schemes;
  std::vector<PracticeOption> auxes;

  bool Load(const std::wstring& data_dir) {
    schemes.clear();
    auxes.clear();
    std::vector<std::wstring> lines;
    if (!ReadUtf8Lines(data_dir + L"\\meta.tsv", &lines)) return false;
    for (size_t i = 0; i < lines.size(); ++i) {
      const std::wstring& line = lines[i];
      if (line.empty()) continue;
      const std::vector<std::wstring> f = SplitFields(line);
      if (i == 0 && !f.empty() && f[0] == L"kind") continue;  // header
      if (f.size() < 4) continue;
      const bool verified = f[3] == L"1" || f[3] == L"true";
      PracticeOption option{f[1], f[2], verified};
      if (f[0] == L"scheme") {
        schemes.push_back(option);
      } else if (f[0] == L"aux") {
        auxes.push_back(option);
      }
    }
    return !schemes.empty();
  }

  std::wstring SchemeName(const std::wstring& id) const {
    for (const PracticeOption& option : schemes)
      if (option.id == id) return option.name;
    return id;
  }

  std::wstring AuxName(const std::wstring& id) const {
    for (const PracticeOption& option : auxes)
      if (option.id == id) return option.name;
    return id;
  }

  std::wstring ComboName(const std::wstring& scheme_id,
                         const std::wstring& aux_id) const {
    return SchemeName(scheme_id) + L" · " + AuxName(aux_id);
  }
};

struct PracticeEntry {
  std::wstring hanzi;
  std::wstring pinyin;   // zh_core.p（带调拼音，界面展示）
  std::wstring plain;    // zh_core.pn（无声调全拼）
  std::wstring split;
  std::vector<std::wstring> dp;   // 全部双拼码（2 码）
  std::vector<std::wstring> aux;  // 全部辅码（非空，至少一个）

  std::wstring dpCode() const { return dp.empty() ? L"" : dp.front(); }

  std::wstring auxCode() const {
    if (!aux.empty()) return aux.front();
    return dpCode();
  }

  // 判定与提示同源：优先选择与当前已输入前缀相符的第一个码，否则退回主码。
  std::wstring bestAux(const std::wstring& typed) const {
    for (const std::wstring& code : aux)
      if (code.compare(0, typed.size(), typed) == 0) return code;
    return auxCode();
  }

  std::wstring bestDp(const std::wstring& typed) const {
    for (const std::wstring& code : dp)
      if (code.compare(0, typed.size(), typed) == 0) return code;
    return dpCode();
  }

  std::vector<std::wstring> dpAlts() const {
    return dp.size() > 1 ? std::vector<std::wstring>(dp.begin() + 1, dp.end())
                         : std::vector<std::wstring>();
  }

  bool accept(const std::wstring& typed, bool aux_mode) const {
    if (aux_mode) {
      for (const std::wstring& code : aux)
        if (code == typed) return true;
      return false;
    }
    for (const std::wstring& code : dp)
      if (code == typed) return true;
    return false;
  }

  bool prefixOk(const std::wstring& typed, bool aux_mode) const {
    const std::vector<std::wstring>& codes = aux_mode ? aux : dp;
    for (const std::wstring& code : codes)
      if (code.size() >= typed.size() && code.compare(0, typed.size(), typed) == 0)
        return true;
    return false;
  }
};

class PracticeRepository {
 public:
  bool Load(const std::wstring& data_dir,
            const std::wstring& scheme_id,
            const std::wstring& aux_id,
            const std::wstring& pinyin_override = L"") {
    entries_.clear();
    error_.clear();
    const std::wstring dir = data_dir;
    std::vector<std::wstring> lines;

    // 1) 字频表：保持 zh_core 顺序作为「按字频」出题顺序。
    struct CoreRow {
      std::wstring hanzi, pinyin, plain;
    };
    std::vector<CoreRow> core;
    if (!ReadUtf8Lines(dir + L"\\core.tsv", &lines)) {
      error_ = L"缺少题库文件：" + dir + L"\\core.tsv";
      return false;
    }
    for (size_t i = 0; i < lines.size(); ++i) {
      if (lines[i].empty()) continue;
      const std::vector<std::wstring> f = SplitFields(lines[i]);
      if (i == 0 && !f.empty() && f[0] == L"hanzi") continue;
      if (f.size() < 3) continue;
      if (f[0].empty() || f[2].empty()) continue;
      core.push_back(CoreRow{f[0], f[1], f[2]});
    }

    // 2) 双拼码表。
    std::vector<std::wstring> dp_lines;
    if (!ReadUtf8Lines(dir + L"\\dp\\" + scheme_id + L".tsv", &dp_lines)) {
      error_ = L"缺少双拼码表：" + scheme_id;
      return false;
    }
    std::vector<std::pair<std::wstring, std::vector<std::wstring>>> dp_rows;
    for (size_t i = 0; i < dp_lines.size(); ++i) {
      if (dp_lines[i].empty()) continue;
      const std::vector<std::wstring> f = SplitFields(dp_lines[i]);
      if (i == 0 && !f.empty() && f[0] == L"key") continue;
      if (f.size() < 2) continue;
      std::vector<std::wstring> codes;
      for (const std::wstring& code : SplitCodes(f[1])) {
        if (code.size() == 2) codes.push_back(code);
      }
      if (!codes.empty()) dp_rows.emplace_back(f[0], std::move(codes));
    }

    // 3) 辅码码表（始终加载，双拼模式下也可在面板里即时切到辅码）。
    std::vector<std::pair<std::wstring, std::vector<std::wstring>>> aux_rows;
    if (!aux_id.empty()) {
      if (!ReadUtf8Lines(dir + L"\\auxcodes\\" + aux_id + L".tsv", &lines)) {
        error_ = L"缺少辅码码表：" + aux_id;
        return false;
      }
      for (size_t i = 0; i < lines.size(); ++i) {
        if (lines[i].empty()) continue;
        const std::vector<std::wstring> f = SplitFields(lines[i]);
        if (i == 0 && !f.empty() && f[0] == L"key") continue;
        if (f.size() < 2) continue;
        std::vector<std::wstring> codes = SplitCodes(f[1]);
        if (!codes.empty()) aux_rows.emplace_back(f[0], std::move(codes));
      }
    }

    // 4) 拆分表（可缺失；缺省时提示里显示「—」）。
    std::vector<std::pair<std::wstring, std::wstring>> split_rows;
    if (!aux_id.empty()) {
      std::vector<std::wstring> split_lines;
      if (ReadUtf8Lines(dir + L"\\splits\\" + aux_id + L".tsv", &split_lines)) {
        for (size_t i = 0; i < split_lines.size(); ++i) {
          if (split_lines[i].empty()) continue;
          const std::vector<std::wstring> f = SplitFields(split_lines[i]);
          if (i == 0 && !f.empty() && f[0] == L"hanzi") continue;
          if (f.size() < 2 || f[0].empty() || f[1].empty()) continue;
          split_rows.emplace_back(f[0], f[1]);
        }
      }
    }

    // 线性扫描足够（2000 行）；保持文件内原始顺序，重复 key 取第一个。
    std::vector<PracticeEntry> assembled;
    assembled.reserve(core.size());
    for (const CoreRow& row : core) {
      if (!pinyin_override.empty() && row.plain != pinyin_override) continue;
      const std::wstring key = row.hanzi + L"|" + row.plain;
      std::vector<std::wstring> dp;
      for (const auto& kv : dp_rows) {
        if (kv.first == key) {
          dp = kv.second;
          break;
        }
      }
      if (dp.empty()) continue;
      std::vector<std::wstring> aux;
      for (const auto& kv : aux_rows) {
        if (kv.first == key) {
          aux = kv.second;
          break;
        }
      }
      PracticeEntry entry;
      entry.hanzi = row.hanzi;
      entry.pinyin = row.pinyin;
      entry.plain = row.plain;
      entry.dp = std::move(dp);
      entry.aux = std::move(aux);
      for (const auto& kv : split_rows) {
        if (kv.first == row.hanzi) {
          entry.split = kv.second;
          break;
        }
      }
      assembled.push_back(std::move(entry));
    }
    if (assembled.empty()) {
      error_ = L"题目为空：方案 " + scheme_id;
      return false;
    }
    entries_ = std::move(assembled);
    return true;
  }

  const std::vector<PracticeEntry>& Entries() const { return entries_; }
  const std::vector<PracticeEntry>& entries() const { return entries_; }
  const std::wstring& Error() const { return error_; }
  bool Ok() const { return !entries_.empty(); }

 private:
  std::vector<PracticeEntry> entries_;
  std::wstring error_;
};

// ---------------------------------------------------------------- 会话

class PracticeSession {
 public:
  enum class State { Empty, Typing, Correct, Wrong };

  PracticeSession() = default;

  PracticeSession(std::vector<PracticeEntry> entries,
                  bool need_aux,
                  const std::wstring& order,
                  uint32_t seed = 0)
      : entries_(std::move(entries)),
        aux_mode_(need_aux),
        order_(order == kOrderRandom ? kOrderRandom : kOrderFreq),
        rng_(seed ? seed : std::random_device{}()) {
    Next();
  }

  void Next() {
    if (entries_.empty()) {
      state_ = State::Empty;
      entry_ = nullptr;
      return;
    }
    if (order_ == kOrderFreq) {
      index_ = static_cast<int>(seq_cursor_ % entries_.size());
      ++seq_cursor_;
    } else {
      std::uniform_int_distribution<size_t> dist(0, entries_.size() - 1);
      index_ = static_cast<int>(dist(rng_));
    }
    entry_ = &entries_[static_cast<size_t>(index_)];
    typed_.clear();
    state_ = State::Typing;
    ++total_;
  }

  void SetAuxMode(bool aux) {
    if (aux_mode_ == aux) return;
    aux_mode_ = aux;
    ResetTyping();
  }

  // 无条件同步（对应 Android forceAuxMode：不做「值相同就返回」短路）。
  void ForceAuxMode(bool aux) {
    aux_mode_ = aux;
    ResetTyping();
  }

  void ResetTyping() {
    typed_.clear();
    state_ = entry_ ? State::Typing : State::Empty;
  }

  // 收一个字母；返回是否被消费（非 a-z 返回 false）。
  bool Input(wchar_t ch) {
    const PracticeEntry* e = entry_;
    if (!e) return false;
    wchar_t c = ch;
    if (c >= L'A' && c <= L'Z') c = static_cast<wchar_t>(c - L'A' + L'a');
    if (c < L'a' || c > L'z') return false;
    if (typed_.size() >= 2) return true;
    typed_.push_back(c);
    if (e->accept(typed_, aux_mode_)) {
      state_ = State::Correct;
      ++correct_;  // 与 Android 一致：每次落入 accept 分支都计数
    } else if (e->prefixOk(typed_, aux_mode_)) {
      state_ = State::Typing;
    } else {
      state_ = State::Wrong;
    }
    return true;
  }

  // 退格只删练习输入；返回是否真的删了字符（门控会无条件消费 Backspace）。
  bool Backspace() {
    if (typed_.empty()) return false;
    typed_.pop_back();
    const PracticeEntry* e = entry_;
    if (!e) {
      state_ = State::Empty;
    } else if (typed_.empty()) {
      state_ = State::Typing;
    } else if (e->accept(typed_, aux_mode_)) {
      state_ = State::Correct;
    } else if (e->prefixOk(typed_, aux_mode_)) {
      state_ = State::Typing;
    } else {
      state_ = State::Wrong;
    }
    return true;
  }

  void ToggleHint() { hint_on_ = !hint_on_; }
  void SetHintOn(bool on) { hint_on_ = on; }

  // 逐位状态：0 未输入 / 1 正确 / 2 错误。
  int CharState(int pos) const {
    const PracticeEntry* e = entry_;
    if (!e) return 0;
    const std::wstring want = aux_mode_ ? e->bestAux(typed_) : e->bestDp(typed_);
    if (pos < 0 || static_cast<size_t>(pos) >= typed_.size()) return 0;
    const size_t at = static_cast<size_t>(pos);
    return (at < want.size() && typed_[at] == want[at]) ? 1 : 2;
  }

  void SetOrder(const std::wstring& order) {
    order_ = order == kOrderRandom ? kOrderRandom : kOrderFreq;
  }

  std::wstring WantedCode() const {
    const PracticeEntry* e = entry_;
    if (!e) return L"";
    return aux_mode_ ? e->bestAux(typed_) : e->bestDp(typed_);
  }

  std::vector<std::wstring> AltCodes() const {
    const PracticeEntry* e = entry_;
    if (!e || aux_mode_) return std::vector<std::wstring>();
    return e->dpAlts();
  }

  std::vector<std::wstring> AllAuxCodes() const {
    const PracticeEntry* e = entry_;
    return e ? e->aux : std::vector<std::wstring>();
  }

  const PracticeEntry* Entry() const { return entry_; }
  const std::vector<PracticeEntry>& Entries() const { return entries_; }
  int Index() const { return index_; }
  const std::wstring& Typed() const { return typed_; }
  State GetState() const { return state_; }
  bool HintOn() const { return hint_on_; }
  bool AuxMode() const { return aux_mode_; }
  const std::wstring& Order() const { return order_; }
  int Total() const { return total_; }
  int Correct() const { return correct_; }
  bool IsEmpty() const { return entries_.empty(); }
  int ExpectLength() const { return entry_ ? 2 : 0; }

 private:
  std::vector<PracticeEntry> entries_;
  const PracticeEntry* entry_ = nullptr;
  bool aux_mode_ = false;
  std::wstring order_ = L"freq";
  std::mt19937 rng_{std::random_device{}()};
  size_t seq_cursor_ = 0;
  int index_ = -1;
  std::wstring typed_;
  State state_ = State::Empty;
  bool hint_on_ = false;
  int total_ = 0;
  int correct_ = 0;
};

// ---------------------------------------------------------------- 按键门控

// RimeWithWeasel 的 ProcessKeyEvent 只负责把「字母 / 退格 / 空格 / 回车」的
// 按下事件映射到这里；真正的消费者是 WeaselServer 里的练习面板（通过
// RegisterPracticeKeySink 注册）。只有面板可见且练习开启时才会消费。
enum PracticeKeySpecial {
  kPracticeKeyNone = 0,
  kPracticeKeyBackspace = 1,
  kPracticeKeySpace = 2,
  kPracticeKeyEnter = 3,
};

using PracticeKeySink = bool (*)(wchar_t letter, int special);

inline PracticeKeySink& PracticeKeySinkSlot() {
  static PracticeKeySink sink = nullptr;
  return sink;
}

inline void SetPracticeKeySink(PracticeKeySink sink) {
  PracticeKeySinkSlot() = sink;
}

inline PracticeKeySink GetPracticeKeySink() { return PracticeKeySinkSlot(); }

inline std::atomic<bool>& PracticeGateActiveFlag() {
  static std::atomic<bool> active(false);
  return active;
}

inline void SetPracticeGateActive(bool active) {
  PracticeGateActiveFlag().store(active);
}

inline bool PracticeGateActive() { return PracticeGateActiveFlag().load(); }

// 面板打开时置位：RimeWithWeasel 在下一次收到按键时（IPC 线程里安全地）
// 清掉 Rime 残留组合，避免旧候选窗挂在练习面板旁边。
inline std::atomic<bool>& PracticeClearRequestedFlag() {
  static std::atomic<bool> requested(false);
  return requested;
}

inline void RequestPracticeClear() {
  PracticeClearRequestedFlag().store(true);
}

inline bool TakePracticeClearRequest() {
  return PracticeClearRequestedFlag().exchange(false);
}

inline void ResetPracticeGate() {
  PracticeKeySinkSlot() = nullptr;
  PracticeGateActiveFlag().store(false);
  PracticeClearRequestedFlag().store(false);
}

// 调用方已确认是「按下 + 无 Ctrl/Alt/Win 等修饰」的字母/退格/空格/回车。
// 返回 true = 练习消费掉这个按键，调用方不得再交给 Rime / 应用。
inline bool InvokePracticeKeySink(wchar_t letter, int special) {
  if (!PracticeGateActive()) return false;
  PracticeKeySink sink = PracticeKeySinkSlot();
  if (!sink) return false;
  return sink(letter, special);
}

}  // namespace practice
}  // namespace bamboo
}  // namespace weasel
