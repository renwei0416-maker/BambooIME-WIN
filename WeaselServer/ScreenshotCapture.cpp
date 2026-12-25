#include "stdafx.h"
#include "ScreenshotCapture.h"

#include <algorithm>
#include <BambooMenu.h>
#include <gdiplus.h>
#include <knownfolders.h>
#include <shlobj.h>

#include <algorithm>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>

#pragma comment(lib, "gdiplus.lib")

namespace bamboo {

namespace {

const wchar_t kConfigFileName[] = L"screenshot.ini";
const wchar_t kConfigSection[] = L"screenshot";

std::wstring TrimWhitespace(const std::wstring& text) {
  const size_t first = text.find_first_not_of(L" \t\r\n");
  if (first == std::wstring::npos)
    return std::wstring();
  const size_t last = text.find_last_not_of(L" \t\r\n");
  return text.substr(first, last - first + 1);
}

std::wstring StripQuotes(std::wstring value) {
  value = TrimWhitespace(value);
  if (value.size() >= 2 &&
      ((value.front() == L'"' && value.back() == L'"') ||
       (value.front() == L'\'' && value.back() == L'\''))) {
    value = value.substr(1, value.size() - 2);
  }
  return value;
}

std::wstring AsciiLower(std::wstring value) {
  for (auto& ch : value) {
    if (ch >= L'A' && ch <= L'Z')
      ch = static_cast<wchar_t>(ch - L'A' + L'a');
  }
  return value;
}

bool DecodeUtf8(const std::string& raw, std::wstring* out) {
  if (!out)
    return false;
  out->clear();
  size_t offset = 0;
  if (raw.size() >= 3 && static_cast<unsigned char>(raw[0]) == 0xEF &&
      static_cast<unsigned char>(raw[1]) == 0xBB &&
      static_cast<unsigned char>(raw[2]) == 0xBF) {
    offset = 3;
  }
  if (raw.size() <= offset)
    return true;
  const int size = static_cast<int>(raw.size() - offset);
  int needed = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS,
                                   raw.data() + offset, size, nullptr, 0);
  UINT flags = CP_UTF8;
  if (needed <= 0) {
    // Not valid UTF-8: fall back to the ANSI code page so a hand-edited file
    // still loads instead of silently losing every value.
    needed = MultiByteToWideChar(CP_ACP, 0, raw.data() + offset, size,
                                 nullptr, 0);
    flags = CP_ACP;
  }
  if (needed <= 0)
    return false;
  out->resize(static_cast<size_t>(needed));
  MultiByteToWideChar(flags, 0, raw.data() + offset, size, &(*out)[0], needed);
  return true;
}

std::string EncodeUtf8(const std::wstring& text) {
  if (text.empty())
    return std::string();
  const int size = static_cast<int>(text.size());
  const int needed = WideCharToMultiByte(CP_UTF8, 0, text.data(), size, nullptr,
                                         0, nullptr, nullptr);
  if (needed <= 0)
    return std::string();
  std::string out(static_cast<size_t>(needed), '\0');
  WideCharToMultiByte(CP_UTF8, 0, text.data(), size, &out[0], needed, nullptr,
                      nullptr);
  return out;
}

int ClampInt(int value, int low, int high) {
  if (high < low)
    high = low;
  if (value < low)
    return low;
  if (value > high)
    return high;
  return value;
}

bool OpenClipboardWithRetry(HWND owner) {
  for (int attempt = 0; attempt < 10; ++attempt) {
    if (OpenClipboard(owner))
      return true;
    Sleep(15);
  }
  return false;
}

int GetEncoderClsid(const wchar_t* mime_type, CLSID* clsid) {
  if (!mime_type || !clsid)
    return -1;
  UINT count = 0;
  UINT bytes = 0;
  if (Gdiplus::GetImageEncodersSize(&count, &bytes) != Gdiplus::Ok ||
      bytes == 0)
    return -1;
  std::vector<unsigned char> buffer(bytes);
  Gdiplus::ImageCodecInfo* codecs =
      reinterpret_cast<Gdiplus::ImageCodecInfo*>(buffer.data());
  if (Gdiplus::GetImageEncoders(count, bytes, codecs) != Gdiplus::Ok)
    return -1;
  for (UINT i = 0; i < count; ++i) {
    if (wcscmp(codecs[i].MimeType, mime_type) == 0) {
      *clsid = codecs[i].Clsid;
      return static_cast<int>(i);
    }
  }
  return -1;
}

}  // namespace

