#pragma once

#include <windows.h>
#include <shlobj.h>

#include <algorithm>
#include <cwctype>
#include <fstream>
#include <string>
#include <utility>
#include <vector>

// BambooIME n50: shared custom-phrase rules.
// The file format and lookup order intentionally match the Android app:
//   <data root>\phrases\custom_phrase.tsv, UTF-8 without BOM, LF only,
//   "text<TAB>code[<TAB>weight]\n".
// Phrase matching is independent of the active Rime schema.  Exact matches
// may be shown alongside the first page of native candidates; prefix matches
// are used only when the native first page is empty.
namespace weasel {
namespace bamboo {

struct PhraseEntry {
  std::wstring text;
  std::wstring code;
  int weight = 0;
  size_t order = 0;
};

// Match the Unicode whitespace set used by the settings centre's char.Trim()
// and char.IsWhiteSpace().  std::iswspace() in the default C locale only
// knows ASCII, so a full-width space in an imported code would otherwise
// survive in the input service but disappear after a round trip through the
// settings UI.
inline bool PhraseIsSpace(wchar_t ch) {
  const unsigned int c = static_cast<unsigned int>(ch);
  return (c >= 0x0009 && c <= 0x000D) || c == 0x0020 || c == 0x0085 ||
         c == 0x00A0 || c == 0x1680 || (c >= 0x2000 && c <= 0x200A) ||
         c == 0x2028 || c == 0x2029 || c == 0x202F || c == 0x205F ||
         c == 0x3000;
}

inline std::wstring PhraseTrim(const std::wstring& value) {
  size_t first = 0;
  size_t last = value.size();
  while (first < last && PhraseIsSpace(value[first])) ++first;
  while (last > first && PhraseIsSpace(value[last - 1])) --last;
  return value.substr(first, last - first);
}

inline std::wstring PhraseLower(const std::wstring& value) {
  if (value.empty()) return value;
  int needed = ::LCMapStringEx(LOCALE_NAME_INVARIANT, LCMAP_LOWERCASE,
                               value.data(), static_cast<int>(value.size()),
                               nullptr, 0, nullptr, nullptr, 0);
  if (needed > 0) {
    std::wstring result(static_cast<size_t>(needed), L'\0');
    int mapped = ::LCMapStringEx(
        LOCALE_NAME_INVARIANT, LCMAP_LOWERCASE, value.data(),
        static_cast<int>(value.size()), &result[0], needed, nullptr, nullptr, 0);
    if (mapped > 0) {
      result.resize(static_cast<size_t>(mapped));
      return result;
    }
  }
  std::wstring fallback = value;
  for (size_t i = 0; i < fallback.size(); ++i)
    fallback[i] = static_cast<wchar_t>(std::towlower(fallback[i]));
  return fallback;
}

inline std::wstring PhraseNormalizeCode(const std::wstring& value) {
  const std::wstring trimmed = PhraseTrim(value);
  const std::wstring lowered = PhraseLower(trimmed);
  std::wstring result;
  result.reserve(lowered.size());
  for (size_t i = 0; i < lowered.size(); ++i) {
    if (!PhraseIsSpace(lowered[i])) result.push_back(lowered[i]);
  }
  return result;
}

inline std::wstring PhraseUtf8ToWide(const std::string& value) {
  if (value.empty()) return std::wstring();
  int count = MultiByteToWideChar(CP_UTF8, 0, value.data(),
                                  static_cast<int>(value.size()), NULL, 0);
  if (count <= 0) return std::wstring();
  std::wstring result(static_cast<size_t>(count), L'\0');
  MultiByteToWideChar(CP_UTF8, 0, value.data(),
                      static_cast<int>(value.size()), &result[0], count);
  return result;
}

inline std::string PhraseWideToUtf8(const std::wstring& value) {
  if (value.empty()) return std::string();
  int count = WideCharToMultiByte(CP_UTF8, 0, value.data(),
                                  static_cast<int>(value.size()), NULL, 0,
                                  NULL, NULL);
  if (count <= 0) return std::string();
  std::string result(static_cast<size_t>(count), '\0');
  WideCharToMultiByte(CP_UTF8, 0, value.data(),
                      static_cast<int>(value.size()), &result[0], count, NULL,
                      NULL);
  return result;
}

inline int PhraseClampWeight(int weight) {
  if (weight < 0) return 0;
  if (weight > 9999) return 9999;
  return weight;
}

inline int PhraseParseWeight(const std::wstring& value) {
  std::wstring s = PhraseTrim(value);
  if (s.empty()) return 0;
  size_t i = 0;
  bool negative = false;
  if (s[i] == L'+' || s[i] == L'-') {
    negative = s[i] == L'-';
    ++i;
  }
  if (i == s.size()) return 0;
  long long number = 0;
  for (; i < s.size(); ++i) {
    if (s[i] < L'0' || s[i] > L'9') return 0;
    number = number * 10 + (s[i] - L'0');
    // Android uses Kotlin's toIntOrNull(): an out-of-range value is not a
    // weight at all and therefore falls back to zero.
    if (number > 2147483647LL) return 0;
  }
  if (negative) number = -number;
  return PhraseClampWeight(static_cast<int>(number));
}

inline bool PhraseParseLine(const std::wstring& raw,
                            std::wstring* text,
                            std::wstring* code,
                            int* weight) {
  size_t delimiter = raw.find(L'\t');
  size_t colon = raw.find(L'\uFF1A');
  if (delimiter == std::wstring::npos ||
      (colon != std::wstring::npos && colon < delimiter))
    delimiter = colon;
  if (delimiter == std::wstring::npos || delimiter == 0 ||
      delimiter + 1 >= raw.size())
    return false;
  std::wstring first = PhraseTrim(raw.substr(0, delimiter));
  size_t third_start = raw.find_first_of(L"\t\uFF1A", delimiter + 1);
  std::wstring second = PhraseTrim(raw.substr(
      delimiter + 1, third_start == std::wstring::npos
                          ? std::wstring::npos
                          : third_start - delimiter - 1));
  std::wstring normalized = PhraseNormalizeCode(second);
  if (first.empty() || normalized.empty()) return false;
  *text = first;
  *code = second;
  *weight = 0;
  if (third_start != std::wstring::npos) {
    size_t third_end = raw.find_first_of(L"\t\uFF1A", third_start + 1);
    std::wstring third = raw.substr(
        third_start + 1, third_end == std::wstring::npos
                             ? std::wstring::npos
                             : third_end - third_start - 1);
    // Kotlin only looks at the third split part; a malformed weight falls back
    // to zero while the phrase itself is still kept.
    *weight = PhraseParseWeight(third);
  }
  return true;
}

inline std::vector<PhraseEntry> PhraseParse(const std::wstring& value) {
  // Android reads the file with Kotlin's lineSequence(), which treats CRLF,
  // lone CR and lone LF as line terminators. Normalise all three before
  // parsing so the C++ store accepts the same external edits as the UI.
  std::wstring input;
  input.reserve(value.size());
  for (size_t i = 0; i < value.size(); ++i) {
    const wchar_t c = value[i];
    if (c == L'\r') {
      input.push_back(L'\n');
      if (i + 1 < value.size() && value[i + 1] == L'\n') ++i;
    } else {
      input.push_back(c);
    }
  }
  if (!input.empty() && input[0] == L'\uFEFF') input.erase(0, 1);
  std::vector<PhraseEntry> entries;
  size_t pos = 0;
  while (pos <= input.size()) {
    size_t end = input.find(L'\n', pos);
    if (end == std::wstring::npos) end = input.size();
    std::wstring line = input.substr(pos, end - pos);
    pos = end + 1;
    std::wstring trimmed = PhraseTrim(line);
    if (trimmed.empty() || trimmed[0] == L'#') {
      if (end == input.size()) break;
      continue;
    }
    std::wstring text;
    std::wstring code;
    int weight = 0;
    // Split the original line, as Android's parseLine does. Trimming first
    // would turn a malformed leading tab into a valid-looking phrase.
    if (PhraseParseLine(line, &text, &code, &weight)) {
      PhraseEntry entry;
      entry.text = text;
      entry.code = PhraseNormalizeCode(code);
      entry.weight = PhraseClampWeight(weight);
      entry.order = entries.size();
      entries.push_back(entry);
    }
    if (end == input.size()) break;
  }
  return entries;
}

inline std::wstring PhraseSerialize(
    const std::vector<PhraseEntry>& entries) {
  std::wstring out;
  for (size_t i = 0; i < entries.size(); ++i) {
    const PhraseEntry& entry = entries[i];
    const std::wstring text = PhraseTrim(entry.text);
    const std::wstring code = PhraseNormalizeCode(entry.code);
    if (text.empty() || code.empty()) continue;
    out.append(text);
    out.push_back(L'\t');
    out.append(code);
    const int weight = PhraseClampWeight(entry.weight);
    if (weight != 0) {
      out.push_back(L'\t');
      out.append(std::to_wstring(weight));
    }
    out.push_back(L'\n');
  }
  return out;
}

inline std::wstring PhraseResolveRoot(const std::wstring& env_root,
                                      const std::wstring& registry_root,
                                      const std::wstring& appdata_root) {
  std::wstring root = env_root;
  if (root.empty()) root = registry_root;
  if (root.empty() && !appdata_root.empty())
    root = appdata_root + L"\\BambooIME";
  while (!root.empty() &&
         (root[root.size() - 1] == L'\\' || root[root.size() - 1] == L'/'))
    root.pop_back();
  return root;
}

inline std::wstring PhraseStorePath() {
  std::wstring env_root, registry_root, appdata_root;
  wchar_t buffer[32768];
  DWORD n = GetEnvironmentVariableW(L"BAMBOOIME_ROOT", buffer, 32768);
  if (n > 0 && n < 32767) env_root.assign(buffer, n);
  if (env_root.empty()) {
    HKEY key = NULL;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\BambooIME", 0, KEY_READ,
                      &key) == ERROR_SUCCESS) {
      DWORD type = 0;
      DWORD bytes = sizeof(buffer);
      if (RegQueryValueExW(key, L"BambooRoot", NULL, &type,
                           reinterpret_cast<LPBYTE>(buffer), &bytes) ==
               ERROR_SUCCESS &&
          (type == REG_SZ || type == REG_EXPAND_SZ) && bytes >= sizeof(wchar_t)) {
        registry_root.assign(buffer, bytes / sizeof(wchar_t));
        while (!registry_root.empty() &&
               registry_root[registry_root.size() - 1] == L'\0')
          registry_root.pop_back();
      }
      RegCloseKey(key);
    }
  }
  if (env_root.empty() && registry_root.empty()) {
    wchar_t appdata[MAX_PATH];
    DWORD app_n = GetEnvironmentVariableW(L"APPDATA", appdata, MAX_PATH);
    if (app_n > 0 && app_n < MAX_PATH)
      appdata_root.assign(appdata, app_n);
    else if (SUCCEEDED(SHGetFolderPathW(NULL, CSIDL_APPDATA, NULL, 0, buffer)))
      appdata_root.assign(buffer);
  }
  return PhraseResolveRoot(env_root, registry_root, appdata_root) +
         L"\\phrases\\custom_phrase.tsv";
}

