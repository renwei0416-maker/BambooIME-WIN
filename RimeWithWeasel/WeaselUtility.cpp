#include "stdafx.h"
#include <filesystem>
#include <string>
#include <WeaselUtility.h>

fs::path WeaselUserDataPath() {
  WCHAR _path[MAX_PATH] = {0};
  std::wstring active = L"wanxiang-base";
  // Test hook: keep automated runs out of the real user profile.
  WCHAR overrideRoot[MAX_PATH] = {0};
  DWORD overrideLen =
      GetEnvironmentVariableW(L"BAMBOOIME_ROOT", overrideRoot, _countof(overrideRoot));
  if (overrideLen > 0 && overrideLen < _countof(overrideRoot)) {
    WCHAR overrideProfile[128] = {0};
    DWORD profileLen = GetEnvironmentVariableW(L"BAMBOOIME_ACTIVE_PROFILE",
                                               overrideProfile, _countof(overrideProfile));
    if (profileLen > 0 && profileLen < _countof(overrideProfile)) {
      std::wstring candidate(overrideProfile);
      if (candidate != L"." && candidate != L".." &&
          candidate.find_first_of(L"\\/:") == std::wstring::npos) {
        active = candidate;
      }
    }
    return fs::path(overrideRoot) / active;
  }
  const WCHAR KEY[] = L"Software\\BambooIME";
  WCHAR root[MAX_PATH] = {0};
  HKEY hKey;
  if (RegOpenKey(HKEY_CURRENT_USER, KEY, &hKey) == ERROR_SUCCESS) {
    DWORD root_len = sizeof(root);
    DWORD root_type = 0;
    if (RegQueryValueEx(hKey, L"BambooRoot", NULL, &root_type, (LPBYTE)root,
                        &root_len) == ERROR_SUCCESS &&
        root_type == REG_SZ && root[0]) {
      WCHAR profile[MAX_PATH] = {0};
      DWORD plen = sizeof(profile);
      DWORD ptype = 0;
      if (RegQueryValueEx(hKey, L"BambooActiveProfile", NULL, &ptype,
                          (LPBYTE)profile, &plen) == ERROR_SUCCESS &&
          ptype == REG_SZ && profile[0]) {
        std::wstring candidate(profile);
        if (candidate != L"." && candidate != L".." &&
            candidate.find_first_of(L"\\/:") == std::wstring::npos) {
          active = candidate;
        }
      }
      RegCloseKey(hKey);
      return fs::path(root) / active;
    }
    RegCloseKey(hKey);
  }
  // Default layout: %APPDATA%\BambooIME\<active profile>.
  ExpandEnvironmentStringsW(L"%APPDATA%\\BambooIME", _path, _countof(_path));
  return fs::path(_path) / active;
}

fs::path WeaselSharedDataPath() {
  wchar_t _path[MAX_PATH] = {0};
  GetModuleFileNameW(NULL, _path, _countof(_path));
  return fs::path(_path).remove_filename().append("data");
}

bool IsWeaselUserDataUsable() {
  std::error_code error;
  fs::path profile = WeaselUserDataPath();
  if (!fs::is_directory(profile, error) || error) return false;
  for (fs::directory_iterator it(profile, error), end;
       !error && it != end; it.increment(error)) {
    std::error_code file_error;
    if (!it->is_regular_file(file_error) || file_error) continue;
    std::wstring name = it->path().filename().wstring();
    const std::wstring suffix = L".schema.yaml";
    if (name.size() > suffix.size() &&
        _wcsicmp(name.c_str() + name.size() - suffix.size(),
                 suffix.c_str()) == 0)
      return true;
  }
  return false;
}

std::string GetCustomResource(const char* name, const char* type) {
  const HINSTANCE module = 0;  // main executable
  HRSRC hRes = FindResourceA(module, name, type);
  if (hRes) {
    HGLOBAL hData = LoadResource(module, hRes);
    if (hData) {
      const char* data = (const char*)::LockResource(hData);
      size_t size = ::SizeofResource(module, hRes);

      if (data && size) {
        if (data[size - 1] == '\0')  // null-terminated string
          size--;
        return std::string(data, size);
      }
    }
  }

  return std::string();
}