ScreenshotSettings DefaultScreenshotSettings() {
  return ScreenshotSettings();
}

ScreenshotSettings NormalizeScreenshotSettings(
    const ScreenshotSettings& settings) {
  ScreenshotSettings out = settings;
  out.save_dir = StripQuotes(settings.save_dir);
  return out;
}

std::wstring ScreenshotConfigPath(const std::wstring& config_dir) {
  std::filesystem::path path(config_dir);
  path /= kConfigFileName;
  return path.wstring();
}

ScreenshotSettings LoadScreenshotSettings(const std::wstring& config_dir) {
  ScreenshotSettings settings = DefaultScreenshotSettings();
  const std::wstring path = ScreenshotConfigPath(config_dir);
  std::ifstream file(path.c_str(), std::ios::binary);
  if (!file)
    return settings;

  std::string raw((std::istreambuf_iterator<char>(file)),
                  std::istreambuf_iterator<char>());
  std::wstring text;
  if (!DecodeUtf8(raw, &text))
    return settings;

  bool in_section = false;
  size_t position = 0;
  while (position <= text.size()) {
    size_t end = text.find(L'\n', position);
    if (end == std::wstring::npos)
      end = text.size();
    const std::wstring line = TrimWhitespace(text.substr(position, end - position));
    position = end + 1;
    if (line.empty() || line[0] == L';' || line[0] == L'#')
      continue;
    if (line.front() == L'[' && line.back() == L']') {
      in_section = AsciiLower(TrimWhitespace(
                       line.substr(1, line.size() - 2))) == kConfigSection;
      continue;
    }
    if (!in_section)
      continue;
    const size_t equals = line.find(L'=');
    if (equals == std::wstring::npos)
      continue;
    const std::wstring key = AsciiLower(TrimWhitespace(line.substr(0, equals)));
    const std::wstring value = StripQuotes(line.substr(equals + 1));
    if (key == L"default_action") {
      const std::wstring lowered = AsciiLower(value);
      if (lowered == L"save")
        settings.default_is_save = true;
      else if (lowered == L"copy")
        settings.default_is_save = false;
    } else if (key == L"save_dir") {
      settings.save_dir = value;
    }
  }
  return NormalizeScreenshotSettings(settings);
}

bool SaveScreenshotSettings(const std::wstring& config_dir,
                            const ScreenshotSettings& settings) {
  const ScreenshotSettings normalized = NormalizeScreenshotSettings(settings);
  std::error_code ec;
  std::filesystem::create_directories(std::filesystem::path(config_dir), ec);
  if (ec)
    return false;
  const std::wstring path = ScreenshotConfigPath(config_dir);
  std::wstring text;
  text += L"[";
  text += kConfigSection;
  text += L"]\r\n";
  text += L"default_action=";
  text += normalized.default_is_save ? L"save" : L"copy";
  text += L"\r\nsave_dir=";
  text += normalized.save_dir;
  text += L"\r\n";
  const std::string utf8 = EncodeUtf8(text);
  std::ofstream file(path.c_str(), std::ios::binary | std::ios::trunc);
  if (!file)
    return false;
  file.write(utf8.data(), static_cast<std::streamsize>(utf8.size()));
  file.close();
  return file ? true : false;
}

