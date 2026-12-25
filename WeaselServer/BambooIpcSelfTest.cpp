#include "stdafx.h"
#include "BambooIpcSelfTest.h"

#include <WeaselIPC.h>

#include <cstdio>
#include <cwctype>
#include <fstream>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

namespace {

const wchar_t kSelfTestSwitch[] = L"/bamboo-ipc-selftest";
const wchar_t kTestServerSwitch[] = L"/bamboo-ipc-test-server";

class TestRequestHandler : public weasel::RequestHandler {
 public:
  DWORD AddSession(LPWSTR, EatLine) override {
    return ++m_last_session;
  }
  DWORD FindSession(DWORD session_id) override {
    return session_id != 0 && session_id <= m_last_session ? session_id : 0;
  }
  DWORD RemoveSession(DWORD session_id) override {
    return FindSession(session_id);
  }

 private:
  DWORD m_last_session = 0;
};

struct ChildProcess {
  HANDLE process = NULL;
  DWORD pid = 0;

  ChildProcess() = default;
  ChildProcess(const ChildProcess&) = delete;
  ChildProcess& operator=(const ChildProcess&) = delete;
  ChildProcess(ChildProcess&& other) noexcept
      : process(other.process), pid(other.pid) {
    other.process = NULL;
    other.pid = 0;
  }
  ChildProcess& operator=(ChildProcess&& other) noexcept {
    if (this != &other) {
      Close(true);
      process = other.process;
      pid = other.pid;
      other.process = NULL;
      other.pid = 0;
    }
    return *this;
  }
  ~ChildProcess() { Close(true); }

