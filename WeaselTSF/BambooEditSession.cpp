#include "stdafx.h"
#include "WeaselTSF.h"
#include "EditSession.h"
#include "BambooBase64.h"
#include "BambooMessages.h"
#include "BambooDiag.h"

// BambooIME（n16a 输入回退）：服务端在一次按键响应里下发
//   bamboo.revert=<base64(UTF-16LE expected)>.<codePoints>
// 编辑会话在本编辑会话（清掉组合串的会话）之后排队执行：
// 读光标前的文本，与账本里记录的 expected 尾部逐字核对，一致才删除。
// n16e：不一致时只提示「光标处内容已变化，未执行回退」，不再清空服务端账本
// （BambooRevertResult(-1) 仅用于诊断记录）；真机排查走 BambooDiag.h 的诊断日志。
// n16f：服务端不再下发 bamboo.revert=，回退/删除改为服务端后台线程 SendInput
// 发 VK_BACK；下面这段 TSF 编辑会话已无调用方，保留作参考。

namespace {

const int kMaxRevertCodePoints = 2000;

}  // namespace

class CBambooRevertEditSession : public CEditSession {
 public:
  CBambooRevertEditSession(com_ptr<WeaselTSF> pTextService,
                           com_ptr<ITfContext> pContext,
                           const std::wstring& expected,
                           int codePoints)
      : CEditSession(pTextService, pContext),
        _expected(expected),
        _codePoints(codePoints) {}

  STDMETHODIMP DoEditSession(TfEditCookie ec);

 private:
  void _Notice(unsigned notice) {
    if (_pTextService)
      _pTextService->_BambooClientNotice(notice);
  }
  void _Report(int deleted) {
    if (_pTextService)
      _pTextService->_BambooClientRevertResult(deleted);
  }

  std::wstring _expected;
  int _codePoints;
};

STDMETHODIMP CBambooRevertEditSession::DoEditSession(TfEditCookie ec) {
  if (!_pTextService || !_pContext || _expected.empty() || _codePoints <= 0)
    return S_OK;
  weasel::bamboo::DiagLog(L"tsf revert: edit session start code_points=" +
                          std::to_wstring(_codePoints) +
                          L" expected_units=" +
                          std::to_wstring(_expected.size()));

  TF_SELECTION selection = {};
  ULONG fetched = 0;
  HRESULT hr = _pContext->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &selection,
                                       &fetched);
  if (FAILED(hr) || fetched == 0 || selection.range == nullptr) {
    weasel::bamboo::DiagLog(L"tsf revert: GetSelection failed hr=" +
                            std::to_wstring(static_cast<long>(hr)) +
                            L" fetched=" + std::to_wstring(fetched));
    _Notice(weasel::bamboo::kNoticeRevertUnsupported);
    _Report(0);
    return S_OK;
  }

  // 非空选区时不敢猜用户意图（删除会落在选区前），按“不支持”处理，不动账本。
  {
    WCHAR peek = 0;
    ULONG peekCount = 0;
    hr = selection.range->GetText(ec, 0, &peek, 1, &peekCount);
    if (SUCCEEDED(hr) && peekCount > 0) {
      weasel::bamboo::DiagLog(L"tsf revert: non-empty selection");
      _Notice(weasel::bamboo::kNoticeRevertUnsupported);
      _Report(0);
      return S_OK;
    }
  }

  com_ptr<ITfRange> range;
  hr = selection.range->Clone(&range);
  if (FAILED(hr) || range == nullptr) {
    weasel::bamboo::DiagLog(L"tsf revert: Clone failed hr=" +
                            std::to_wstring(static_cast<long>(hr)));
    _Notice(weasel::bamboo::kNoticeRevertUnsupported);
    _Report(0);
    return S_OK;
  }

  hr = range->Collapse(ec, TF_ANCHOR_START);
  if (FAILED(hr)) {
    weasel::bamboo::DiagLog(L"tsf revert: Collapse failed hr=" +
                            std::to_wstring(static_cast<long>(hr)));
    _Notice(weasel::bamboo::kNoticeRevertUnsupported);
    _Report(0);
    return S_OK;
  }

  LONG shifted = 0;
  hr = range->ShiftStart(ec, -static_cast<LONG>(_expected.size()), &shifted,
                         NULL);
  if (FAILED(hr)) {
    weasel::bamboo::DiagLog(L"tsf revert: ShiftStart failed hr=" +
                            std::to_wstring(static_cast<long>(hr)) +
                            L" shifted=" + std::to_wstring(shifted));
    _Notice(weasel::bamboo::kNoticeRevertUnsupported);
    _Report(0);
    return S_OK;
  }

  const ULONG want = static_cast<ULONG>(_expected.size());
  std::vector<WCHAR> before(want + 1, 0);
  ULONG got = 0;
  hr = range->GetText(ec, 0, before.data(), want, &got);
  if (FAILED(hr)) {
    weasel::bamboo::DiagLog(L"tsf revert: GetText failed hr=" +
                            std::to_wstring(static_cast<long>(hr)));
    _Notice(weasel::bamboo::kNoticeRevertUnsupported);
    _Report(0);
    return S_OK;
  }

  const bool match =
      got == want &&
      memcmp(before.data(), _expected.data(), want * sizeof(WCHAR)) == 0;
  if (!match) {
    weasel::bamboo::DiagLog(L"tsf revert: text mismatch got=" +
                            std::to_wstring(got) + L" want=" +
                            std::to_wstring(want));
    _Notice(weasel::bamboo::kNoticeRevertChanged);
    _Report(-1);
    return S_OK;
  }

  hr = range->SetText(ec, 0, L"", 0);
  if (FAILED(hr)) {
    weasel::bamboo::DiagLog(L"tsf revert: SetText failed hr=" +
                            std::to_wstring(static_cast<long>(hr)));
    _Notice(weasel::bamboo::kNoticeRevertFailed);
    _Report(0);
    return S_OK;
  }

  weasel::bamboo::DiagLog(L"tsf revert: deleted code_points=" +
                          std::to_wstring(_codePoints));
  _Report(_codePoints);
  return S_OK;
}

