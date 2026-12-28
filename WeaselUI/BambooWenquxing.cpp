#include "BambooWenquxing.h"

#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <cwctype>
#include <utility>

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

// GetModuleHandleExW(FROM_ADDRESS) 用于定位当前 DLL 的地址锚点。
const wchar_t kModuleAnchor = L'\0';

template <typename T>
T ReadLE(const uint8_t* p) {
  T v;
  std::memcpy(&v, p, sizeof(T));
  return v;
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

uint32_t Fnv1a32(const std::string& bytes) {
  uint32_t hash = 0x811C9DC5u;
  for (size_t i = 0; i < bytes.size(); ++i) {
    hash ^= static_cast<uint8_t>(bytes[i]);
    hash *= 0x01000193u;
  }
  return hash;
}

std::wstring TrimW(const std::wstring& s) {
  size_t a = 0, b = s.size();
  while (a < b && std::iswspace(s[a])) ++a;
  while (b > a && std::iswspace(s[b - 1])) --b;
  return s.substr(a, b - a);
}

std::wstring LowerW(std::wstring s) {
  for (size_t i = 0; i < s.size(); ++i)
    if (s[i] >= L'A' && s[i] <= L'Z') s[i] = static_cast<wchar_t>(s[i] - L'A' + L'a');
  return s;
}

std::wstring FileStem(const std::wstring& path) {
  size_t slash = path.find_last_of(L"\\/");
  std::wstring name = slash == std::wstring::npos ? path : path.substr(slash + 1);
  size_t dot = name.rfind(L'.');
  if (dot != std::wstring::npos) name.resize(dot);
  return LowerW(name);
}

bool FileExists(const std::wstring& path) {
  WIN32_FILE_ATTRIBUTE_DATA d;
  if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &d)) return false;
  return (d.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

bool DirExists(const std::wstring& path) {
  const DWORD attrs = GetFileAttributesW(path.c_str());
  return attrs != INVALID_FILE_ATTRIBUTES &&
         (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
}

// 安装器把 InstallDir 写在 32 位注册表视图（HKLM\Software\WOW6432Node\BambooIME）。
// 64 位宿主读取该视图时需要显式指定 KEY_WOW64_32KEY；32 位进程默认即该视图。
std::wstring InstallDirFromRegistry(REGSAM view) {
  HKEY key = NULL;
  if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"Software\\BambooIME", 0,
                    KEY_READ | view, &key) != ERROR_SUCCESS)
    return std::wstring();
  DWORD type = 0;
  DWORD size = 0;
  if (RegQueryValueExW(key, L"InstallDir", NULL, &type, NULL, &size) !=
          ERROR_SUCCESS ||
      (type != REG_SZ && type != REG_EXPAND_SZ) || size == 0) {
    RegCloseKey(key);
    return std::wstring();
  }
  std::wstring buf(size / sizeof(wchar_t) + 1, L'\0');
  const LONG rc = RegQueryValueExW(key, L"InstallDir", NULL, &type,
                                   reinterpret_cast<LPBYTE>(&buf[0]), &size);
  RegCloseKey(key);
  if (rc != ERROR_SUCCESS) return std::wstring();
  size_t chars = size / sizeof(wchar_t);
  while (chars > 0 && buf[chars - 1] == L'\0') --chars;
  return TrimW(buf.substr(0, chars));
}

std::wstring ModuleDirectory(const void* address) {
  if (!address) return std::wstring();
  HMODULE module = NULL;
  if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                              GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                          reinterpret_cast<LPCWSTR>(address), &module) ||
      !module)
    return std::wstring();
  wchar_t buf[32768];
  const DWORD len = GetModuleFileNameW(module, buf, 32768);
  if (len == 0 || len >= 32768) return std::wstring();
  std::wstring path(buf, len);
  const size_t slash = path.find_last_of(L"\\/");
  return slash == std::wstring::npos ? std::wstring() : path.substr(0, slash);
}

