#pragma once

// BambooIME 扩展触发码（输入回退 / 快捷动作，n16e）——中文标点归一化。
// 中文输入法状态下用户在设置里键入 "aa，" 会得到全角逗号；这里把常见的
// 全角/中文标点统一映射为对应的英文按键字符，使 "aa，" 与 "aa," 等价。
// 只处理标点；字母、数字、ASCII 符号保持原样（大小写由调用方处理）。

#include <string>

namespace weasel {
namespace bamboo {

// 返回 c 对应的英文按键字符；没有映射时原样返回。
inline wchar_t AsciiPunctuationForTrigger(wchar_t c) {
  switch (c) {
    case 0xFF0C:  // ，
      return L',';
    case 0x3002:  // 。
    case 0xFF0E:  // ．
      return L'.';
    case 0xFF1B:  // ；
      return L';';
    case 0xFF1A:  // ：
      return L':';
    case 0xFF1F:  // ？
      return L'?';
    case 0xFF01:  // ！
      return L'!';
    case 0x3001:  // 、
    case 0xFF0F:  // ／
      return L'/';
    case 0x201C:  // “
    case 0x201D:  // ”
      return L'"';
    case 0x2018:  // ‘
    case 0x2019:  // ’
      return L'\'';
    case 0xFF08:  // （
      return L'(';
    case 0xFF09:  // ）
      return L')';
    case 0x3010:  // 【
    case 0x300C:  // 「
    case 0x300E:  // 『
    case 0xFF3B:  // ［
      return L'[';
    case 0x3011:  // 】
    case 0x300D:  // 」
    case 0x300F:  // 』
    case 0xFF3D:  // ］
      return L']';
    case 0x300A:  // 《
    case 0xFF1C:  // ＜
      return L'<';
    case 0x300B:  // 》
    case 0xFF1E:  // ＞
      return L'>';
    case 0xFF5B:  // ｛
      return L'{';
    case 0xFF5D:  // ｝
      return L'}';
    case 0x2014:  // —
    case 0x2013:  // –
    case 0xFF0D:  // －
      return L'-';
    case 0xFF5E:  // ～
      return L'~';
    case 0x2026:  // …
      return L'^';
    case 0x00B7:  // ·
      return L'`';
    case 0xFF04:  // ＄
      return L'$';
    case 0xFF05:  // ％
      return L'%';
    case 0xFF06:  // ＆
      return L'&';
    case 0xFF0A:  // ＊
      return L'*';
    case 0xFF0B:  // ＋
      return L'+';
    case 0xFF20:  // ＠
      return L'@';
    case 0xFF03:  // ＃
      return L'#';
    case 0xFF1D:  // ＝
      return L'=';
    default:
      return c;
  }
}

// 把一段文本里的全角/中文标点换成对应的英文按键字符。
inline std::wstring NormalizeTriggerText(const std::wstring& text) {
  std::wstring out;
  out.reserve(text.size());
  for (size_t i = 0; i < text.size(); ++i)
    out.push_back(AsciiPunctuationForTrigger(text[i]));
  return out;
}

}  // namespace bamboo
}  // namespace weasel
