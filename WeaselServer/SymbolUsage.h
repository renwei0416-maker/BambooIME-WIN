#pragma once

#include <string>
#include <utility>
#include <vector>

namespace weasel {

// Usage ledger behind the "常用" page of the symbol panel.  It mirrors the
// Android SymbolUsage store (counts + a most-recently-used list) and persists
// to a small UTF-8 text file in the Weasel user data directory:
//
//   BambooIME-SymbolUsage 1
//   C <count> <symbol>
//   R <symbol>
//
// Only the UI thread touches an instance; the file itself is replaced
// atomically (temp file + MoveFileEx) so a crash can never leave it half
// written.
class SymbolUsage {
 public:
  static constexpr size_t kFavoriteMax = 20;
  static constexpr size_t kRecentMax = kFavoriteMax * 4;

  // Uses WeaselUserDataPath()/bamboo-symbol-usage.txt, or the path named by
  // the BAMBOOIME_SYMBOL_USAGE_FILE environment variable (tests only).
  SymbolUsage();
  explicit SymbolUsage(const std::wstring& path);
  ~SymbolUsage();

  // Records one successful commit: bumps the count and moves the symbol to
  // the front of the recent list, then saves.
  void Record(const std::wstring& symbol);
  // The "常用" page: symbols with count > 0, highest count first; equal
  // counts follow the recent list order.  Never more than `limit`.
  std::vector<std::wstring> Favorites(size_t limit = kFavoriteMax) const;
  // `base` re-ordered by count descending (stable for equal counts).
  std::vector<std::wstring> Ordered(
      const std::vector<std::wstring>& base) const;
  void Clear();
  bool Empty() const { return m_counts.empty() && m_recent.empty(); }
  int Count(const std::wstring& symbol) const;
  bool Save() const;
  const std::wstring& Path() const { return m_path; }

 private:
  void Load();
  std::wstring m_path;
  std::vector<std::pair<std::wstring, int>> m_counts;
  std::vector<std::wstring> m_recent;
};

}  // namespace weasel