// 只读映射一个 .bwx 包；只在一批查询期间存活，查询结束即解除映射，
// 这样用户删除/替换词包不会被长期映射住。
struct BwxPack {
  HANDLE file = NULL;
  HANDLE mapping = NULL;
  const uint8_t* view = NULL;
  size_t size = 0;
  uint32_t keyCount = 0;
  uint32_t recCount = 0;
  uint32_t contentCount = 0;
  uint32_t arenaSize = 0;
  uint32_t hashCap = 0;
  uint32_t offHash = 0;
  uint32_t offKeys = 0;
  uint32_t offRecs = 0;
  uint32_t offContents = 0;
  uint32_t offArena = 0;
  std::wstring title;
  std::wstring id;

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
  }
  BwxPack() = default;
  BwxPack(const BwxPack&) = delete;
  BwxPack& operator=(const BwxPack&) = delete;
  BwxPack(BwxPack&& other) noexcept { TakeFrom(other); }
  BwxPack& operator=(BwxPack&& other) noexcept {
    if (this != &other) {
      Close();
      TakeFrom(other);
    }
    return *this;
  }
  ~BwxPack() { Close(); }

  // 转移映射句柄的所有权，来源对象置空后才能安全析构。
  void TakeFrom(BwxPack& other) {
    file = other.file;
    mapping = other.mapping;
    view = other.view;
    size = other.size;
    keyCount = other.keyCount;
    recCount = other.recCount;
    contentCount = other.contentCount;
    arenaSize = other.arenaSize;
    hashCap = other.hashCap;
    offHash = other.offHash;
    offKeys = other.offKeys;
    offRecs = other.offRecs;
    offContents = other.offContents;
    offArena = other.offArena;
    titleLen_ = other.titleLen_;
    title = std::move(other.title);
    id = std::move(other.id);
    other.file = NULL;
    other.mapping = NULL;
    other.view = NULL;
    other.size = 0;
    other.keyCount = 0;
    other.recCount = 0;
    other.contentCount = 0;
    other.arenaSize = 0;
    other.hashCap = 0;
    other.offHash = 0;
    other.offKeys = 0;
    other.offRecs = 0;
    other.offContents = 0;
    other.offArena = 0;
    other.titleLen_ = 0;
    other.title.clear();
    other.id.clear();
  }

  bool Open(const std::wstring& path, const std::wstring& packId) {
    Close();
    id = packId;
    WIN32_FILE_ATTRIBUTE_DATA d;
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &d)) return false;
    if (d.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) return false;
    const uint64_t sz = (static_cast<uint64_t>(d.nFileSizeHigh) << 32) | d.nFileSizeLow;
    if (sz < 48 || sz > 0x7fffffffu) return false;
    HANDLE f = CreateFileW(path.c_str(), GENERIC_READ,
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
    size = static_cast<size_t>(sz);
    if (!Validate()) {
      Close();
      return false;
    }
    if (!titleLen_) title = id;
    return true;
  }

  uint32_t titleLen_ = 0;

  bool Validate() {
    if (!view || size < 48) return false;
    if (std::memcmp(view, "BWX1", 4) != 0) return false;
    const uint16_t version = ReadLE<uint16_t>(view + 4);
    if (version != 1) return false;
    titleLen_ = ReadLE<uint16_t>(view + 6);
    keyCount = ReadLE<uint32_t>(view + 8);
    recCount = ReadLE<uint32_t>(view + 12);
    contentCount = ReadLE<uint32_t>(view + 16);
    arenaSize = ReadLE<uint32_t>(view + 20);
    hashCap = ReadLE<uint32_t>(view + 24);
    offHash = ReadLE<uint32_t>(view + 28);
    offKeys = ReadLE<uint32_t>(view + 32);
    offRecs = ReadLE<uint32_t>(view + 36);
    offContents = ReadLE<uint32_t>(view + 40);
    offArena = ReadLE<uint32_t>(view + 44);
    if (keyCount == 0 || hashCap == 0) return false;
    if ((hashCap & (hashCap - 1)) != 0) return false;
    const uint64_t hashEnd = static_cast<uint64_t>(offHash) +
                             static_cast<uint64_t>(hashCap) * 4u;
    const uint64_t keysEnd = static_cast<uint64_t>(offKeys) +
                             static_cast<uint64_t>(keyCount) * 12u;
    const uint64_t recsEnd = static_cast<uint64_t>(offRecs) +
                             static_cast<uint64_t>(recCount) * 4u;
    const uint64_t contentsEnd = static_cast<uint64_t>(offContents) +
                                 static_cast<uint64_t>(contentCount) * 8u;
    const uint64_t arenaEnd = static_cast<uint64_t>(offArena) + arenaSize;
    if (hashEnd > size || keysEnd > size || recsEnd > size ||
        contentsEnd > size || arenaEnd > size)
      return false;
    if (titleLen_ > arenaSize) return false;
    if (titleLen_ > 0) {
      std::wstring t = Utf8ToWide(view + offArena, titleLen_);
      if (!t.empty()) title = t;
    }
    return true;
  }

  bool KeyText(uint32_t kid, std::wstring* out) const {
    if (kid >= keyCount) return false;
    const uint64_t row = static_cast<uint64_t>(offKeys) +
                         static_cast<uint64_t>(kid) * 12u;
    const uint32_t off = ReadLE<uint32_t>(view + row);
    const uint16_t len = ReadLE<uint16_t>(view + row + 4);
    if (off > arenaSize || static_cast<uint64_t>(off) + len > arenaSize)
      return false;
    *out = Utf8ToWide(view + offArena + off, len);
    return true;
  }

  bool ContentText(uint32_t cid, std::wstring* out) const {
    if (cid >= contentCount) return false;
    const uint64_t row = static_cast<uint64_t>(offContents) +
                         static_cast<uint64_t>(cid) * 8u;
    const uint32_t off = ReadLE<uint32_t>(view + row);
    const uint32_t len = ReadLE<uint32_t>(view + row + 4);
    if (off > arenaSize || static_cast<uint64_t>(off) + len > arenaSize)
      return false;
    *out = Utf8ToWide(view + offArena + off, len);
    return true;
  }

  // 返回 (type, text)；type: 1=KEY 2=SEG 3=FULL。
  void Lookup(const std::wstring& key, std::vector<std::pair<int, std::wstring>>* hits) const {
    if (!view) return;
    const std::string target = WideToUtf8(key);
    if (target.empty()) return;
    const uint32_t mask = hashCap - 1;
    uint32_t slot = Fnv1a32(target) & mask;
    for (uint32_t probe = 0; probe < hashCap; ++probe) {
      const uint64_t hp = static_cast<uint64_t>(offHash) +
                          static_cast<uint64_t>(slot) * 4u;
      const int32_t value = ReadLE<int32_t>(view + hp);
      if (value == 0) return;
      const uint32_t kid = static_cast<uint32_t>(value - 1);
      if (kid < keyCount) {
        const uint64_t row = static_cast<uint64_t>(offKeys) +
                             static_cast<uint64_t>(kid) * 12u;
        const uint32_t off = ReadLE<uint32_t>(view + row);
        const uint16_t len = ReadLE<uint16_t>(view + row + 4);
        if (off <= arenaSize && static_cast<uint64_t>(off) + len <= arenaSize &&
            len == target.size() &&
            std::memcmp(view + offArena + off, target.data(), len) == 0) {
          const uint16_t rcount = ReadLE<uint16_t>(view + row + 6);
          const uint32_t rstart = ReadLE<uint32_t>(view + row + 8);
          if (static_cast<uint64_t>(rstart) + rcount > recCount) return;
          for (uint32_t i = 0; i < rcount; ++i) {
            const uint64_t rp = static_cast<uint64_t>(offRecs) +
                                static_cast<uint64_t>(rstart + i) * 4u;
            const uint32_t packed = ReadLE<uint32_t>(view + rp);
            const int type = static_cast<int>(packed >> 30);
            const uint32_t cid = packed & 0x3fffffffu;
            std::wstring text;
            if (type == 3) {
              if (!KeyText(cid, &text)) continue;
            } else {
              if (!ContentText(cid, &text)) continue;
            }
            hits->push_back(std::make_pair(type, std::move(text)));
          }
          return;
        }
      }
      slot = (slot + 1) & mask;
    }
  }
};

