// WeaselSetup.cpp : main source file for WeaselSetup.exe
//

#include "stdafx.h"

#include "resource.h"
#include "WeaselUtility.h"
#include <thread>

#include "InstallOptionsDlg.h"

#include <ShellScalingApi.h>
#pragma comment(lib, "Shcore.lib")
#include <RestartManager.h>
#include <vector>
#pragma comment(lib, "Rstrtmgr.lib")
CAppModule _Module;

static int Run(LPTSTR lpCmdLine);
static bool IsProcAdmin();
static int RestartAsAdmin(LPTSTR lpCmdLine);

int WINAPI _tWinMain(HINSTANCE hInstance,
                     HINSTANCE /*hPrevInstance*/,
                     LPTSTR lpstrCmdLine,
                     int /*nCmdShow*/) {
  HRESULT hRes = ::CoInitialize(NULL);
  ATLASSERT(SUCCEEDED(hRes));
  SetProcessDpiAwareness(PROCESS_PER_MONITOR_DPI_AWARE);

  AtlInitCommonControls(
      ICC_BAR_CLASSES);  // add flags to support other controls

  hRes = _Module.Init(NULL, hInstance);
  ATLASSERT(SUCCEEDED(hRes));

  LANGID langId = get_language_id();
  SetThreadUILanguage(langId);
  SetThreadLocale(langId);

  int nRet = Run(lpstrCmdLine);

  _Module.Term();
  ::CoUninitialize();

  return nRet;
}
int install(const std::wstring& profile, bool silent);
int uninstall(bool silent);
bool has_installed();

static std::wstring install_dir() {
  WCHAR exe_path[MAX_PATH] = {0};
  GetModuleFileNameW(GetModuleHandle(NULL), exe_path, _countof(exe_path));
  std::wstring dir(exe_path);
  size_t pos = dir.find_last_of(L"\\");
  dir.resize(pos);
  return dir;
}

// Programs loaded with the TSF text service keep their own copy of the UI
// DLL mapped until they exit. Restart them so a new build is active in every
// program right after installation.
struct RestartHostEntry {
  DWORD pid = 0;
  bool restartable = false;
  std::wstring name;
  std::wstring path;
  HANDLE process = NULL;
};

static bool HostExeNameIs(const std::wstring& path, const wchar_t* name) {
  size_t pos = path.find_last_of(L"\\/");
  std::wstring base = pos == std::wstring::npos ? path : path.substr(pos + 1);
  return _wcsicmp(base.c_str(), name) == 0;
}

static std::wstring HostImagePath(DWORD pid) {
  HANDLE h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
  if (!h)
    return std::wstring();
  WCHAR buf[32768];
  DWORD size = _countof(buf);
  std::wstring path;
  if (QueryFullProcessImageNameW(h, 0, buf, &size))
    path.assign(buf, size);
  CloseHandle(h);
  return path;
}

static bool IsExcludedHostExe(const std::wstring& path) {
  if (path.empty())
    return false;
  return HostExeNameIs(path, L"WeaselSetup.exe") ||
         HostExeNameIs(path, L"WeaselServer.exe") ||
         HostExeNameIs(path, L"WeaselDeployer.exe") ||
         HostExeNameIs(path, L"BambooSettings.exe") ||
         HostExeNameIs(path, L"BambooUpdateHelper.exe") ||
         HostExeNameIs(path, L"uninstall.exe");
}

static std::wstring HostNameList(const std::vector<RestartHostEntry>& hosts) {
  std::wstring text;
  for (const auto& host : hosts) {
    if (!text.empty())
      text += L"\n";
    text += L"  · " + host.name;
  }
  return text;
}

