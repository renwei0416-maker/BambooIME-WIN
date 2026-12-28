#include "BambooGlossary.h"

#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <cwctype>
#include <map>

#include <BambooExtConfig.h>

#ifdef min
#undef min
#endif
#ifdef max
#undef max
#endif

namespace weasel {
namespace bamboo {
namespace {

const wchar_t* kPosNames[] = {L"",       L"n.",     L"v.",     L"adj.",
                              L"adv.",   L"prep.",  L"conj.",  L"pron.",
                              L"num.",   L"interj.", L"part.", L"meas."};
const wchar_t* kLabelNames[] = {
    L"书面", L"口语", L"俚语", L"方言", L"旧",   L"古",   L"敬",
    L"贬",   L"婉",   L"外来", L"喻",   L"直译", L"拟声", L"网络",
    L"构词", L"计算机", L"数学", L"化学", L"物理", L"医学", L"中医",
    L"佛教", L"体育", L"植物", L"地质", L"解剖", L"成语", L"人名",
    L"台湾", L"鸟类"};
const int kStyleMaxId = 15;

template <typename T>
T ReadLE(const uint8_t* p) {
  T v;
  std::memcpy(&v, p, sizeof(T));
  return v;
}

bool ReadFileStamp(const std::wstring& path, ULONGLONG* stamp, size_t* size) {
  WIN32_FILE_ATTRIBUTE_DATA data;
  if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data))
    return false;
  if (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) return false;
  *stamp = (static_cast<ULONGLONG>(data.ftLastWriteTime.dwHighDateTime) << 32) |
           data.ftLastWriteTime.dwLowDateTime;
  *size = static_cast<size_t>(data.nFileSizeLow);
  return true;
}

std::wstring Utf8ToWide(const uint8_t* data, size_t len) {
  if (!data || len == 0) return std::wstring();
  int n = MultiByteToWideChar(CP_UTF8, 0, reinterpret_cast<LPCCH>(data),
                              static_cast<int>(len), NULL, 0);
  if (n <= 0) return std::wstring();
  std::wstring out(static_cast<size_t>(n), L'\0');
  MultiByteToWideChar(CP_UTF8, 0, reinterpret_cast<LPCCH>(data),
                      static_cast<int>(len), &out[0], n);
  return out;
}

std::string WideToUtf8(const std::wstring& text) {
  if (text.empty()) return std::string();
  int n = WideCharToMultiByte(CP_UTF8, 0, text.data(),
                              static_cast<int>(text.size()), NULL, 0, NULL, NULL);
  if (n <= 0) return std::string();
  std::string out(static_cast<size_t>(n), '\0');
  WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                      &out[0], n, NULL, NULL);
  return out;
}

struct Sense {
  std::wstring text;
  uint8_t pos = 0;
  uint8_t label1 = 0;
  uint8_t label2 = 0;
};

// 只读映射一个词库文件。映射只在一次查询期间存活：
// Windows 不允许截断/删除仍被映射的文件（ERROR_USER_MAPPED_FILE / ACCESS_DENIED），
// 设置页下载或导入新词库时若服务端一直握着旧映射，替换就会失败。
// 每次查询重新打开（CreateFileMapping 不读取文件内容，开销可忽略），
// 这样词库替换/删除立即生效，也不会把语言不匹配的文件长期映射住。
struct PackSlot {
  std::wstring path;
  ULONGLONG stamp = 0;
  size_t stampSize = 0;
  HANDLE file = NULL;
  HANDLE mapping = NULL;
  const uint8_t* view = NULL;
  size_t size = 0;
  uint32_t entryCount = 0;
  uint32_t senseCount = 0;
  uint32_t offKeys = 0;
  uint32_t offRecs = 0;
  uint32_t offArena = 0;
  uint32_t arenaSize = 0;

  void Close() {
    if (view) {
      UnmapViewOfFile(view);
      view = NULL;
    }
    if (mapping) {
      CloseHandle(mapping);
      mapping = NULL;
    }
    if (file && file != INVALID_HANDLE_VALUE) CloseHandle(file);
    file = NULL;
    size = 0;
    stamp = 0;
    stampSize = 0;
    entryCount = senseCount = offKeys = offRecs = offArena = arenaSize = 0;
  }
  ~PackSlot() { Close(); }

