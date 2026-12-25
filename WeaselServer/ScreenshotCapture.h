#pragma once

#include <windows.h>

#include <string>
#include <vector>

namespace bamboo {

// BambooIME n21: screenshot helpers shared by the screenshot overlay, the C#
// settings page (through screenshot.ini) and the isolated self-test.  The
// pixel layout used everywhere in this module is 32bpp BGRA, top-down,
// stride == width * 4, with the alpha byte set to 255 (a desktop image is
// opaque).  Nothing here depends on Rime or the TSF session.

constexpr int kScreenshotMinSide = 8;

struct ScreenshotBox {
  int left = 0;
  int top = 0;
  int right = 0;
  int bottom = 0;
  int Width() const { return right - left; }
  int Height() const { return bottom - top; }
  bool Empty() const { return Width() <= 0 || Height() <= 0; }
};

// screenshot.ini in the active profile directory (same folder as
// clipboard.ini).  Mirrors BambooIME.ScreenshotSettings on the C# side.
struct ScreenshotSettings {
  // false: Enter / default action copies the shot to the clipboard.
  // true : Enter / default action saves it to the configured directory.
  bool default_is_save = false;
  // Empty means the default "%USERPROFILE%\Pictures\BambooIME".
  std::wstring save_dir;
};

ScreenshotSettings DefaultScreenshotSettings();
ScreenshotSettings NormalizeScreenshotSettings(const ScreenshotSettings& settings);
std::wstring ScreenshotConfigPath(const std::wstring& config_dir);
ScreenshotSettings LoadScreenshotSettings(const std::wstring& config_dir);
bool SaveScreenshotSettings(const std::wstring& config_dir,
                            const ScreenshotSettings& settings);

// "<FOLDERID_Pictures>\BambooIME".
std::wstring DefaultScreenshotDirectory();
// The configured directory (environment variables expanded, quotes removed)
// or the default when it is empty / not an absolute path.
std::wstring ResolveScreenshotDirectory(const ScreenshotSettings& settings);

// --- selection geometry (client / desktop pixel coordinates) --------------
ScreenshotBox MakeScreenshotBox(int x0, int y0, int x1, int y1);
ScreenshotBox ClampScreenshotBox(const ScreenshotBox& box, int width, int height);
bool ValidScreenshotBox(const ScreenshotBox& box);
// Moves `box` by (dx, dy) keeping its size and staying inside the dimensions.
ScreenshotBox MoveScreenshotBox(const ScreenshotBox& box, int dx, int dy,
                                int width, int height);
// Resizes `box` by dragging a handle.  Handle indices:
//   0 NW, 1 N, 2 NE, 3 E, 4 SE, 5 S, 6 SW, 7 W.
// The opposite side stays fixed; the result is clamped and never inverted.
ScreenshotBox ResizeScreenshotBox(const ScreenshotBox& box, int handle, int dx,
                                  int dy, int width, int height);

// Copies the sub-rectangle of `pixels` into `out` (BGRA, alpha forced to 255).
bool ScreenshotCrop(const unsigned char* pixels, int width, int height,
                    const ScreenshotBox& box, std::vector<unsigned char>* out);

// --- output -----------------------------------------------------------------
// Encodes opaque 32bpp BGRA pixels as PNG bytes through GDI+.
bool ScreenshotEncodePng(const unsigned char* pixels, int width, int height,
                         std::vector<unsigned char>* out_png);
// 截图-YYYYMMDD-HHMMSS.png (suffix > 1 appends "-N" before the extension).
std::wstring ScreenshotFileName(const SYSTEMTIME& time, int suffix);
// Writes `png` as 截图-YYYYMMDD-HHMMSS[-N].png, creating `directory` first.
bool ScreenshotSavePng(const std::wstring& directory,
                       const std::vector<unsigned char>& png,
                       std::wstring* out_path, std::wstring* out_error);
// Puts the image on the clipboard twice: registered "PNG" (original bytes,
// what the clipboard history and modern apps read) and CF_DIB (32bpp
// bottom-up, for classic apps).  EmptyClipboard starts a fresh clip, so no
// stale text formats survive next to the image.
bool ScreenshotCopyToClipboard(HWND owner, const unsigned char* pixels,
                               int width, int height,
                               const std::vector<unsigned char>& png,
                               std::wstring* out_error);

}  // namespace bamboo