static int RestartHosts(bool silent) {
  WCHAR sys_dir[MAX_PATH] = {0};
  UINT sys_len = GetSystemDirectoryW(sys_dir, _countof(sys_dir));
  if (sys_len == 0 || sys_len >= _countof(sys_dir))
    return 0;
  std::wstring dll_path = std::wstring(sys_dir) + L"\\BambooIME.dll";
  if (GetFileAttributesW(dll_path.c_str()) == INVALID_FILE_ATTRIBUTES)
    return 0;

  DWORD session = 0;
  WCHAR session_key[CCH_RM_SESSION_KEY + 1] = {0};
  if (RmStartSession(&session, 0, session_key) != ERROR_SUCCESS)
    return 0;

  LPCWSTR resources[] = {dll_path.c_str()};
  DWORD rc = RmRegisterResources(session, 1, resources, 0, NULL, 0, NULL);
  std::vector<RestartHostEntry> hosts;
  if (rc == ERROR_SUCCESS) {
    UINT needed = 0;
    UINT count = 0;
    DWORD reason = 0;
    rc = RmGetList(session, &needed, &count, NULL, &reason);
    std::vector<RM_PROCESS_INFO> infos;
    if (rc == ERROR_MORE_DATA && needed > 0) {
      infos.resize(needed);
      count = needed;
      rc = RmGetList(session, &needed, &count, infos.data(), &reason);
      if (rc == ERROR_SUCCESS) {
        for (UINT i = 0; i < count; ++i) {
          const RM_PROCESS_INFO& info = infos[i];
          DWORD pid = info.Process.dwProcessId;
          if (pid == GetCurrentProcessId())
            continue;
          if (info.ApplicationType == RmCritical)
            continue;
          std::wstring path = HostImagePath(pid);
          if (IsExcludedHostExe(path))
            continue;
          RestartHostEntry host;
          host.pid = pid;
          host.restartable = info.bRestartable != FALSE;
          host.path = path;
          host.name = info.strAppName[0]
                          ? std::wstring(info.strAppName)
                          : (path.empty() ? std::wstring(L"未知程序") : path);
          hosts.push_back(host);
        }
      }
    }
  }
  if (hosts.empty())
  {
    RmEndSession(session);
    return 0;
  }

  if (!silent) {
    std::wstring message =
        L"BambooIME 已更新。以下程序仍在使用旧版输入法界面：\n\n" +
        HostNameList(hosts) +
        L"\n\n要让新版本立即生效，需要重新启动这些程序；未保存的内容可能丢失。\n\n"
        L"点「确定」立即重新启动这些程序；点「取消」稍后自行关闭并重新打开它们（或重启电脑）。";
    if (MessageBoxW(NULL, message.c_str(), L"BambooIME 更新完成",
                    MB_OKCANCEL | MB_ICONWARNING | MB_SETFOREGROUND | MB_TOPMOST) !=
        IDOK)
    {
      RmEndSession(session);
      return 0;
    }
  }

  for (auto& host : hosts) {
    host.process = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION,
                               FALSE, host.pid);
  }

  RmShutdown(session, 0, NULL);
  RmRestart(session, 0, NULL);
  RmEndSession(session);

  std::vector<std::wstring> failed;
  ULONGLONG deadline = GetTickCount64() + 6000;
  for (auto& host : hosts) {
    bool exited = false;
    if (host.process) {
      ULONGLONG now = GetTickCount64();
      DWORD wait = deadline > now ? static_cast<DWORD>(deadline - now) : 0;
      exited = WaitForSingleObject(host.process, wait) == WAIT_OBJECT_0;
    }
    if (!host.restartable) {
      if (exited && !host.path.empty()) {
        HINSTANCE started = ShellExecuteW(NULL, L"open", host.path.c_str(),
                                          NULL, NULL, SW_SHOWNORMAL);
        if (reinterpret_cast<INT_PTR>(started) <= 32)
          failed.push_back(host.name);
      } else if (!exited) {
        failed.push_back(host.name);
      }
    }
    if (host.process)
      CloseHandle(host.process);
  }

  if (!failed.empty()) {
    std::wstring failed_text;
    for (const auto& name : failed) {
      if (!failed_text.empty())
        failed_text += L"\n";
      failed_text += L"  · " + name;
    }
    std::wstring message =
        L"以下程序未能自动重新启动，请保存工作后手动关闭并重新打开它们（或重启电脑），"
        L"新版本才会对这些程序生效：\n\n" +
        failed_text;
    MessageBoxW(NULL, message.c_str(), L"BambooIME 更新提示",
                MB_OK | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST);
  }
  return 0;
}

