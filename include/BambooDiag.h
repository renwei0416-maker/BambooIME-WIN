#pragma once

// BambooIME 扩展功能（n16e）——轻量诊断日志。
// 只在回退/快捷动作这类低频路径上写，用来排查真机上的 TSF 行为：
//   %TEMP%\BambooIME\bamboo-diag.log（UTF-16LE 文本，追加写，超过 512 KiB 时清空重写）
// 与 Weasel 的 LOG()/DLOG() 不同：后者只走 OutputDebugString，且默认
// HKCU\Software\BambooIME\LogLevel=0 时完全不输出；存档的 librime INFO 日志
// 也不包含服务端/TSF 的这些分支信息。诊断日志不记录完整上屏文本，只记长度。

#include <windows.h>
#include <string>

namespace weasel {
namespace bamboo {

inline void DiagLog(const std::wstring& message) {
  wchar_t temp[MAX_PATH];
  const DWORD n = GetTempPathW(MAX_PATH, temp);
  if (n == 0 || n + 32 >= MAX_PATH) return;
  const std::wstring dir = std::wstring(temp) + L"BambooIME";
  CreateDirectoryW(dir.c_str(), NULL);
  const std::wstring path = dir + L"\\bamboo-diag.log";

  HANDLE h = CreateFileW(
      path.c_str(), FILE_APPEND_DATA,
      FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL,
      OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
  if (h == INVALID_HANDLE_VALUE) return;
  LARGE_INTEGER size;
  if (GetFileSizeEx(h, &size) && size.QuadPart > 512 * 1024) {
    CloseHandle(h);
    h = CreateFileW(
        path.c_str(), GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL,
        CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE) return;
  }
  SYSTEMTIME st;
  GetLocalTime(&st);
  wchar_t ts[64];
  wsprintfW(ts, L"%04u-%02u-%02u %02u:%02u:%02u.%03u ", st.wYear, st.wMonth,
            st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
  const std::wstring line = std::wstring(ts) + message + L"\r\n";
  DWORD written = 0;
  WriteFile(h, line.data(),
            static_cast<DWORD>(line.size() * sizeof(wchar_t)), &written, NULL);
  CloseHandle(h);
}

}  // namespace bamboo
}  // namespace weasel