struct PhraseHit {
  std::wstring text;
  std::wstring code;
  int weight = 0;
  size_t order = 0;
};

// File-backed store with mtime/size cache.  The settings center is the sole
// writer; the input service re-reads on the next key after a save.
class PhraseStore {
 public:
  explicit PhraseStore(const std::wstring& path = std::wstring())
      : path_(path.empty() ? PhraseStorePath() : path) {}

  const std::vector<PhraseEntry>& Entries() {
    Refresh();
    return entries_;
  }

  std::vector<PhraseHit> Lookup(const std::wstring& raw_code,
                                bool prefix) {
    Refresh();
    std::vector<PhraseHit> hits;
    std::wstring code = PhraseNormalizeCode(raw_code);
    if (code.empty()) return hits;
    if (!prefix) {
      for (size_t i = 0; i < entries_.size(); ++i) {
        if (entries_[i].code == code) hits.push_back(ToHit(entries_[i]));
      }
      std::stable_sort(hits.begin(), hits.end(), [](const PhraseHit& a,
                                                     const PhraseHit& b) {
        return a.weight > b.weight;
      });
      return hits;
    }
    if (code.size() < 2) return hits;
    std::vector<const PhraseEntry*> by_code;
    by_code.reserve(entries_.size());
    for (size_t i = 0; i < entries_.size(); ++i)
      by_code.push_back(&entries_[i]);
    std::stable_sort(by_code.begin(), by_code.end(),
                     [](const PhraseEntry* a, const PhraseEntry* b) {
                       if (a->code != b->code) return a->code < b->code;
                       return a->order < b->order;
                     });
    std::vector<const PhraseEntry*> gathered;
    for (size_t i = 0; i < by_code.size() && gathered.size() < 2000; ++i) {
      if (by_code[i]->code.compare(0, code.size(), code) == 0)
        gathered.push_back(by_code[i]);
    }
    std::stable_sort(gathered.begin(), gathered.end(),
                     [&code](const PhraseEntry* a, const PhraseEntry* b) {
                       bool ae = a->code == code;
                       bool be = b->code == code;
                       if (ae != be) return ae;
                       if (a->weight != b->weight) return a->weight > b->weight;
                       if (a->code.size() != b->code.size())
                         return a->code.size() < b->code.size();
                       return a->order < b->order;
                     });
    for (size_t i = 0; i < gathered.size() && i < 9; ++i)
      hits.push_back(ToHit(*gathered[i]));
    return hits;
  }

