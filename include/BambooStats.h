#pragma once

// BambooIME n27: local input statistics.
//
// The engine is deliberately independent of Rime and of Win32 UI code so the
// counting rules can be exercised in the isolated /bamboo-stats-selftest mode.
// Only derived counters are persisted; committed / dictated text is never
// written to disk or included in an IPC response.

#include <windows.h>

#include <cstdint>
#include <memory>
#include <string>

namespace weasel::bamboo::stats {

class Engine {
 public:
  explicit Engine(std::wstring data_directory);
  ~Engine();
  Engine(const Engine&) = delete;
  Engine& operator=(const Engine&) = delete;

  // Creates the directory if needed and loads the bounded TSV data file.
  bool Initialize();
  bool IsEnabled() const;
  // Disabling keeps all existing counters. Re-enabling never bridges the
  // disabled interval with an artificial speed sample.
  bool SetEnabled(bool enabled);
  // Clears every counter and saves the empty dataset immediately.
  bool Clear();
  bool Flush();

  // Clock-injected primitives (also used by the deterministic self-test).
  void RecordKeyAt(const std::string& key_id,
                   bool is_code_key,
                   uint64_t mono_ms,
                   const std::string& day);
  void RecordRimeCommitAt(const std::string& utf8_text,
                          const std::string& schema_id,
                          const std::string& schema_name,
                          uint64_t mono_ms,
                          int64_t wall_ms,
                          const std::string& day);
  void RecordVoiceAt(const std::wstring& text, const std::string& day);
  void MarkSchemaUsedAt(const std::string& schema_id,
                        const std::string& schema_name,
                        int64_t wall_ms);

  // Production entry points. They take the current monotonic / wall clock and
  // the local calendar day themselves.
  void RecordRimeKey(UINT ibus_keycode, UINT mask, bool handled);
  void RecordRimeCommit(const char* utf8_text,
                        const std::string& schema_id,
                        const std::string& schema_name);
  void RecordVoice(const std::wstring& text);
  void MarkSchemaUsed(const std::string& schema_id,
                      const std::string& schema_name);

  // All-time or a rolling window ending today (days = 7 / 30), or all data
  // (days <= 0). The result contains derived counters and layout metadata only.
  std::string ReportJson(int days, const std::string& today) const;
  std::string SettingsJson() const;
  // One newline-delimited request -> one compact JSON response (no newline).
  std::string HandleRequest(const std::string& json);
  std::wstring FilePath() const;

 private:
  struct Impl;
  std::unique_ptr<Impl> impl_;
};

// Server-wide singleton used by the Rime hooks and the local statistics pipe.
Engine& GlobalEngine();

constexpr wchar_t kDefaultStatsPipePrefix[] = L"\\\\.\\pipe\\BambooIMEStats-";

// The pipe server has one short-lived connection per request. It is started
// and stopped by WeaselServerApp alongside the normal IPC server.
class StatsPipeServer {
 public:
  explicit StatsPipeServer(Engine& engine, std::wstring pipe_name = {});
  ~StatsPipeServer();
  StatsPipeServer(const StatsPipeServer&) = delete;
  StatsPipeServer& operator=(const StatsPipeServer&) = delete;
  bool Start();
  void Stop();
  const std::wstring& Name() const;

 private:
  struct Impl;
  std::unique_ptr<Impl> impl_;
};

bool StartStatsServer();
void StopStatsServer();

// Handles the isolated executable modes:
//   /bamboo-stats-selftest <report.txt>
int RunBambooStatsCommand(LPCWSTR command_line);

}  // namespace weasel::bamboo::stats