  bool Open(const std::wstring& p) {
    ULONGLONG s = 0;
    size_t sz = 0;
    Close();
    path = p;
    if (!ReadFileStamp(p, &s, &sz) || sz < 48) return false;
    HANDLE f = CreateFileW(p.c_str(), GENERIC_READ,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (f == INVALID_HANDLE_VALUE) return false;
    HANDLE m = CreateFileMappingW(f, NULL, PAGE_READONLY, 0, 0, NULL);
    if (!m) {
      CloseHandle(f);
      return false;
    }
    const uint8_t* v =
        static_cast<const uint8_t*>(MapViewOfFile(m, FILE_MAP_READ, 0, 0, 0));
    if (!v) {
      CloseHandle(m);
      CloseHandle(f);
      return false;
    }
    file = f;
    mapping = m;
    view = v;
    size = sz;
    stamp = s;
    stampSize = sz;
    if (!Validate()) {
      Close();
      return false;
    }
    return true;
  }

  bool Validate() {
    if (!view || size < 48) return false;
    if (ReadLE<uint32_t>(view + 0) != 0x31454742u) return false;  // BGE1
    const uint16_t version = ReadLE<uint16_t>(view + 4);
    if (version != 1) return false;
    entryCount = ReadLE<uint32_t>(view + 12);
    senseCount = ReadLE<uint32_t>(view + 16);
    offKeys = ReadLE<uint32_t>(view + 20);
    offRecs = ReadLE<uint32_t>(view + 24);
    offArena = ReadLE<uint32_t>(view + 28);
    arenaSize = ReadLE<uint32_t>(view + 32);
    // 防止损坏文件造成越界读。所有偏移都是相对文件起点。
    const uint64_t keysEnd = static_cast<uint64_t>(offKeys) +
                             static_cast<uint64_t>(entryCount) * 12u;
    const uint64_t recsEnd = static_cast<uint64_t>(offRecs) +
                             static_cast<uint64_t>(senseCount) * 10u;
    const uint64_t arenaEnd = static_cast<uint64_t>(offArena) + arenaSize;
    if (keysEnd > size || recsEnd > size || arenaEnd > size) return false;
    return true;
  }

  bool KeyAt(uint32_t i, uint32_t* off, uint16_t* len) const {
    if (!view || i >= entryCount) return false;
    const uint64_t p = static_cast<uint64_t>(offKeys) +
                       static_cast<uint64_t>(i) * 12u;
    if (p + 12 > size) return false;
    const uint32_t koff = ReadLE<uint32_t>(view + p);
    const uint16_t klen = ReadLE<uint16_t>(view + p + 4);
    if (koff > arenaSize || static_cast<uint64_t>(koff) + klen > arenaSize)
      return false;
    *off = koff;
    *len = klen;
    return true;
  }

  std::vector<Sense> Lookup(const std::wstring& word) const {
    std::vector<Sense> out;
    if (!view) return out;
    const std::string target = WideToUtf8(word);
    if (target.empty()) return out;
    int64_t lo = 0;
    int64_t hi = static_cast<int64_t>(entryCount) - 1;
    while (lo <= hi) {
      const uint32_t mid = static_cast<uint32_t>((lo + hi) / 2);
      uint32_t koff = 0;
      uint16_t klen = 0;
      if (!KeyAt(mid, &koff, &klen)) return out;
      const uint8_t* key = view + offArena + koff;
      const size_t n = std::min<size_t>(klen, target.size());
      const int cmp = std::memcmp(key, target.data(), n);
      int diff = cmp;
      if (cmp == 0) diff = static_cast<int>(klen) - static_cast<int>(target.size());
      if (diff == 0) {
        const uint64_t kp = static_cast<uint64_t>(offKeys) +
                            static_cast<uint64_t>(mid) * 12u;
        const uint32_t start = ReadLE<uint32_t>(view + kp + 6);
        const uint16_t count = ReadLE<uint16_t>(view + kp + 10);
        if (start > senseCount || static_cast<uint64_t>(start) + count > senseCount)
          return out;
        for (uint32_t j = 0; j < count; ++j) {
          const uint64_t rp = static_cast<uint64_t>(offRecs) +
                              static_cast<uint64_t>(start + j) * 10u;
          const uint32_t toff = ReadLE<uint32_t>(view + rp);
          const uint16_t tlen = ReadLE<uint16_t>(view + rp + 4);
          if (toff > arenaSize || static_cast<uint64_t>(toff) + tlen > arenaSize)
            continue;
          Sense s;
          s.text = Utf8ToWide(view + offArena + toff, tlen);
          s.pos = view[rp + 6];
          s.label1 = view[rp + 7];
          s.label2 = view[rp + 8];
          out.push_back(std::move(s));
        }
        return out;
      }
      if (diff < 0)
        lo = mid + 1;
      else
        hi = mid - 1;
    }
    return out;
  }
};

bool OpenPack(const std::wstring& language, PackSlot* slot) {
  const std::wstring lang = language == L"ja" ? L"ja" : L"en";
  if (!slot->Open(GlossaryFilePath(lang))) return false;
  const uint32_t want = lang == L"ja" ? 0x00006A61u : 0x00006E65u;
  return slot->size >= 12 && ReadLE<uint32_t>(slot->view + 8) == want;
}

bool IsKana(wchar_t c) {
  return (c >= 0x3041 && c <= 0x3096) || (c >= 0x30A1 && c <= 0x30FA) ||
         c == 0x30FC || c == 0x30FB;
}

std::wstring TrimW(const std::wstring& s) {
  size_t a = 0, b = s.size();
  while (a < b && std::iswspace(s[a])) ++a;
  while (b > a && std::iswspace(s[b - 1])) --b;
  return s.substr(a, b - a);
}

std::wstring TruncateW(const std::wstring& s, int maxChars) {
  if (maxChars <= 0 || static_cast<int>(s.size()) <= maxChars) return s;
  std::wstring out = s.substr(0, static_cast<size_t>(std::max(1, maxChars - 1)));
  while (!out.empty() && std::iswspace(out.back())) out.pop_back();
  out.push_back(0x2026);
  return out;
}

std::wstring CollapseSpaces(const std::wstring& s) {
  std::wstring out;
  out.reserve(s.size());
  bool prevSpace = false;
  for (wchar_t c : s) {
    const bool sp = (c == L' ' || c == L'\t' || c == L'\r' || c == L'\n');
    if (sp) {
      if (!prevSpace && !out.empty()) out.push_back(L' ');
      prevSpace = true;
    } else {
      out.push_back(c);
      prevSpace = false;
    }
  }
  return TrimW(out);
}

std::wstring StripCl(const std::wstring& s) {
  std::wstring out;
  size_t i = 0;
  while (i < s.size()) {
    if (i + 1 < s.size() && s[i] == 0x3014 && s[i + 1] == L'C' && i + 3 < s.size() &&
        s[i + 2] == L'L' && s[i + 3] == L':') {
      size_t end = i + 4;
      while (end < s.size() && s[end] != 0x3015) ++end;
      if (end < s.size()) {
        i = end + 1;
        continue;
      }
    }
    out.push_back(s[i]);
    ++i;
  }
  return out;
}

// 日语释义存成「訳|かな」；按安卓的规则渲染成 開発(かいはつ)する。
std::wstring WithFurigana(const std::wstring& raw) {
  const size_t bar = raw.find(L'|');
  if (bar == std::wstring::npos || bar == 0 || bar + 1 >= raw.size())
    return raw;
  const std::wstring word = TrimW(raw.substr(0, bar));
  const std::wstring reading = TrimW(raw.substr(bar + 1));
  if (word.empty() || reading.empty()) return word;
  size_t k = 0;
  while (k < word.size() && k < reading.size() &&
         word[word.size() - 1 - k] == reading[reading.size() - 1 - k] &&
         IsKana(word[word.size() - 1 - k]))
    ++k;
  const std::wstring head = word.substr(0, word.size() - k);
  const std::wstring kana = reading.substr(0, reading.size() - k);
  if (head.empty()) return word;
  if (kana.empty()) return word + L"(" + reading + L")";
  return head + L"(" + kana + L")" + word.substr(word.size() - k);
}

std::wstring LabelOf(const Sense& s, const GlossaryConfig& cfg) {
  const uint8_t ids[2] = {s.label1, s.label2};
  for (uint8_t id : ids) {
    if (id == 0) continue;
    const bool isStyle = id <= kStyleMaxId;
    if (isStyle && !cfg.show_style) continue;
    if (!isStyle && !cfg.show_domain) continue;
    if (id > sizeof(kLabelNames) / sizeof(kLabelNames[0])) continue;
    return kLabelNames[id - 1];
  }
  return L"";
}

bool IsAsciiLetter(wchar_t c) {
  return (c >= L'A' && c <= L'Z') || (c >= L'a' && c <= L'z');
}
bool IsAsciiWord(wchar_t c) {
  return IsAsciiLetter(c) || (c >= L'0' && c <= L'9') ||
         c == L'\'' || c == 0x2019 || c == L'-';
}

// 把英文正文按“单词”切成可点击片段；词性/标签前缀不参与。正文里的空格与标点永远保留。
void AppendEnglishSpans(const std::wstring& body, std::vector<GlossarySpan>* spans) {
  size_t i = 0;
  while (i < body.size()) {
    if (IsAsciiWord(body[i])) {
      size_t j = i + 1;
      while (j < body.size() && IsAsciiWord(body[j])) ++j;
      std::wstring run = body.substr(i, j - i);
      bool hasLetter = false;
      for (wchar_t c : run) if (IsAsciiLetter(c)) hasLetter = true;
      GlossarySpan sp;
      sp.text = run;
      if (hasLetter && run.size() >= 2) {
        sp.clickable = true;
        sp.commit = run;
      }
      spans->push_back(std::move(sp));
      i = j;
    } else {
      size_t j = i + 1;
      while (j < body.size() && !IsAsciiWord(body[j])) ++j;
      GlossarySpan sp;
      sp.text = body.substr(i, j - i);
      spans->push_back(std::move(sp));
      i = j;
    }
  }
}

// 日语义项在词库里是一条「訳|かな」，也就是一个日文词加整词读音。
// 显示成「食(た)べる」，但点击时只上屏日文写法「食べる」——不能把假名注音
// 一起塞进用户的文档里。没有 `|` 的义项直接显示什么就上屏什么。
void AppendJapaneseSpan(const std::wstring& display,
                        const std::wstring& commit,
                        std::vector<GlossarySpan>* spans) {
  GlossarySpan sp;
  sp.text = display;
  const std::wstring t = TrimW(commit);
  if (!t.empty()) {
    sp.clickable = true;
    sp.commit = t;
  }
  spans->push_back(std::move(sp));
}

// limit：最多取几个义项；maxChars <= 0 表示不截断（展开全文）。
void AppendRowSpans(const std::vector<Sense>& senses, const GlossaryConfig& cfg,
                    int limit, int maxChars, std::vector<GlossarySpan>* spans,
                    bool* truncated) {
  const bool ja = cfg.language == L"ja";
  limit = std::min<int>(static_cast<int>(senses.size()), limit);
  for (int i = 0; i < limit; ++i) {
    const Sense& s = senses[static_cast<size_t>(i)];
    std::wstring body = s.text;
    if (!cfg.show_cl) body = StripCl(body);
    body = CollapseSpaces(body);
    std::wstring jaCommit;
    if (ja) {
      const size_t bar = body.find(L'|');
      if (bar != std::wstring::npos && bar > 0 && bar + 1 < body.size())
        jaCommit = TrimW(body.substr(0, bar));
      if (jaCommit.empty()) jaCommit = TrimW(body);
      body = WithFurigana(body);
    }
    if (maxChars > 0) {
      std::wstring cut = TruncateW(body, maxChars);
      if (cut != body) {
        if (truncated) *truncated = true;
        body = std::move(cut);
      }
    }
    if (body.empty()) continue;
    if (!spans->empty()) {
      GlossarySpan sep;
      sep.text = L"  \uFF5C  ";
      spans->push_back(std::move(sep));
    }
    std::wstring prefix;
    if (cfg.show_pos && s.pos < sizeof(kPosNames) / sizeof(kPosNames[0]) &&
        kPosNames[s.pos][0] != 0) {
      prefix = kPosNames[s.pos];
      prefix += L" ";
    }
    const std::wstring label = LabelOf(s, cfg);
    if (!label.empty()) {
      prefix += 0x300C;  // 「
      prefix += label;
      prefix += 0x300D;  // 」
      prefix += L" ";
    }
    if (!prefix.empty()) {
      GlossarySpan sp;
      sp.text = prefix;
      spans->push_back(std::move(sp));
    }
    if (ja)
      AppendJapaneseSpan(body, jaCommit, spans);
    else
      AppendEnglishSpans(body, spans);
  }
}

std::wstring DefinitionOf(const std::vector<GlossarySpan>& spans) {
  std::wstring out;
  for (const auto& sp : spans) out += sp.text;
  return out;
}

}  // namespace

