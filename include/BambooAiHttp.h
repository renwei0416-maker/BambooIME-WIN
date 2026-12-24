#pragma once

// BambooIME 扩展功能 n16b —— AI 助手的 WinHTTP 调用（仅在 RimeWithWeasel 工程内使用）。
// 只实现最小需求：POST JSON 到 OpenAI 兼容的 /chat/completions 接口，读回完整响应体。
// 所有函数都在调用线程内同步执行；调用方必须放在后台工作线程里，不能占住 g_api_mutex。

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <winhttp.h>
#include <wincrypt.h>
#include <string>
#include <vector>

#pragma comment(lib, "winhttp.lib")
#pragma comment(lib, "crypt32.lib")

namespace weasel {
namespace bamboo {

struct AiHttpResult {
  bool ok = false;
  int status = 0;
  std::string body;
  std::wstring error;
};

inline std::string AiWideToUtf8(const std::wstring& w) {
  if (w.empty()) return std::string();
  int n = ::WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()),
                                NULL, 0, NULL, NULL);
  if (n <= 0) return std::string();
  std::string out(static_cast<size_t>(n), '\0');
  ::WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()),
                        &out[0], n, NULL, NULL);
  return out;
}

inline std::wstring AiUtf8ToWide(const std::string& s) {
  if (s.empty()) return std::wstring();
  int n = ::MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()),
                                NULL, 0);
  if (n <= 0) return std::wstring();
  std::wstring out(static_cast<size_t>(n), L'\0');
  ::MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()),
                        &out[0], n);
  return out;
}

inline std::string AiBase64Encode(const unsigned char* data, size_t len) {
  DWORD need = ::CryptBinaryToStringA(data, static_cast<DWORD>(len),
                                      CRYPT_STRING_BASE64 | CRYPT_STRING_NOCRLF,
                                      NULL, &need);
  if (need == 0) return std::string();
  std::string out(need, '\0');
  if (!::CryptBinaryToStringA(data, static_cast<DWORD>(len),
                              CRYPT_STRING_BASE64 | CRYPT_STRING_NOCRLF,
                              &out[0], &need))
    return std::string();
  while (!out.empty() && (out.back() == '\0' || out.back() == '\r' || out.back() == '\n'))
    out.pop_back();
  return out;
}

inline bool AiBase64Decode(const std::string& text, std::vector<unsigned char>* out) {
  if (!out) return false;
  out->clear();
  if (text.empty()) return true;
  DWORD need = 0;
  if (!::CryptStringToBinaryA(text.data(), static_cast<DWORD>(text.size()),
                              CRYPT_STRING_BASE64, NULL, &need, NULL, NULL))
    return false;
  out->assign(need, 0);
  if (need == 0) return true;
  if (!::CryptStringToBinaryA(text.data(), static_cast<DWORD>(text.size()),
                              CRYPT_STRING_BASE64, &(*out)[0], &need, NULL, NULL))
    return false;
  out->resize(need);
  return true;
}

// DPAPI（当前用户）：与设置中心 System.Security.Cryptography.ProtectedData 的
// Protect(bytes, entropy, DataProtectionScope.CurrentUser) 对应，entropy 为 UTF-8 "BambooIME.Ai.v1"。
inline const char* const kAiDpapiEntropy = "BambooIME.Ai.v1";

inline std::wstring AiUnprotectSecret(const std::wstring& stored, bool* ok = NULL) {
  if (ok) *ok = false;
  const std::wstring prefix = L"dpapi:";
  if (stored.size() <= prefix.size() || stored.compare(0, prefix.size(), prefix) != 0) {
    if (ok) *ok = true;
    return stored;  // 明文（含空串）
  }
  std::string b64;
  const std::wstring tail = stored.substr(prefix.size());
  b64.reserve(tail.size());
  for (size_t i = 0; i < tail.size(); ++i) {
    if (tail[i] < 0x80) b64.push_back(static_cast<char>(tail[i]));
  }
  std::vector<unsigned char> blob;
  if (!AiBase64Decode(b64, &blob) || blob.empty()) return std::wstring();
  DATA_BLOB in;
  in.pbData = &blob[0];
  in.cbData = static_cast<DWORD>(blob.size());
  std::string entropy(kAiDpapiEntropy);
  DATA_BLOB ent;
  ent.pbData = reinterpret_cast<BYTE*>(&entropy[0]);
  ent.cbData = static_cast<DWORD>(entropy.size());
  DATA_BLOB outBlob = {0, NULL};
  if (!::CryptUnprotectData(&in, NULL, &ent, NULL, NULL, 0, &outBlob))
    return std::wstring();
  std::wstring plain = AiUtf8ToWide(std::string(
      reinterpret_cast<const char*>(outBlob.pbData), outBlob.cbData));
  ::LocalFree(outBlob.pbData);
  if (ok) *ok = true;
  return plain;
}

inline std::wstring AiWinHttpError(int code) {
  wchar_t buf[64];
  wsprintfW(buf, L"WinHTTP 错误 %d", code);
  return buf;
}

// 解析后的 http(s) 接口地址（n16h 从 AiPostJson 抽出，便于单测）。
struct AiUrlParts {
  std::wstring host;
  std::wstring path;
  unsigned short port = 0;
  bool https = false;
};

