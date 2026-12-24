#pragma once

// BambooIME 扩展功能——服务端 → TSF 的一次性指令（bamboo.* 行）需要携带任意
// Unicode 文本，行协议里不便转义，统一用 base64（UTF-16LE）承载。

#include <cstring>
#include <string>

namespace weasel {
namespace bamboo {

inline const char kBase64Alphabet[] =
    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

inline std::string Base64Encode(const unsigned char* data, size_t size) {
  std::string out;
  out.reserve(((size + 2) / 3) * 4);
  size_t i = 0;
  while (i + 2 < size) {
    unsigned v = (static_cast<unsigned>(data[i]) << 16) |
                 (static_cast<unsigned>(data[i + 1]) << 8) | data[i + 2];
    out.push_back(kBase64Alphabet[(v >> 18) & 63]);
    out.push_back(kBase64Alphabet[(v >> 12) & 63]);
    out.push_back(kBase64Alphabet[(v >> 6) & 63]);
    out.push_back(kBase64Alphabet[v & 63]);
    i += 3;
  }
  if (i < size) {
    unsigned v = static_cast<unsigned>(data[i]) << 16;
    if (i + 1 < size) v |= static_cast<unsigned>(data[i + 1]) << 8;
    out.push_back(kBase64Alphabet[(v >> 18) & 63]);
    out.push_back(kBase64Alphabet[(v >> 12) & 63]);
    out.push_back(i + 1 < size ? kBase64Alphabet[(v >> 6) & 63] : '=');
    out.push_back('=');
  }
  return out;
}

inline int Base64Value(unsigned char c) {
  if (c >= 'A' && c <= 'Z') return c - 'A';
  if (c >= 'a' && c <= 'z') return c - 'a' + 26;
  if (c >= '0' && c <= '9') return c - '0' + 52;
  if (c == '+') return 62;
  if (c == '/') return 63;
  return -1;
}

inline bool Base64Decode(const std::string& text, std::string* out) {
  std::string result;
  result.reserve(text.size() * 3 / 4);
  unsigned buffer = 0;
  int bits = 0;
  for (size_t i = 0; i < text.size(); ++i) {
    unsigned char c = static_cast<unsigned char>(text[i]);
    if (c == '=' || c == '\r' || c == '\n' || c == ' ' || c == '\t') continue;
    int v = Base64Value(c);
    if (v < 0) return false;
    buffer = (buffer << 6) | static_cast<unsigned>(v);
    bits += 6;
    if (bits >= 8) {
      bits -= 8;
      result.push_back(static_cast<char>((buffer >> bits) & 0xFF));
    }
  }
  if (out) *out = result;
  return true;
}

inline std::string EncodeWideBase64(const std::wstring& text) {
  return Base64Encode(reinterpret_cast<const unsigned char*>(text.data()),
                      text.size() * sizeof(wchar_t));
}

inline bool DecodeWideBase64(const std::string& text, std::wstring* out) {
  std::string bytes;
  if (!Base64Decode(text, &bytes)) return false;
  if (bytes.size() % sizeof(wchar_t) != 0) return false;
  out->resize(bytes.size() / sizeof(wchar_t));
  if (!bytes.empty())
    memcpy(&(*out)[0], bytes.data(), bytes.size());
  return true;
}

}  // namespace bamboo
}  // namespace weasel
