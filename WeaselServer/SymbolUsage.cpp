#include "stdafx.h"
#include "SymbolUsage.h"

#include <WeaselUtility.h>
#include <windows.h>

#include <algorithm>
#include <climits>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

namespace weasel {

namespace {

std::wstring UsageFilePath() {
  wchar_t buffer[2048] = {0};
  const DWORD length = GetEnvironmentVariableW(
      L"BAMBOOIME_SYMBOL_USAGE_FILE", buffer,
      static_cast<DWORD>(_countof(buffer)));
  if (length > 0 && length < _countof(buffer))
    return std::wstring(buffer, length);
  return (WeaselUserDataPath() / L"bamboo-symbol-usage.txt").wstring();
}

std::string WideToUtf8(const std::wstring& text) {
  if (text.empty())
    return std::string();
  const int size = WideCharToMultiByte(CP_UTF8, 0, text.data(),
                                       static_cast<int>(text.size()), nullptr,
                                       0, nullptr, nullptr);
  if (size <= 0)
    return std::string();
  std::string result(static_cast<size_t>(size), '\0');
  WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                      &result[0], size, nullptr, nullptr);
  return result;
}

std::wstring Utf8ToWide(const std::string& text) {
  if (text.empty())
    return std::wstring();
  const int size =
      MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                          nullptr, 0);
  if (size <= 0)
    return std::wstring();
  std::wstring result(static_cast<size_t>(size), L'\0');
  MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                      &result[0], size);
  return result;
}

// Symbols are arbitrary small text runs (kaomoji included).  Escape only the
// two characters that would break the one-record-per-line file layout.
std::wstring EscapeSymbol(const std::wstring& symbol) {
  std::wstring result;
  result.reserve(symbol.size() + 2);
  for (wchar_t ch : symbol) {
    if (ch == L'\\')
      result += L"\\\\";
    else if (ch == L'\n')
      result += L"\\n";
    else if (ch == L'\r')
      result += L"\\r";
    else
      result.push_back(ch);
  }
  return result;
}

std::wstring UnescapeSymbol(const std::wstring& text) {
  std::wstring result;
  result.reserve(text.size());
  for (size_t i = 0; i < text.size(); ++i) {
    if (text[i] != L'\\' || i + 1 >= text.size()) {
      result.push_back(text[i]);
      continue;
    }
    const wchar_t next = text[++i];
    if (next == L'n')
      result.push_back(L'\n');
    else if (next == L'r')
      result.push_back(L'\r');
    else if (next == L'\\')
      result.push_back(L'\\');
    else {
      result.push_back(L'\\');
      result.push_back(next);
    }
  }
  return result;
}

}  // namespace

SymbolUsage::SymbolUsage() : SymbolUsage(UsageFilePath()) {}

SymbolUsage::SymbolUsage(const std::wstring& path) : m_path(path) {
  Load();
}

SymbolUsage::~SymbolUsage() {}

void SymbolUsage::Load() {
  m_counts.clear();
  m_recent.clear();
  std::ifstream in(std::filesystem::path(m_path), std::ios::binary);
  if (!in)
    return;
  std::string raw((std::istreambuf_iterator<char>(in)),
                  std::istreambuf_iterator<char>());
  // Tolerate a UTF-8 BOM.
  if (raw.size() >= 3 && static_cast<unsigned char>(raw[0]) == 0xEF &&
      static_cast<unsigned char>(raw[1]) == 0xBB &&
      static_cast<unsigned char>(raw[2]) == 0xBF)
    raw.erase(0, 3);
  std::wstring text = Utf8ToWide(raw);
  size_t start = 0;
  while (start <= text.size()) {
    size_t end = text.find(L'\n', start);
    if (end == std::wstring::npos)
      end = text.size();
    std::wstring line = text.substr(start, end - start);
    if (!line.empty() && line.back() == L'\r')
      line.pop_back();
    start = end + 1;
    if (line.empty())
      continue;
    if (line[0] == L'C' && line.size() > 2 && line[1] == L' ') {
      const size_t space = line.find(L' ', 2);
      if (space == std::wstring::npos)
        continue;
      int count = 0;
      try {
        count = std::stoi(line.substr(2, space - 2));
      } catch (...) {
        continue;
      }
      if (count <= 0)
        continue;
      const std::wstring symbol = UnescapeSymbol(line.substr(space + 1));
      if (symbol.empty())
        continue;
      bool merged = false;
      for (auto& entry : m_counts) {
        if (entry.first == symbol) {
          entry.second = count;
          merged = true;
          break;
        }
      }
      if (!merged)
        m_counts.emplace_back(symbol, count);
    } else if (line[0] == L'R' && line.size() > 2 && line[1] == L' ') {
      const std::wstring symbol = UnescapeSymbol(line.substr(2));
      if (symbol.empty())
        continue;
      if (std::find(m_recent.begin(), m_recent.end(), symbol) ==
          m_recent.end())
        m_recent.push_back(symbol);
      if (m_recent.size() > kRecentMax)
        m_recent.resize(kRecentMax);
    }
  }
  // Drop duplicates such as "C 3 x" + "R x" already fine; nothing else to
  // validate.  Never throw on malformed lines: they were skipped above.
}