std::wstring DefaultScreenshotDirectory() {
  std::wstring pictures;
  PWSTR raw = nullptr;
  if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_Pictures, 0, nullptr, &raw)) &&
      raw) {
    pictures = raw;
    CoTaskMemFree(raw);
  }
  if (pictures.empty()) {
    wchar_t buffer[MAX_PATH] = {0};
    if (SUCCEEDED(SHGetFolderPathW(nullptr, CSIDL_MYPICTURES, nullptr, 0,
                                   buffer))) {
      pictures = buffer;
    }
  }
  if (pictures.empty()) {
    wchar_t profile[MAX_PATH] = {0};
    const DWORD length =
        GetEnvironmentVariableW(L"USERPROFILE", profile, MAX_PATH);
    if (length > 0 && length < MAX_PATH)
      pictures = std::wstring(profile) + L"\\Pictures";
  }
  std::filesystem::path dir(pictures);
  dir /= L"BambooIME";
  return dir.wstring();
}

std::wstring ResolveScreenshotDirectory(const ScreenshotSettings& settings) {
  std::wstring dir = StripQuotes(settings.save_dir);
  if (dir.empty())
    return DefaultScreenshotDirectory();
  std::wstring expanded(32768, L'\0');
  const DWORD length = ExpandEnvironmentStringsW(
      dir.c_str(), &expanded[0], static_cast<DWORD>(expanded.size()));
  if (length > 0 && length <= expanded.size()) {
    expanded.resize(length - 1);
    dir = expanded;
  }
  dir = TrimWhitespace(dir);
  if (dir.empty())
    return DefaultScreenshotDirectory();
  std::filesystem::path path(dir);
  if (!path.is_absolute())
    return DefaultScreenshotDirectory();
  dir = path.lexically_normal().wstring();
  while (dir.size() > 3 &&
         (dir.back() == L'\\' || dir.back() == L'/')) {
    dir.pop_back();
  }
  return dir;
}

ScreenshotBox MakeScreenshotBox(int x0, int y0, int x1, int y1) {
  ScreenshotBox box;
  box.left = (std::min)(x0, x1);
  box.top = (std::min)(y0, y1);
  box.right = (std::max)(x0, x1);
  box.bottom = (std::max)(y0, y1);
  return box;
}

ScreenshotBox ClampScreenshotBox(const ScreenshotBox& box, int width,
                                 int height) {
  ScreenshotBox out;
  if (width <= 0 || height <= 0)
    return out;
  out.left = ClampInt((std::min)(box.left, box.right), 0, width);
  out.right = ClampInt((std::max)(box.left, box.right), 0, width);
  out.top = ClampInt((std::min)(box.top, box.bottom), 0, height);
  out.bottom = ClampInt((std::max)(box.top, box.bottom), 0, height);
  if (out.right <= out.left || out.bottom <= out.top)
    return ScreenshotBox();
  return out;
}

bool ValidScreenshotBox(const ScreenshotBox& box) {
  return box.Width() >= kScreenshotMinSide &&
         box.Height() >= kScreenshotMinSide;
}

ScreenshotBox MoveScreenshotBox(const ScreenshotBox& box, int dx, int dy,
                                int width, int height) {
  ScreenshotBox out = box;
  const int box_width = box.Width();
  const int box_height = box.Height();
  int left = box.left + dx;
  int top = box.top + dy;
  left = ClampInt(left, 0, width - box_width);
  top = ClampInt(top, 0, height - box_height);
  out.left = left;
  out.top = top;
  out.right = left + box_width;
  out.bottom = top + box_height;
  return out;
}

ScreenshotBox ResizeScreenshotBox(const ScreenshotBox& box, int handle, int dx,
                                  int dy, int width, int height) {
  ScreenshotBox out = box;
  const bool west = handle == 0 || handle == 6 || handle == 7;
  const bool east = handle == 2 || handle == 3 || handle == 4;
  const bool north = handle == 0 || handle == 1 || handle == 2;
  const bool south = handle == 4 || handle == 5 || handle == 6;
  if (west)
    out.left += dx;
  if (east)
    out.right += dx;
  if (north)
    out.top += dy;
  if (south)
    out.bottom += dy;
  if (west)
    out.left = ClampInt(out.left, 0, out.right - kScreenshotMinSide);
  if (east)
    out.right = ClampInt(out.right, out.left + kScreenshotMinSide, width);
  if (north)
    out.top = ClampInt(out.top, 0, out.bottom - kScreenshotMinSide);
  if (south)
    out.bottom = ClampInt(out.bottom, out.top + kScreenshotMinSide, height);
  return out;
}

