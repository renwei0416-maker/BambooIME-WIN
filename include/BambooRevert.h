#pragma once

// BambooIME 扩展功能（n16a 输入回退）——纯逻辑，不依赖 Windows / Rime。
// 上屏账本记录「经由输入法上屏的文字」（候选上屏、AI 助手结果、语音上屏），
// 回退触发码命中时引用账本末尾最多 N 个码点，由 TSF 在光标前比对后再删除。
// 语义对照 Android 版 BambooActions.kt 的 RevertLedger / revert / deleteCodePoints。

#include <string>
#include <vector>

namespace weasel {
namespace bamboo {

inline bool IsHighSurrogate(wchar_t c) {
  return c >= 0xD800 && c <= 0xDBFF;
}
inline bool IsLowSurrogate(wchar_t c) {
  return c >= 0xDC00 && c <= 0xDFFF;
}

// 一个码点（Unicode scalar value）在 UTF-16 里占 1 或 2 个 code unit。
inline size_t CodePointUnits(const std::wstring& text, size_t index) {
  if (index >= text.size()) return 0;
  if (IsHighSurrogate(text[index]) && index + 1 < text.size() &&
      IsLowSurrogate(text[index + 1]))
    return 2;
  return 1;
}

// UTF-16 字符串里的码点数。
inline size_t CodePointCount(const std::wstring& text) {
  size_t count = 0;
  for (size_t i = 0; i < text.size();) {
    i += CodePointUnits(text, i);
    ++count;
  }
  return count;
}

// 末尾 n 个码点在 UTF-16 里占用的 code unit 数（n 大于总码点数时取全部）。
inline size_t TailUnits(const std::wstring& text, size_t n) {
  if (n == 0) return 0;
  size_t total = CodePointCount(text);
  if (n >= total) return text.size();
  size_t skip = total - n;
  size_t i = 0;
  size_t seen = 0;
  while (i < text.size() && seen < skip) {
    i += CodePointUnits(text, i);
    ++seen;
  }
  return text.size() - i;
}

// 末尾 n 个码点组成的字符串（n 大于总码点数时取全部）。
inline std::wstring TailCodePoints(const std::wstring& text, size_t n) {
  if (n == 0 || text.empty()) return std::wstring();
  return text.substr(text.size() - TailUnits(text, n));
}

// n45：账本原样记录上屏文本（含前导空格与 \n）。实测文曲星词条在 Windows
// 记事本里每个换行只占 1 个 UTF-16 单元，故不再做 CRLF 归一（n44 的
// GlossaryDocumentText 会把多行词条多算「换行数」个字符）。n43/n44 回退字数
// 不对的根因是 IPC 正文偏移丢掉开头 6 个单元，已在 PipeChannel 修正。

// 上屏账本：最多保留 kMaxEntries 条；回退按「最近一条 → 更早」顺序消费。
// 一条只被回退一部分时，剩余前缀留在栈顶等待下一次触发。
// n16j：条目带来源标记（用户上屏 / AI 助手注入的回复）。AI 发送时从账本往回拼
// 用户上屏的文字，遇到 AI 自己的条目就停 —— 等价于 rime-actions 的 env.revert_stack
// 里 { text, ai } 与 ai_current_text 的 ai_skip_own。
class RevertLedger {
 public:
  static const size_t kMaxEntries = 50;
  // rime-actions ai_current_text 往回最多拼 2000 个字符就停。
  static const size_t kMaxAiTextCodePoints = 2000;

  void Record(const std::wstring& text, bool ai = false) {
    if (text.empty()) return;
    Entry entry;
    entry.text = text;
    entry.ai = ai;
    entries_.push_back(entry);
    while (entries_.size() > kMaxEntries) entries_.erase(entries_.begin());
  }

  void Clear() { entries_.clear(); }

  size_t Size() const { return entries_.size(); }
  bool Empty() const { return entries_.empty(); }

  // 最近一次上屏的整段文字（AI 助手「上次上屏」内容来源）。
  bool LastText(std::wstring* out) const {
    if (entries_.empty()) return false;
    if (out) *out = entries_.back().text;
    return true;
  }