std::wstring GlossaryDirectory() { return BambooDataRoot() + L"\\glossary"; }

std::wstring GlossaryFilePath(const std::wstring& language) {
  return GlossaryDirectory() + (language == L"ja" ? L"\\ja.bge" : L"\\en.bge");
}

bool GlossaryPackAvailable(const std::wstring& language) {
  PackSlot slot;
  return OpenPack(language, &slot) && slot.entryCount > 0;
}

std::vector<GlossaryRow> BuildGlossaryRows(
    const std::vector<std::wstring>& candidates, int highlighted,
    const GlossaryConfig& cfgIn) {
  std::vector<GlossaryRow> rows;
  if (!cfgIn.enabled || candidates.empty()) return rows;
  GlossaryConfig cfg = cfgIn;
  cfg.Sanitize();
  PackSlot pack;
  if (!OpenPack(cfg.language, &pack)) return rows;
  const int size = static_cast<int>(candidates.size());
  int start = highlighted;
  if (start < 0 || start >= size) start = 0;
  const int end = std::min(size, start + cfg.scan_count);
  const bool hitsOnly = cfg.display_mode == 1;
  const std::wstring tag = cfg.language == L"ja" ? L"JA" : L"EN";
  for (int i = start; i < end && static_cast<int>(rows.size()) < cfg.max_rows; ++i) {
    const std::wstring& candidate = candidates[static_cast<size_t>(i)];
    if (candidate.empty() || candidate.size() > 8) continue;
    const std::vector<Sense> senses = pack.Lookup(candidate);
    if (senses.empty()) {
      if (!hitsOnly) {
        GlossaryRow row;
        row.candidate = candidate;
        row.tag = tag;
        row.hit = false;
        row.candidate_index = i;
        rows.push_back(std::move(row));
      }
      continue;
    }
    GlossaryRow row;
    row.candidate = candidate;
    row.tag = tag;
    row.hit = true;
    row.candidate_index = i;
    bool truncated = static_cast<int>(senses.size()) > cfg.sense_count;
    AppendRowSpans(senses, cfg, cfg.sense_count, cfg.max_chars, &row.spans,
                   &truncated);
    row.definition = DefinitionOf(row.spans);
    if (row.spans.empty()) {
      if (!hitsOnly) {
        row.hit = false;
        rows.push_back(std::move(row));
      }
      continue;
    }
    if (truncated) {
      AppendRowSpans(senses, cfg, static_cast<int>(senses.size()), 0,
                     &row.full_spans, nullptr);
      row.full_definition = DefinitionOf(row.full_spans);
      // 展开后与摘要完全相同（例如多出来的义项本身为空）：不显示展开按钮。
      if (row.full_definition == row.definition) {
        row.full_spans.clear();
        row.full_definition.clear();
        truncated = false;
      }
    }
    row.truncated = truncated;
    rows.push_back(std::move(row));
  }
  return rows;
}

}  // namespace bamboo
}  // namespace weasel