// Input language profile used when no previous profile is remembered and the
// installer did not pass an explicit language switch. Mirrors the Windows
// display language: Traditional/Hong Kong/Macau/Singapore Chinese variants get
// their matching TSF profile, everything else keeps Simplified Chinese.
static std::wstring default_profile_from_ui_language() {
  const LANGID ui = GetUserDefaultUILanguage();
  if (PRIMARYLANGID(ui) == LANG_CHINESE) {
    switch (SUBLANGID(ui)) {
      case SUBLANG_CHINESE_TRADITIONAL:
        return L"hant";
      case SUBLANG_CHINESE_HONGKONG:
        return L"hongkong";
      case SUBLANG_CHINESE_MACAU:
        return L"macau";
      case SUBLANG_CHINESE_SINGAPORE:
        return L"singapore";
    }
  }
  return L"hans";
}

static int CustomInstall(bool installing) {
  std::wstring profile = L"hans";
  bool silent = false;
  std::wstring user_dir;

  // install.nsi sets this around its WeaselSetup.exe /i call. The installer
  // already has pages for the install directory and the user data directory,
  // so WeaselSetup's legacy "install options" dialog (input language + user
  // folder) must not ask for the folder a second time on a fresh registry.
  WCHAR installer_flag[8] = {0};
  bool launched_by_installer =
      GetEnvironmentVariableW(L"BAMBOOIME_INSTALLER", installer_flag,
                              _countof(installer_flag)) > 0;

  const WCHAR KEY[] = L"Software\\BambooIME";
  HKEY hKey;
  LSTATUS ret = RegOpenKey(HKEY_CURRENT_USER, KEY, &hKey);
  bool profile_remembered = false;
  if (ret == ERROR_SUCCESS) {
    WCHAR value[MAX_PATH];
    DWORD len = sizeof(value);
    DWORD type = 0;
    DWORD data = 0;
    ret =
        RegQueryValueEx(hKey, L"BambooRoot", NULL, &type, (LPBYTE)value, &len);
    if (ret == ERROR_SUCCESS && type == REG_SZ) {
      user_dir = value;
    }
    len = sizeof(value);
    ret = RegQueryValueEx(hKey, L"Profile", NULL, &type, (LPBYTE)value, &len);
    if (ret == ERROR_SUCCESS && type == REG_SZ && value[0] != L'\0') {
      profile = value;
      profile_remembered = true;
      if (installing)
        silent = true;
    } else {
      len = sizeof(data);
      ret = RegQueryValueEx(hKey, L"Hant", NULL, &type, (LPBYTE)&data, &len);
      if (ret == ERROR_SUCCESS && type == REG_DWORD) {
        profile = (data != 0) ? L"hant" : L"hans";
        profile_remembered = true;
        if (installing)
          silent = true;
      }
    }
    RegCloseKey(hKey);
  }
  if (installing && launched_by_installer) {
    // The installer-driven flow is unattended from WeaselSetup's point of view:
    // no extra dialog, success MessageBox or language-profile warning box.
    silent = true;
    if (!profile_remembered)
      profile = default_profile_from_ui_language();
  }
  bool _has_installed = !installing && has_installed();
  if (!silent) {
    InstallOptionsDialog dlg;
    dlg.installed = _has_installed;
    dlg.profile = profile;
    dlg.user_dir = user_dir;
    if (IDOK != dlg.DoModal()) {
      if (!installing)
        return 1;  // aborted by user
    } else {
      profile = dlg.profile;
      user_dir = dlg.user_dir;
      _has_installed = dlg.installed;
    }
  }
  if (!_has_installed)
    if (0 != install(profile, silent))
      return 1;

  if (user_dir.empty()) {
    // default user dir %APPDATA%\BambooIME
    WCHAR _path[MAX_PATH] = {0};
    ExpandEnvironmentStringsW(L"%APPDATA%\\BambooIME", _path, _countof(_path));
    user_dir = std::wstring(_path);
  }
  ret = SetRegKeyValue(HKEY_CURRENT_USER, KEY, L"BambooRoot", user_dir.c_str(),
                       REG_SZ, false);
  if (FAILED(HRESULT_FROM_WIN32(ret))) {
    MSG_BY_IDS(IDS_STR_ERR_WRITE_USER_DIR, IDS_STR_INSTALL_FAILED,
               MB_ICONERROR | MB_OK);
    return 1;
  }
  ret = SetRegKeyValue(HKEY_CURRENT_USER, KEY, L"Profile", profile.c_str(),
                       REG_SZ, false);
  if (FAILED(HRESULT_FROM_WIN32(ret))) {
    MSG_BY_IDS(IDS_STR_ERR_WRITE_PROFILE, IDS_STR_INSTALL_FAILED,
               MB_ICONERROR | MB_OK);
    return 1;
  }

  ret = SetRegKeyValue(HKEY_CURRENT_USER, KEY, L"Hant",
                       (profile == L"hant" ? 1 : 0), REG_DWORD, false);
  if (FAILED(HRESULT_FROM_WIN32(ret))) {
    MSG_BY_IDS(IDS_STR_ERR_WRITE_HANT, IDS_STR_INSTALL_FAILED,
               MB_ICONERROR | MB_OK);
    return 1;
  }
  if (_has_installed && !launched_by_installer) {
    std::wstring dir(install_dir());
    std::thread th([dir]() {
      ShellExecuteW(NULL, NULL, (dir + L"\\WeaselServer.exe").c_str(), L"/q",
                    NULL, SW_SHOWNORMAL);
      Sleep(500);
      ShellExecuteW(NULL, NULL, (dir + L"\\WeaselServer.exe").c_str(), L"",
                    NULL, SW_SHOWNORMAL);
      Sleep(500);
      ShellExecuteW(NULL, NULL, (dir + L"\\WeaselDeployer.exe").c_str(),
                    L"/deploy", NULL, SW_HIDE);
    });
    th.detach();
    MSG_BY_IDS(IDS_STR_MODIFY_SUCCESS_INFO, IDS_STR_MODIFY_SUCCESS_CAP,
               MB_ICONINFORMATION | MB_OK);
  }

  return 0;
}