// 解析 http(s) URL。n16h 修复：旧实现没有给 lpszScheme 提供缓冲区，WinHttpCrackUrl
// 回填的 dwSchemeLength 恒为 0，于是所有合法地址都被判成「接口地址需要以 http:// 或
// https:// 开头」，AI 请求从未真正发出。现在提供 scheme 缓冲区，并按 nScheme 判定协议。
inline bool AiParseUrl(const std::wstring& url, AiUrlParts* out, std::wstring* error) {
  if (url.empty()) {
    if (error) *error = L"接口地址为空";
    return false;
  }
  URL_COMPONENTS uc;
  ::ZeroMemory(&uc, sizeof(uc));
  uc.dwStructSize = sizeof(uc);
  wchar_t schemeBuf[16] = {0};
  wchar_t hostBuf[256] = {0};
  wchar_t pathBuf[4096] = {0};
  uc.lpszScheme = schemeBuf;
  uc.dwSchemeLength = 15;
  uc.lpszHostName = hostBuf;
  uc.dwHostNameLength = 255;
  uc.lpszUrlPath = pathBuf;
  uc.dwUrlPathLength = 4095;
  if (!::WinHttpCrackUrl(url.c_str(), static_cast<DWORD>(url.size()), 0, &uc)) {
    if (error) *error = L"接口地址格式不正确";
    return false;
  }
  if (uc.nScheme != INTERNET_SCHEME_HTTP && uc.nScheme != INTERNET_SCHEME_HTTPS) {
    if (error) *error = L"接口地址需要以 http:// 或 https:// 开头";
    return false;
  }
  if (uc.dwHostNameLength == 0) {
    if (error) *error = L"接口地址格式不正确";
    return false;
  }
  if (out) {
    out->host.assign(hostBuf, uc.dwHostNameLength);
    out->path.assign(pathBuf, uc.dwUrlPathLength);
    out->port = uc.nPort;
    out->https = uc.nScheme == INTERNET_SCHEME_HTTPS;
  }
  return true;
}

// 同步 POST。url 形如 https://host[:port]/path；api_key 为空时不发 Authorization。
inline AiHttpResult AiPostJson(const std::wstring& url, const std::wstring& api_key,
                               const std::string& body, int timeout_ms) {
  AiHttpResult result;
  AiUrlParts parts;
  if (!AiParseUrl(url, &parts, &result.error)) return result;
  HINTERNET hSession = NULL;
#ifdef WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY
  hSession = ::WinHttpOpen(L"BambooIME/1.0", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                           WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
#endif
  if (!hSession) {
    hSession = ::WinHttpOpen(L"BambooIME/1.0", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY,
                             WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
  }
  if (!hSession) {
    result.error = AiWinHttpError(::GetLastError());
    return result;
  }
  if (timeout_ms < 5000) timeout_ms = 5000;
  ::WinHttpSetTimeouts(hSession, timeout_ms, timeout_ms, timeout_ms, timeout_ms);
  HINTERNET hConnect = ::WinHttpConnect(hSession, parts.host.c_str(), parts.port, 0);
  if (!hConnect) {
    result.error = AiWinHttpError(::GetLastError());
    ::WinHttpCloseHandle(hSession);
    return result;
  }
  const std::wstring& path = parts.path;
  HINTERNET hRequest = ::WinHttpOpenRequest(
      hConnect, L"POST", path.empty() ? L"/" : path.c_str(), NULL,
      WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES,
      parts.https ? WINHTTP_FLAG_SECURE : 0);
  if (!hRequest) {
    result.error = AiWinHttpError(::GetLastError());
    ::WinHttpCloseHandle(hConnect);
    ::WinHttpCloseHandle(hSession);
    return result;
  }
  std::wstring headers = L"Content-Type: application/json\r\nAccept: application/json\r\n";
  if (!api_key.empty()) headers += L"Authorization: Bearer " + api_key + L"\r\n";
  BOOL sent = ::WinHttpSendRequest(
      hRequest, headers.c_str(), static_cast<DWORD>(headers.size()),
      const_cast<char*>(body.data()), static_cast<DWORD>(body.size()),
      static_cast<DWORD>(body.size()), 0);
  if (!sent) result.error = AiWinHttpError(::GetLastError());
  BOOL received = sent ? ::WinHttpReceiveResponse(hRequest, NULL) : FALSE;
  if (!received && result.error.empty())
    result.error = AiWinHttpError(::GetLastError());
  if (received) {
    DWORD status = 0;
    DWORD statusSize = sizeof(status);
    if (::WinHttpQueryHeaders(hRequest,
                              WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                              WINHTTP_HEADER_NAME_BY_INDEX, &status, &statusSize,
                              WINHTTP_NO_HEADER_INDEX)) {
      result.status = static_cast<int>(status);
    }
    for (;;) {
      DWORD avail = 0;
      if (!::WinHttpQueryDataAvailable(hRequest, &avail)) {
        result.error = AiWinHttpError(::GetLastError());
        break;
      }
      if (avail == 0) break;
      std::string chunk;
      chunk.resize(avail);
      DWORD read = 0;
      if (!::WinHttpReadData(hRequest, &chunk[0], avail, &read)) {
        result.error = AiWinHttpError(::GetLastError());
        break;
      }
      if (read == 0) break;
      if (result.body.size() > 4 * 1024 * 1024) {
        result.error = L"AI 响应过大";
        break;
      }
      result.body.append(chunk.data(), read);
    }
  }
  ::WinHttpCloseHandle(hRequest);
  ::WinHttpCloseHandle(hConnect);
  ::WinHttpCloseHandle(hSession);
  return result;
}

}  // namespace bamboo
}  // namespace weasel
