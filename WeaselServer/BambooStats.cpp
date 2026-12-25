#include "stdafx.h"
#include "BambooStats.h"

#include <WeaselUtility.h>
#include <KeyEvent.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cwctype>
#include <deque>
#include <fstream>
#include <iomanip>
#include <limits>
#include <map>
#include <mutex>
#include <optional>
#include <sstream>
#include <thread>
#include <utility>
#include <vector>

namespace weasel::bamboo::stats {
namespace {

constexpr uint64_t kActiveGapMs = 10000;
constexpr uint64_t kPeakWindowMs = 10000;
constexpr uint64_t kPeakMinChars = 5;
constexpr uint64_t kSaveIntervalMs = 2000;
constexpr uint64_t kSaveBatch = 64;
constexpr size_t kMaxRequestBytes = 65536;
constexpr int kFileVersion = 1;

bool IsLeap(int year) {
  return (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;
}

int DaysInMonth(int year, int month) {
  static const int days[] = {31, 28, 31, 30, 31, 30,
                             31, 31, 30, 31, 30, 31};
  if (month < 1 || month > 12)
    return 0;
  return month == 2 && IsLeap(year) ? 29 : days[month - 1];
}

bool ParseDate(const std::string& text, int* year, int* month, int* day) {
  if (text.size() != 10 || text[4] != '-' || text[7] != '-')
    return false;
  for (size_t i = 0; i < text.size(); ++i) {
    if (i == 4 || i == 7)
      continue;
    if (text[i] < '0' || text[i] > '9')
      return false;
  }
  int y = std::stoi(text.substr(0, 4));
  int m = std::stoi(text.substr(5, 2));
  int d = std::stoi(text.substr(8, 2));
  if (y < 1970 || y > 9999 || m < 1 || m > 12 || d < 1 ||
      d > DaysInMonth(y, m))
    return false;
  *year = y;
  *month = m;
  *day = d;
  return true;
}

// Howard Hinnant's civil calendar algorithms (days since 1970-01-01).
int64_t DaysFromCivil(int y, unsigned m, unsigned d) {
  y -= m <= 2;
  const int era = (y >= 0 ? y : y - 399) / 400;
  const unsigned yoe = static_cast<unsigned>(y - era * 400);
  const unsigned doy =
      (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1;
  const unsigned doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
  return static_cast<int64_t>(era) * 146097 + static_cast<int>(doe) - 719468;
}

void CivilFromDays(int64_t z, int* year, int* month, int* day) {
  z += 719468;
  const int64_t era = (z >= 0 ? z : z - 146096) / 146097;
  const unsigned doe = static_cast<unsigned>(z - era * 146097);
  const unsigned yoe =
      (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
  const int y = static_cast<int>(yoe) + static_cast<int>(era) * 400;
  const unsigned doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
  const unsigned mp = (5 * doy + 2) / 153;
  const unsigned d = doy - (153 * mp + 2) / 5 + 1;
  const unsigned m = mp + (mp < 10 ? 3 : -9);
  *year = y + (m <= 2);
  *month = static_cast<int>(m);
  *day = static_cast<int>(d);
}

std::string FormatDate(int64_t z) {
  int y = 0, m = 0, d = 0;
  CivilFromDays(z, &y, &m, &d);
  char out[16] = {0};
  sprintf_s(out, "%04d-%02d-%02d", y, m, d);
  return out;
}

std::string AddDays(const std::string& date, int offset) {
  int y = 0, m = 0, d = 0;
  if (!ParseDate(date, &y, &m, &d))
    return date;
  return FormatDate(DaysFromCivil(y, static_cast<unsigned>(m),
                                  static_cast<unsigned>(d)) +
                    offset);
}

uint64_t SteadyNowMs() {
  using namespace std::chrono;
  return static_cast<uint64_t>(
      duration_cast<milliseconds>(steady_clock::now().time_since_epoch())
          .count());
}

int64_t WallNowMs() {
  using namespace std::chrono;
  return duration_cast<milliseconds>(system_clock::now().time_since_epoch())
      .count();
}

std::string LocalDayNow() {
  SYSTEMTIME now;
  GetLocalTime(&now);
  char out[16] = {0};
  sprintf_s(out, "%04d-%02d-%02d", now.wYear, now.wMonth, now.wDay);
  return out;
}

std::string WideToUtf8(const std::wstring& text) {
  if (text.empty())
    return {};
  const int need = WideCharToMultiByte(CP_UTF8, 0, text.data(),
                                       static_cast<int>(text.size()), nullptr,
                                       0, nullptr, nullptr);
  if (need <= 0)
    return {};
  std::string out(static_cast<size_t>(need), '\0');
  WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                      out.data(), need, nullptr, nullptr);
  return out;
}

std::vector<uint32_t> DecodeUtf8(const std::string& text) {
  std::vector<uint32_t> out;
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
      ++i;
      continue;
    }
    if (extra > 0 && i + extra >= text.size()) {
      break;
    }
    bool valid = true;
    for (size_t k = 1; k <= extra; ++k) {
      const unsigned char cc = static_cast<unsigned char>(text[i + k]);
      if ((cc & 0xC0) != 0x80) {
        valid = false;
        break;
      }
      cp = (cp << 6) | (cc & 0x3F);
    }
    if (!valid) {
      ++i;
      continue;
    }
    out.push_back(cp);
    i += extra + 1;
  }
  return out;
}

bool IsHan(uint32_t cp) {
  return (cp >= 0x3400 && cp <= 0x4DBF) ||
         (cp >= 0x4E00 && cp <= 0x9FFF) ||
         (cp >= 0xF900 && cp <= 0xFAFF) ||
         (cp >= 0x20000 && cp <= 0x2FA1F) ||
         (cp >= 0x30000 && cp <= 0x323AF);
}

uint32_t CountHan(const std::string& utf8) {
  uint32_t count = 0;
  for (uint32_t cp : DecodeUtf8(utf8)) {
    if (IsHan(cp))
      ++count;
  }
  return count;
}

uint32_t CountHanWide(const std::wstring& text) {
  uint32_t count = 0;
  for (size_t i = 0; i < text.size(); ++i) {
    uint32_t cp = text[i];
    if (cp >= 0xD800 && cp <= 0xDBFF && i + 1 < text.size()) {
      const uint32_t low = text[i + 1];
      if (low >= 0xDC00 && low <= 0xDFFF) {
        cp = 0x10000 + ((cp - 0xD800) << 10) + (low - 0xDC00);
        ++i;
      }
    }
    if (IsHan(cp))
      ++count;
  }
  return count;
}

bool IsBlankWide(const std::wstring& text) {
  for (wchar_t c : text) {
    if (!iswspace(c))
      return false;
  }
  return true;
}

std::string HexEncode(const std::string& bytes) {
  static const char digits[] = "0123456789abcdef";
  std::string out;
  out.reserve(bytes.size() * 2);
  for (unsigned char c : bytes) {
    out.push_back(digits[c >> 4]);
    out.push_back(digits[c & 0x0F]);
  }
  return out;
}

std::string HexDecode(const std::string& hex) {
  if (hex.size() % 2 != 0)
    return {};
  auto nibble = [](char c) -> int {
    if (c >= '0' && c <= '9')
      return c - '0';
    if (c >= 'a' && c <= 'f')
      return c - 'a' + 10;
    if (c >= 'A' && c <= 'F')
      return c - 'A' + 10;
    return -1;
  };
  std::string out;
  out.reserve(hex.size() / 2);
  for (size_t i = 0; i < hex.size(); i += 2) {
    const int hi = nibble(hex[i]);
    const int lo = nibble(hex[i + 1]);
    if (hi < 0 || lo < 0)
      return {};
    out.push_back(static_cast<char>((hi << 4) | lo));
  }
  return out;
}

std::string JsonString(const std::string& text) {
  std::string out = "\"";
  for (unsigned char c : text) {
    switch (c) {
      case '\"':
        out += "\\\"";
        break;
      case '\\':
        out += "\\\\";
        break;
      case '\b':
        out += "\\b";
        break;
      case '\f':
        out += "\\f";
        break;
      case '\n':
        out += "\\n";
        break;
      case '\r':
        out += "\\r";
        break;
      case '\t':
        out += "\\t";
        break;
      default:
        if (c < 0x20) {
          char buf[8];
          sprintf_s(buf, "\\u%04x", c);
          out += buf;
        } else {
          out.push_back(static_cast<char>(c));
        }
    }
  }
  out += "\"";
  return out;
}

std::string JsonDouble(const std::optional<double>& value) {
  if (!value.has_value())
    return "null";
  std::ostringstream out;
  out << std::fixed << std::setprecision(4) << *value;
  std::string text = out.str();
  while (!text.empty() && text.back() == '0')
    text.pop_back();
  if (!text.empty() && text.back() == '.')
    text.pop_back();
  return text.empty() ? "0" : text;
}

std::string Trim(std::string text) {
  const size_t first = text.find_first_not_of(" \t\r\n");
  if (first == std::string::npos)
    return {};
  const size_t last = text.find_last_not_of(" \t\r\n");
  return text.substr(first, last - first + 1);
}

std::wstring TrimWide(std::wstring text) {
  const size_t first = text.find_first_not_of(L" \t\r\n");
  if (first == std::wstring::npos)
    return {};
  const size_t last = text.find_last_not_of(L" \t\r\n");
  return text.substr(first, last - first + 1);
}

bool JsonStringField(const std::string& json,
                     const std::string& key,
                     std::string* value) {
  const std::string needle = "\"" + key + "\"";
  size_t pos = json.find(needle);
  if (pos == std::string::npos)
    return false;
  pos = json.find(':', pos + needle.size());
  if (pos == std::string::npos)
    return false;
  ++pos;
  while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t'))
    ++pos;
  if (pos >= json.size() || json[pos] != '\"')
    return false;
  ++pos;
  std::string out;
  while (pos < json.size() && json[pos] != '\"') {
    if (json[pos] == '\\' && pos + 1 < json.size())
      ++pos;
    out.push_back(json[pos++]);
  }
  if (pos >= json.size())
    return false;
  *value = out;
  return true;
}

bool JsonIntField(const std::string& json, const std::string& key, int* value) {
  const std::string needle = "\"" + key + "\"";
  size_t pos = json.find(needle);
  if (pos == std::string::npos)
    return false;
  pos = json.find(':', pos + needle.size());
  if (pos == std::string::npos)
    return false;
  ++pos;
  while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t'))
    ++pos;
  const size_t start = pos;
  if (pos < json.size() && json[pos] == '-')
    ++pos;
  while (pos < json.size() && json[pos] >= '0' && json[pos] <= '9')
    ++pos;
  if (pos == start)
    return false;
  try {
    *value = std::stoi(json.substr(start, pos - start));
    return true;
  } catch (...) {
    return false;
  }
}

bool JsonBoolField(const std::string& json, const std::string& key,
                   bool* value) {
  const std::string needle = "\"" + key + "\"";
  size_t pos = json.find(needle);
  if (pos == std::string::npos)
    return false;
  pos = json.find(':', pos + needle.size());
  if (pos == std::string::npos)
    return false;
  ++pos;
  while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t'))
    ++pos;
  if (json.compare(pos, 4, "true") == 0) {
    *value = true;
    return true;
  }
  if (json.compare(pos, 5, "false") == 0) {
    *value = false;
    return true;
  }
  return false;
}

struct Totals {
  uint64_t entries = 0;
  uint64_t chars = 0;
  uint64_t active_ms = 0;
  uint64_t timed_chars = 0;
};

struct DailyKey {
  std::string day;
  std::string origin;
  std::string schema;
  int bucket = 0;

