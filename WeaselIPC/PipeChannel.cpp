#include "stdafx.h"

#include <PipeChannel.h>

using namespace weasel;
using namespace std;
using namespace boost;

#define _ThrowLastError throw ::GetLastError()
#define _ThrowCode(__c) throw __c
#define _ThrowIfNot(__c)                 \
  {                                      \
    DWORD err;                           \
    if ((err = ::GetLastError()) != __c) \
      throw err;                         \
  }

PipeChannelBase::PipeChannelBase(std::wstring&& pn_cmd,
                                 size_t bs = 4 * 1024,
                                 SECURITY_ATTRIBUTES* s = NULL)
    : pname(pn_cmd), buff_size(bs), sa(s) {};

PipeChannelBase::~PipeChannelBase() {
  // Thread-specific pointers are cleaned up automatically
}

bool PipeChannelBase::_Ensure() {
  try {
    HANDLE* phandle = _GetPipeHandle();
    if (_Invalid(*phandle)) {
      *phandle = _Connect(pname.c_str());
      return !_Invalid(*phandle);
    }
  } catch (...) {
    return false;
  }

  return true;
}

HANDLE PipeChannelBase::_Connect(const wchar_t* name,
                                 DWORD timeout_ms,
                                 bool* pipe_busy) {
  if (pipe_busy)
    *pipe_busy = false;
  const ULONGLONG deadline =
      timeout_ms == INFINITE ? MAXULONGLONG
                             : ::GetTickCount64() + timeout_ms;
  HANDLE pipe = INVALID_HANDLE_VALUE;
  for (;;) {
    pipe = _TryConnect();
    if (!_Invalid(pipe))
      break;
    // _TryConnect only returns INVALID when all instances are busy. Absent
    // pipes throw ERROR_FILE_NOT_FOUND above and fail immediately.
    if (timeout_ms != INFINITE) {
      const ULONGLONG now = ::GetTickCount64();
      if (now >= deadline) {
        // CreateFile reached the server's namespace, but every listener was
        // occupied.  The caller must retry, not start another server process.
        if (pipe_busy)
          *pipe_busy = true;
        return INVALID_HANDLE_VALUE;
      }
      const ULONGLONG remaining = deadline - now;
      const DWORD wait_ms =
          remaining > 500 ? 500 : static_cast<DWORD>(remaining);
      ::WaitNamedPipeW(name, wait_ms);
    } else {
      ::WaitNamedPipeW(name, 500);
    }
  }
  DWORD mode = PIPE_READMODE_MESSAGE;
  if (!SetNamedPipeHandleState(pipe, &mode, NULL, NULL)) {
    const DWORD error = ::GetLastError();
    ::CloseHandle(pipe);
    _ThrowCode(error);
  }
  return pipe;
}

void PipeChannelBase::_Reconnect() {
  HANDLE* phandle = _GetPipeHandle();
  _FinalizePipe(*phandle);
  _Ensure();
}

HANDLE PipeChannelBase::_TryConnect() {
  auto pipe = ::CreateFile(pname.c_str(), GENERIC_READ | GENERIC_WRITE, 0, NULL,
                           OPEN_EXISTING, 0, NULL);
  if (!_Invalid(pipe)) {
    // connected to the pipe
    return pipe;
  }
  // being busy is not really an error since we just need to wait.
  _ThrowIfNot(ERROR_PIPE_BUSY);
  // All pipe instances are busy
  return INVALID_HANDLE_VALUE;
}

size_t PipeChannelBase::_WritePipe(HANDLE pipe, size_t s, char* b) {
  DWORD lwritten;
  if (!::WriteFile(pipe, b, s, &lwritten, NULL) || lwritten <= 0) {
    _ThrowLastError;
  }
  ::FlushFileBuffers(pipe);
  return lwritten;
}

void PipeChannelBase::_FinalizePipe(HANDLE& p) {
  if (!_Invalid(p)) {
    DisconnectNamedPipe(p);
    CloseHandle(p);
  }
  p = INVALID_HANDLE_VALUE;
}

void PipeChannelBase::_Receive(HANDLE pipe, LPVOID msg, size_t rec_len,
                               size_t body_offset) {
  DWORD lread;
  BOOL success = ::ReadFile(pipe, msg, rec_len, &lread, NULL);
  if (!success) {
    _ThrowIfNot(ERROR_MORE_DATA);

    auto ctx = _GetContext();
    memset(ctx->buffer.get(), 0, buff_size);
    // n45：正文落到接收方约定的正文起点（模板的 _ResSize），与
    // ReceiveBuffer() 一致。此前一律写到 buffer[0]，服务端（_ResSize =
    // sizeof(PipeMessage) = 12 字节）的 ReceiveBuffer() 却从 buffer+12 取，
    // 于是请求正文开头 6 个 UTF-16 单元被跳过（文曲星词条记账少 6 个字符
    // 的根因）。命名管道是 PIPE_TYPE_MESSAGE，ERROR_MORE_DATA 后的第二次
    // ReadFile 读到的是同一条消息的剩余部分，从传入的缓冲区起点开始写。
    if (body_offset > buff_size)
      body_offset = buff_size;
    const DWORD want = static_cast<DWORD>(buff_size - body_offset);
    success = ::ReadFile(pipe, ctx->buffer.get() + body_offset, want, &lread,
                         NULL);
    if (!success) {
      _ThrowLastError;
    }
  }
  _GetContext()->has_body = false;
}

HANDLE PipeChannelBase::_ConnectServerPipe(std::wstring& pn) {
  HANDLE pipe =
      CreateNamedPipe(pn.c_str(), PIPE_ACCESS_DUPLEX,
                      PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT,
                      PIPE_UNLIMITED_INSTANCES, buff_size, buff_size, 0, sa);
  if (pipe == INVALID_HANDLE_VALUE || !::ConnectNamedPipe(pipe, NULL)) {
    _ThrowLastError;
  }
  return pipe;
}
