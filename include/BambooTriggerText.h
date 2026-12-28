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

// 外语学习开关的保留快捷码（n38）。设置中心、内置 AI 模式、快捷动作与输入回退
// 都不得占用这个码；它由服务端直接处理，与设置页「启用外语学习」是同一个开关。
inline const wchar_t* const kGlossaryToggleCode = L"wy;";
// 文曲星开关的保留快捷码（n39）。规则同上。
inline const wchar_t* const kWenquxingToggleCode = L"mj;";

// raw 经标点归一化、ASCII 小写后是否正好是保留快捷码。
inline bool IsGlossaryReservedTrigger(const std::wstring& raw) {
  const std::wstring text = NormalizeTriggerText(raw);
  if (text.size() != 3) return false;
  wchar_t a = text[0];
  wchar_t b = text[1];
  if (a >= L'A' && a <= L'Z') a = static_cast<wchar_t>(a - L'A' + L'a');
  if (b >= L'A' && b <= L'Z') b = static_cast<wchar_t>(b - L'A' + L'a');
  return a == L'w' && b == L'y' && text[2] == L';';
}

inline bool IsWenquxingReservedTrigger(const std::wstring& raw) {
  const std::wstring text = NormalizeTriggerText(raw);
  if (text.size() != 3) return false;
  wchar_t a = text[0];
  wchar_t b = text[1];
  if (a >= L'A' && a <= L'Z') a = static_cast<wchar_t>(a - L'A' + L'a');
  if (b >= L'A' && b <= L'Z') b = static_cast<wchar_t>(b - L'A' + L'a');
  return a == L'm' && b == L'j' && text[2] == L';';
}

// 任一保留快捷码：设置中心、AI 模式、快捷动作与输入回退都不得占用。
inline bool IsReservedToggleTrigger(const std::wstring& raw) {
  return IsGlossaryReservedTrigger(raw) || IsWenquxingReservedTrigger(raw);
}

// 拼写过程中已输入的 raw 加上本次按键 typed 是否命中保留快捷码（大小写不敏感）。
inline bool MatchesGlossaryToggleCode(const std::wstring& raw, wchar_t typed) {
  std::wstring lower = NormalizeTriggerText(raw);
  for (size_t i = 0; i < lower.size(); ++i)
    if (lower[i] >= L'A' && lower[i] <= L'Z')
      lower[i] = static_cast<wchar_t>(lower[i] - L'A' + L'a');
  wchar_t t = AsciiPunctuationForTrigger(typed);
  if (t >= L'A' && t <= L'Z') t = static_cast<wchar_t>(t - L'A' + L'a');
  if (t != L';') return false;
  return lower == L"wy";
}

inline bool MatchesWenquxingToggleCode(const std::wstring& raw, wchar_t typed) {
  std::wstring lower = NormalizeTriggerText(raw);
  for (size_t i = 0; i < lower.size(); ++i)
    if (lower[i] >= L'A' && lower[i] <= L'Z')
      lower[i] = static_cast<wchar_t>(lower[i] - L'A' + L'a');
  wchar_t t = AsciiPunctuationForTrigger(typed);
  if (t >= L'A' && t <= L'Z') t = static_cast<wchar_t>(t - L'A' + L'a');
  if (t != L';') return false;
  return lower == L"mj";
}

}  // namespace bamboo
}  // namespace weasel
