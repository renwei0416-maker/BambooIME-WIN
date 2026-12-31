#pragma once

// BambooIME 文曲星（诗词提示）：Windows 候选窗共用的只读查询核心。
// 词包沿用 Android 版的 .bwx（BWX1，小端，开放寻址哈希索引），按次只读映射。
#include <string>
#include <vector>

namespace weasel {
namespace bamboo {

struct WenquxingConfig {
  bool enabled = false;
  // 启用的词包 id，逗号分隔；默认只开三个内置包。
  std::wstring enabled_packs = L"mingju,songci1000,tangshi1000";
  int max_rows = 6;        // 词条区可见行数 1..6
  int max_chars = 40;      // 摘要每行最多字符 4..100
  int min_title_len = 2;   // 标题类命中（K/F）的最短查询词 1..8
  int min_seg_len = 4;     // 分句类命中（S）的最短查询词 1..8
  int font_size = 12;      // 词条区文字大小 10..24
  int min_width = 360;     // 词条区最小宽度（DIP）
  int max_width = 760;     // 词条区最大宽度（DIP），超出后换行
  std::wstring background = L"";  // ""=跟随候选窗；否则 #RRGGBB
  bool continuous = false; // true=点击后保留编码，可连续点；默认结束本次组合
  bool show_source = true; // 词条末尾显示来源词包名

  void Sanitize();
};

struct WenquxingEntry {
  std::wstring key;         // 命中的查询词（来自候选）
  std::wstring text;        // 点击后上屏/展开的全文
  std::wstring pack_id;     // mingju 等
  std::wstring pack_title;  // 词包中文名，没有时取文件名
  int candidate_index = -1; // 对应候选列表下标
};

// 用户导入的 .bwx 放在 <数据根>\wenquxing；内置包放在安装目录 data\wenquxing。
std::wstring WenquxingUserDirectory();
std::wstring WenquxingBuiltinDirectory();

// 扫描并加载启用的词包。enabled=false、候选为空、没有可读词包时返回空。
// 命中去重后按全文长度降序（同长度稳定）排列，最多返回 max_rows 条。
std::vector<WenquxingEntry> BuildWenquxingEntries(
    const std::vector<std::wstring>& candidates, int highlighted,
    const WenquxingConfig& config, int scan_count);

// 全部去重命中（按全文长度降序、同长度稳定，最多 99 条），不按 max_rows 截断。
// 「，／。」键（n42）需要 total = 全部命中数：两条时「。」上屏第二条，
// 三条及以上时在全部命中里循环轮换；界面仍只显示前 max_rows 条。
std::vector<WenquxingEntry> BuildWenquxingEntriesAll(
    const std::vector<std::wstring>& candidates, int highlighted,
    const WenquxingConfig& config, int scan_count);

// 检查指定 id 的词包是否存在且可读（先用户目录，后内置目录）。
bool WenquxingPackAvailable(const std::wstring& id);

}  // namespace bamboo
}  // namespace weasel