bool ScreenshotCrop(const unsigned char* pixels, int width, int height,
                    const ScreenshotBox& box, std::vector<unsigned char>* out) {
  if (!pixels || !out || width <= 0 || height <= 0)
    return false;
  if (box.left < 0 || box.top < 0 || box.right > width || box.bottom > height ||
      box.Empty()) {
    return false;
  }
  const size_t row_bytes = static_cast<size_t>(box.Width()) * 4;
  out->resize(row_bytes * static_cast<size_t>(box.Height()));
  unsigned char* dst = out->data();
  for (int row = 0; row < box.Height(); ++row) {
    const unsigned char* src =
        pixels + (static_cast<size_t>(box.top + row) * width + box.left) * 4;
    memcpy(dst + static_cast<size_t>(row) * row_bytes, src, row_bytes);
  }
  for (size_t alpha = 3; alpha < out->size(); alpha += 4)
    (*out)[alpha] = 0xFF;
  return true;
}

bool ScreenshotEncodePng(const unsigned char* pixels, int width, int height,
                         std::vector<unsigned char>* out_png) {
  if (!pixels || !out_png || width <= 0 || height <= 0)
    return false;
  out_png->clear();
  if (!bamboo_menu::GdiplusToken())
    return false;

  // GDI+ treats the alpha channel of PixelFormat32bppARGB as real alpha.  A
  // screen capture has no alpha, so encode a copy with opaque alpha bytes.
  const size_t size = static_cast<size_t>(width) * height * 4;
  std::vector<unsigned char> opaque(size);
  memcpy(opaque.data(), pixels, size);
  for (size_t alpha = 3; alpha < size; alpha += 4)
    opaque[alpha] = 0xFF;

  CLSID png_clsid;
  if (GetEncoderClsid(L"image/png", &png_clsid) < 0)
    return false;

  Gdiplus::Bitmap bitmap(width, height, width * 4,
                         PixelFormat32bppARGB, opaque.data());
  if (bitmap.GetLastStatus() != Gdiplus::Ok)
    return false;
  IStream* stream = nullptr;
  if (CreateStreamOnHGlobal(nullptr, TRUE, &stream) != S_OK || !stream)
    return false;
  bool ok = bitmap.Save(stream, &png_clsid, nullptr) == Gdiplus::Ok;
  if (ok) {
    HGLOBAL global = nullptr;
    if (GetHGlobalFromStream(stream, &global) == S_OK && global) {
      const SIZE_T bytes = GlobalSize(global);
      const void* data = GlobalLock(global);
      if (data && bytes > 0) {
        const unsigned char* begin = static_cast<const unsigned char*>(data);
        out_png->assign(begin, begin + bytes);
      }
      if (data)
        GlobalUnlock(global);
    }
    if (out_png->empty())
      ok = false;
  }
  stream->Release();
  return ok && out_png->size() > 8;
}

std::wstring ScreenshotFileName(const SYSTEMTIME& time, int suffix) {
  wchar_t stamp[64] = {0};
  swprintf_s(stamp, L"%04u%02u%02u-%02u%02u%02u",
             static_cast<unsigned>(time.wYear),
             static_cast<unsigned>(time.wMonth),
             static_cast<unsigned>(time.wDay),
             static_cast<unsigned>(time.wHour),
             static_cast<unsigned>(time.wMinute),
             static_cast<unsigned>(time.wSecond));
  std::wstring name = L"截图-";
  name += stamp;
  if (suffix > 1)
    name += L"-" + std::to_wstring(suffix);
  name += L".png";
  return name;
}

