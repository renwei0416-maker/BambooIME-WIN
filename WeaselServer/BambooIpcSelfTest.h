#pragma once

namespace weasel {

// Isolated IPC command used by the release verification scripts.  Returns -1
// when the command line is not an IPC self-test command.
int RunBambooIpcCommand(const wchar_t* command_line);

}  // namespace weasel