  void Invalidate() { loaded_ = false; }

 private:
  static PhraseHit ToHit(const PhraseEntry& entry) {
    PhraseHit hit;
    hit.text = entry.text;
    hit.code = entry.code;
    hit.weight = entry.weight;
    hit.order = entry.order;
    return hit;
  }

  void Refresh() {
    WIN32_FILE_ATTRIBUTE_DATA data = {};
    if (!GetFileAttributesExW(path_.c_str(), GetFileExInfoStandard, &data)) {
      if (!loaded_ || !entries_.empty()) entries_.clear();
      loaded_ = true;
      stamp_high_ = stamp_low_ = 0;
      size_high_ = size_low_ = 0;
      return;
    }
    if (loaded_ && data.ftLastWriteTime.dwHighDateTime == stamp_high_ &&
        data.ftLastWriteTime.dwLowDateTime == stamp_low_ &&
        data.nFileSizeHigh == size_high_ && data.nFileSizeLow == size_low_)
      return;
    std::ifstream file(path_.c_str(), std::ios::binary);
    if (!file) return;
    std::string bytes((std::istreambuf_iterator<char>(file)),
                      std::istreambuf_iterator<char>());
    entries_ = PhraseParse(PhraseUtf8ToWide(bytes));
    loaded_ = true;
    stamp_high_ = data.ftLastWriteTime.dwHighDateTime;
    stamp_low_ = data.ftLastWriteTime.dwLowDateTime;
    size_high_ = data.nFileSizeHigh;
    size_low_ = data.nFileSizeLow;
  }

  std::wstring path_;
  std::vector<PhraseEntry> entries_;
  bool loaded_ = false;
  DWORD stamp_high_ = 0;
  DWORD stamp_low_ = 0;
  DWORD size_high_ = 0;
  DWORD size_low_ = 0;
};

}  // namespace bamboo
}  // namespace weasel
