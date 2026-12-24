#pragma once
#include <WeaselIPCData.h>
#include <windows.h>
#include <map>
#include <memory>
#include <string>
#include <utility>
#include <vector>

namespace weasel {
class Deserializer;

// 解析server回應文本
struct ResponseParser {
  std::map<std::wstring, std::shared_ptr<Deserializer> > deserializers;

  std::wstring* p_commit;
  Context* p_context;
  Status* p_status;
  Config* p_config;
  UIStyle* p_style;

  // BambooIME 扩展指令（n16a 起）：server 下发的 bamboo.<name>=<value>。
  // 普通 deserializer 只认 commit/ctx/status/config/style，这里单独收集，
  // 由 WeaselTSF 在编辑会话里消费。
  std::vector<std::pair<std::wstring, std::wstring> > bamboo;

  ResponseParser(std::wstring* commit,
                 Context* context = 0,
                 Status* status = 0,
                 Config* config = 0,
                 UIStyle* style = 0);

  // 重載函數調用運算符, 以扮做ResponseHandler
  bool operator()(LPWSTR buffer, UINT length);

  // 處理一行回應文本
  void Feed(const std::wstring& line);
};

}  // namespace weasel