  bool operator<(const DailyKey& other) const {
    if (day != other.day)
      return day < other.day;
    if (origin != other.origin)
      return origin < other.origin;
    if (schema != other.schema)
      return schema < other.schema;
    return bucket < other.bucket;
  }
};

struct SchemaUse {
  std::string id;
  std::string name;
  uint64_t entries = 0;
  uint64_t chars = 0;
  int64_t last_used = 0;
};

struct CodeCount {
  uint64_t keys = 0;
  uint64_t chars = 0;
};

struct SpeedCount {
  uint64_t peak = 0;
  uint64_t presses = 0;
  uint64_t active_ms = 0;
};

struct DayAgg {
  uint64_t entries = 0;
  uint64_t chars = 0;
  uint64_t keyboard_entries = 0;
  uint64_t keyboard_chars = 0;
  uint64_t voice_entries = 0;
  uint64_t voice_chars = 0;
  uint64_t active_ms = 0;
  uint64_t timed_chars = 0;
  uint64_t key_presses = 0;
  uint64_t peak = 0;
};

struct CommitEvent {
  uint64_t mono = 0;
  uint32_t han = 0;
};

bool ClassifyIbusKey(UINT keycode, std::string* id, bool* is_code) {
  *is_code = false;
  if ((keycode >= 0x41 && keycode <= 0x5A) ||
      (keycode >= 0x61 && keycode <= 0x7A)) {
    char letter = static_cast<char>(keycode);
    if (letter >= 'A' && letter <= 'Z')
      letter = static_cast<char>(letter - 'A' + 'a');
    *id = std::string(1, letter);
    *is_code = true;
    return true;
  }
  if (keycode >= 0x30 && keycode <= 0x39) {
    *id = std::string(1, static_cast<char>(keycode));
    *is_code = true;
    return true;
  }
  switch (keycode) {
    case ibus::Keycode::space:
      *id = "space";
      return true;
    case ibus::Keycode::BackSpace:
    case ibus::Keycode::Delete:
      *id = "backspace";
      return true;
    case ibus::Keycode::Return:
    case ibus::Keycode::KP_Enter:
      *id = "enter";
      return true;
    case 0x2C:
      *id = "comma";
      return true;
    case 0x2E:
      *id = "period";
      return true;
    case ibus::Keycode::Shift_L:
    case ibus::Keycode::Shift_R:
      *id = "shift";
      return true;
    case ibus::Keycode::Tab:
      *id = "punct";
      return true;
    default:
      break;
  }
  if ((keycode >= 0x21 && keycode <= 0x2F) ||
      (keycode >= 0x3A && keycode <= 0x40) ||
      (keycode >= 0x5B && keycode <= 0x60) ||
      (keycode >= 0x7B && keycode <= 0x7E)) {
    *id = "punct";
    return true;
  }
  return false;
}

struct HeatKey {
  const char* id;
  const char* label;
  int row;
  double weight;
};

const std::vector<HeatKey>& HeatKeys() {
  static const std::vector<HeatKey> keys = {
      // n27 Windows 实体键盘：数字行 + 三行字母与底部功能键。Android 的语音键
      // 不属于 Windows 热力图；Shift_L / Shift_R 已在采样时合并为逻辑 shift。
      {"1", "1", 0, 1.0},         {"2", "2", 0, 1.0},
      {"3", "3", 0, 1.0},         {"4", "4", 0, 1.0},
      {"5", "5", 0, 1.0},         {"6", "6", 0, 1.0},
      {"7", "7", 0, 1.0},         {"8", "8", 0, 1.0},
      {"9", "9", 0, 1.0},         {"0", "0", 0, 1.0},
      {"q", "Q", 1, 1.0},         {"w", "W", 1, 1.0},
      {"e", "E", 1, 1.0},         {"r", "R", 1, 1.0},
      {"t", "T", 1, 1.0},         {"y", "Y", 1, 1.0},
      {"u", "U", 1, 1.0},         {"i", "I", 1, 1.0},
      {"o", "O", 1, 1.0},         {"p", "P", 1, 1.0},
      {"a", "A", 2, 1.0},         {"s", "S", 2, 1.0},
      {"d", "D", 2, 1.0},         {"f", "F", 2, 1.0},
      {"g", "G", 2, 1.0},         {"h", "H", 2, 1.0},
      {"j", "J", 2, 1.0},         {"k", "K", 2, 1.0},
      {"l", "L", 2, 1.0},
      {"shift", "⇧", 3, 1.25},    {"z", "Z", 3, 1.0},
      {"x", "X", 3, 1.0},         {"c", "C", 3, 1.0},
      {"v", "V", 3, 1.0},         {"b", "B", 3, 1.0},
      {"n", "N", 3, 1.0},         {"m", "M", 3, 1.0},
      {"backspace", "⌫", 3, 1.25},
      {"comma", "，", 4, 0.95},   {"space", "空格", 4, 4.0},
      {"period", "。", 4, 0.95},  {"enter", "↵", 4, 1.05},
      {"punct", "其他标点", -1, 1.0},
  };
  return keys;
}

std::string TotalsJson(const Totals& value) {
  std::ostringstream out;
  out << "{\"entries\":" << value.entries << ",\"chars\":" << value.chars
      << ",\"activeMs\":" << value.active_ms
      << ",\"timedChars\":" << value.timed_chars << "}";
  return out.str();
}

}  // namespace

struct Engine::Impl {
  explicit Impl(std::wstring directory) : directory(std::move(directory)) {
    if (this->directory.empty()) {
      this->directory = WeaselUserDataPath().wstring();
      if (!this->directory.empty() && this->directory.back() != L'\\' &&
          this->directory.back() != L'/') {
        this->directory += L"\\";
      }
      this->directory += L"stats";
    }
    path = this->directory + L"\\input-stats.tsv";
  }