LPCTSTR GetParamByPrefix(LPCTSTR lpCmdLine, LPCTSTR prefix) {
  return (wcsncmp(lpCmdLine, prefix, wcslen(prefix)) == 0)
             ? (lpCmdLine + wcslen(prefix))
             : 0;
}

static int Run(LPTSTR lpCmdLine) {
  constexpr bool silent = true;
  // parameter /? or /help to show commandline args
  if (!wcscmp(L"/?", lpCmdLine) || !wcscmp(L"/help", lpCmdLine)) {
    WCHAR msg[1024] = {0};
    if (LoadString(GetModuleHandle(NULL), IDS_STR_HELP, msg,
                   sizeof(msg) / sizeof(TCHAR))) {
      MessageBox(NULL, msg, L"BambooIME 苍竹输入法 安装程序", MB_ICONINFORMATION | MB_OK);
    } else {
      MessageBox(
          NULL,
          L"Usage: WeaselSetup.exe [options]\n"
          L"/? or /help    - Show this help message\n"
          L"/u             - Uninstall BambooIME\n"
          L"/i             - Install BambooIME\n"
          L"/s             - Install BambooIME (Simplified Chinese)\n"
          L"/t             - Install BambooIME (Traditional Chinese)\n"
          L"/hk            - Install BambooIME (Traditional Chinese, Hong Kong)\n"
          L"/mc            - Install BambooIME (Traditional Chinese, Macao)\n"
          L"/sg            - Install BambooIME (Simplified Chinese, Singapore)\n"
          L"/ls            - Set BambooIME language to Simplified Chinese\n"
          L"/lt            - Set BambooIME language to Traditional Chinese\n"
          L"/le            - Set BambooIME language to English\n"
          L"/eu            - Enable automatic update check\n"
          L"/du            - Disable automatic update check\n"
          L"/toggleime     - Toggle IME on open/close(ctrl+space)\n"
          L"/toggleascii   - Toggle ASCII on open/close(ctrl+space)\n"
          L"/testing       - Set update channel to testing\n"
          L"/release       - Set update channel to release\n"
          L"/restart-hosts - Restart programs that use the previous UI DLL\n"
          L"/userdir:<dir> - Set user directory\n",
          L"BambooIME 苍竹输入法 安装程序", MB_ICONINFORMATION | MB_OK);
    }
    return 0;
  }
  if (GetParamByPrefix(lpCmdLine, L"/restart-hosts")) {
    if (!IsProcAdmin())
      return RestartAsAdmin(lpCmdLine);
    return RestartHosts(wcsstr(lpCmdLine, L"/silent") != NULL);
  }
  bool uninstalling = !wcscmp(L"/u", lpCmdLine);
  if (uninstalling) {
    if (IsProcAdmin())
      return uninstall(silent);
    else
      return RestartAsAdmin(lpCmdLine);
  }

  if (auto res = GetParamByPrefix(lpCmdLine, L"/userdir:")) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"BambooRoot", res, REG_SZ);
  }

  if (!wcscmp(L"/ls", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"Language", L"chs", REG_SZ);
  } else if (!wcscmp(L"/lt", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"Language", L"cht", REG_SZ);
  } else if (!wcscmp(L"/le", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"Language", L"eng", REG_SZ);
  }

  if (!wcscmp(L"/eu", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME\\Updates",
                          L"CheckForUpdates", L"1", REG_SZ);
  }
  if (!wcscmp(L"/du", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME\\Updates",
                          L"CheckForUpdates", L"0", REG_SZ);
  }

  if (!wcscmp(L"/toggleime", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"ToggleImeOnOpenClose", L"yes", REG_SZ);
  }
  if (!wcscmp(L"/toggleascii", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"ToggleImeOnOpenClose", L"no", REG_SZ);
  }
  if (!wcscmp(L"/testing", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"UpdateChannel", L"testing", REG_SZ);
  }
  if (!wcscmp(L"/release", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\BambooIME",
                          L"UpdateChannel", L"release", REG_SZ);
  }

  if (!IsProcAdmin()) {
    return RestartAsAdmin(lpCmdLine);
  }

  bool hans = !wcscmp(L"/s", lpCmdLine);
  if (hans)
    return install(L"hans", silent);
  bool hant = !wcscmp(L"/t", lpCmdLine);
  if (hant)
    return install(L"hant", silent);
  bool hongkong = !wcscmp(L"/hk", lpCmdLine);
  if (hongkong)
    return install(L"hongkong", silent);
  bool macau = !wcscmp(L"/mc", lpCmdLine);
  if (macau)
    return install(L"macau", silent);
  bool singapore = !wcscmp(L"/sg", lpCmdLine);
  if (singapore)
    return install(L"singapore", silent);
  bool installing = !wcscmp(L"/i", lpCmdLine);
  return CustomInstall(installing);
}

