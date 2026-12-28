#pragma once
#include <WeaselIPCData.h>
#include <functional>
#include <memory>
#include <string>
#include <vector>
#include <windows.h>
#include <wrl.h>

namespace weasel {
using namespace Microsoft::WRL;

template <typename T>
using an = std::shared_ptr<T>;
template <typename T>
using the = std::unique_ptr<T>;
typedef std::function<
    void(size_t* const, size_t* const, bool* const, bool* const)>
    UICallbackFunc;
// 外语学习：提交一个外文词；continuous=true 表示保留组合连续点词。
typedef std::function<void(const std::wstring&, bool)> GlossaryCallbackFunc;

enum ClientCapabilities {
  INLINE_PREEDIT_CAPABLE = 1,
};

class UIImpl;
class UI {
 public:
  UI();
  virtual ~UI();
  // 创建输入法界面
  bool Create(HWND parent, bool preview_mode = false);
  // 销毁界面
  void Destroy(bool full = false);
  // 界面显隐
  void Show();
  void Hide();
  void ShowWithTimeout(size_t millisec);
  BOOL IsCountingDown() const;
  BOOL IsShown() const;
  // 重绘界面
  void Refresh();
  // Reattach an undragged preview window to its parent dialog.
  void RepositionPreview();
  // 置输入焦点位置（光标跟随时移动候选窗）但不重绘
  void UpdateInputPosition(RECT const& rc);
  // 更新界面显示内容
  void Update(Context const& ctx, Status const& status);
  Context& ctx() { return ctx_; }
  Status& status() { return status_; }
  UIStyle& style() { return style_; }
  UIStyle& ostyle() { return ostyle_; }
  bool GetIsReposition();
  // Render the current candidate panel once and return premultiplied BGRA
  // pixels. This uses the same layout and Direct2D painting path as the live
  // candidate window; it does not display or activate the window.
  bool RenderPreviewToPixels(std::vector<uint8_t>& pixels,
                             int& width,
                             int& height);
  // n42 文曲星「，」「。」键处理；返回 true 表示该键已被候选窗消费。
  bool HandleWenquxingPunctuation(wchar_t ch);
  UICallbackFunc& uiCallback() { return _uiCallback; }
  GlossaryCallbackFunc& glossaryCallback() { return _glossaryCallback; }
  // compatibility shim for existing call sites
  void SetUICallBack(const UICallbackFunc& func) { _uiCallback = func; }
  void SetCallback(const UICallbackFunc& func) { _uiCallback = func; }
  bool& InServer() { return in_server_; }
  HWND hwnd();

 private:
  the<UIImpl> pimpl_;
  Context ctx_;
  Status status_;
  UIStyle style_;
  UIStyle ostyle_;
  bool in_server_;
  UICallbackFunc _uiCallback;
  GlossaryCallbackFunc _glossaryCallback;
};
}  // namespace weasel