bool SymbolUsage::Save() const {
  std::error_code ec;
  const std::filesystem::path path(m_path);
  if (!path.parent_path().empty())
    std::filesystem::create_directories(path.parent_path(), ec);
  const std::filesystem::path temp = std::filesystem::path(m_path + L".tmp");
  {
    std::ofstream out(temp, std::ios::binary | std::ios::trunc);
    if (!out)
      return false;
    out << "BambooIME-SymbolUsage 1\n";
    for (const auto& entry : m_counts)
      out << "C " << entry.second << ' ' << WideToUtf8(EscapeSymbol(entry.first))
          << "\n";
    for (const auto& symbol : m_recent)
      out << "R " << WideToUtf8(EscapeSymbol(symbol)) << "\n";
    out.flush();
    if (!out)
      return false;
  }
  if (!MoveFileExW(temp.c_str(), path.c_str(),
                   MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
    std::error_code remove_ec;
    std::filesystem::remove(temp, remove_ec);
    return false;
  }
  return true;
}

int SymbolUsage::Count(const std::wstring& symbol) const {
  for (const auto& entry : m_counts) {
    if (entry.first == symbol)
      return entry.second;
  }
  return 0;
}

void SymbolUsage::Record(const std::wstring& symbol) {
  if (symbol.empty())
    return;
  bool found = false;
  for (auto& entry : m_counts) {
    if (entry.first == symbol) {
      ++entry.second;
      found = true;
      break;
    }
  }
  if (!found)
    m_counts.emplace_back(symbol, 1);
  auto it = std::find(m_recent.begin(), m_recent.end(), symbol);
  if (it != m_recent.end())
    m_recent.erase(it);
  m_recent.insert(m_recent.begin(), symbol);
  if (m_recent.size() > kRecentMax)
    m_recent.resize(kRecentMax);
  Save();
}

std::vector<std::wstring> SymbolUsage::Favorites(size_t limit) const {
  struct Entry {
    const std::wstring* symbol;
    int count;
    size_t recent_index;
  };
  std::vector<Entry> entries;
  for (const auto& entry : m_counts) {
    if (entry.second <= 0)
      continue;
    size_t recent_index = SIZE_MAX;
    for (size_t i = 0; i < m_recent.size(); ++i) {
      if (m_recent[i] == entry.first) {
        recent_index = i;
        break;
      }
    }
    entries.push_back({&entry.first, entry.second, recent_index});
  }
  std::stable_sort(entries.begin(), entries.end(),
                   [](const Entry& a, const Entry& b) {
                     if (a.count != b.count)
                       return a.count > b.count;
                     return a.recent_index < b.recent_index;
                   });
  std::vector<std::wstring> result;
  for (const auto& entry : entries) {
    if (result.size() >= limit)
      break;
    result.push_back(*entry.symbol);
  }
  return result;
}

std::vector<std::wstring> SymbolUsage::Ordered(
    const std::vector<std::wstring>& base) const {
  std::vector<std::pair<std::wstring, int>> counts;
  counts.reserve(base.size());
  for (const auto& symbol : base)
    counts.emplace_back(symbol, Count(symbol));
  std::stable_sort(counts.begin(), counts.end(),
                   [](const std::pair<std::wstring, int>& a,
                      const std::pair<std::wstring, int>& b) {
                     return a.second > b.second;
                   });
  std::vector<std::wstring> result;
  result.reserve(counts.size());
  for (const auto& entry : counts)
    result.push_back(entry.first);
  return result;
}

void SymbolUsage::Clear() {
  m_counts.clear();
  m_recent.clear();
  Save();
}

}  // namespace weasel