void WeaselTSF::_ScheduleBambooRevert(com_ptr<ITfContext> pContext,
                                      const std::wstring& value) {
  if (!pContext) {
    weasel::bamboo::DiagLog(L"tsf revert: null context");
    return;
  }

  const std::wstring::size_type dot = value.rfind(L'.');
  if (dot == std::wstring::npos || dot == 0 || dot + 1 >= value.size()) {
    weasel::bamboo::DiagLog(L"tsf revert: malformed instruction");
    return;
  }

  int codePoints = 0;
  for (std::wstring::size_type i = dot + 1; i < value.size(); ++i) {
    const wchar_t c = value[i];
    if (c < L'0' || c > L'9') {
      weasel::bamboo::DiagLog(L"tsf revert: bad code point digits");
      return;
    }
    codePoints = codePoints * 10 + (c - L'0');
    if (codePoints > kMaxRevertCodePoints) {
      weasel::bamboo::DiagLog(L"tsf revert: code points over limit");
      return;
    }
  }
  if (codePoints <= 0) {
    weasel::bamboo::DiagLog(L"tsf revert: zero code points");
    return;
  }

  std::string encoded;
  encoded.reserve(dot);
  for (std::wstring::size_type i = 0; i < dot; ++i) {
    const wchar_t c = value[i];
    if (c <= 0 || c > 0x7f) {
      weasel::bamboo::DiagLog(L"tsf revert: non-ascii base64");
      return;
    }
    encoded.push_back(static_cast<char>(c));
  }

  std::wstring expected;
  if (!weasel::bamboo::DecodeWideBase64(encoded, &expected) ||
      expected.empty()) {
    weasel::bamboo::DiagLog(L"tsf revert: base64 decode failed");
    return;
  }
  // 账本里最多 max_code_points 个码点，UTF-16 单元数不超过两倍（另加个宽限）。
  if (expected.size() > static_cast<size_t>(codePoints) * 2) {
    weasel::bamboo::DiagLog(L"tsf revert: expected longer than code points");
    return;
  }
  weasel::bamboo::DiagLog(L"tsf revert: scheduled code_points=" +
                          std::to_wstring(codePoints) + L" expected_units=" +
                          std::to_wstring(expected.size()));

  CBambooRevertEditSession* pEditSession = new CBambooRevertEditSession(
      this, pContext, expected, codePoints);
  if (pEditSession != nullptr) {
    HRESULT hr = E_FAIL;
    pContext->RequestEditSession(
        _tfClientId, pEditSession,
        TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hr);
    pEditSession->Release();
  }
}

// ---------------------------------------------------------------------------
// BambooIME（n16b AI 助手）的 TSF 侧：只负责采集（读剪贴板 / 光标前文本）并交给服务端。
//   bamboo.ai=clip  ：读剪贴板后交给服务端
//   bamboo.ai=read  ：读光标前最多 kMaxAiReadUnits 个 UTF-16 单元后交给服务端
// n16h：结果不再由 TSF 轮询 + 编辑会话写入 —— 真机上 TSF 的 SetTimer 回调不触发
// （与 n16f 退格/按键同一现象），结果永远不插入、状态机卡在 Waiting。现在由
// WeaselServer 的注入线程用 SendInput(KEYEVENTF_UNICODE) 直接写入（见
// RimeWithWeasel.cpp「_BambooAiDeliver」），TSF 侧不再有定时器。
// ---------------------------------------------------------------------------

namespace {

const int kMaxAiReadUnits = 4000;

}  // namespace