  std::wstring directory;
  std::wstring path;
  mutable std::mutex mutex;
  bool initialized = false;
  bool enabled = true;
  bool dirty = false;
  bool save_ok = true;
  uint64_t pending = 0;
  uint64_t last_save_tick = 0;
  uint64_t last_key_at = 0;
  uint64_t last_commit_at = 0;
  std::deque<CommitEvent> commits;
  std::map<DailyKey, Totals> daily;
  std::map<std::string, SchemaUse> schemas;
  std::map<std::pair<std::string, std::string>, uint64_t> keys;
  std::map<std::string, CodeCount> code;
  std::map<std::string, SpeedCount> speed;

  void ResetTrackers() {
    commits.clear();
    last_key_at = 0;
    last_commit_at = 0;
  }

  void ResetData() {
    daily.clear();
    schemas.clear();
    keys.clear();
    code.clear();
    speed.clear();
    ResetTrackers();
  }

  bool SaveLocked() {
    if (!initialized)
      return false;
    CreateDirectoryW(directory.c_str(), nullptr);
    const std::wstring temporary = path + L".tmp";
    std::ofstream out(temporary, std::ios::binary | std::ios::trunc);
    if (!out) {
      save_ok = false;
      return false;
    }
    out << "BAMBOO-STATS " << kFileVersion << "\n";
    out << "enabled " << (enabled ? 1 : 0) << "\n";
    for (const auto& entry : daily) {
      const auto& k = entry.first;
      const auto& v = entry.second;
      out << "daily " << k.day << ' ' << k.origin << ' '
          << HexEncode(k.schema) << ' ' << k.bucket << ' ' << v.entries << ' '
          << v.chars << ' ' << v.active_ms << ' ' << v.timed_chars << "\n";
    }
    for (const auto& entry : schemas) {
      const auto& v = entry.second;
      out << "schema " << HexEncode(v.id) << ' ' << HexEncode(v.name) << ' '
          << v.entries << ' ' << v.chars << ' ' << v.last_used << "\n";
    }
    for (const auto& entry : keys) {
      out << "key " << entry.first.first << ' ' << entry.first.second << ' '
          << entry.second << "\n";
    }
    for (const auto& entry : code) {
      out << "code " << entry.first << ' ' << entry.second.keys << ' '
          << entry.second.chars << "\n";
    }
    for (const auto& entry : speed) {
      out << "speed " << entry.first << ' ' << entry.second.peak << ' '
          << entry.second.presses << ' ' << entry.second.active_ms << "\n";
    }
    out.flush();
    if (!out) {
      save_ok = false;
      return false;
    }
    out.close();
    if (!MoveFileExW(temporary.c_str(), path.c_str(),
                     MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
      DeleteFileW(temporary.c_str());
      save_ok = false;
      return false;
    }
    dirty = false;
    save_ok = true;
    pending = 0;
    last_save_tick = SteadyNowMs();
    return true;
  }

  void MaybeSaveLocked() {
    if (!dirty)
      return;
    const uint64_t now = SteadyNowMs();
    if (pending >= kSaveBatch || now - last_save_tick >= kSaveIntervalMs)
      SaveLocked();
  }

  bool Load() {
    WIN32_FILE_ATTRIBUTE_DATA attr{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &attr))
      return true;  // first run
    std::ifstream in(path, std::ios::binary);
    if (!in)
      return false;
    std::string line;
    if (!std::getline(in, line)) {
      save_ok = false;
      return false;
    }
    line = Trim(line);
    if (line != "BAMBOO-STATS " + std::to_string(kFileVersion)) {
      save_ok = false;
      return false;
    }
    while (std::getline(in, line)) {
      line = Trim(line);
      if (line.empty() || line[0] == '#')
        continue;
      std::istringstream fields(line);
      std::string kind;
      fields >> kind;
      try {
        if (kind == "enabled") {
          int value = 1;
          fields >> value;
          enabled = value != 0;
        } else if (kind == "daily") {
          DailyKey key;
          Totals value;
          std::string schema_hex;
          fields >> key.day >> key.origin >> schema_hex >> key.bucket >>
              value.entries >> value.chars >> value.active_ms >>
              value.timed_chars;
          key.schema = HexDecode(schema_hex);
          if (fields)
            daily[key] = value;
        } else if (kind == "schema") {
          SchemaUse value;
          std::string id_hex, name_hex;
          fields >> id_hex >> name_hex >> value.entries >> value.chars >>
              value.last_used;
          value.id = HexDecode(id_hex);
          value.name = HexDecode(name_hex);
          if (fields && !value.id.empty())
            schemas[value.id] = value;
        } else if (kind == "key") {
          std::string day, id;
          uint64_t count = 0;
          fields >> day >> id >> count;
          if (fields)
            keys[{day, id}] = count;
        } else if (kind == "code") {
          std::string day;
          CodeCount value;
          fields >> day >> value.keys >> value.chars;
          if (fields)
            code[day] = value;
        } else if (kind == "speed") {
          std::string day;
          SpeedCount value;
          fields >> day >> value.peak >> value.presses >> value.active_ms;
          if (fields)
            speed[day] = value;
        }
      } catch (...) {
        // A malformed line must not discard other already loaded aggregates.
        continue;
      }
    }
    return true;
  }
};

Engine::Engine(std::wstring data_directory)
    : impl_(std::make_unique<Impl>(std::move(data_directory))) {}
Engine::~Engine() = default;

bool Engine::Initialize() {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  if (impl_->initialized)
    return true;
  impl_->ResetTrackers();
  impl_->last_save_tick = SteadyNowMs();
  if (!impl_->directory.empty()) {
    std::wstring parent = impl_->directory;
    const size_t slash = parent.find_last_of(L"\\/");
    if (slash != std::wstring::npos && slash > 0) {
      CreateDirectoryW(parent.substr(0, slash).c_str(), nullptr);
    }
  }
  if (!CreateDirectoryW(impl_->directory.c_str(), nullptr) &&
      GetLastError() != ERROR_ALREADY_EXISTS) {
    impl_->save_ok = false;
    impl_->initialized = true;
    return false;
  }
  impl_->initialized = true;
  return impl_->Load();
}

bool Engine::IsEnabled() const {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  return impl_->enabled;
}

bool Engine::SetEnabled(bool enabled) {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  if (impl_->enabled == enabled)
    return impl_->save_ok || impl_->SaveLocked();
  impl_->enabled = enabled;
  impl_->ResetTrackers();
  impl_->dirty = true;
  return impl_->SaveLocked();
}

bool Engine::Clear() {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  impl_->ResetData();
  impl_->dirty = true;
  return impl_->SaveLocked();
}

bool Engine::Flush() {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  if (!impl_->initialized)
    return false;
  return impl_->SaveLocked();
}

std::wstring Engine::FilePath() const {
  return impl_->path;
}

void Engine::RecordKeyAt(const std::string& key_id,
                         bool is_code_key,
                         uint64_t mono_ms,
                         const std::string& day) {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  if (!impl_->enabled)
    return;
  if (key_id != "voice") {
    SpeedCount& s = impl_->speed[day];
    uint64_t active = 0;
    if (impl_->last_key_at > 0 && mono_ms >= impl_->last_key_at) {
      const uint64_t gap = mono_ms - impl_->last_key_at;
      if (gap >= 1 && gap <= kActiveGapMs)
        active = gap;
    }
    impl_->last_key_at = mono_ms;
    ++s.presses;
    s.active_ms += active;
  }
  ++impl_->keys[{day, key_id}];
  if (is_code_key)
    ++impl_->code[day].keys;
  impl_->dirty = true;
  ++impl_->pending;
  impl_->MaybeSaveLocked();
}

void Engine::RecordRimeCommitAt(const std::string& utf8_text,
                                const std::string& schema_id,
                                const std::string& schema_name,
                                uint64_t mono_ms,
                                int64_t wall_ms,
                                const std::string& day) {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  if (!impl_->enabled)
    return;
  const uint32_t han = CountHan(utf8_text);
  const uint64_t previous_commit = impl_->last_commit_at;
  impl_->last_commit_at = mono_ms;
  uint64_t commit_active = 0;
  if (previous_commit > 0 && mono_ms > previous_commit &&
      mono_ms - previous_commit <= kActiveGapMs) {
    commit_active = mono_ms - previous_commit;
  }
  const uint64_t timed = commit_active > 0 ? han : 0;

  uint64_t key_active = 0;
  if (impl_->last_key_at > 0 && mono_ms >= impl_->last_key_at) {
    const uint64_t gap = mono_ms - impl_->last_key_at;
    if (gap >= 1 && gap <= kActiveGapMs)
      key_active = gap;
  }
  impl_->last_key_at = 0;

  if (han == 0)
    return;

  while (!impl_->commits.empty() && impl_->commits.back().mono > mono_ms)
    impl_->commits.pop_back();
  impl_->commits.push_back({mono_ms, han});
  while (!impl_->commits.empty() &&
         mono_ms - impl_->commits.front().mono > kPeakWindowMs) {
    impl_->commits.pop_front();
  }
  uint64_t window_chars = 0;
  for (const auto& event : impl_->commits)
    window_chars += event.han;
  const uint64_t peak =
      window_chars >= kPeakMinChars ? window_chars * 60000 / kPeakWindowMs : 0;
  if (peak > 0 || key_active > 0) {
    SpeedCount& s = impl_->speed[day];
    s.peak = (std::max)(s.peak, peak);
    s.active_ms += key_active;
  }

  const std::string dimension =
      schema_id.empty() ? std::string("unknown") : schema_id;
  const int bucket =
      han > 5 ? 5 : static_cast<int>(han);
  Totals& d = impl_->daily[{day, "rime", dimension, bucket}];
  ++d.entries;
  d.chars += han;
  d.active_ms += commit_active;
  d.timed_chars += timed;
  impl_->code[day].chars += han;
  if (!schema_id.empty() && schema_id != "unknown") {
    SchemaUse& s = impl_->schemas[schema_id];
    s.id = schema_id;
    if (!schema_name.empty())
      s.name = schema_name;
    else if (s.name.empty())
      s.name = schema_id;
    ++s.entries;
    s.chars += han;
    s.last_used = wall_ms;
  }
  impl_->dirty = true;
  ++impl_->pending;
  impl_->MaybeSaveLocked();
}

void Engine::RecordVoiceAt(const std::wstring& text, const std::string& day) {
  if (IsBlankWide(text))
    return;
  std::lock_guard<std::mutex> lock(impl_->mutex);
  if (!impl_->enabled)
    return;
  const uint32_t han = CountHanWide(text);
  const int bucket = han > 5 ? 5 : static_cast<int>(han);
  Totals& d = impl_->daily[{day, "voice", "voice", bucket}];
  ++d.entries;
  d.chars += han;
  impl_->dirty = true;
  ++impl_->pending;
  impl_->MaybeSaveLocked();
}

void Engine::MarkSchemaUsedAt(const std::string& schema_id,
                              const std::string& schema_name,
                              int64_t wall_ms) {
  if (schema_id.empty() || schema_id == ".default" ||
      schema_id == "unknown") {
    return;
  }
  std::lock_guard<std::mutex> lock(impl_->mutex);
  if (!impl_->enabled)
    return;
  SchemaUse& s = impl_->schemas[schema_id];
  s.id = schema_id;
  if (!schema_name.empty())
    s.name = schema_name;
  else if (s.name.empty())
    s.name = schema_id;
  s.last_used = wall_ms;
  impl_->dirty = true;
  ++impl_->pending;
  impl_->MaybeSaveLocked();
}

void Engine::RecordRimeKey(UINT ibus_keycode, UINT mask, bool handled) {
  if (!handled || (mask & ibus::Modifier::RELEASE_MASK))
    return;
  const UINT blocked = ibus::Modifier::CONTROL_MASK |
                       ibus::Modifier::ALT_MASK |
                       ibus::Modifier::SUPER_MASK |
                       ibus::Modifier::HYPER_MASK |
                       ibus::Modifier::META_MASK;
  if (mask & blocked)
    return;
  std::string id;
  bool is_code = false;
  if (!ClassifyIbusKey(ibus_keycode, &id, &is_code))
    return;
  RecordKeyAt(id, is_code, GetTickCount64(), LocalDayNow());
}

void Engine::RecordRimeCommit(const char* utf8_text,
                              const std::string& schema_id,
                              const std::string& schema_name) {
  const std::string text = utf8_text ? utf8_text : "";
  RecordRimeCommitAt(text, schema_id, schema_name, GetTickCount64(),
                     WallNowMs(), LocalDayNow());
}

void Engine::RecordVoice(const std::wstring& text) {
  RecordVoiceAt(text, LocalDayNow());
}

void Engine::MarkSchemaUsed(const std::string& schema_id,
                            const std::string& schema_name) {
  MarkSchemaUsedAt(schema_id, schema_name, WallNowMs());
}

std::string Engine::SettingsJson() const {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  std::ostringstream out;
  out << "{\"ok\":true,\"enabled\":" << (impl_->enabled ? "true" : "false")
      << ",\"saveOk\":" << (impl_->save_ok ? "true" : "false")
      << ",\"file\":" << JsonString(WideToUtf8(impl_->path)) << "}";
  return out.str();
}

std::string Engine::ReportJson(int days, const std::string& today) const {
  std::lock_guard<std::mutex> lock(impl_->mutex);
  int today_y = 0, today_m = 0, today_d = 0;
  std::string actual_today = today;
  if (!ParseDate(actual_today, &today_y, &today_m, &today_d)) {
    actual_today = LocalDayNow();
    ParseDate(actual_today, &today_y, &today_m, &today_d);
  }
  const int64_t today_index =
      DaysFromCivil(today_y, static_cast<unsigned>(today_m),
                    static_cast<unsigned>(today_d));
  if (days < 0)
    days = 0;
  int64_t start_index = today_index;
  bool have_range = true;
  if (days > 0) {
    start_index = today_index - (days - 1);
  } else {
    std::optional<int64_t> earliest;
    auto consider = [&](const std::string& day) {
      int y = 0, m = 0, d = 0;
      if (!ParseDate(day, &y, &m, &d))
        return;
      const int64_t index =
          DaysFromCivil(y, static_cast<unsigned>(m), static_cast<unsigned>(d));
      if (index <= today_index && (!earliest || index < *earliest))
        earliest = index;
    };
    for (const auto& entry : impl_->daily)
      consider(entry.first.day);
    for (const auto& entry : impl_->keys)
      consider(entry.first.first);
    for (const auto& entry : impl_->code)
      consider(entry.first);
    for (const auto& entry : impl_->speed)
      consider(entry.first);
    if (earliest)
      start_index = *earliest;
    else
      have_range = false;
  }

  std::map<std::string, DayAgg> points;
  if (have_range) {
    for (int64_t index = start_index; index <= today_index; ++index)
      points[FormatDate(index)] = DayAgg{};
  }
  const std::string first_day =
      have_range ? FormatDate(start_index) : std::string();
  const std::string last_day = actual_today;
  auto in_range = [&](const std::string& day) {
    return have_range && day >= first_day && day <= last_day && !day.empty();
  };

  Totals keyboard;
  Totals voice;
  std::map<int, Totals> buckets;
  std::map<std::string, Totals> period_schemas;
  std::map<std::string, uint64_t> period_keys;
  CodeCount period_code;
  uint64_t period_peak = 0;
  uint64_t period_presses = 0;
  uint64_t period_key_active = 0;

  for (const auto& entry : impl_->daily) {
    const DailyKey& key = entry.first;
    if (!in_range(key.day))
      continue;
    const Totals& value = entry.second;
    DayAgg& day = points[key.day];
    day.entries += value.entries;
    day.chars += value.chars;
    if (key.origin == "rime") {
      keyboard.entries += value.entries;
      keyboard.chars += value.chars;
      keyboard.active_ms += value.active_ms;
      keyboard.timed_chars += value.timed_chars;
      day.keyboard_entries += value.entries;
      day.keyboard_chars += value.chars;
      day.active_ms += value.active_ms;
      day.timed_chars += value.timed_chars;
      if (!key.schema.empty() && key.schema != "unknown") {
        Totals& s = period_schemas[key.schema];
        s.entries += value.entries;
        s.chars += value.chars;
      }
    } else if (key.origin == "voice") {
      voice.entries += value.entries;
      voice.chars += value.chars;
      day.voice_entries += value.entries;
      day.voice_chars += value.chars;
    }
    if (key.bucket >= 1 && key.bucket <= 5) {
      Totals& b = buckets[key.bucket];
      b.entries += value.entries;
      b.chars += value.chars;
    }
  }
  for (const auto& entry : impl_->keys) {
    if (!in_range(entry.first.first))
      continue;
    ++points[entry.first.first].key_presses;
    period_keys[entry.first.second] += entry.second;
  }
  for (const auto& entry : impl_->code) {
    if (!in_range(entry.first))
      continue;
    period_code.keys += entry.second.keys;
    period_code.chars += entry.second.chars;
  }
  for (const auto& entry : impl_->speed) {
    if (!in_range(entry.first))
      continue;
    const SpeedCount& value = entry.second;
    period_peak = (std::max)(period_peak, value.peak);
    period_presses += value.presses;
    period_key_active += value.active_ms;
    DayAgg& day = points[entry.first];
    day.peak = (std::max)(day.peak, value.peak);
  }

  Totals total;
  total.entries = keyboard.entries + voice.entries;
  total.chars = keyboard.chars + voice.chars;
  total.active_ms = keyboard.active_ms;
  total.timed_chars = keyboard.timed_chars;
  uint64_t active_days = 0;
  uint64_t key_presses = 0;
  for (const auto& entry : period_keys)
    key_presses += entry.second;
  for (const auto& entry : points) {
    if (entry.second.entries > 0)
      ++active_days;
  }
  const DayAgg* today_agg = nullptr;
  auto today_it = points.find(actual_today);
  if (today_it != points.end())
    today_agg = &today_it->second;

  std::optional<double> average_speed;
  if (keyboard.active_ms > 0) {
    average_speed =
        static_cast<double>(keyboard.timed_chars) * 60000.0 /
        static_cast<double>(keyboard.active_ms);
  }
  std::optional<double> keystroke_rate;
  if (period_key_active > 0) {
    keystroke_rate = static_cast<double>(period_presses) * 1000.0 /
                     static_cast<double>(period_key_active);
  }
  std::optional<double> code_length;
  if (period_code.chars > 0) {
    code_length = static_cast<double>(period_code.keys) /
                  static_cast<double>(period_code.chars);
  }

  const std::string first_active =
      [&]() {
        for (const auto& entry : points) {
          if (entry.second.entries > 0)
            return entry.first;
        }
        return std::string();
      }();
  const std::string last_active =
      [&]() {
        std::string result;
        for (const auto& entry : points) {
          if (entry.second.entries > 0)
            result = entry.first;
        }
        return result;
      }();

  std::ostringstream out;
  out << "{\"ok\":true,\"enabled\":" << (impl_->enabled ? "true" : "false")
      << ",\"saveOk\":" << (impl_->save_ok ? "true" : "false")
      << ",\"today\":" << JsonString(actual_today)
      << ",\"rangeDays\":" << days
      << ",\"firstDay\":" << JsonString(first_day)
      << ",\"lastDay\":" << JsonString(last_day)
      << ",\"firstActiveDay\":" << JsonString(first_active)
      << ",\"lastActiveDay\":" << JsonString(last_active)
      << ",\"totals\":" << TotalsJson(total)
      << ",\"keyboard\":" << TotalsJson(keyboard)
      << ",\"voice\":" << TotalsJson(voice)
      << ",\"todayChars\":" << (today_agg ? today_agg->chars : 0)
      << ",\"todayEntries\":" << (today_agg ? today_agg->entries : 0)
      << ",\"activeDays\":" << active_days
      << ",\"metrics\":{\"averageSpeed\":" << JsonDouble(average_speed)
      << ",\"peakSpeed\":"
      << (period_peak > 0 ? std::to_string(period_peak) : "null")
      << ",\"keystrokeRate\":" << JsonDouble(keystroke_rate)
      << ",\"codeLength\":" << JsonDouble(code_length)
      << ",\"keyPresses\":" << key_presses << ",\"codeKeys\":"
      << period_code.keys << ",\"codeChars\":" << period_code.chars
      << ",\"keyActivityPresses\":" << period_presses
      << ",\"keyActivityMs\":" << period_key_active << "}";

  out << ",\"buckets\":[";
  for (int b = 1; b <= 5; ++b) {
    if (b > 1)
      out << ',';
    const Totals& t = buckets[b];
    out << "{\"bucket\":" << b << ",\"entries\":" << t.entries
        << ",\"chars\":" << t.chars << '}';
  }
  out << "],\"keys\":[";
  bool first_key = true;
  for (const HeatKey& key : HeatKeys()) {
    if (!first_key)
      out << ',';
    first_key = false;
    uint64_t count = 0;
    auto counted = period_keys.find(key.id);
    if (counted != period_keys.end())
      count = counted->second;
    out << "{\"id\":" << JsonString(key.id) << ",\"label\":"
        << JsonString(key.label) << ",\"row\":" << key.row
        << ",\"weight\":" << JsonDouble(std::optional<double>(key.weight))
        << ",\"count\":" << count << '}';
  }
  out << "],\"days\":[";
  bool first_entry = true;
  for (const auto& entry : points) {
    if (!first_entry)
      out << ',';
    first_entry = false;
    const DayAgg& d = entry.second;
    out << "{\"day\":" << JsonString(entry.first) << ",\"entries\":" << d.entries
        << ",\"chars\":" << d.chars
        << ",\"keyboardEntries\":" << d.keyboard_entries
        << ",\"keyboardChars\":" << d.keyboard_chars
        << ",\"voiceEntries\":" << d.voice_entries
        << ",\"voiceChars\":" << d.voice_chars
        << ",\"activeMs\":" << d.active_ms
        << ",\"timedChars\":" << d.timed_chars
        << ",\"keyPresses\":" << d.key_presses << ",\"peak\":" << d.peak << '}';
  }
  out << "],\"schemas\":[";
  bool first_schema = true;
  for (const auto& entry : period_schemas) {
    if (!first_schema)
      out << ',';
    first_schema = false;
    const Totals& t = entry.second;
    std::string name = entry.first;
    int64_t last_used = 0;
    auto stored = impl_->schemas.find(entry.first);
    if (stored != impl_->schemas.end()) {
      if (!stored->second.name.empty())
        name = stored->second.name;
      last_used = stored->second.last_used;
    }
    out << "{\"id\":" << JsonString(entry.first) << ",\"name\":"
        << JsonString(name) << ",\"entries\":" << t.entries
        << ",\"chars\":" << t.chars << ",\"lastUsed\":" << last_used << '}';
  }
  out << "]}";
  return out.str();
}

std::string Engine::HandleRequest(const std::string& json) {
  std::string command;
  if (!JsonStringField(json, "cmd", &command) &&
      !JsonStringField(json, "action", &command)) {
    return "{\"ok\":false,\"error\":\"missing_command\"}";
  }
  if (command == "report") {
    int days = 0;
    JsonIntField(json, "days", &days);
    std::string today;
    JsonStringField(json, "today", &today);
    return ReportJson(days, today);
  }
  if (command == "settings") {
    return SettingsJson();
  }
  if (command == "setEnabled") {
    bool enabled = false;
    if (!JsonBoolField(json, "enabled", &enabled))
      return "{\"ok\":false,\"error\":\"invalid_enabled\"}";
    if (!SetEnabled(enabled))
      return "{\"ok\":false,\"error\":\"save_failed\",\"saveOk\":false}";
    return SettingsJson();
  }
  if (command == "clear") {
    if (!Clear())
      return "{\"ok\":false,\"error\":\"save_failed\",\"saveOk\":false}";
    return "{\"ok\":true,\"cleared\":true,\"saveOk\":true}";
  }
  if (command == "ping") {
    return "{\"ok\":true}";
  }
  return "{\"ok\":false,\"error\":\"unknown_command\"}";
}

Engine& GlobalEngine() {
  static Engine engine(L"");
  return engine;
}

struct StatsPipeServer::Impl {
  Impl(Engine& engine, std::wstring requested_name)
      : engine(engine), name(std::move(requested_name)) {
    if (name.empty()) {
      wchar_t user[128] = {0};
      DWORD size = _countof(user);
      std::wstring suffix = L"user";
      if (GetUserNameW(user, &size) && user[0])
        suffix = user;
      name = std::wstring(kDefaultStatsPipePrefix) + suffix;
    }
  }