  void Close(bool terminate_if_running) {
    if (!process)
      return;
    if (terminate_if_running &&
        ::WaitForSingleObject(process, 0) == WAIT_TIMEOUT) {
      ::TerminateProcess(process, 99);
      ::WaitForSingleObject(process, 3000);
    }
    ::CloseHandle(process);
    process = NULL;
  }
};

ChildProcess SpawnTestServer(DWORD ready_delay_ms) {
  ChildProcess child;
  std::wstring exe(MAX_PATH, L'\0');
  const DWORD length =
      ::GetModuleFileNameW(NULL, &exe[0], static_cast<DWORD>(exe.size()));
  if (length == 0 || length >= exe.size())
    return child;
  exe.resize(length);

  std::wstring command = L"\"" + exe + L"\" " + kTestServerSwitch + L" " +
                         std::to_wstring(ready_delay_ms);
  std::vector<wchar_t> mutable_command(command.begin(), command.end());
  mutable_command.push_back(L'\0');
  STARTUPINFOW startup = {sizeof(startup)};
  PROCESS_INFORMATION info = {};
  if (!::CreateProcessW(NULL, mutable_command.data(), NULL, NULL, FALSE,
                        CREATE_NO_WINDOW, NULL, NULL, &startup, &info)) {
    return child;
  }
  ::CloseHandle(info.hThread);
  child.process = info.hProcess;
  child.pid = info.dwProcessId;
  return child;
}

bool WaitForExit(ChildProcess& child, DWORD timeout_ms) {
  return child.process &&
         ::WaitForSingleObject(child.process, timeout_ms) == WAIT_OBJECT_0;
}

bool IsChildRunning(ChildProcess& child) {
  return child.process &&
         ::WaitForSingleObject(child.process, 0) == WAIT_TIMEOUT;
}

int RunTestServer(DWORD ready_delay_ms) {
  TestRequestHandler handler;
  weasel::Server server;
  server.SetRequestHandler(&handler);
  if (!server.Start())
    return 2;

  // Start unready, like production.  A delayed readiness flag gives the
  // parent time to connect and prove that a connection is not readiness.
  server.SetReady(false);
  std::thread ready_thread;
  if (ready_delay_ms > 0) {
    ready_thread = std::thread([&server, ready_delay_ms]() {
      ::Sleep(ready_delay_ms);
      server.SetReady(true);
    });
  } else {
    server.SetReady(true);
  }
  const int result = server.Run();
  server.SetReady(false);
  if (ready_thread.joinable())
    ready_thread.join();
  return result;
}

int RunSelfTest() {
  wchar_t log_path[MAX_PATH] = {0};
  DWORD log_length = ::GetEnvironmentVariableW(
      L"BAMBOOIME_IPC_SELFTEST_LOG", log_path, _countof(log_path));
  if (log_length == 0 || log_length >= _countof(log_path)) {
    wchar_t temp[MAX_PATH] = {0};
    const DWORD temp_length = ::GetTempPathW(_countof(temp), temp);
    std::wstring generated =
        std::wstring(temp, temp_length) + L"bambooime-ipc-selftest-" +
        std::to_wstring(::GetCurrentProcessId()) + L".log";
    wcsncpy_s(log_path, _countof(log_path), generated.c_str(), _TRUNCATE);
  }
  std::ofstream log(log_path, std::ios::binary | std::ios::trunc);
  if (!log)
    return 3;
  std::wprintf(L"IPC selftest log: %s\n", log_path);
  log << "BambooIME n16r isolated IPC self-test\n";

  int checks = 0;
  int failures = 0;
  auto check = [&](bool ok, const std::string& name) {
    ++checks;
    if (!ok)
      ++failures;
    const std::string line = std::string(ok ? "PASS " : "FAIL ") + name;
    log << line << "\n";
    log.flush();
    std::printf("%s\n", line.c_str());
  };
  auto elapsed_since = [](ULONGLONG start) {
    return static_cast<ULONGLONG>(::GetTickCount64() - start);
  };

  // Every test server and raw pipe uses a unique test token.  Production names
  // and the user's running server are never opened.
  const std::wstring token =
      L"n16r-" + std::to_wstring(::GetCurrentProcessId()) + L"-" +
      std::to_wstring(::GetTickCount64());
  check(::SetEnvironmentVariableW(L"BAMBOOIME_IPC_TEST_PIPE", token.c_str()) !=
            FALSE,
        "generated isolated test pipe token");
  const std::wstring pipe_name = weasel::GetPipeName();
  check(pipe_name.find(L"\\BambooIME-Test-" + token) != std::wstring::npos,
        "GetPipeName honors BAMBOOIME_IPC_TEST_PIPE");

  weasel::Client client;
  bool busy = false;
  ULONGLONG start = ::GetTickCount64();
  const bool missing_connected = client.ConnectWithTimeout(0, &busy);
  const ULONGLONG missing_elapsed = elapsed_since(start);
  check(!missing_connected && !busy && missing_elapsed < 500,
        "absent isolated pipe fails fast and is not classified busy (" +
            std::to_string(missing_elapsed) + " ms)");
  check(!client.ServerAlive(),
        "Client::ServerAlive false when no server exists");

  const DWORD ready_delay_ms = 4000;
  ChildProcess first = SpawnTestServer(ready_delay_ms);
  check(first.process != NULL && first.pid != 0,
        "started isolated test server process");

  bool connected = false;
  start = ::GetTickCount64();
  while (first.process && elapsed_since(start) < 8000) {
    bool attempt_busy = false;
    if (client.ConnectWithTimeout(25, &attempt_busy)) {
      connected = true;
      break;
    }
    ::Sleep(20);
  }
  check(connected,
        "Client connects to isolated server while it is still initializing");
  check(client.ServerAlive(), "connected server passes ServerAlive");

  const bool ready_immediately = connected && client.IsReady();
  check(connected && !ready_immediately,
        "connection succeeds but SERVER_READY remains false during handshake");

  bool ready = false;
  start = ::GetTickCount64();
  while (connected && elapsed_since(start) < 10000) {
    if (client.IsReady()) {
      ready = true;
      break;
    }
    ::Sleep(40);
  }
  check(ready && client.IsReady(),
        "SERVER_READY changes to true after delayed server initialization");
  check(!client.IsReady() || client.ServerAlive(),
        "readiness stays tied to the live pipe connection");

  const bool started = ready && client.StartSession();
  check(started, "StartSession succeeds after readiness handshake");
  check(started && client.Echo(),
        "session id round-trips through ECHO after handshake");
  if (started) {
    client.FocusIn();
    client.FocusOut();
  }
  check(started && client.ServerAlive(),
        "FocusIn/FocusOut leave the active session connection healthy");

  ChildProcess duplicate = SpawnTestServer(0);
  const bool duplicate_exited =
      duplicate.process && WaitForExit(duplicate, 5000);
  DWORD duplicate_exit = 0;
  if (duplicate_exited)
    ::GetExitCodeProcess(duplicate.process, &duplicate_exit);
  check(duplicate_exited && duplicate_exit != 0,
        "second isolated server process exits instead of replacing the first");
  duplicate.Close(false);
  check(IsChildRunning(first),
        "first server remains alive after duplicate startup attempt");

  client.AbortConnection();
  check(!client.ServerAlive(),
        "AbortConnection drops the local handle without stopping the server");
  bool reconnect_busy = false;
  start = ::GetTickCount64();
  const bool reconnected = client.ConnectWithTimeout(200, &reconnect_busy);
  check(reconnected && !reconnect_busy,
        "a new connection can be opened to the still-running server (" +
            std::to_string(elapsed_since(start)) + " ms)");
  check(reconnected && client.IsReady(),
        "reconnected client observes the existing server's ready state");
  const bool restarted = reconnected && client.StartSession();
  check(restarted && client.Echo(),
        "new session works after reconnection");

  client.ShutdownServer();
  const bool first_exited = WaitForExit(first, 5000);
  check(first_exited, "ShutdownServer stops the isolated test server");
  first.Close(false);
  if (client.ServerAlive())
    ::Sleep(100);
  check(!client.ServerAlive(),
        "ServerAlive detects that the server exited");
  client.AbortConnection();

  // A raw pipe with one instance occupied lets us reproduce ERROR_PIPE_BUSY
  // deterministically.  This is the branch that used to be indistinguishable
  // from "no server" and could start a second server.
  HANDLE raw_pipe = ::CreateNamedPipeW(
      pipe_name.c_str(), PIPE_ACCESS_DUPLEX,
      PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT, 1,
      WEASEL_IPC_CHANNEL_BUFFER_SIZE, WEASEL_IPC_CHANNEL_BUFFER_SIZE, 0, NULL);
  check(raw_pipe != INVALID_HANDLE_VALUE,
        "created one-instance raw pipe with the isolated name");
  if (raw_pipe != INVALID_HANDLE_VALUE) {
    weasel::Client holder;
    bool holder_busy = false;
    const bool held = holder.ConnectWithTimeout(0, &holder_busy);
    check(held && !holder_busy,
          "first client occupies the only pipe instance");

    weasel::Client contender;
    bool busy_zero = false;
    start = ::GetTickCount64();
    const bool rush_connected = contender.ConnectWithTimeout(0, &busy_zero);
    const ULONGLONG busy_elapsed = elapsed_since(start);
    check(!rush_connected && busy_zero && busy_elapsed < 500,
          "occupied pipe returns false with pipe_busy=true immediately (" +
              std::to_string(busy_elapsed) + " ms)");

    bool busy_wait = false;
    start = ::GetTickCount64();
    const bool wait_connected = contender.ConnectWithTimeout(150, &busy_wait);
    const ULONGLONG wait_elapsed = elapsed_since(start);
    check(!wait_connected && busy_wait && wait_elapsed >= 120 &&
              wait_elapsed < 1000,
          "busy pipe retries until the bounded timeout, then reports busy (" +
              std::to_string(wait_elapsed) + " ms)");

    // A second Client instance must not inherit the first one's thread-local
    // handle; confirm absence of a server is still reported as not busy.
    holder.AbortConnection();
    ::CloseHandle(raw_pipe);
    raw_pipe = INVALID_HANDLE_VALUE;
    bool after_close_busy = false;
    const bool after_close =
        contender.ConnectWithTimeout(0, &after_close_busy);
    check(!after_close && !after_close_busy,
          "closed raw pipe is absent rather than busy");
  }

  client.AbortConnection();
  ChildProcess fresh = SpawnTestServer(0);
  bool fresh_connected = false;
  start = ::GetTickCount64();
  while (fresh.process && elapsed_since(start) < 8000) {
    bool attempt_busy = false;
    if (client.ConnectWithTimeout(25, &attempt_busy)) {
      fresh_connected = true;
      break;
    }
    ::Sleep(20);
  }
  bool fresh_ready = false;
  start = ::GetTickCount64();
  while (fresh_connected && elapsed_since(start) < 4000) {
    if (client.IsReady()) {
      fresh_ready = true;
      break;
    }
    ::Sleep(20);
  }
  check(fresh_connected && fresh_ready,
        "a fresh server can be launched and reached on the same isolated name");
  const bool fresh_started = fresh_ready && client.StartSession();
  check(fresh_started && client.Echo(),
        "the freshly launched server accepts and echoes a session");
  client.ShutdownServer();
  check(WaitForExit(fresh, 5000),
        "fresh isolated server shuts down cleanly");
  fresh.Close(false);
  client.AbortConnection();

  const bool pass = failures == 0;
  std::ostringstream result;
  result << "RESULT: " << (pass ? "ALL PASS" : "FAILURES") << " (" << checks
         << " checks, " << failures << " failures)";
  log << result.str() << "\n";
  log.flush();
  std::printf("%s\n", result.str().c_str());
  return pass ? 0 : 1;
}

}  // namespace

namespace weasel {

int RunBambooIpcCommand(const wchar_t* command_line) {
  if (!command_line)
    return -1;
  std::wstring command(command_line);
  // WinMain's lpstrCmdLine can include the separator whitespace after the
  // executable (notably when launched through Start-Process).  Normalize it
  // before matching the private test switches so a test launch can never fall
  // through to the normal server startup path.
  size_t begin = 0;
  while (begin < command.size() && iswspace(command[begin]))
    ++begin;
  size_t end = command.size();
  while (end > begin && iswspace(command[end - 1]))
    --end;
  command = command.substr(begin, end - begin);
  if (command == kSelfTestSwitch)
    return RunSelfTest();
  const std::wstring prefix = std::wstring(kTestServerSwitch) + L" ";
  if (command.compare(0, prefix.size(), prefix) == 0) {
    DWORD delay_ms = 0;
    const int parsed =
        ::swscanf_s(command.c_str() + prefix.size(), L"%lu", &delay_ms);
    if (parsed != 1 || delay_ms > 15000)
      return 4;
    return RunTestServer(delay_ms);
  }
  return -1;
}

}  // namespace weasel