class CBambooAiPrepareEditSession : public CEditSession {
 public:
  CBambooAiPrepareEditSession(com_ptr<WeaselTSF> pTextService,
                              com_ptr<ITfContext> pContext,
                              const std::wstring& value)
      : CEditSession(pTextService, pContext), _value(value) {}

  STDMETHODIMP DoEditSession(TfEditCookie ec);

 private:
  std::wstring _value;
};

STDMETHODIMP CBambooAiPrepareEditSession::DoEditSession(TfEditCookie ec) {
  if (!_pTextService || !_pContext)
    return S_OK;

  if (_value == L"clip") {
    std::wstring text;
    if (::OpenClipboard(NULL)) {
      HANDLE h = ::GetClipboardData(CF_UNICODETEXT);
      if (h) {
        const wchar_t* p = static_cast<const wchar_t*>(::GlobalLock(h));
        if (p)
          text = p;
        ::GlobalUnlock(h);
      }
      ::CloseClipboard();
    }
    // 空文本也回报（对话框被占用/剪贴板为空），服务端会提示“剪贴板里没有文本”。
    _pTextService->_BambooClientAiText(text);
    return S_OK;
  }

  if (_value == L"read") {
    std::wstring text;
    TF_SELECTION selection = {};
    ULONG fetched = 0;
    HRESULT hr = _pContext->GetSelection(ec, TF_DEFAULT_SELECTION, 1,
                                         &selection, &fetched);
    ULONG selected_units = 0;
    if (SUCCEEDED(hr) && fetched > 0 && selection.range != nullptr) {
      com_ptr<ITfRange> range;
      if (SUCCEEDED(selection.range->Clone(&range)) && range != nullptr) {
        // n16i ①：有选区时读选中的文字（设置页说明「选中任意输入框里的一段文字，
        // 按 Ctrl+; 发给 AI」）。
        {
          std::vector<WCHAR> selbuf(
              static_cast<size_t>(kMaxAiReadUnits) + 1, 0);
          ULONG got = 0;
          if (SUCCEEDED(range->GetText(ec, 0, selbuf.data(),
                                       static_cast<ULONG>(kMaxAiReadUnits),
                                       &got)) &&
              got > 0) {
            selected_units = got;
            text.assign(selbuf.data(), got);
          }
        }
        // n16i ②：没有选区（或读不到选中文字）时读光标前的文字。
        // ITfRange::ShiftStart 的文档说：起点越过终点时，终点会被拉到起点 —— 对
        // Collapse 后的退化 range 调 ShiftStart 会整段平移、仍旧退化，GetText 只能
        // 拿到 0 个字符（真机上「只发最后一句」因此总是回落账本整段）。这里在
        // ShiftStart 之后再 ShiftEnd 把它重新撑开成一段。
        if (text.empty() && SUCCEEDED(range->Collapse(ec, TF_ANCHOR_START))) {
          LONG shifted = 0;
          if (SUCCEEDED(range->ShiftStart(
                  ec, -static_cast<LONG>(kMaxAiReadUnits), &shifted, NULL)) &&
              shifted < 0) {
            LONG extended = 0;
            if (SUCCEEDED(range->ShiftEnd(ec, -shifted, &extended, NULL)) &&
                extended > 0) {
              std::vector<WCHAR> buf(static_cast<size_t>(extended) + 1, 0);
              ULONG got = 0;
              if (SUCCEEDED(range->GetText(ec, 0, buf.data(),
                                           static_cast<ULONG>(extended),
                                           &got)) &&
                  got > 0) {
                text.assign(buf.data(), got);
              }
            }
          }
        }
      }
      selection.range->Release();
    }
    weasel::bamboo::DiagLog(
        L"tsf ai: read selection_units=" + std::to_wstring(selected_units) +
        L" text_units=" + std::to_wstring(text.size()));
    _pTextService->_BambooClientAiText(text);
    return S_OK;
  }
  return S_OK;
}

void WeaselTSF::_ScheduleBambooAi(com_ptr<ITfContext> pContext,
                                  const std::wstring& value) {
  if (!pContext)
    return;
  if (value != L"clip" && value != L"read")
    return;

  CBambooAiPrepareEditSession* pEditSession =
      new CBambooAiPrepareEditSession(this, pContext, value);
  if (pEditSession != nullptr) {
    HRESULT hr = E_FAIL;
    pContext->RequestEditSession(
        _tfClientId, pEditSession,
        TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hr);
    pEditSession->Release();
  }
}

