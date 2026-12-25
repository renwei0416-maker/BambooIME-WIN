#pragma once

// BambooIME n18: clipboard history data layer shared by the WeaselServer
// clipboard panel and its self-test.  The settings page writes
// `clipboard.ini` in the active user-data profile directory; the panel keeps
// its history in `bamboo-clipboard.dat` next to it and images in
// `bamboo-clipboard-images\`.  Everything here is plain Win32/STL so it can
// be exercised without a visible desktop.

#include <string>
#include <vector>

namespace bamboo {

enum class ClipboardKind {
  Text = 0,
  Link = 1,
  Phone = 2,
  Email = 3,
  Address = 4,
  Image = 5,
};

struct ClipboardPrefs {
  bool enabled = true;
  int maxItems = 100;
  bool maskSensitive = true;
  std::wstring sensitiveWords = L"密码,password,口令";
  bool singleLine = false;
  bool detectLinks = true;
  bool detectContacts = true;
  bool detectAddress = true;
};

constexpr int kClipboardDefaultMaxItems = 100;
constexpr int kClipboardMinItems = 20;
constexpr int kClipboardMaxItems = 500;
constexpr int kClipboardMaxTextChars = 20000;
constexpr size_t kClipboardPreviewChars = 160;

struct ClipboardEntry {
  unsigned int id = 0;
  ClipboardKind kind = ClipboardKind::Text;
  std::wstring text;       // Image entries keep an empty text.
  std::wstring imageFile;  // File name inside the images directory.
  bool favorite = false;
  bool masked = false;
  long long timestamp = 0;  // Unix seconds.
};

ClipboardPrefs DefaultClipboardPrefs();
ClipboardPrefs NormalizeClipboardPrefs(const ClipboardPrefs& prefs);
std::wstring ClipboardConfigPath(const std::wstring& config_dir);
std::wstring ClipboardHistoryPath(const std::wstring& config_dir);
std::wstring ClipboardImageDir(const std::wstring& config_dir);
ClipboardPrefs LoadClipboardPrefs(const std::wstring& config_dir);

// Filter indices shown in the panel's filter row.
enum ClipboardFilter {
  kClipboardFilterAll = 0,
  kClipboardFilterFavorites = 1,
  kClipboardFilterText = 2,
  kClipboardFilterLink = 3,
  kClipboardFilterPhone = 4,
  kClipboardFilterEmail = 5,
  kClipboardFilterAddress = 6,
  kClipboardFilterImage = 7,
  kClipboardFilterCount = 8,
};

ClipboardKind ClassifyClipboardText(const std::wstring& text,
                                    const ClipboardPrefs& prefs);
bool ContainsClipboardKeyword(const std::wstring& text,
                              const std::wstring& keywords);
// Text entries are multi-label: a sentence that merely contains a link, an
// e-mail address, a phone number or an address is found by both the 文本
// filter and the matching kind filter.  `prefs` decides which recognisers are
// enabled.
bool ClipboardMatchesFilter(const ClipboardEntry& entry, int filter,
                            const ClipboardPrefs& prefs);
ClipboardKind ClipboardDisplayKind(const ClipboardEntry& entry,
                                   const ClipboardPrefs& prefs);
std::wstring ClipboardPreview(const std::wstring& text,
                              bool masked,
                              size_t max_chars = kClipboardPreviewChars);
std::wstring ClipboardPasteText(const std::wstring& text,
                                const ClipboardPrefs& prefs);
const wchar_t* ClipboardKindLabel(ClipboardKind kind);
const wchar_t* ClipboardFilterLabel(int filter);

// Remembers history entries (newest first), honours the item limit while
// keeping favourites, and keeps one undo snapshot of the last destructive
// operation.  Pure in-memory; the panel owns persistence.
class ClipboardStore {
 public:
  explicit ClipboardStore(const ClipboardPrefs& prefs = ClipboardPrefs());

  void SetPrefs(const ClipboardPrefs& prefs);
  const ClipboardPrefs& Prefs() const { return m_prefs; }

  // Returns the index of the inserted/updated entry, or -1 when the text is
  // empty or exceeds kClipboardMaxTextChars.
  int AddText(const std::wstring& text);
  int AddImage(const std::wstring& image_file);

  // Destructive operations push an undo snapshot first.
  bool Remove(unsigned int id);
  // Removes every listed id with ONE shared undo snapshot (multi-select
  // delete).  Returns how many entries were removed.
  int RemoveMany(const std::vector<unsigned int>& ids);
  bool ToggleFavorite(unsigned int id);
  bool Clear();
  bool Undo();
  bool HasUndo() const { return m_has_undo; }
  const std::vector<ClipboardEntry>& UndoEntries() const {
    return m_undo_entries;
  }

  const std::vector<ClipboardEntry>& Entries() const { return m_entries; }
  const ClipboardEntry* Find(unsigned int id) const;
  std::vector<const ClipboardEntry*> Filtered(int filter,
                                              const std::wstring& query) const;

  bool Load(const std::wstring& path);
  bool Save(const std::wstring& path) const;

 private:
  void EnforceLimit();
  void PushUndo();

  ClipboardPrefs m_prefs;
  std::vector<ClipboardEntry> m_entries;
  std::vector<ClipboardEntry> m_undo_entries;
  bool m_has_undo = false;
  unsigned int m_next_id = 1;
};

}  // namespace bamboo
