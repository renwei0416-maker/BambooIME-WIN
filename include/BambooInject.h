#pragma once

// BambooIME 扩展功能（n16f）——服务端 SendInput 注入的纯逻辑部分。
// n16e 及以前，「输入回退 / 删除上一段 / 符号后删 / 快捷按键」都只把
// bamboo.revert=... / bamboo.keys=... 交给 TSF 的文本编辑会话/定时器；
// 真机上 TSF 侧从未执行（见 docs\research\24-bambooime-extensions-revert-inject-n16f.md）。
// n16f 改为像 rime-actions 一样：由 WeaselServer 的后台线程等界面把
// composition 清掉之后，直接 SendInput(VK_BACK) 退格或按键序列
// （rime-actions actions.c：FIRE_DELAY_MS 80、BATCH_SIZE 8、BATCH_GAP_MS 5）。
// 本头只放可单测的纯逻辑（不调用 SendInput），Win32 调用留在 RimeWithWeasel.cpp。

#include <string>
#include <vector>

#include "BambooKeys.h"

namespace weasel {
namespace bamboo {

// 触发键处理完之后、真正发退格之前的等待（毫秒）。
// rime-actions 是 80ms；WeaselServer 还要先返回 ProcessKeyEvent → _Respond 把
// 「已清 composition」回给 TSF 的 UI 线程，留一点余量。
const int kInjectFireDelayMs = 120;
// 一次 SendInput 最多发几个退格（rime-actions: BATCH_SIZE）。
const int kInjectBackspaceBatch = 8;
// 相邻两批之间的间隔（rime-actions: BATCH_GAP_MS）。
const int kInjectBatchGapMs = 5;

// count 个退格 → 每批的实际个数（每批 ≤ batch）。count<=0 或 batch<=0 返回空。
// 例：20 → {8, 8, 4}；3 → {3}；0 → {}。
inline std::vector<int> PlanBackspaceBatches(
    int count, int batch = kInjectBackspaceBatch) {
  std::vector<int> out;
  if (count <= 0 || batch <= 0) return out;
  while (count > 0) {
    const int n = count > batch ? batch : count;
    out.push_back(n);
    count -= n;
  }
  return out;
}

// 部分成功时只从账本扣掉真正发出的个数（rime-actions：done>0 才 consume）。
// 异常值（delivered<0 或 >asked）做钳制；asked<=0 一律 0。
inline int InjectedBackspaces(int asked, int delivered) {
  if (asked <= 0 || delivered <= 0) return 0;
  if (delivered > asked) return asked;
  return delivered;
}

// ---------------------------------------------------------------------------
// BambooIME（n16h）——AI 回复的 SendInput(KEYEVENTF_UNICODE) 注入（纯逻辑）。
// 和 BambooVoice\TextInjector.cs（已真机验证）同一套做法：每批最多 32 个 UTF-16
// 码元，每个码元发 down + KEYEVENTF_KEYUP 两个键盘事件（wVk=0、wScan=码元）。
// 不拆代理对（一个 emoji 的两个码元必须在同一批、相邻发出）。
// ---------------------------------------------------------------------------
const int kInjectUnicodeBatch = 32;

// 把文本切成每批 ≤ batch 个 UTF-16 码元的片段；不拆代理对（batch>=2 时）。
// 空文本或 batch<=0 返回空。batch==1 且遇到代理对时只能逐码元发出。
inline std::vector<std::wstring> PlanUnicodeBatches(
    const std::wstring& text, int batch = kInjectUnicodeBatch) {
  std::vector<std::wstring> out;
  if (text.empty() || batch <= 0) return out;
  const size_t max_units = static_cast<size_t>(batch);
  size_t i = 0;
  while (i < text.size()) {
    size_t end = i;
    while (end < text.size()) {
      size_t step = 1;
      if (text[end] >= 0xD800 && text[end] <= 0xDBFF && end + 1 < text.size() &&
          text[end + 1] >= 0xDC00 && text[end + 1] <= 0xDFFF)
        step = 2;
      if (end - i + step > max_units) break;
      end += step;
    }
    if (end == i) end = i + 1;  // batch==1 且是代理对：只能单独发高位，保证有进展
    out.push_back(text.substr(i, end - i));
    i = end;
  }
  return out;
}

// 要注入、同时要写进回退账本的文本：把 \r\n 与单独的 \r 都归一成 \n（和
// BambooVoice\TextInjector.cs 一致；编辑框里 Enter 是 CR，直接发 \r 有的程序不换行），
// send_after 为真时在末尾补一个空格。写入账本的是同一份归一化文本，
// 这样回退按码点数退格才对得上。
inline std::wstring PrepareAiInjectText(const std::wstring& text,
                                        bool send_after) {
  std::wstring out;
  out.reserve(text.size() + (send_after ? 1 : 0));
  for (size_t i = 0; i < text.size(); ++i) {
    const wchar_t c = text[i];
    if (c == L'\r') {
      out.push_back(L'\n');
      if (i + 1 < text.size() && text[i + 1] == L'\n') ++i;
    } else {
      out.push_back(c);
    }
  }
  if (send_after) out.push_back(L' ');
  return out;
}

// 部分成功时只把真正完整发出的码元写进账本：sent 是 SendInput 成功的事件数
// （每个码元 2 个事件），上限是 text 的 UTF-16 码元数。
inline size_t InjectedUnicodeUnits(size_t asked_units, unsigned sent_events) {
  const size_t delivered = static_cast<size_t>(sent_events) / 2;
  return delivered > asked_units ? asked_units : delivered;
}

// 注入一个键盘事件（down/up）的纯数据表示。
struct InjectKeyEvent {
  unsigned vk = 0;
  bool up = false;
};

// 一个 ActionKeyStep → 键盘事件序列：按下的修饰键（ctrl/shift/alt/win）
// → 主键按下 → 主键抬起 → 修饰键倒序抬起。与 TSF 侧 _BambooKeysTick 的顺序一致。
// vk==0 的步骤返回空。
inline std::vector<InjectKeyEvent> PlanKeyStepEvents(const ActionKeyStep& step) {
  std::vector<InjectKeyEvent> out;
  if (step.vk == 0) return out;
  std::vector<unsigned> mods;
  if (step.ctrl) mods.push_back(VK_CONTROL);
  if (step.shift) mods.push_back(VK_SHIFT);
  if (step.alt) mods.push_back(VK_MENU);
  if (step.win) mods.push_back(VK_LWIN);
  for (size_t i = 0; i < mods.size(); ++i)
    out.push_back(InjectKeyEvent{mods[i], false});
  out.push_back(InjectKeyEvent{step.vk, false});
  out.push_back(InjectKeyEvent{step.vk, true});
  for (size_t i = mods.size(); i > 0; --i)
    out.push_back(InjectKeyEvent{mods[i - 1], true});
  return out;
}

// 整个按键序列 → 每一步的键盘事件列表（步间停顿由调用方按 gap_ms 处理）。
// 任何一步无事件（vk==0）时返回空，调用方不应发出任何按键。
inline std::vector<std::vector<InjectKeyEvent>> PlanKeySequenceEvents(
    const std::vector<ActionKeyStep>& steps) {
  std::vector<std::vector<InjectKeyEvent>> out;
  for (size_t i = 0; i < steps.size(); ++i) {
    std::vector<InjectKeyEvent> events = PlanKeyStepEvents(steps[i]);
    if (events.empty()) {
      out.clear();
      return out;
    }
    out.push_back(events);
  }
  return out;
}

}  // namespace bamboo
}  // namespace weasel