  Engine& engine;
  std::wstring name;
  std::atomic<bool> running{false};
  std::thread worker;

  void Serve() {
    while (running.load()) {
      HANDLE pipe = CreateNamedPipeW(
          name.c_str(), PIPE_ACCESS_DUPLEX,
          PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT |
              PIPE_REJECT_REMOTE_CLIENTS,
          8, kMaxRequestBytes, kMaxRequestBytes, 0, nullptr);
      if (pipe == INVALID_HANDLE_VALUE) {
        Sleep(50);
        continue;
      }
      const BOOL connected =
          ConnectNamedPipe(pipe, nullptr) ||
          GetLastError() == ERROR_PIPE_CONNECTED;
      if (!running.load()) {
        CloseHandle(pipe);
        break;
      }
      if (!connected) {
        CloseHandle(pipe);
        continue;
      }
      std::string request;
      char buffer[4096];
      bool overflow = false;
      while (request.size() < kMaxRequestBytes) {
        DWORD read = 0;
        if (!ReadFile(pipe, buffer, sizeof(buffer), &read, nullptr) || read == 0)
          break;
        request.append(buffer, buffer + read);
        if (request.find('\n') != std::string::npos)
          break;
      }
      if (request.size() > kMaxRequestBytes)
        overflow = true;
      std::string response =
          overflow ? "{\"ok\":false,\"error\":\"request_too_large\"}"
                   : engine.HandleRequest(request);
      response.push_back('\n');
      DWORD written = 0;
      WriteFile(pipe, response.data(), static_cast<DWORD>(response.size()),
                &written, nullptr);
      FlushFileBuffers(pipe);
      DisconnectNamedPipe(pipe);
      CloseHandle(pipe);
    }
  }
};

StatsPipeServer::StatsPipeServer(Engine& engine, std::wstring pipe_name)
    : impl_(std::make_unique<Impl>(engine, std::move(pipe_name))) {}
StatsPipeServer::~StatsPipeServer() {
  Stop();
}
bool StatsPipeServer::Start() {
  if (impl_->running.exchange(true))
    return true;
  impl_->worker = std::thread([this] { impl_->Serve(); });
  return true;
}
void StatsPipeServer::Stop() {
  if (!impl_->running.exchange(false))
    return;
  for (int attempt = 0; attempt < 100; ++attempt) {
    HANDLE wake = CreateFileW(impl_->name.c_str(), GENERIC_READ | GENERIC_WRITE,
                              0, nullptr, OPEN_EXISTING, 0, nullptr);
    if (wake != INVALID_HANDLE_VALUE) {
      CloseHandle(wake);
      break;
    }
    Sleep(10);
  }
  if (impl_->worker.joinable())
    impl_->worker.join();
}
const std::wstring& StatsPipeServer::Name() const {
  return impl_->name;
}

namespace {
std::mutex g_stats_server_mutex;
std::unique_ptr<StatsPipeServer> g_stats_server;
}  // namespace

bool StartStatsServer() {
  std::lock_guard<std::mutex> lock(g_stats_server_mutex);
  if (g_stats_server)
    return true;
  Engine& engine = GlobalEngine();
  engine.Initialize();
  auto server = std::make_unique<StatsPipeServer>(engine);
  if (!server->Start())
    return false;
  g_stats_server = std::move(server);
  return true;
}

void StopStatsServer() {
  std::lock_guard<std::mutex> lock(g_stats_server_mutex);
  if (g_stats_server) {
    g_stats_server->Stop();
    g_stats_server.reset();
  }
  GlobalEngine().Flush();
}

namespace {

// A deliberately small JSON well-formedness check for self-test responses.
// It verifies quoting, escapes and bracket nesting, without depending on any
// external JSON library inside WeaselServer.
bool JsonBalanced(const std::string& text) {
  std::vector<char> stack;
  bool quoted = false;
  bool escaped = false;
  for (char c : text) {
    if (quoted) {
      if (escaped) {
        escaped = false;
      } else if (c == '\\') {
        escaped = true;
      } else if (c == '"') {
        quoted = false;
      } else if (static_cast<unsigned char>(c) < 0x20) {
        return false;
      }
      continue;
    }
    if (c == '"') {
      quoted = true;
    } else if (c == '{' || c == '[') {
      stack.push_back(c);
    } else if (c == '}' || c == ']') {
      if (stack.empty())
        return false;
      const char open = stack.back();
      if ((c == '}' && open != '{') || (c == ']' && open != '['))
        return false;
      stack.pop_back();
    }
  }
  return !quoted && !escaped && stack.empty();
}

size_t CountOccurrences(const std::string& text, const std::string& needle) {
  size_t count = 0;
  size_t at = 0;
  while (!needle.empty() && (at = text.find(needle, at)) != std::string::npos) {
    ++count;
    at += needle.size();
  }
  return count;
}

bool ReadFileBytes(const std::wstring& path, std::string* bytes) {
  std::ifstream in(path, std::ios::binary);
  if (!in)
    return false;
  std::ostringstream out;
  out << in.rdbuf();
  *bytes = out.str();
  return true;
}

bool WriteReport(const std::wstring& path, const std::string& text) {
  std::ofstream out(path, std::ios::binary | std::ios::trunc);
  if (!out)
    return false;
  out << text;
  out.flush();
  return static_cast<bool>(out);
}

bool PipeRoundTrip(const std::wstring& name,
                   const std::string& request,
                   std::string* response) {
  HANDLE pipe = INVALID_HANDLE_VALUE;
  for (int attempt = 0; attempt < 200; ++attempt) {
    pipe = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                       OPEN_EXISTING, 0, nullptr);
    if (pipe != INVALID_HANDLE_VALUE)
      break;
    Sleep(10);
  }
  if (pipe == INVALID_HANDLE_VALUE)
    return false;
  DWORD written = 0;
  const std::string line = request + "\n";
  BOOL ok = WriteFile(pipe, line.data(), static_cast<DWORD>(line.size()),
                      &written, nullptr);
  std::string received;
  if (ok) {
    for (int attempt = 0; attempt < 300; ++attempt) {
      DWORD available = 0;
      if (!PeekNamedPipe(pipe, nullptr, 0, nullptr, &available, nullptr)) {
        ok = FALSE;
        break;
      }
      if (available > 0) {
        char buffer[4096];
        DWORD read = 0;
        if (!ReadFile(pipe, buffer, sizeof(buffer), &read, nullptr) || read == 0)
          break;
        received.append(buffer, buffer + read);
        if (received.find('\n') != std::string::npos)
          break;
      } else {
        Sleep(10);
      }
    }
  }
  CloseHandle(pipe);
  *response = received;
  return ok && !received.empty();
}

int RunStatsSelfTest(const std::wstring& report_path) {
  std::ostringstream report;
  int failures = 0;
  auto check = [&](bool condition, const std::string& name,
                   const std::string& detail = {}) {
    report << (condition ? "PASS " : "FAIL ") << name;
    if (!detail.empty())
      report << " | " << detail;
    report << "\n";
    if (!condition)
      ++failures;
  };

  wchar_t temp[MAX_PATH] = {0};
  const DWORD temp_len = GetTempPathW(MAX_PATH, temp);
  std::wstring directory;
  if (temp_len > 0 && temp_len < MAX_PATH) {
    directory = temp;
    directory += L"BambooIME-StatsSelfTest-";
    directory += std::to_wstring(GetCurrentProcessId());
    directory += L"-";
    directory += std::to_wstring(GetTickCount64());
  }
  report << "BambooIME n27 input statistics self-test\n";
  report << "isolatedDir=" << WideToUtf8(directory) << "\n";
  check(!directory.empty(), "temporary directory path");
  if (directory.empty()) {
    WriteReport(report_path, report.str());
    return 1;
  }

  const std::string day = "2026-12-25";
  {
    Engine engine(directory);
    check(engine.Initialize(), "fresh Engine::Initialize");
    check(engine.IsEnabled(), "enabled by default");
    const std::string empty = engine.ReportJson(0, day);
    check(JsonBalanced(empty), "empty report is balanced JSON");
    check(empty.find("\"totals\":{\"entries\":0,\"chars\":0") !=
              std::string::npos,
          "empty report totals are zero");
    check(empty.find("\"averageSpeed\":null") != std::string::npos &&
              empty.find("\"peakSpeed\":null") != std::string::npos &&
              empty.find("\"keystrokeRate\":null") != std::string::npos &&
              empty.find("\"codeLength\":null") != std::string::npos,
          "empty report has null metrics");
    check(empty.find("\"days\":[]") != std::string::npos,
          "all-time empty report has no artificial day");

    // Five coding keys, then two Han commits and one non-Han commit.
    const char* key_ids[] = {"q", "w", "e", "n", "i"};
    const uint64_t key_ms[] = {1000, 1150, 1300, 1450, 1600};
    for (int i = 0; i < 5; ++i)
      engine.RecordKeyAt(key_ids[i], true, key_ms[i], day);
    engine.RecordRimeCommitAt(u8"\u4f60\u597d", "luna",
                              u8"\u6708\u767d", 2000, 1001, day);
    engine.RecordRimeCommitAt(u8"\u6d4b\u8bd5\u4e00\u4e0b\u5427", "luna",
                              u8"\u6708\u767d", 3500, 1002, day);
    engine.RecordRimeCommitAt("abc", "luna", u8"\u6708\u767d", 4000, 1003,
                              day);
    engine.RecordRimeCommitAt(u8"\u4f60", "luna", u8"\u6708\u767d", 15000,
                              1004, day);
    engine.RecordVoiceAt(L"\u8bed\u97f3\u8f93\u5165", day);
    engine.RecordVoiceAt(L"Hello", day);
    engine.RecordVoiceAt(L"   ", day);
    check(engine.Flush(), "Engine::Flush");

    std::string disk;
    check(ReadFileBytes(engine.FilePath(), &disk),
          "stats file exists under isolated directory");
    check(disk.find("BAMBOO-STATS 1") == 0, "stats file header");
    check(disk.find(u8"\u4f60\u597d") == std::string::npos &&
              disk.find(u8"\u6d4b\u8bd5\u4e00\u4e0b\u5427") ==
                  std::string::npos &&
              disk.find("Hello") == std::string::npos &&
              disk.find(u8"\u8bed\u97f3\u8f93\u5165") == std::string::npos,
          "persisted file contains aggregates only, no committed text");
    check(disk.find("luna") == std::string::npos,
          "schema id is hex-encoded in the persisted file");

    const std::string report7 = engine.ReportJson(7, day);
    const std::string report30 = engine.ReportJson(30, day);
    const std::string reportAll = engine.ReportJson(0, day);
    report << "report7=" << report7 << "\n";
    report << "report30=" << report30 << "\n";
    check(JsonBalanced(report7) && JsonBalanced(report30) &&
              JsonBalanced(reportAll),
          "reports are balanced JSON");
    check(report7.find("\"rangeDays\":7") != std::string::npos &&
              CountOccurrences(report7, "\"day\":") == 7 &&
              CountOccurrences(report30, "\"day\":") == 30 &&
              CountOccurrences(reportAll, "\"day\":") == 1,
          "report range is padded to 7/30 days and all-time starts at first day");
    check(report7.find("\"firstDay\":\"2026-12-19\",\"lastDay\":\"2026-12-25\"") !=
              std::string::npos,
          "7-day window dates");
    check(report7.find("\"totals\":{\"entries\":5,\"chars\":12,") !=
                  std::string::npos &&
              report7.find("\"keyboard\":{\"entries\":3,\"chars\":8,") !=
                  std::string::npos &&
              report7.find("\"voice\":{\"entries\":2,\"chars\":4,") !=
                  std::string::npos,
          "keyboard/voice totals 5 entries and 12 chars");
    check(report7.find("\"todayChars\":12,\"todayEntries\":5,") !=
                  std::string::npos &&
              report7.find("\"activeDays\":1") != std::string::npos,
          "today and active-day counters");
    check(report7.find("\"metrics\":{\"averageSpeed\":200,\"peakSpeed\":42,") !=
                  std::string::npos &&
              report7.find("\"keystrokeRate\":5,\"codeLength\":0.625,") !=
                  std::string::npos &&
              report7.find("\"keyPresses\":5,\"codeKeys\":5,\"codeChars\":8,") !=
                  std::string::npos &&
              report7.find("\"keyActivityPresses\":5,\"keyActivityMs\":1000") !=
                  std::string::npos,
          "speed, peak, keystroke rate, code length and key counters");
    check(report7.find("\"buckets\":[{\"bucket\":1,\"entries\":1,\"chars\":1},"
                       "{\"bucket\":2,\"entries\":1,\"chars\":2},"
                       "{\"bucket\":3,\"entries\":0,\"chars\":0},"
                       "{\"bucket\":4,\"entries\":1,\"chars\":4},"
                       "{\"bucket\":5,\"entries\":1,\"chars\":5}]") !=
              std::string::npos,
          "1/2/3/4/5 Han buckets with keyboard and voice input");
    check(report7.find("\"id\":\"1\",\"label\":\"1\",\"row\":0,\"weight\":1,"
                       "\"count\":0}") != std::string::npos &&
              report7.find("\"id\":\"q\",\"label\":\"Q\",\"row\":1,\"weight\":1,"
                       "\"count\":1}") != std::string::npos &&
              report7.find("\"id\":\"i\",\"label\":\"I\",\"row\":1,\"weight\":1,"
                           "\"count\":1}") != std::string::npos &&
              report7.find("\"id\":\"r\",\"label\":\"R\",\"row\":1,\"weight\":1,"
                           "\"count\":0}") != std::string::npos &&
              report7.find("\"id\":\"voice\"") == std::string::npos,
          "Windows heatmap has digits and no voice key, including zero-count keys");
    check(report7.find("\"schemas\":[{\"id\":\"luna\",\"name\":"
                       "\"\xe6\x9c\x88\xe7\x99\xbd\",\"entries\":3,"
                       "\"chars\":8,\"lastUsed\":1004}]") != std::string::npos,
          "schema ranking uses Han commits only (non-Han commit ignored)");

    // Round-trip through a fresh engine reading the same aggregate file.
    {
      Engine reloaded(directory);
      check(reloaded.Initialize(), "reload persisted aggregates");
      const std::string again = reloaded.ReportJson(7, day);
      check(again == report7, "reloaded report equals in-memory report");
    }

    // Built-in dispatch: disable, ensure new samples are ignored, and verify
    // trackers do not bridge the disabled interval after re-enabling.
    check(JsonBalanced(engine.HandleRequest(R"({"cmd":"ping"})")) &&
              engine.HandleRequest(R"({"cmd":"ping"})") ==
                  R"({"ok":true})",
          "IPC ping");
    check(engine.HandleRequest(R"({"cmd":"nope"})") ==
              R"({"ok":false,"error":"unknown_command"})",
          "unknown IPC command is rejected");
    check(engine.HandleRequest("{}") ==
              R"({"ok":false,"error":"missing_command"})",
          "missing command is rejected");
    check(engine.HandleRequest(R"({"cmd":"setEnabled"})") ==
              R"({"ok":false,"error":"invalid_enabled"})",
          "invalid enabled value is rejected");
    check(engine.HandleRequest(R"({"cmd":"setEnabled","enabled":false})")
              .find("\"enabled\":false") != std::string::npos &&
              !engine.IsEnabled(),
          "setEnabled false through request");
    engine.RecordKeyAt("x", true, 16000, day);
    engine.RecordRimeCommitAt(u8"\u65b0\u6587\u5b57", "luna",
                              u8"\u6708\u767d", 17000, 1005, day);
    engine.RecordVoiceAt(L"\u8bed\u97f3", day);
    engine.MarkSchemaUsedAt("other", "Other", 1006);
    check(engine.ReportJson(7, day).find("\"totals\":{\"entries\":5,\"chars\":12,") !=
              std::string::npos,
          "disabled samples and schema mark are ignored");
    check(engine.HandleRequest(R"({"cmd":"setEnabled","enabled":true})")
              .find("\"enabled\":true") != std::string::npos &&
              engine.IsEnabled(),
          "re-enable through request");
    engine.RecordKeyAt("y", true, 30000, day);
    const std::string afterDisable = engine.ReportJson(7, day);
    // y 是编码键：关闭期间的 x 必须被忽略，但重开后这次 y 要同时计入按键与编码键。
    check(afterDisable.find("\"keyPresses\":6,\"codeKeys\":6,\"codeChars\":8,") !=
                  std::string::npos &&
              afterDisable.find("\"keyActivityPresses\":6,\"keyActivityMs\":1000") !=
                  std::string::npos,
          "re-enabled key press is counted without bridging disabled gap");
    const std::string settings = engine.HandleRequest(R"({"cmd":"settings"})");
    check(JsonBalanced(settings) && settings.find("\"enabled\":true") !=
                                        std::string::npos &&
              settings.find("\"saveOk\":true") != std::string::npos,
          "settings response");
    check(engine.HandleRequest(R"({"cmd":"report","days":7,"today":"2026-12-25"})") ==
              afterDisable,
          "report request via HandleRequest");

    // End-to-end named-pipe test on a private name, never the production pipe.
    const std::wstring pipe_name =
        L"\\\\.\\pipe\\BambooIMEStats-SelfTest-" +
        std::to_wstring(GetCurrentProcessId()) + L"-" +
        std::to_wstring(GetTickCount64());
    {
      StatsPipeServer server(engine, pipe_name);
      check(server.Start(), "private statistics pipe starts");
      std::string ping, settings_reply, clear_reply, missing;
      check(PipeRoundTrip(pipe_name, R"({"cmd":"ping"})", &ping) &&
                ping == "{\"ok\":true}\n",
            "named-pipe ping round trip", ping);
      check(PipeRoundTrip(pipe_name, R"({"cmd":"settings"})", &settings_reply) &&
                settings_reply == settings + "\n",
            "named-pipe settings round trip");
      check(PipeRoundTrip(pipe_name, R"({"cmd":"clear"})", &clear_reply) &&
                clear_reply ==
                    "{\"ok\":true,\"cleared\":true,\"saveOk\":true}\n",
            "named-pipe clear round trip", clear_reply);
      const std::string cleared = engine.ReportJson(7, day);
      check(cleared.find("\"totals\":{\"entries\":0,\"chars\":0,") !=
                std::string::npos,
            "clear removes counters");
      check(PipeRoundTrip(pipe_name, R"({"cmd":"bogus"})", &missing) &&
                missing == "{\"ok\":false,\"error\":\"unknown_command\"}\n",
            "named-pipe error round trip", missing);
      server.Stop();
      check(PipeRoundTrip(pipe_name, R"({"cmd":"ping"})", &missing) == false,
            "statistics pipe closes after Stop");
    }
  }

  const std::wstring stats_file = directory + L"\\input-stats.tsv";
  DeleteFileW(stats_file.c_str());
  DeleteFileW((stats_file + L".tmp").c_str());
  RemoveDirectoryW(directory.c_str());
  check(GetFileAttributesW(directory.c_str()) == INVALID_FILE_ATTRIBUTES,
        "isolated temporary directory cleaned up");
  report << "RESULT " << (failures == 0 ? "PASS" : "FAIL");
  report << " failures=" << failures << "\n";
  if (!WriteReport(report_path, report.str()))
    return 1;
  return failures == 0 ? 0 : 1;
}

bool ParseSelftestReportPath(const wchar_t* command_line,
                             std::wstring* report_path) {
  if (!command_line)
    return false;
  std::wstring line = command_line;
  const std::wstring flag = L"/bamboo-stats-selftest";
  const size_t at = line.find(flag);
  if (at == std::wstring::npos)
    return false;
  size_t pos = at + flag.size();
  while (pos < line.size() && iswspace(line[pos]))
    ++pos;
  if (pos >= line.size())
    return false;
  if (line[pos] == L'"') {
    const size_t end = line.find(L'"', pos + 1);
    if (end == std::wstring::npos)
      return false;
    *report_path = line.substr(pos + 1, end - pos - 1);
  } else {
    size_t end = pos;
    while (end < line.size() && !iswspace(line[end]))
      ++end;
    *report_path = line.substr(pos, end - pos);
  }
  return !report_path->empty();
}

}  // namespace

int RunBambooStatsCommand(LPCWSTR command_line) {
  if (!command_line || std::wstring(command_line).find(
                           L"/bamboo-stats-selftest") == std::wstring::npos)
    return -1;
  std::wstring report_path;
  if (!ParseSelftestReportPath(command_line, &report_path))
    return 2;
  return RunStatsSelfTest(report_path);
}

}  // namespace weasel::bamboo::stats