  // rime-actions ai_current_text 的等价物：从最近一条上屏起往回拼「光标前的一段」，
  //   * 遇到 AI 助手自己注入的条目就停（上一轮回答不是用户这次的输入）；
  //   * 跳过末尾的断句符/空白之后，前面已经出现过断句符就停（已拼到上一句，
  //     不必再往更早找）；所以一句话分几次上屏也能拼完整；
  //   * 最多往回拼 kMaxAiTextCodePoints 个码点（整条加入，切最后一句交给
  //     LastSentenceSegment）。
  // 返回「旧 → 新」顺序的原文；账本为空或最近一条是 AI 回复时返回 false。
  bool RecentUserText(const std::wstring& marks, std::wstring* out_text) const {
    if (out_text) out_text->clear();
    std::wstring all;
    size_t total = 0;
    for (size_t i = entries_.size(); i > 0; --i) {
      const Entry& entry = entries_[i - 1];
      if (entry.ai) break;
      all.insert(0, entry.text);
      total += CodePointCount(entry.text);
      // 末尾那串断句符/空白不算断句点：先跳过去，再看前面有没有断句符。
      size_t end = all.size();
      while (end > 0 &&
             (marks.find(all[end - 1]) != std::wstring::npos ||
              AiSpaceChar(all[end - 1])))
        --end;
      bool has_mark = false;
      if (!marks.empty()) {
        for (size_t k = 0; k < end; ++k) {
          if (marks.find(all[k]) != std::wstring::npos) {
            has_mark = true;
            break;
          }
        }
      }
      if (has_mark) break;
      if (total >= kMaxAiTextCodePoints) break;
    }
    if (all.empty()) return false;
    if (out_text) *out_text = all;
    return true;
  }

  // 预览下一次触发会回退的文字：账本栈顶末尾最多 max_code_points 个码点。
  // code_points 是本次回退的码点数（可能小于栈顶整条的码点数）。
  bool PeekTail(int max_code_points,
                std::wstring* out_text,
                int* out_code_points) const {
    if (out_text) out_text->clear();
    if (out_code_points) *out_code_points = 0;
    if (entries_.empty() || max_code_points <= 0) return false;
    const std::wstring& top = entries_.back().text;
    size_t total = CodePointCount(top);
    size_t n = total < static_cast<size_t>(max_code_points)
                   ? total
                   : static_cast<size_t>(max_code_points);
    if (n == 0) return false;
    if (out_text) *out_text = TailCodePoints(top, n);
    if (out_code_points) *out_code_points = static_cast<int>(n);
    return true;
  }

  // 跨条目回看：从最近一笔往回拼接，取账本末尾最多 max_code_points 个码点。
  // 快捷动作 @to-symbol 用（和 rime-actions 一样会回看多笔上屏记录）。
  bool PeekHistory(int max_code_points,
                   std::wstring* out_text,
                   int* out_code_points) const {
    if (out_text) out_text->clear();
    if (out_code_points) *out_code_points = 0;
    if (entries_.empty() || max_code_points <= 0) return false;
    std::wstring all;
    for (size_t i = entries_.size(); i > 0; --i)
      all.insert(0, entries_[i - 1].text);
    const size_t total = CodePointCount(all);
    const size_t n = total < static_cast<size_t>(max_code_points)
                         ? total
                         : static_cast<size_t>(max_code_points);
    if (n == 0) return false;
    if (out_text) *out_text = TailCodePoints(all, n);
    if (out_code_points) *out_code_points = static_cast<int>(n);
    return true;
  }

  // 已实际删掉 code_points 个码点：从栈顶扣掉同样数量，删空则弹出。
  void Consume(int code_points) {
    if (entries_.empty() || code_points <= 0) return;
    std::wstring& top = entries_.back().text;
    size_t total = CodePointCount(top);
    if (static_cast<size_t>(code_points) >= total) {
      entries_.pop_back();
      return;
    }
    top.resize(top.size() - TailUnits(top, static_cast<size_t>(code_points)));
  }

 private:
  struct Entry {
    std::wstring text;
    bool ai = false;  // true = AI 助手回复注入的文字（不当作「用户上屏」）
  };

  // 与 BambooAi.h 的 AiIsSpace 一致（BambooRevert.h 不依赖 BambooAi.h）。
  static bool AiSpaceChar(wchar_t c) {
    return c == L' ' || c == L'\t' || c == L'\n' || c == L'\r' || c == L'\f' ||
           c == L'\v';
  }

  std::vector<Entry> entries_;
};

}  // namespace bamboo
}  // namespace weasel