// https://learn.microsoft.com/zh-cn/windows/win32/api/securitybaseapi/nf-securitybaseapi-checktokenmembership
bool IsProcAdmin() {
  BOOL b = FALSE;
  SID_IDENTIFIER_AUTHORITY NtAuthority = SECURITY_NT_AUTHORITY;
  PSID AdministratorsGroup;
  b = AllocateAndInitializeSid(&NtAuthority, 2, SECURITY_BUILTIN_DOMAIN_RID,
                               DOMAIN_ALIAS_RID_ADMINS, 0, 0, 0, 0, 0, 0,
                               &AdministratorsGroup);

  if (b) {
    if (!CheckTokenMembership(NULL, AdministratorsGroup, &b)) {
      b = FALSE;
    }
    FreeSid(AdministratorsGroup);
  }

  return (b);
}

int RestartAsAdmin(LPTSTR lpCmdLine) {
  SHELLEXECUTEINFO execInfo{0};
  TCHAR path[MAX_PATH];
  GetModuleFileName(GetModuleHandle(NULL), path, _countof(path));
  execInfo.lpFile = path;
  execInfo.lpParameters = lpCmdLine;
  execInfo.lpVerb = _T("runas");
  execInfo.cbSize = sizeof(execInfo);
  execInfo.nShow = SW_SHOWNORMAL;
  execInfo.fMask = SEE_MASK_NOASYNC | SEE_MASK_NOCLOSEPROCESS;
  execInfo.hwnd = NULL;
  execInfo.hProcess = NULL;
  if (::ShellExecuteEx(&execInfo) && execInfo.hProcess != NULL) {
    ::WaitForSingleObject(execInfo.hProcess, INFINITE);
    DWORD dwExitCode = 0;
    ::GetExitCodeProcess(execInfo.hProcess, &dwExitCode);
    ::CloseHandle(execInfo.hProcess);
    return dwExitCode;
  }
  return -1;
}
