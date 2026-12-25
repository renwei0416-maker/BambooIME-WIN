#pragma once

// BambooIME n19: clipboard search box helper.
//
// The clipboard panel is a non-activating popup: it cannot own keyboard focus,
// so its search field could only ever receive ASCII key presses through a
// low-level hook.  To let the user type Chinese (and use any IME), the search
// box lives in a tiny helper instance of WeaselServer.exe.  The helper owns a
// real EDIT child window and overlays the panel's search rect; the panel
// forwards the query text back to itself over WM_COPYDATA and gets notified
// about Enter / Esc / focus loss through registered messages.
//
//   WeaselServer.exe /clipboard-search-host <panel_hwnd> <x> <y> <w> <h>
//       <dpi> <bg> <text> <accent>
//
// It never runs the service: WeaselServer's WinMain dispatches this command
// line before the single-instance check and before ImmDisableIME.

#include <windows.h>

#include <cstddef>

namespace weasel {

// Helper -> panel: WM_COPYDATA (dwData) carrying the EDIT text as UTF-16.
constexpr DWORD kClipboardSearchCopyText = 0x434C4950;  // 'CLIP'

// Helper -> panel events posted with ClipboardSearchEventMessage().
constexpr UINT kClipboardSearchEventCommit = 1;     // Enter in the search box
constexpr UINT kClipboardSearchEventCancel = 2;     // Esc in the search box
constexpr UINT kClipboardSearchEventFocusLost = 3;  // user activated another window

// Panel -> helper commands sent with ClipboardSearchCommandMessage().
constexpr UINT kClipboardSearchHostFocus = 1;
// lparam = HWND that gets the foreground back before the helper window dies.
constexpr UINT kClipboardSearchHostQuit = 2;

constexpr wchar_t kClipboardSearchHostClass[] =
    L"BambooIMEClipboardSearchHost";
constexpr wchar_t kClipboardSearchEventName[] =
    L"BambooIME.ClipboardSearchHost.Event";
constexpr wchar_t kClipboardSearchCommandName[] =
    L"BambooIME.ClipboardSearchHost.Command";
constexpr size_t kClipboardSearchMaxChars = 80;

inline UINT ClipboardSearchEventMessage() {
  static const UINT message = RegisterWindowMessageW(kClipboardSearchEventName);
  return message;
}

inline UINT ClipboardSearchCommandMessage() {
  static const UINT message =
      RegisterWindowMessageW(kClipboardSearchCommandName);
  return message;
}

// Returns the helper's exit code (0 on success) or -1 when `command` is not
// the clipboard-search-host switch.
int RunBambooClipboardSearchHostCommand(const wchar_t* command);

}  // namespace weasel