bool IsValidPackId(const std::wstring& id) {
  if (id.empty() || id.size() > 48) return false;
  for (size_t i = 0; i < id.size(); ++i) {
    const wchar_t c = id[i];
    const bool ok = (c >= L'a' && c <= L'z') || (c >= L'0' && c <= L'9') ||
                    c == L'_' || c == L'-';
    if (!ok) return false;
  }
  return true;
}

std::vector<std::wstring> EnabledPackIds(const std::wstring& value) {
  std::vector<std::wstring> out;
  size_t start = 0;
  while (start <= value.size()) {
    size_t comma = value.find(L',', start);
    if (comma == std::wstring::npos) comma = value.size();
    std::wstring id = LowerW(TrimW(value.substr(start, comma - start)));
    if (IsValidPackId(id) &&
        std::find(out.begin(), out.end(), id) == out.end())
      out.push_back(id);
    start = comma + 1;
    if (comma == value.size()) break;
  }
  return out;
}

std::wstring ResolvePackPath(const std::wstring& id) {
  std::wstring user = WenquxingUserDirectory() + L"\\" + id + L".bwx";
  if (FileExists(user)) return user;
  std::wstring builtin = WenquxingBuiltinDirectory() + L"\\" + id + L".bwx";
  if (FileExists(builtin)) return builtin;
  return std::wstring();
}

}  // namespace

