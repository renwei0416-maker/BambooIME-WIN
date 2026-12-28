#pragma once

// BambooIME 外语学习：Windows 候选窗共用的轻量查词核心。
// 词库沿用 Android 的 .bge（BGE1，小端，二分索引），只读映射。
#include <string>
#include <vector>

namespace weasel {
namespace bamboo {

struct GlossaryConfig {
  bool enabled = false;
  std::wstring language = L"en";       // en / ja
  int display_mode = 1;                // 0=始终显示候选，1=只显示命中项
  int max_rows = 6;                    // 学习区可见行数 1..6
  int scan_count = 6;                  // 从高亮起向后查看的候选数 1..16
  int sense_count = 2;                 // 每词最多几个义项 1..8
  int max_chars = 60;                  // 每个义项最多字符 12..200
  bool show_pos = true;
  bool show_style = true;
  bool show_domain = false;
  bool show_cl = true;
  int font_size = 10;                  // 学习区文字大小 10..24 pt
  int min_width = 360;                 // 学习区最小宽度（DIP）
  int max_width = 760;                 // 学习区最大宽度（DIP），超出后换行
  std::wstring background = L"";       // ""=跟随候选窗；否则 #RRGGBB
  bool continuous = false;             // true=点词后保留编码，可连续点；默认结束本次组合

  void Sanitize() {
    if (language != L"ja") language = L"en";
    if (display_mode != 0) display_mode = 1;
    if (max_rows < 1) max_rows = 1;
    if (max_rows > 6) max_rows = 6;
    if (scan_count < 1) scan_count = 1;
    if (scan_count > 16) scan_count = 16;
    if (scan_count < max_rows) scan_count = max_rows;
    if (sense_count < 1) sense_count = 1;
    if (sense_count > 8) sense_count = 8;
    if (max_chars < 12) max_chars = 12;
    if (max_chars > 200) max_chars = 200;
    if (font_size < 10) font_size = 10;
    if (font_size > 24) font_size = 24;
    if (min_width < 220) min_width = 220;
    if (min_width > 1200) min_width = 1200;
    if (max_width < min_width) max_width = min_width;
    if (max_width > 1600) max_width = 1600;
    // 空串表示跟随主题；非空时只接受 #RRGGBB（避免把任意配置写进 GDI/D2D 颜色）。
    if (!background.empty()) {
      bool ok = background.size() == 7 && background[0] == L'#';
      for (size_t i = 1; ok && i < background.size(); ++i) {
        const wchar_t c = background[i];
        ok = (c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') ||
             (c >= L'A' && c <= L'F');
      }
      if (!ok) background.clear();
    }
  }
};

struct GlossarySpan {
  std::wstring text;    // 原文片段（保留空格与标点）
  std::wstring commit;  // 可点击时真正上屏的外文词
  bool clickable = false;
};

struct GlossaryRow {
  std::wstring candidate;  // 中文候选
  std::wstring tag;        // EN / JA
  std::wstring definition; // 格式化后的完整释义
  std::vector<GlossarySpan> spans;  // definition 的可点击/不可点击分段
  bool hit = false;
  int candidate_index = -1;
  // 摘要被截断（有义项被 max_chars 截断，或义项数超过 sense_count）时，
  // 下面两个字段保存未经截断的全部义项，供候选窗「展开全文」；未截断时为空。
  bool truncated = false;
  std::wstring full_definition;
  std::vector<GlossarySpan> full_spans;
};

// 数据根目录下 glossary/。设置页下载或导入后也放在这里。
std::wstring GlossaryDirectory();
std::wstring GlossaryFilePath(const std::wstring& language);

// 查询候选列表：从高亮候选开始向后最多 scan_count 个，按配置返回最多 max_rows 行。
// 没有开启、未安装词库、词库格式无效或无候选时返回空；任何异常都只导致返回空，不影响输入。
std::vector<GlossaryRow> BuildGlossaryRows(
    const std::vector<std::wstring>& candidates, int highlighted,
    const GlossaryConfig& config);

// 查看当前指定语言的词库是否可读，供设置页/测试核对（解析失败返回 false）。
bool GlossaryPackAvailable(const std::wstring& language);

}  // namespace bamboo
}  // namespace weasel
