#include "stdafx.h"
#include "ClipboardStore.h"

#ifdef max
#undef max
#endif
#ifdef min
#undef min
#endif
#include <algorithm>
#include <cctype>
#include <ctime>
#include <fstream>
#include <sstream>

namespace bamboo {

namespace {

std::wstring Trim(const std::wstring& text) {
  const size_t first = text.find_first_not_of(L" \t\r\n");
  if (first == std::wstring::npos)
    return std::wstring();
  const size_t last = text.find_last_not_of(L" \t\r\n");
  return text.substr(first, last - first + 1);
}

std::wstring LowerAscii(std::wstring text) {
  for (wchar_t& c : text) {
    if (c >= L'A' && c <= L'Z')
      c = static_cast<wchar_t>(c - L'A' + L'a');
  }
  return text;
}

std::wstring StripQuotes(const std::wstring& value) {
  std::wstring v = Trim(value);
  if (v.size() >= 2 &&
      ((v.front() == L'"' && v.back() == L'"') ||
       (v.front() == L'\'' && v.back() == L'\'')))
    v = v.substr(1, v.size() - 2);
  return v;
}

// 设置中心把 clipboard.ini 写成 UTF-8 无 BOM（文件里有中文关键词，如默认的
// “密码”“口令”）。GetPrivateProfileStringW 只认 ANSI / UTF-16，读这种文件会把
// 中文读成乱码，所以这里自己按 UTF-8 解码并逐行解析，键名与 C# ClipboardSettings
// 的解析规则保持一致：只认 [clipboard] 段，键名/段名大小写不敏感，忽略空行与
// ; # 开头的注释行，值去掉首尾空白。
std::wstring DecodeUtf8(const std::string& bytes);

std::wstring ReadIni(const std::wstring& path,
                     const wchar_t* section,
                     const wchar_t* key,
                     const wchar_t* fallback) {
  std::ifstream file(path.c_str(), std::ios::binary);
  if (!file)
    return fallback;
  std::ostringstream buffer;
  buffer << file.rdbuf();
  std::string bytes = buffer.str();
  if (bytes.size() >= 3 && static_cast<unsigned char>(bytes[0]) == 0xEF &&
      static_cast<unsigned char>(bytes[1]) == 0xBB &&
      static_cast<unsigned char>(bytes[2]) == 0xBF)
    bytes.erase(0, 3);
  const std::wstring text = DecodeUtf8(bytes);
  const std::wstring wanted_section = LowerAscii(section ? section : L"");
  const std::wstring wanted_key = LowerAscii(key ? key : L"");
  bool in_section = false;
  bool found = false;
  std::wstring value;
  std::wstringstream lines(text);
  std::wstring raw;
  while (std::getline(lines, raw)) {
    const std::wstring line = Trim(raw);
    if (line.empty() || line[0] == L';' || line[0] == L'#')
      continue;
    if (line[0] == L'[') {
      const size_t close = line.find(L']');
      const std::wstring name =
          close == std::wstring::npos ? line.substr(1)
                                      : line.substr(1, close - 1);
      in_section = LowerAscii(Trim(name)) == wanted_section;
      continue;
    }
    if (!in_section)
      continue;
    const size_t eq = line.find(L'=');
    if (eq == std::wstring::npos)
      continue;
    if (LowerAscii(Trim(line.substr(0, eq))) != wanted_key)
      continue;
    value = Trim(line.substr(eq + 1));
    found = true;
  }
  return found ? value : std::wstring(fallback ? fallback : L"");
}

// 去掉行尾注释（; 或 #）。只用于布尔/数字键；sensitive_words 可以合法包含这些
// 字符（与 C# ClipboardSettings.Parse 的行为一致）。
std::wstring StripInlineComment(const std::wstring& value) {
  const size_t at = value.find_first_of(L";#");
  return at == std::wstring::npos ? value : Trim(value.substr(0, at));
}

int ReadIniInt(const std::wstring& path,
               const wchar_t* section,
               const wchar_t* key,
               int fallback) {
  const std::wstring raw = ReadIni(path, section, key, L"");
  if (raw.empty())
    return fallback;
  wchar_t* end = nullptr;
  const long value = wcstol(raw.c_str(), &end, 10);
  if (end == raw.c_str())
    return fallback;
  return static_cast<int>(value);
}

bool ReadIniBool(const std::wstring& path,
                 const wchar_t* section,
                 const wchar_t* key,
                 bool fallback) {
  const std::wstring raw =
      LowerAscii(StripInlineComment(Trim(ReadIni(path, section, key, L""))));
  if (raw.empty())
    return fallback;
  if (raw == L"1" || raw == L"true" || raw == L"yes" || raw == L"on")
    return true;
  if (raw == L"0" || raw == L"false" || raw == L"no" || raw == L"off")
    return false;
  return fallback;
}

void AppendUtf8(std::string& out, unsigned int cp) {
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

std::string EncodeUtf8(const std::wstring& text) {
  std::string out;
  out.reserve(text.size() * 2);
  for (size_t i = 0; i < text.size(); ++i) {
    unsigned int cp = static_cast<unsigned int>(text[i]);
    if (cp >= 0xD800 && cp <= 0xDBFF && i + 1 < text.size()) {
      const unsigned int low = static_cast<unsigned int>(text[i + 1]);
      if (low >= 0xDC00 && low <= 0xDFFF) {
        cp = 0x10000 + ((cp - 0xD800) << 10) + (low - 0xDC00);
        ++i;
      }
    }
    if (cp >= 0xD800 && cp <= 0xDFFF)
      cp = 0xFFFD;
    AppendUtf8(out, cp);
  }
  return out;
}

std::wstring DecodeUtf8(const std::string& bytes) {
  std::wstring out;
  size_t i = 0;
  auto next_cont = [&](size_t at, unsigned int* value) -> bool {
    if (at >= bytes.size())
      return false;
    const unsigned char c = static_cast<unsigned char>(bytes[at]);
    if ((c & 0xC0) != 0x80)
      return false;
    *value = c & 0x3F;
    return true;
  };
  while (i < bytes.size()) {
    const unsigned char c = static_cast<unsigned char>(bytes[i]);
    unsigned int cp = 0;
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
      out.push_back(0xFFFD);
      ++i;
      continue;
    }
    bool ok = true;
    for (size_t k = 0; k < extra; ++k) {
      unsigned int cont = 0;
      if (!next_cont(i + 1 + k, &cont)) {
        ok = false;
        break;
      }
      cp = (cp << 6) | cont;
    }
    if (!ok) {
      out.push_back(0xFFFD);
      ++i;
      continue;
    }
    i += extra + 1;
    if (cp <= 0xFFFF) {
      out.push_back(static_cast<wchar_t>(cp));
    } else {
      cp -= 0x10000;
      out.push_back(static_cast<wchar_t>(0xD800 + (cp >> 10)));
      out.push_back(static_cast<wchar_t>(0xDC00 + (cp & 0x3FF)));
    }
  }
  return out;
}

const char kBase64[] =
    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

std::string Base64Encode(const std::string& input) {
  std::string out;
  out.reserve((input.size() + 2) / 3 * 4);
  size_t i = 0;
  while (i + 2 < input.size()) {
    const unsigned int v = (static_cast<unsigned char>(input[i]) << 16) |
                           (static_cast<unsigned char>(input[i + 1]) << 8) |
                           static_cast<unsigned char>(input[i + 2]);
    out.push_back(kBase64[(v >> 18) & 63]);
    out.push_back(kBase64[(v >> 12) & 63]);
    out.push_back(kBase64[(v >> 6) & 63]);
    out.push_back(kBase64[v & 63]);
    i += 3;
  }
  if (i + 1 == input.size()) {
    const unsigned int v = static_cast<unsigned char>(input[i]) << 16;
    out.push_back(kBase64[(v >> 18) & 63]);
    out.push_back(kBase64[(v >> 12) & 63]);
    out.push_back('=');
    out.push_back('=');
  } else if (i + 2 == input.size()) {
    const unsigned int v = (static_cast<unsigned char>(input[i]) << 16) |
                           (static_cast<unsigned char>(input[i + 1]) << 8);
    out.push_back(kBase64[(v >> 18) & 63]);
    out.push_back(kBase64[(v >> 12) & 63]);
    out.push_back(kBase64[(v >> 6) & 63]);
    out.push_back('=');
  }
  return out;
}

bool Base64Decode(const std::string& input, std::string* output) {
  output->clear();
  int value = 0;
  int bits = -8;
  for (const char ch : input) {
    if (ch == '=')
      break;
    if (ch == ' ' || ch == '\r' || ch == '\n' || ch == '\t')
      continue;
    int index = -1;
    if (ch >= 'A' && ch <= 'Z')
      index = ch - 'A';
    else if (ch >= 'a' && ch <= 'z')
      index = ch - 'a' + 26;
    else if (ch >= '0' && ch <= '9')
      index = ch - '0' + 52;
    else if (ch == '+')
      index = 62;
    else if (ch == '/')
      index = 63;
    else
      return false;
    value = (value << 6) + index;
    bits += 6;
    if (bits >= 0) {
      output->push_back(static_cast<char>((value >> bits) & 0xFF));
      bits -= 8;
    }
  }
  return true;
}

bool ContainsAny(const std::wstring& haystack, const wchar_t* const* needles,
                 size_t count) {
  for (size_t i = 0; i < count; ++i) {
    if (haystack.find(needles[i]) != std::wstring::npos)
      return true;
  }
  return false;
}

bool LooksLikeLink(const std::wstring& text) {
  if (text.empty() || text.size() > 2048)
    return false;
  for (const wchar_t c : text) {
    if (iswspace(c))
      return false;
  }
  const std::wstring lower = LowerAscii(text);
  const wchar_t* schemes[] = {L"http://", L"https://", L"ftp://", L"www."};
  for (const wchar_t* scheme : schemes) {
    const size_t n = wcslen(scheme);
    if (lower.compare(0, n, scheme) == 0) {
      if (lower.size() <= n + 3)
        return false;
      return lower.find(L'.', n) != std::wstring::npos;
    }
  }
  return false;
}

bool LooksLikeEmail(const std::wstring& text) {
  if (text.size() < 5 || text.size() > 256)
    return false;
  const size_t at = text.find(L'@');
  if (at == std::wstring::npos || at == 0 || at + 1 >= text.size())
    return false;
  if (text.find(L'@', at + 1) != std::wstring::npos)
    return false;
  for (const wchar_t c : text) {
    if (iswspace(c))
      return false;
  }
  const std::wstring domain = text.substr(at + 1);
  if (domain.find(L'.') == std::wstring::npos || domain.front() == L'.' ||
      domain.back() == L'.')
    return false;
  for (const wchar_t c : text) {
    const bool allowed = iswalnum(c) || c == L'@' || c == L'.' || c == L'_' ||
                         c == L'-' || c == L'+';
    if (!allowed)
      return false;
  }
  return true;
}

bool LooksLikePhone(const std::wstring& text) {
  if (text.size() < 7 || text.size() > 24)
    return false;
  int digits = 0;
  std::wstring only_digits;
  bool separator = false;
  for (const wchar_t c : text) {
    if (iswdigit(c)) {
      ++digits;
      only_digits.push_back(c);
    } else if (c == L' ' || c == L'-' || c == L'+' || c == L'(' ||
               c == L')' || c == L'.') {
      separator = true;
    } else {
      return false;
    }
  }
  if (digits < 7 || digits > 15)
    return false;
  if (only_digits.size() == 11 && only_digits[0] == L'1' &&
      (only_digits[1] == L'3' || only_digits[1] == L'4' || only_digits[1] == L'5' ||
       only_digits[1] == L'6' || only_digits[1] == L'7' || only_digits[1] == L'8' ||
       only_digits[1] == L'9'))
    return true;
  if (text[0] == L'+' || separator)
    return true;
  return false;
}

bool LooksLikeAddress(const std::wstring& text) {
  if (text.size() < 6 || text.size() > 200)
    return false;
  for (const wchar_t c : text) {
    if (c == L'\n' || c == L'\r')
      return false;
  }
  bool has_digit = false;
  for (const wchar_t c : text) {
    if (iswdigit(c)) {
      has_digit = true;
      break;
    }
  }
  const wchar_t* regions[] = {L"省", L"市", L"区", L"县", L"镇",
                              L"街道", L"路", L"街", L"号", L"室",
                              L"楼", L"栋", L"单元", L"村"};
  if (has_digit &&
      ContainsAny(text, regions, _countof(regions)))
    return true;
  const wchar_t* strong[] = {L"省", L"区", L"县", L"镇", L"街道", L"村"};
  return ContainsAny(text, strong, _countof(strong));
}

bool IsEmailLocalChar(wchar_t c) {
  return iswalnum(c) || c == L'.' || c == L'_' || c == L'-' || c == L'+';
}

bool IsEmailDomainChar(wchar_t c) {
  return iswalnum(c) || c == L'.' || c == L'-';
}

// n19: a text entry is multi-label.  These scanners look for a recognisable
// link / e-mail address / phone number / address *inside* a longer piece of
// text ("详见 https://…", "收货地址：北京市海淀区…，电话 138…").  A text that is
// exactly one kind is still found by the same scan, so the old single-label
// behaviour is preserved for whole-text entries.
bool TextHasLink(const std::wstring& text) {
  const std::wstring lower = LowerAscii(text);
  const wchar_t* schemes[] = {L"http://", L"https://", L"ftp://", L"www."};
  const wchar_t trail[] = L".,;:!?)]}>\"'。，；：！？）】」』、";
  for (const wchar_t* scheme : schemes) {
    const size_t n = wcslen(scheme);
    size_t pos = 0;
    while ((pos = lower.find(scheme, pos)) != std::wstring::npos) {
      size_t end = pos;
      while (end < text.size() && !iswspace(text[end]))
        ++end;
      std::wstring token = text.substr(pos, end - pos);
      while (!token.empty() && wcschr(trail, token.back()) != nullptr)
        token.pop_back();
      if (LooksLikeLink(token))
        return true;
      pos += n;
    }
  }
  return false;
}

bool TextHasEmail(const std::wstring& text) {
  size_t at = text.find(L'@');
  while (at != std::wstring::npos) {
    size_t start = at;
    while (start > 0 && IsEmailLocalChar(text[start - 1]))
      --start;
    size_t end = at + 1;
    while (end < text.size() && IsEmailDomainChar(text[end]))
      ++end;
    if (end > at + 1) {
      const std::wstring token = text.substr(start, end - start);
      if (LooksLikeEmail(token))
        return true;
    }
    at = text.find(L'@', at + 1);
  }
  return false;
}

bool TextHasPhone(const std::wstring& text) {
  auto is_phone_char = [](wchar_t c) {
    return iswdigit(c) || c == L' ' || c == L'-' || c == L'+' || c == L'(' ||
           c == L')' || c == L'.';
  };
  auto is_sep = [](wchar_t c) {
    return c == L' ' || c == L'-' || c == L'+' || c == L'(' || c == L')' ||
           c == L'.';
  };
  for (size_t i = 0; i < text.size(); ++i) {
    const wchar_t c = text[i];
    if (!(c == L'+' || iswdigit(c)))
      continue;
    if (i > 0 && is_phone_char(text[i - 1]))
      continue;
    size_t end = i;
    while (end < text.size() && is_phone_char(text[end]))
      ++end;
    std::wstring token = text.substr(i, end - i);
    while (!token.empty() && is_sep(token.back()))
      token.pop_back();
    if (LooksLikePhone(token))
      return true;
    if (end > i)
      i = end - 1;
  }
  return false;
}

bool TextHasAddress(const std::wstring& text) {
  size_t start = 0;
  while (start <= text.size()) {
    size_t end = text.find_first_of(L"\r\n", start);
    if (end == std::wstring::npos)
      end = text.size();
    const std::wstring line = Trim(text.substr(start, end - start));
    if (!line.empty() && LooksLikeAddress(line))
      return true;
    if (end == text.size())
      break;
    start = end + 1;
  }
  return false;
}

bool EntryHasKind(const ClipboardEntry& entry,
                  ClipboardKind kind,
                  const ClipboardPrefs& prefs) {
  if (entry.kind == ClipboardKind::Image)
    return kind == ClipboardKind::Image;
  if (kind == ClipboardKind::Image)
    return false;
  if (kind == ClipboardKind::Text)
    return true;
  switch (kind) {
    case ClipboardKind::Link:
      return prefs.detectLinks && TextHasLink(entry.text);
    case ClipboardKind::Email:
      return prefs.detectContacts && TextHasEmail(entry.text);
    case ClipboardKind::Phone:
      return prefs.detectContacts && TextHasPhone(entry.text);
    case ClipboardKind::Address:
      return prefs.detectAddress && TextHasAddress(entry.text);
    default:
      return false;
  }
}

std::wstring JoinPath(const std::wstring& dir, const std::wstring& name) {
  if (dir.empty())
    return name;
  if (dir.back() == L'\\' || dir.back() == L'/')
    return dir + name;
  return dir + L"\\" + name;
}

}  // namespace

ClipboardPrefs DefaultClipboardPrefs() { return ClipboardPrefs(); }

ClipboardPrefs NormalizeClipboardPrefs(const ClipboardPrefs& prefs) {
  ClipboardPrefs out = prefs;
  out.maxItems = std::max(kClipboardMinItems,
                          std::min(kClipboardMaxItems, out.maxItems));
  out.sensitiveWords = Trim(out.sensitiveWords);
  return out;
}

std::wstring ClipboardConfigPath(const std::wstring& config_dir) {
  return JoinPath(config_dir, L"clipboard.ini");
}

std::wstring ClipboardHistoryPath(const std::wstring& config_dir) {
  return JoinPath(config_dir, L"bamboo-clipboard.dat");
}

std::wstring ClipboardImageDir(const std::wstring& config_dir) {
  return JoinPath(config_dir, L"bamboo-clipboard-images");
}

ClipboardPrefs LoadClipboardPrefs(const std::wstring& config_dir) {
  const std::wstring path = ClipboardConfigPath(config_dir);
  ClipboardPrefs prefs;
  prefs.enabled = ReadIniBool(path, L"clipboard", L"enabled", true);
  prefs.maxItems = ReadIniInt(path, L"clipboard", L"max_items",
                              kClipboardDefaultMaxItems);
  prefs.maskSensitive =
      ReadIniBool(path, L"clipboard", L"mask_sensitive", true);
  prefs.sensitiveWords = StripQuotes(ReadIni(
      path, L"clipboard", L"sensitive_words", L"密码,password,口令"));
  prefs.singleLine = ReadIniBool(path, L"clipboard", L"single_line", false);
  prefs.detectLinks = ReadIniBool(path, L"clipboard", L"detect_links", true);
  prefs.detectContacts =
      ReadIniBool(path, L"clipboard", L"detect_contacts", true);
  prefs.detectAddress =
      ReadIniBool(path, L"clipboard", L"detect_address", true);
  return NormalizeClipboardPrefs(prefs);
}

const wchar_t* ClipboardKindLabel(ClipboardKind kind) {
  switch (kind) {
    case ClipboardKind::Link:
      return L"链接";
    case ClipboardKind::Phone:
      return L"电话";
    case ClipboardKind::Email:
      return L"邮箱";
    case ClipboardKind::Address:
      return L"地址";
    case ClipboardKind::Image:
      return L"图片";
    case ClipboardKind::Text:
    default:
      return L"文本";
  }
}

const wchar_t* ClipboardFilterLabel(int filter) {
  switch (filter) {
    case kClipboardFilterAll:
      return L"全部";
    case kClipboardFilterFavorites:
      return L"收藏";
    case kClipboardFilterText:
      return L"文本";
    case kClipboardFilterLink:
      return L"链接";
    case kClipboardFilterPhone:
      return L"电话";
    case kClipboardFilterEmail:
      return L"邮箱";
    case kClipboardFilterAddress:
      return L"地址";
    case kClipboardFilterImage:
      return L"图片";
    default:
      return L"";
  }
}

bool ContainsClipboardKeyword(const std::wstring& text,
                              const std::wstring& keywords) {
  const std::wstring small_text = LowerAscii(text);
  size_t start = 0;
  while (start <= keywords.size()) {
    size_t end = keywords.find_first_of(L",，;；\r\n", start);
    if (end == std::wstring::npos)
      end = keywords.size();
    const std::wstring word = Trim(keywords.substr(start, end - start));
    if (!word.empty() && small_text.find(LowerAscii(word)) != std::wstring::npos)
      return true;
    if (end == keywords.size())
      break;
    start = end + 1;
  }
  return false;
}

ClipboardKind ClassifyClipboardText(const std::wstring& text,
                                    const ClipboardPrefs& prefs) {
  const std::wstring trimmed = Trim(text);
  if (trimmed.empty())
    return ClipboardKind::Text;
  if (prefs.detectLinks && LooksLikeLink(trimmed))
    return ClipboardKind::Link;
  if (prefs.detectContacts && LooksLikeEmail(trimmed))
    return ClipboardKind::Email;
  if (prefs.detectContacts && LooksLikePhone(trimmed))
    return ClipboardKind::Phone;
  if (prefs.detectAddress && LooksLikeAddress(trimmed))
    return ClipboardKind::Address;
  return ClipboardKind::Text;
}

bool ClipboardMatchesFilter(const ClipboardEntry& entry,
                            int filter,
                            const ClipboardPrefs& prefs) {
  switch (filter) {
    case kClipboardFilterAll:
      return true;
    case kClipboardFilterFavorites:
      return entry.favorite;
    case kClipboardFilterText:
      return EntryHasKind(entry, ClipboardKind::Text, prefs);
    case kClipboardFilterLink:
      return EntryHasKind(entry, ClipboardKind::Link, prefs);
    case kClipboardFilterPhone:
      return EntryHasKind(entry, ClipboardKind::Phone, prefs);
    case kClipboardFilterEmail:
      return EntryHasKind(entry, ClipboardKind::Email, prefs);
    case kClipboardFilterAddress:
      return EntryHasKind(entry, ClipboardKind::Address, prefs);
    case kClipboardFilterImage:
      return EntryHasKind(entry, ClipboardKind::Image, prefs);
    default:
      return true;
  }
}

ClipboardKind ClipboardDisplayKind(const ClipboardEntry& entry,
                                   const ClipboardPrefs& prefs) {
  if (entry.kind == ClipboardKind::Image)
    return ClipboardKind::Image;
  const ClipboardKind order[] = {ClipboardKind::Link, ClipboardKind::Email,
                                 ClipboardKind::Phone, ClipboardKind::Address};
  for (const ClipboardKind kind : order) {
    if (EntryHasKind(entry, kind, prefs))
      return kind;
  }
  return ClipboardKind::Text;
}

std::wstring ClipboardPreview(const std::wstring& text,
                              bool masked,
                              size_t max_chars) {
  if (masked)
    return L"••••••••（敏感内容已隐藏）";
  std::wstring single;
  single.reserve(std::min(text.size(), max_chars + 1));
  bool space = false;
  for (const wchar_t c : text) {
    if (iswspace(c)) {
      space = true;
      continue;
    }
    if (space && !single.empty())
      single.push_back(L' ');
    space = false;
    single.push_back(c);
    if (single.size() > max_chars)
      break;
  }
  if (single.size() > max_chars) {
    single.resize(max_chars);
    single.push_back(L'…');
  }
  return single;
}

std::wstring ClipboardPasteText(const std::wstring& text,
                                const ClipboardPrefs& prefs) {
  if (!prefs.singleLine)
    return text;
  std::wstring out;
  out.reserve(text.size());
  for (const wchar_t c : text) {
    if (c == L'\r' || c == L'\n' || c == L'\t') {
      // 一段连续换行/制表符合并成一个空格（CRLF 也只算一个换行）。
      if (!out.empty() && out.back() != L' ')
        out.push_back(L' ');
    } else {
      out.push_back(c);
    }
  }
  return out;
}

ClipboardStore::ClipboardStore(const ClipboardPrefs& prefs)
    : m_prefs(NormalizeClipboardPrefs(prefs)) {}

void ClipboardStore::SetPrefs(const ClipboardPrefs& prefs) {
  m_prefs = NormalizeClipboardPrefs(prefs);
  for (ClipboardEntry& entry : m_entries) {
    if (entry.kind == ClipboardKind::Image)
      continue;
    entry.kind = ClassifyClipboardText(entry.text, m_prefs);
    entry.masked = m_prefs.maskSensitive &&
                   ContainsClipboardKeyword(entry.text, m_prefs.sensitiveWords);
  }
  EnforceLimit();
}

const ClipboardEntry* ClipboardStore::Find(unsigned int id) const {
  for (const ClipboardEntry& entry : m_entries) {
    if (entry.id == id)
      return &entry;
  }
  return nullptr;
}

void ClipboardStore::PushUndo() {
  m_undo_entries = m_entries;
  m_has_undo = true;
}

void ClipboardStore::EnforceLimit() {
  while (static_cast<int>(m_entries.size()) > m_prefs.maxItems) {
    bool removed = false;
    for (size_t i = m_entries.size(); i > 0; --i) {
      if (!m_entries[i - 1].favorite) {
        m_entries.erase(m_entries.begin() + (i - 1));
        removed = true;
        break;
      }
    }
    if (!removed)
      m_entries.pop_back();
  }
}

int ClipboardStore::AddText(const std::wstring& text) {
  if (text.empty() || text.size() > kClipboardMaxTextChars)
    return -1;
  bool only_space = true;
  for (const wchar_t c : text) {
    if (!iswspace(c)) {
      only_space = false;
      break;
    }
  }
  if (only_space)
    return -1;
  const ClipboardKind kind = ClassifyClipboardText(text, m_prefs);
  const bool masked = m_prefs.maskSensitive &&
                      ContainsClipboardKeyword(text, m_prefs.sensitiveWords);
  for (size_t i = 0; i < m_entries.size(); ++i) {
    if (m_entries[i].kind != ClipboardKind::Image &&
        m_entries[i].text == text) {
      ClipboardEntry moved = m_entries[i];
      moved.kind = kind;
      moved.masked = masked;
      moved.timestamp = static_cast<long long>(time(nullptr));
      m_entries.erase(m_entries.begin() + i);
      m_entries.insert(m_entries.begin(), moved);
      EnforceLimit();
      return 0;
    }
  }
  ClipboardEntry entry;
  entry.id = m_next_id++;
  entry.kind = kind;
  entry.text = text;
  entry.masked = masked;
  entry.timestamp = static_cast<long long>(time(nullptr));
  m_entries.insert(m_entries.begin(), entry);
  EnforceLimit();
  return 0;
}

int ClipboardStore::AddImage(const std::wstring& image_file) {
  if (image_file.empty())
    return -1;
  for (size_t i = 0; i < m_entries.size(); ++i) {
    if (m_entries[i].kind == ClipboardKind::Image &&
        m_entries[i].imageFile == image_file) {
      ClipboardEntry moved = m_entries[i];
      moved.timestamp = static_cast<long long>(time(nullptr));
      m_entries.erase(m_entries.begin() + i);
      m_entries.insert(m_entries.begin(), moved);
      EnforceLimit();
      return 0;
    }
  }
  ClipboardEntry entry;
  entry.id = m_next_id++;
  entry.kind = ClipboardKind::Image;
  entry.imageFile = image_file;
  entry.timestamp = static_cast<long long>(time(nullptr));
  m_entries.insert(m_entries.begin(), entry);
  EnforceLimit();
  return 0;
}

bool ClipboardStore::Remove(unsigned int id) {
  for (size_t i = 0; i < m_entries.size(); ++i) {
    if (m_entries[i].id == id) {
      PushUndo();
      m_entries.erase(m_entries.begin() + i);
      return true;
    }
  }
  return false;
}

int ClipboardStore::RemoveMany(const std::vector<unsigned int>& ids) {
  int count = 0;
  for (const unsigned int id : ids)
    count += Find(id) != nullptr ? 1 : 0;
  if (count == 0)
    return 0;
  PushUndo();
  const size_t before = m_entries.size();
  m_entries.erase(
      std::remove_if(m_entries.begin(), m_entries.end(),
                     [&ids](const ClipboardEntry& entry) {
                       return std::find(ids.begin(), ids.end(), entry.id) !=
                              ids.end();
                     }),
      m_entries.end());
  return static_cast<int>(before - m_entries.size());
}

bool ClipboardStore::ToggleFavorite(unsigned int id) {
  for (ClipboardEntry& entry : m_entries) {
    if (entry.id == id) {
      entry.favorite = !entry.favorite;
      return true;
    }
  }
  return false;
}

bool ClipboardStore::Clear() {
  if (m_entries.empty())
    return false;
  PushUndo();
  m_entries.clear();
  return true;
}

bool ClipboardStore::Undo() {
  if (!m_has_undo)
    return false;
  m_entries = m_undo_entries;
  m_undo_entries.clear();
  m_has_undo = false;
  EnforceLimit();
  return true;
}

std::vector<const ClipboardEntry*> ClipboardStore::Filtered(
    int filter,
    const std::wstring& query) const {
  std::vector<const ClipboardEntry*> out;
  const std::wstring needle = LowerAscii(Trim(query));
  for (const ClipboardEntry& entry : m_entries) {
    if (!ClipboardMatchesFilter(entry, filter, m_prefs))
      continue;
    if (!needle.empty()) {
      if (entry.kind == ClipboardKind::Image) {
        if (LowerAscii(std::wstring(ClipboardKindLabel(entry.kind)))
                .find(needle) == std::wstring::npos)
          continue;
      } else if (entry.masked) {
        // Masked content is only searchable by its kind label so a shoulder
        // surfer cannot probe the hidden text.
        if (LowerAscii(std::wstring(
                ClipboardKindLabel(ClipboardDisplayKind(entry, m_prefs))))
                .find(needle) == std::wstring::npos)
          continue;
      } else if (LowerAscii(entry.text).find(needle) == std::wstring::npos) {
        continue;
      }
    }
    out.push_back(&entry);
  }
  return out;
}

bool ClipboardStore::Save(const std::wstring& path) const {
  if (path.empty())
    return false;
  std::ostringstream out;
  out << "BAMBOO-CLIPBOARD 1\r\n";
  for (const ClipboardEntry& entry : m_entries) {
    const std::string encoded = Base64Encode(EncodeUtf8(entry.text));
    const int flags = (entry.favorite ? 1 : 0) | (entry.masked ? 2 : 0);
    // BambooIME n20: field 6 is the image file name (relative to the image
    // directory).  Field 5 stays empty for backwards compatibility with the
    // n19 format, which wrote a trailing tab only.
    out << entry.id << '\t' << static_cast<int>(entry.kind) << '\t' << flags
        << '\t' << entry.timestamp << '\t' << encoded << '\t' << '\t'
        << EncodeUtf8(entry.imageFile) << '\r' << '\n';
  }
  const std::string data = out.str();
  const std::wstring temp = path + L".tmp";
  {
    std::ofstream file(temp.c_str(), std::ios::binary | std::ios::trunc);
    if (!file)
      return false;
    file.write(data.data(), static_cast<std::streamsize>(data.size()));
    if (!file)
      return false;
  }
  if (!MoveFileExW(temp.c_str(), path.c_str(),
                   MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
    DeleteFileW(temp.c_str());
    return false;
  }
  return true;
}

bool ClipboardStore::Load(const std::wstring& path) {
  std::ifstream file(path.c_str(), std::ios::binary);
  if (!file)
    return false;
  std::string line;
  std::getline(file, line);
  if (!line.empty() && line.back() == '\r')
    line.pop_back();
  if (line != "BAMBOO-CLIPBOARD 1")
    return false;
  m_entries.clear();
  unsigned int max_id = 0;
  while (std::getline(file, line)) {
    if (!line.empty() && line.back() == '\r')
      line.pop_back();
    if (line.empty())
      continue;
    std::vector<std::string> fields;
    size_t start = 0;
    while (true) {
      const size_t tab = line.find('\t', start);
      if (tab == std::string::npos) {
        fields.push_back(line.substr(start));
        break;
      }
      fields.push_back(line.substr(start, tab - start));
      start = tab + 1;
    }
    if (fields.size() < 6)
      continue;
    ClipboardEntry entry;
    try {
      entry.id = static_cast<unsigned int>(std::stoul(fields[0]));
      const int kind = std::stoi(fields[1]);
      const int flags = std::stoi(fields[2]);
      entry.timestamp = std::stoll(fields[3]);
      if (kind < 0 || kind > static_cast<int>(ClipboardKind::Image))
        continue;
      entry.kind = static_cast<ClipboardKind>(kind);
      entry.favorite = (flags & 1) != 0;
      entry.masked = (flags & 2) != 0;
    } catch (...) {
      continue;
    }
    std::string decoded;
    if (!Base64Decode(fields[4], &decoded))
      continue;
    entry.text = DecodeUtf8(decoded);
    if (fields.size() > 6)
      entry.imageFile = DecodeUtf8(fields[6]);
    else if (fields.size() == 6)
      entry.imageFile = DecodeUtf8(fields[5]);
    if (entry.kind == ClipboardKind::Image) {
      if (entry.imageFile.empty())
        continue;
    } else if (entry.text.empty()) {
      continue;
    }
    max_id = std::max(max_id, entry.id);
    m_entries.push_back(entry);
  }
  m_next_id = max_id + 1;
  m_has_undo = false;
  m_undo_entries.clear();
  EnforceLimit();
  return true;
}

}  // namespace bamboo