bool ScreenshotSavePng(const std::wstring& directory,
                       const std::vector<unsigned char>& png,
                       std::wstring* out_path, std::wstring* out_error) {
  if (out_error)
    out_error->clear();
  if (png.empty()) {
    if (out_error)
      *out_error = L"截图数据为空";
    return false;
  }
  if (directory.empty()) {
    if (out_error)
      *out_error = L"保存目录为空";
    return false;
  }
  std::error_code ec;
  const std::filesystem::path dir(directory);
  std::filesystem::create_directories(dir, ec);
  if (ec || !std::filesystem::is_directory(dir, ec)) {
    if (out_error)
      *out_error = L"无法创建保存目录：" + directory;
    return false;
  }
  SYSTEMTIME now;
  GetLocalTime(&now);
  for (int suffix = 1; suffix <= 999; ++suffix) {
    const std::filesystem::path path = dir / ScreenshotFileName(now, suffix);
    std::error_code exists_ec;
    if (std::filesystem::exists(path, exists_ec))
      continue;
    std::ofstream file(path.c_str(), std::ios::binary | std::ios::trunc);
    if (!file) {
      if (out_error)
        *out_error = L"无法写入文件：" + path.wstring();
      return false;
    }
    file.write(reinterpret_cast<const char*>(png.data()),
               static_cast<std::streamsize>(png.size()));
    file.close();
    if (!file) {
      if (out_error)
        *out_error = L"保存截图失败，请检查磁盘空间与目录权限";
      return false;
    }
    if (out_path)
      *out_path = path.wstring();
    return true;
  }
  if (out_error)
    *out_error = L"同名截图文件过多，保存失败";
  return false;
}

bool ScreenshotCopyToClipboard(HWND owner, const unsigned char* pixels,
                               int width, int height,
                               const std::vector<unsigned char>& png,
                               std::wstring* out_error) {
  if (out_error)
    out_error->clear();
  if (!pixels || width <= 0 || height <= 0 || png.empty()) {
    if (out_error)
      *out_error = L"截图数据为空";
    return false;
  }
  if (!OpenClipboardWithRetry(owner)) {
    if (out_error)
      *out_error = L"剪贴板正被其他程序占用，请稍后重试";
    return false;
  }
  bool ok = false;
  if (EmptyClipboard()) {
    const UINT png_format = RegisterClipboardFormatW(L"PNG");
    if (png_format) {
      HGLOBAL handle = GlobalAlloc(GMEM_MOVEABLE, png.size());
      if (handle) {
        void* dst = GlobalLock(handle);
        if (dst) {
          memcpy(dst, png.data(), png.size());
          GlobalUnlock(handle);
          if (SetClipboardData(png_format, handle))
            handle = nullptr;
        }
        if (handle)
          GlobalFree(handle);
      }
    }
    const size_t pixel_bytes = static_cast<size_t>(width) * height * 4;
    const size_t dib_size = sizeof(BITMAPINFOHEADER) + pixel_bytes;
    HGLOBAL handle = GlobalAlloc(GMEM_MOVEABLE, dib_size);
    if (handle) {
      void* raw = GlobalLock(handle);
      if (raw) {
        BITMAPINFOHEADER* header = static_cast<BITMAPINFOHEADER*>(raw);
        ZeroMemory(header, sizeof(*header));
        header->biSize = sizeof(BITMAPINFOHEADER);
        header->biWidth = width;
        header->biHeight = height;  // bottom-up, the classic CF_DIB layout
        header->biPlanes = 1;
        header->biBitCount = 32;
        header->biCompression = BI_RGB;
        header->biSizeImage = static_cast<DWORD>(pixel_bytes);
        unsigned char* dst =
            static_cast<unsigned char*>(raw) + sizeof(BITMAPINFOHEADER);
        const size_t row_bytes = static_cast<size_t>(width) * 4;
        for (int row = 0; row < height; ++row) {
          memcpy(dst + static_cast<size_t>(row) * row_bytes,
                 pixels + static_cast<size_t>(height - 1 - row) * row_bytes,
                 row_bytes);
        }
        GlobalUnlock(handle);
        if (SetClipboardData(CF_DIB, handle))
          handle = nullptr;
      }
      if (handle)
        GlobalFree(handle);
    }
    ok = IsClipboardFormatAvailable(CF_DIB) != FALSE;
  }
  CloseClipboard();
  if (!ok && out_error)
    *out_error = L"无法写入剪贴板，请稍后重试";
  return ok;
}

}  // namespace bamboo
