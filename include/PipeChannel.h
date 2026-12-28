#pragma once
#include <string>
#include <memory>
#include <windows.h>
#include <boost/interprocess/streams/bufferstream.hpp>
#include <boost/thread.hpp>
#include <boost/thread/tss.hpp>

namespace weasel {

class PipeChannelBase {
 public:
  using Stream = boost::interprocess::wbufferstream;

  struct ChannelContext {
    std::unique_ptr<char[]> buffer;
    std::unique_ptr<Stream> write_stream;
    bool has_body;

    ChannelContext(size_t bs)
        : buffer(std::make_unique<char[]>(bs)), has_body(false) {}
  };

  PipeChannelBase(std::wstring&& pn_cmd, size_t bs, SECURITY_ATTRIBUTES* s);
  ~PipeChannelBase();

 protected:
  /* To ensure connection before operation */
  bool _Ensure();
  /* Connect pipe as client; timeout_ms applies only while the pipe is busy. */
  HANDLE _Connect(const wchar_t* name,
                  DWORD timeout_ms = 1500,
                  bool* pipe_busy = nullptr);
  /* To reconnect message pipe */
  void _Reconnect();
  /* Try to connect for one time */
  HANDLE _TryConnect();
  size_t _WritePipe(HANDLE p, size_t s, char* b);
  void _FinalizePipe(HANDLE& p);
  /* Receive the header into msg; a remaining message body (ERROR_MORE_DATA)
     is read into buffer + body_offset, which must be the receiver's _ResSize
     so that ReceiveBuffer() points at it (n45). */
  void _Receive(HANDLE pipe, LPVOID msg, size_t rec_len, size_t body_offset = 0);
  /* Try to get a connection from client */
  HANDLE _ConnectServerPipe(std::wstring& pn);
  inline bool _Invalid(HANDLE p) const { return p == INVALID_HANDLE_VALUE; }

  HANDLE* _GetPipeHandle() const {
    if (!hpipe_ptr.get()) {
      hpipe_ptr.reset(new HANDLE(INVALID_HANDLE_VALUE));
    }
    return hpipe_ptr.get();
  }

  ChannelContext* _GetContext() const {
    if (!context.get()) {
      context.reset(new ChannelContext(buff_size));
    }
    return context.get();
  }

 protected:
  std::wstring pname;
  // Thread-local pipe handle for isolation
  mutable boost::thread_specific_ptr<HANDLE> hpipe_ptr;
  const size_t buff_size;
  // Thread-local context for buffer and state
  mutable boost::thread_specific_ptr<ChannelContext> context;

 private:
  /* Security attributes */
  SECURITY_ATTRIBUTES* sa;
};

/* Pipe based IPC channel */
template <typename _TyMsg,
          typename _TyRes = DWORD,
          size_t _MsgSize = sizeof(_TyMsg),
          size_t _ResSize = sizeof(_TyRes)>
class PipeChannel : public PipeChannelBase {
 public:
  /* Type definitions */

  using Ptr = std::shared_ptr<PipeChannel>;
  using UPtr = std::unique_ptr<PipeChannel>;
  using Msg = _TyMsg;
  using Res = _TyRes;

  enum class ChannalCommand { NEW_MSG_PIPE, REFRESH };

 public:
  PipeChannel(std::wstring&& pn_cmd,
              SECURITY_ATTRIBUTES* s = NULL,
              size_t bs = 64 * 1024)
      : PipeChannelBase(std::move(pn_cmd), bs, s) {}

 public:
  /* Common pipe operations */

