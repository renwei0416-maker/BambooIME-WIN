#pragma once

// BambooIME 扩展功能（n16a 输入回退、n16b AI 助手）——服务端与 TSF 共用的提示文案。
// TSF 端无法直接弹窗，只能把编号通过 WEASEL_IPC_BAMBOO_NOTICE 交回服务端，
// 由服务端在消息线程用自己的一扇短暂提示小窗（BambooNotice）显示。编号保持稳定，新增只能往后追加。

namespace weasel {
namespace bamboo {

enum BambooNotice : unsigned {
  kNoticeNone = 0,
  kNoticeNothingToRevert = 1,
  kNoticeRevertChanged = 2,
  kNoticeRevertUnsupported = 3,
  kNoticeRevertFailed = 4,
  kNoticeRevertDone = 5,
  // n16b AI 助手
  kNoticeAiBusy = 10,
  kNoticeAiModeOff = 11,
  kNoticeAiInsertFailed = 12,
  kNoticeAiNoComposition = 13,
  kNoticeAiNoText = 14,
  kNoticeAiNoClipboard = 15,
  kNoticeAiLostFocus = 16,
  // n16j：服务端注入线程读剪贴板超时（别的程序一直占着剪贴板）。
  kNoticeAiClipboardBusy = 17,
  // n38 外语学习快捷开关 / 退出码。
  kNoticeGlossaryOn = 18,
  kNoticeGlossaryOff = 19,
  kNoticeGlossarySaveFailed = 20,
  kNoticeAllModesOff = 21,
  // n39 文曲星快捷开关。
  kNoticeWenquxingOn = 22,
  kNoticeWenquxingOff = 23,
  kNoticeWenquxingSaveFailed = 24,
  kNoticeAllModesOffWenquxing = 25,
};

// BambooAiPoll 的返回码（WEASEL_IPC_BAMBOO_AI_POLL 的 DWORD 应答）。
enum BambooAiPollCode : unsigned {
  kAiPollIdle = 0,
  kAiPollWait = 1,
  kAiPollResult = 3,
};

// 服务端 AI 助手状态机（内部使用）。
enum BambooAiPhase : unsigned {
  kAiPhaseIdle = 0,
  kAiPhaseNeedClipboard = 1,
  kAiPhaseNeedSentence = 2,
  kAiPhaseWaiting = 3,
};

inline const wchar_t* NoticeText(unsigned id) {
  switch (id) {
    case kNoticeNothingToRevert:
      return L"没有可回退的内容";
    case kNoticeRevertChanged:
      return L"光标处内容已变化，未执行回退";
    case kNoticeRevertUnsupported:
      return L"当前输入框不支持回退";
    case kNoticeRevertFailed:
      return L"回退失败";
    case kNoticeAiBusy:
      return L"AI 正在处理上一条";
    case kNoticeAiModeOff:
      return L"已退出 AI 模式";
    case kNoticeAiInsertFailed:
      return L"AI 结果写入失败";
    case kNoticeAiNoComposition:
      return L"没有正在拼写的内容";
    case kNoticeAiNoText:
      return L"没有可发给 AI 的内容";
    case kNoticeAiNoClipboard:
      return L"剪贴板里没有文本";
    case kNoticeAiLostFocus:
      return L"窗口已切换，AI 回复未输入";
    case kNoticeAiClipboardBusy:
      return L"剪贴板被其他程序占用，读取超时";
    case kNoticeGlossaryOn:
      return L"外语学习已开启（wy;）";
    case kNoticeGlossaryOff:
      return L"外语学习已关闭";
    case kNoticeGlossarySaveFailed:
      return L"外语学习设置保存失败";
    case kNoticeAllModesOff:
      return L"已退出 AI 模式与外语学习";
    case kNoticeWenquxingOn:
      return L"文曲星已开启（mj;）";
    case kNoticeWenquxingOff:
      return L"文曲星已关闭";
    case kNoticeWenquxingSaveFailed:
      return L"文曲星设置保存失败";
    case kNoticeAllModesOffWenquxing:
      return L"已退出 AI 模式、外语学习与文曲星";
    default:
      return nullptr;
  }
}

}  // namespace bamboo
}  // namespace weasel