// ---------------------------------------------------------------------------
// BambooIME（n16c 快捷动作）的 TSF 侧旧实现（n16f 起已停用，保留作参考）：
// 服务端不再下发 bamboo.keys= / bamboo.revert=，按键序列与退格改由 WeaselServer
// 的后台注入线程 SendInput（见 RimeWithWeasel.cpp「n16f 服务端 SendInput 注入」）。
// 真机反馈是 TSF 侧的 SetTimer 回调在这些窗口里没有触发（bamboo-diag.log 只有
// 服务端 schedule 行、没有 tsf 行），所以改成服务端注入。
// 已知限制同样适用：以管理员身份运行的窗口（UIPI）收不到合成的按键。
// ---------------------------------------------------------------------------

namespace {

thread_local WeaselTSF* g_bambooKeysOwner = nullptr;

void CALLBACK BambooKeysTimerProc(HWND, UINT, UINT_PTR, DWORD) {
  if (g_bambooKeysOwner)
    g_bambooKeysOwner->_BambooKeysTick();
}

void AppendBambooKeyEvent(std::vector<INPUT>* events, unsigned vk, bool key_up) {
  INPUT in = {};
  in.type = INPUT_KEYBOARD;
  in.ki.wVk = static_cast<WORD>(vk);
  in.ki.dwFlags = key_up ? KEYEVENTF_KEYUP : 0;
  events->push_back(in);
}

}  // namespace

void WeaselTSF::_ScheduleBambooKeys(com_ptr<ITfContext> pContext,
                                    const std::wstring& value) {
  (void)pContext;
  _StopBambooKeysTimer();

  const size_t comma = value.find(L',');
  if (comma == std::wstring::npos)
    return;

  int gap = weasel::bamboo::kActionsDefaultKeyGapMs;
  const std::wstring gap_text = value.substr(0, comma);
  if (!gap_text.empty()) {
    wchar_t* end = nullptr;
    const long parsed = ::wcstol(gap_text.c_str(), &end, 10);
    if (end != gap_text.c_str()) {
      if (parsed < 0)
        gap = 0;
      else if (parsed > weasel::bamboo::kActionsMaxKeyGapMs)
        gap = weasel::bamboo::kActionsMaxKeyGapMs;
      else
        gap = static_cast<int>(parsed);
    }
  }

  std::vector<weasel::bamboo::ActionKeyStep> steps;
  if (!weasel::bamboo::ParseActionKeySequence(value.substr(comma + 1), &steps))
    return;

  _bambooKeySteps = std::move(steps);
  _bambooKeyStepIndex = 0;
  _bambooKeyGapMs = gap;
  g_bambooKeysOwner = this;
  _bambooKeysTimerId = ::SetTimer(NULL, 0, 80, BambooKeysTimerProc);
}

void WeaselTSF::_BambooKeysTick() {
  if (_bambooKeySteps.empty() ||
      _bambooKeyStepIndex >= _bambooKeySteps.size()) {
    _StopBambooKeysTimer();
    return;
  }

  const weasel::bamboo::ActionKeyStep& step =
      _bambooKeySteps[_bambooKeyStepIndex];
  std::vector<INPUT> events;
  events.reserve(10);
  if (step.ctrl)
    AppendBambooKeyEvent(&events, VK_CONTROL, false);
  if (step.shift)
    AppendBambooKeyEvent(&events, VK_SHIFT, false);
  if (step.alt)
    AppendBambooKeyEvent(&events, VK_MENU, false);
  if (step.win)
    AppendBambooKeyEvent(&events, VK_LWIN, false);
  AppendBambooKeyEvent(&events, step.vk, false);
  AppendBambooKeyEvent(&events, step.vk, true);
  if (step.win)
    AppendBambooKeyEvent(&events, VK_LWIN, true);
  if (step.alt)
    AppendBambooKeyEvent(&events, VK_MENU, true);
  if (step.shift)
    AppendBambooKeyEvent(&events, VK_SHIFT, true);
  if (step.ctrl)
    AppendBambooKeyEvent(&events, VK_CONTROL, true);
  if (!events.empty()) {
    ::SendInput(static_cast<UINT>(events.size()), events.data(), sizeof(INPUT));
  }

  ++_bambooKeyStepIndex;
  if (_bambooKeyStepIndex >= _bambooKeySteps.size()) {
    _StopBambooKeysTimer();
    return;
  }

  if (_bambooKeysTimerId != 0)
    ::KillTimer(NULL, _bambooKeysTimerId);
  const UINT wait = static_cast<UINT>(_bambooKeyGapMs > 0 ? _bambooKeyGapMs : 1);
  _bambooKeysTimerId = ::SetTimer(NULL, 0, wait, BambooKeysTimerProc);
}

void WeaselTSF::_StopBambooKeysTimer() {
  if (_bambooKeysTimerId != 0) {
    ::KillTimer(NULL, _bambooKeysTimerId);
    _bambooKeysTimerId = 0;
  }
  _bambooKeySteps.clear();
  _bambooKeyStepIndex = 0;
  if (g_bambooKeysOwner == this)
    g_bambooKeysOwner = nullptr;
}
