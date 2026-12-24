#pragma once

// BambooIME 扩展功能（n16c 快捷动作）——按键序列解析与虚拟键映射。
// 纯逻辑 + Win32 常量；服务端/TSF 与单元测试共用。
// 服务端把动作规范成 "ctrl+a,ctrl+c" 这样的 spec（见 BambooActions.h），
// TSF 用本头把它转成 SendInput 的步进序列。

#include <windows.h>
#include <string>
#include <vector>

#include "BambooActions.h"

namespace weasel {
namespace bamboo {

struct ActionKeyStep {
  bool ctrl = false;
  bool shift = false;
  bool alt = false;
  bool win = false;
  std::wstring key;  // 规范化键名（小写）
  unsigned vk = 0;   // Windows 虚拟键码；0 = 无效
};

// 键名 → 虚拟键码。单字母/数字直接用 VK 字母/数字键（不受当前键盘布局影响）；
// 标点键名（semicolon 等）用 VK_OEM_*（跟随当前键盘布局）；f1..f12 / numpad0..9。
inline unsigned ActionKeyVirtualKey(const std::wstring& key) {
  if (key.size() == 1) {
    const wchar_t c = key[0];
    if (c >= L'a' && c <= L'z')
      return static_cast<unsigned>(c - L'a' + L'A');
    if (c >= L'0' && c <= L'9') return static_cast<unsigned>(c);
  }
  struct NamedKey {
    const wchar_t* name;
    unsigned vk;
  };
  static const NamedKey kNames[] = {
      {L"backspace", VK_BACK},    {L"tab", VK_TAB},
      {L"return", VK_RETURN},     {L"enter", VK_RETURN},
      {L"escape", VK_ESCAPE},     {L"esc", VK_ESCAPE},
      {L"space", VK_SPACE},       {L"pageup", VK_PRIOR},
      {L"pagedown", VK_NEXT},     {L"end", VK_END},
      {L"home", VK_HOME},         {L"left", VK_LEFT},
      {L"up", VK_UP},             {L"right", VK_RIGHT},
      {L"down", VK_DOWN},         {L"insert", VK_INSERT},
      {L"delete", VK_DELETE},     {L"del", VK_DELETE},
      {L"capslock", VK_CAPITAL},  {L"minus", VK_OEM_MINUS},
      {L"equal", VK_OEM_PLUS},    {L"comma", VK_OEM_COMMA},
      {L"period", VK_OEM_PERIOD}, {L"slash", VK_OEM_2},
      {L"semicolon", VK_OEM_1},   {L"quote", VK_OEM_7},
      {L"grave", VK_OEM_3},       {L"bracketleft", VK_OEM_4},
      {L"bracketright", VK_OEM_6}, {L"backslash", VK_OEM_5},
  };
  for (size_t i = 0; i < sizeof(kNames) / sizeof(kNames[0]); ++i)
    if (key == kNames[i].name) return kNames[i].vk;
  if (key.size() >= 2 && key.size() <= 3 && key[0] == L'f') {
    int n = 0;
    for (size_t i = 1; i < key.size(); ++i) {
      if (key[i] < L'0' || key[i] > L'9') return 0;
      n = n * 10 + (key[i] - L'0');
    }
    if (n >= 1 && n <= 12) return VK_F1 + static_cast<unsigned>(n - 1);
    return 0;
  }
  if (key.size() == 7 && key.compare(0, 6, L"numpad") == 0 && key[6] >= L'0' &&
      key[6] <= L'9')
    return VK_NUMPAD0 + static_cast<unsigned>(key[6] - L'0');
  return 0;
}

// 解析规范化的按键序列（"ctrl+a,ctrl+c"）→ 步进列表。
// 输入不合法（空、未知键、vk=0）返回 false；out 清空。
inline bool ParseActionKeySequence(const std::wstring& spec,
                                   std::vector<ActionKeyStep>* out) {
  if (out) out->clear();
  if (spec.empty()) return false;
  std::vector<ActionKeyStep> steps;
  size_t start = 0;
  while (start <= spec.size()) {
    size_t comma = spec.find(L',', start);
    if (comma == std::wstring::npos) comma = spec.size();
    const std::wstring step = spec.substr(start, comma - start);
    if (step.empty()) return false;
    ActionKeyStep out_step;
    size_t p = 0;
    bool ok = true;
    while (p <= step.size()) {
      size_t plus = step.find(L'+', p);
      if (plus == std::wstring::npos) plus = step.size();
      const std::wstring tok = step.substr(p, plus - p);
      if (plus == step.size()) {
        out_step.key = tok;
        break;
      }
      if (tok == L"ctrl")
        out_step.ctrl = true;
      else if (tok == L"shift")
        out_step.shift = true;
      else if (tok == L"alt")
        out_step.alt = true;
      else if (tok == L"win")
        out_step.win = true;
      else {
        ok = false;
        break;
      }
      p = plus + 1;
    }
    if (!ok) return false;
    out_step.vk = ActionKeyVirtualKey(out_step.key);
    if (out_step.vk == 0) return false;
    steps.push_back(out_step);
    if (steps.size() > kActionsMaxKeySteps) return false;
    start = comma + 1;
  }
  if (out) *out = steps;
  return !steps.empty();
}

}  // namespace bamboo
}  // namespace weasel