void WenquxingConfig::Sanitize() {
  std::wstring cleaned;
  const std::vector<std::wstring> ids = EnabledPackIds(enabled_packs);
  for (size_t i = 0; i < ids.size(); ++i) {
    if (!cleaned.empty()) cleaned += L",";
    cleaned += ids[i];
  }
  enabled_packs = cleaned;
  if (max_rows < 1) max_rows = 1;
  if (max_rows > 6) max_rows = 6;
  if (max_chars < 4) max_chars = 4;
  if (max_chars > 100) max_chars = 100;
  if (min_title_len < 1) min_title_len = 1;
  if (min_title_len > 8) min_title_len = 8;
  if (min_seg_len < 1) min_seg_len = 1;
  if (min_seg_len > 8) min_seg_len = 8;
  if (font_size < 10) font_size = 10;
  if (font_size > 24) font_size = 24;
  if (min_width < 220) min_width = 220;
  if (min_width > 1200) min_width = 1200;
  if (max_width < min_width) max_width = min_width;
  if (max_width > 1600) max_width = 1600;
  if (!background.empty()) {
    bool ok = background.size() == 7 && background[0] == L'#';
    for (size_t i = 1; ok && i < background.size(); ++i) {
      const wchar_t c = background[i];
      ok = (c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') ||
           (c >= L'A' && c <= L'F');
    }
    if (!ok) background.clear();
  }
}

std::wstring WenquxingUserDirectory() {
  return BambooDataRoot() + L"\\wenquxing";
}

std::wstring WenquxingBuiltinDirectory() {
  wchar_t buf[32768];
  DWORD n = GetEnvironmentVariableW(L"BAMBOOIME_WENQUXING_BUILTIN", buf, 32768);
  if (n > 0 && n < 32768) {
    const std::wstring v = TrimW(std::wstring(buf, n));
    if (!v.empty()) return FullPathOf(v);
  }
  // 候选窗 UI 运行在 TSF 宿主进程内，进程主模块（GetModuleFileNameW(NULL)）
  // 是宿主应用而非安装目录；安装位置以注册表 InstallDir 为准。
  const REGSAM views[2] = {KEY_WOW64_32KEY, KEY_WOW64_64KEY};
  for (int i = 0; i < 2; ++i) {
    const std::wstring dir = InstallDirFromRegistry(views[i]);
    if (dir.empty()) continue;
    const std::wstring candidate = FullPathOf(dir) + L"\\data\\wenquxing";
    if (DirExists(candidate)) return candidate;
  }
  // 回退：当前 DLL 所在目录、进程主模块所在目录下的 data\wenquxing。
  const std::wstring moduleDir = ModuleDirectory(&kModuleAnchor);
  if (!moduleDir.empty()) {
    const std::wstring candidate = moduleDir + L"\\data\\wenquxing";
    if (DirExists(candidate)) return candidate;
  }
  const DWORD len = GetModuleFileNameW(NULL, buf, 32768);
  if (len > 0 && len < 32768) {
    std::wstring path(buf, len);
    const size_t slash = path.find_last_of(L"\\/");
    if (slash != std::wstring::npos) {
      const std::wstring candidate =
          path.substr(0, slash) + L"\\data\\wenquxing";
      if (DirExists(candidate)) return candidate;
    }
  }
  return std::wstring();
}

bool WenquxingPackAvailable(const std::wstring& idIn) {
  const std::wstring id = LowerW(TrimW(idIn));
  if (!IsValidPackId(id)) return false;
  const std::wstring path = ResolvePackPath(id);
  if (path.empty()) return false;
  BwxPack pack;
  return pack.Open(path, id);
}

std::vector<WenquxingEntry> BuildWenquxingEntriesAll(
    const std::vector<std::wstring>& candidates, int highlighted,
    const WenquxingConfig& configIn, int scanCount) {
  std::vector<WenquxingEntry> out;
  if (!configIn.enabled || candidates.empty()) return out;
  WenquxingConfig cfg = configIn;
  cfg.Sanitize();
  if (cfg.enabled_packs.empty()) return out;
  if (scanCount < 1) scanCount = 1;
  if (scanCount > 32) scanCount = 32;

  std::vector<BwxPack> packs;
  {
    const std::vector<std::wstring> ids = EnabledPackIds(cfg.enabled_packs);
    for (size_t i = 0; i < ids.size(); ++i) {
      const std::wstring path = ResolvePackPath(ids[i]);
      if (path.empty()) continue;
      BwxPack pack;
      if (!pack.Open(path, ids[i])) continue;
      packs.push_back(std::move(pack));
    }
  }
  if (packs.empty()) return out;

  const int size = static_cast<int>(candidates.size());
  int start = highlighted;
  if (start < 0 || start >= size) start = 0;
  const int end = std::min(size, start + scanCount);
  std::vector<std::wstring> seen;
  std::vector<std::pair<int, std::wstring>> hits;
  bool full = false;
  for (int i = start; i < end && !full; ++i) {
    const std::wstring& key = candidates[static_cast<size_t>(i)];
    if (key.empty()) continue;
    for (size_t p = 0; p < packs.size() && !full; ++p) {
      hits.clear();
      packs[p].Lookup(key, &hits);
      for (size_t h = 0; h < hits.size(); ++h) {
        const int type = hits[h].first;
        const std::wstring& text = hits[h].second;
        const int need = type == 2 ? cfg.min_seg_len : cfg.min_title_len;
        if (static_cast<int>(key.size()) < need) continue;
        // n44：用户要求文曲星上屏内容与词库原文一致（含每行缩进的前导空格与
        // 换行）。n43 的 TrimW 去掉了首尾空白，等于改了上屏文本，撤销：
        // 去重与 e.text 都用原文；显示用的摘要仍由词条区的 brief() 单独处理。
        if (text.empty()) continue;
        if (std::find(seen.begin(), seen.end(), text) != seen.end()) continue;
        seen.push_back(text);
        WenquxingEntry e;
        e.key = key;
        e.text = text;
        e.pack_id = packs[p].id;
        e.pack_title = packs[p].title;
        e.candidate_index = i;
        out.push_back(std::move(e));
        if (out.size() >= 99) {
          full = true;
          break;
        }
      }
    }
  }
  std::stable_sort(out.begin(), out.end(),
                   [](const WenquxingEntry& a, const WenquxingEntry& b) {
                     return a.text.size() > b.text.size();
                   });
  return out;
}

std::vector<WenquxingEntry> BuildWenquxingEntries(
    const std::vector<std::wstring>& candidates, int highlighted,
    const WenquxingConfig& configIn, int scanCount) {
  std::vector<WenquxingEntry> out =
      BuildWenquxingEntriesAll(candidates, highlighted, configIn, scanCount);
  WenquxingConfig cfg = configIn;
  cfg.Sanitize();
  if (static_cast<int>(out.size()) > cfg.max_rows)
    out.resize(static_cast<size_t>(cfg.max_rows));
  return out;
}

}  // namespace bamboo
}  // namespace weasel