  bool Connect() { return _Ensure(); }
  // On failure, *pipe_busy distinguishes a live server whose instances are
  // all busy from a pipe that does not exist (or could not be opened).
  bool Connect(DWORD timeout_ms, bool* pipe_busy = nullptr) {
    if (pipe_busy)
      *pipe_busy = false;
    try {
      HANDLE* phandle = _GetPipeHandle();
      if (_Invalid(*phandle)) {
        *phandle = _Connect(pname.c_str(), timeout_ms, pipe_busy);
      }
      return !_Invalid(*phandle);
    } catch (...) {
      return false;
    }
  }
  bool Connected() const {
    HANDLE* phandle = _GetPipeHandle();
    return !_Invalid(*phandle);
  }
  // Non-blocking liveness check. A closed server handle makes PeekNamedPipe
  // fail, so a stale connection is not mistaken for a live one.
  bool ServerAlive() const {
    HANDLE* phandle = _GetPipeHandle();
    if (_Invalid(*phandle))
      return false;
    DWORD available = 0;
    return ::PeekNamedPipe(*phandle, NULL, 0, NULL, &available, NULL) != FALSE;
  }
  void Disconnect() {
    HANDLE* phandle = _GetPipeHandle();
    _FinalizePipe(*phandle);
  }

  /* Write data to buffer */

  template <typename _TyWrite>
  void Write(_TyWrite cnt) {
    _GetContext()->has_body = true;
    _BufferWriteStream() << cnt;
  }

  /* Write data to buffer */
  template <typename _TyWrite>
  PipeChannel& operator<<(_TyWrite cnt) {
    Write(cnt);
    return *this;
  }

  _TyRes Transact(Msg& msg) {
    _Ensure();
    HANDLE* phandle = _GetPipeHandle();
    _Send(*phandle, msg);
    return _ReceiveResponse();
  }

  void ClearBufferStream() {
    auto ctx = _GetContext();
    ctx->has_body = false;
    if (ctx->write_stream != nullptr) {
      ctx->write_stream.reset(nullptr);
    }
  }

  char* SendBuffer() const { return _GetContext()->buffer.get() + _MsgSize; }

  char* ReceiveBuffer() const { return _GetContext()->buffer.get() + _ResSize; }

  template <typename _TyHandler>
  bool HandleResponseData(_TyHandler const& handler) {
    if (!handler) {
      return false;
    }

    // _ReceiveResponse writes the body after the response header. Give the
    // handler that body start and the remaining capacity, not buffer[0].
    return handler((LPWSTR)ReceiveBuffer(),
                   (UINT)_ReceiveBufferSizeW());
  }

 protected:
  void _Send(HANDLE pipe, Msg& msg) {
    auto ctx = _GetContext();
    char* pbuff = ctx->buffer.get();
    DWORD lwritten = 0;

    *reinterpret_cast<Msg*>(pbuff) = msg;
    size_t body_bytes = 0;
    if (ctx->has_body && ctx->write_stream) {
      std::streampos pos = ctx->write_stream->tellp();
      if (pos != std::streampos(-1)) {
        body_bytes = static_cast<size_t>(pos) * sizeof(wchar_t);
      }
    }
    size_t data_sz = ctx->has_body ? (_MsgSize + body_bytes) : _MsgSize;
    if (data_sz > buff_size)
      data_sz = buff_size;

    try {
      _WritePipe(pipe, data_sz, pbuff);
    } catch (...) {
      _Reconnect();
      _WritePipe(_GetPipeHandle(), data_sz, pbuff);
    }
    ClearBufferStream();
  }

  _TyRes _ReceiveResponse() {
    HANDLE* phandle = _GetPipeHandle();
    _TyRes result;
    _Receive(*phandle, &result, sizeof(result), _ResSize);
    return result;
  }

  Stream& _BufferWriteStream() {
    auto ctx = _GetContext();
    if (ctx->write_stream == nullptr) {
      char* pbuff = (char*)ctx->buffer.get() + _MsgSize;
      memset(pbuff, 0, buff_size - _MsgSize);
      ctx->write_stream =
          std::make_unique<Stream>((wchar_t*)pbuff, _SendBufferSizeW());
    }
    return *ctx->write_stream;
  }

 private:
  inline size_t _SendBufferSizeW() const {
    return (buff_size - _MsgSize) * sizeof(char) / sizeof(wchar_t);
  }

  inline size_t _ReceiveBufferSizeW() const {
    return (buff_size - _ResSize) * sizeof(char) / sizeof(wchar_t);
  }
};
};  // namespace weasel
