#include "stdafx.h"
#include "ClipboardImageCodec.h"

#include <gdiplus.h>

#include "../bamboo/libwebp/include/webp/decode.h"

#include <cstring>
#include <vector>

#pragma comment(lib, "gdiplus.lib")

namespace weasel {

#ifndef BI_ALPHABITFIELDS
#define BI_ALPHABITFIELDS 6
#endif

namespace {

constexpr size_t kMaxImageBytes = 256u * 1024u * 1024u;

bool HasPrefix(const unsigned char* data,
               size_t size,
               const char* magic,
               size_t magic_size) {
  return data && size >= magic_size &&
         std::memcmp(data, magic, magic_size) == 0;
}

bool DecodeWithGdiplus(const unsigned char* data,
                       size_t size,
                       int max_side,
                       HBITMAP* out_bitmap,
                       int* out_width,
                       int* out_height) {
  if (!data || size < 8 || size > 0x7FFFFFFFu)
    return false;
  HGLOBAL memory = GlobalAlloc(GMEM_MOVEABLE, size);
  if (!memory)
    return false;
  void* locked = GlobalLock(memory);
  if (!locked) {
    GlobalFree(memory);
    return false;
  }
  std::memcpy(locked, data, size);
  GlobalUnlock(memory);
  IStream* stream = nullptr;
  if (FAILED(CreateStreamOnHGlobal(memory, TRUE, &stream)) || !stream) {
    GlobalFree(memory);
    return false;
  }
  Gdiplus::Bitmap* image = Gdiplus::Bitmap::FromStream(stream, FALSE);
  bool ok = false;
  if (image && image->GetLastStatus() == Gdiplus::Ok) {
    const UINT w = image->GetWidth();
    const UINT h = image->GetHeight();
    if (w > 0 && h > 0 && w <= 65535u && h <= 65535u) {
      Gdiplus::Image* render = image;
      Gdiplus::Image* scaled = nullptr;
      if (max_side > 0 &&
          (w > static_cast<UINT>(max_side) ||
           h > static_cast<UINT>(max_side))) {
        const double factor = static_cast<double>(max_side) /
                              static_cast<double>((std::max)(w, h));
        UINT tw = static_cast<UINT>((std::max)(1.0, w * factor + 0.5));
        UINT th = static_cast<UINT>((std::max)(1.0, h * factor + 0.5));
        scaled = image->GetThumbnailImage(tw, th, nullptr, nullptr);
        if (scaled && scaled->GetLastStatus() == Gdiplus::Ok)
          render = scaled;
      }
      // Gdiplus::Image has no GetHBITMAP; draw the (possibly scaled) image
      // onto a 32bpp bitmap and hand that HBITMAP out.
      Gdiplus::Bitmap canvas(render->GetWidth(), render->GetHeight(),
                             PixelFormat32bppPARGB);
      if (canvas.GetLastStatus() == Gdiplus::Ok) {
        Gdiplus::Graphics canvas_graphics(&canvas);
        canvas_graphics.SetInterpolationMode(
            Gdiplus::InterpolationModeHighQualityBicubic);
        canvas_graphics.DrawImage(render, 0, 0,
                                  static_cast<INT>(render->GetWidth()),
                                  static_cast<INT>(render->GetHeight()));
        HBITMAP bitmap = nullptr;
        if (canvas.GetHBITMAP(Gdiplus::Color(255, 255, 255, 255), &bitmap) ==
                Gdiplus::Ok &&
            bitmap) {
          BITMAP info = {};
          if (GetObjectW(bitmap, sizeof(info), &info)) {
            *out_bitmap = bitmap;
            if (out_width)
              *out_width = info.bmWidth;
            if (out_height)
              *out_height = info.bmHeight;
            ok = true;
          } else {
            DeleteObject(bitmap);
          }
        }
      }
      if (scaled)
        delete scaled;
    }
  }
  if (image)
    delete image;
  stream->Release();
  return ok;
}

bool DecodeWithWebp(const unsigned char* data,
                    size_t size,
                    int max_side,
                    HBITMAP* out_bitmap,
                    int* out_width,
                    int* out_height) {
  WebPBitstreamFeatures features;
  if (WebPGetFeatures(data, size, &features) != VP8_STATUS_OK)
    return false;
  if (features.width <= 0 || features.height <= 0)
    return false;
  int target_width = features.width;
  int target_height = features.height;
  if (max_side > 0 &&
      (target_width > max_side || target_height > max_side)) {
    const double factor = static_cast<double>(max_side) /
                          static_cast<double>((std::max)(target_width, target_height));
    target_width = (std::max)(1, static_cast<int>(target_width * factor + 0.5));
    target_height = (std::max)(1, static_cast<int>(target_height * factor + 0.5));
  }
  WebPDecoderConfig config;
  if (!WebPInitDecoderConfig(&config))
    return false;
  config.output.colorspace = MODE_BGRA;
  if (target_width != features.width || target_height != features.height) {
    config.options.use_scaling = 1;
    config.options.scaled_width = target_width;
    config.options.scaled_height = target_height;
  }
  bool ok = false;
  if (WebPDecode(data, size, &config) == VP8_STATUS_OK &&
      config.output.u.RGBA.rgba && config.output.width > 0 &&
      config.output.height > 0) {
    Gdiplus::Bitmap bitmap(config.output.width, config.output.height,
                           config.output.u.RGBA.stride,
                           PixelFormat32bppARGB,
                           config.output.u.RGBA.rgba);
    HBITMAP handle = nullptr;
    if (bitmap.GetLastStatus() == Gdiplus::Ok &&
        bitmap.GetHBITMAP(Gdiplus::Color(255, 255, 255, 255), &handle) ==
            Gdiplus::Ok &&
        handle) {
      *out_bitmap = handle;
      if (out_width)
        *out_width = config.output.width;
      if (out_height)
        *out_height = config.output.height;
      ok = true;
    }
  }
  WebPFreeDecBuffer(&config.output);
  return ok;
}

}  // namespace

ClipboardImageFormat DetectImageFormat(const unsigned char* data, size_t size) {
  if (!data)
    return ClipboardImageFormat::Unknown;
  static const unsigned char kPng[8] = {0x89, 'P', 'N', 'G', 0x0D, 0x0A, 0x1A, 0x0A};
  if (size >= 8 && std::memcmp(data, kPng, 8) == 0)
    return ClipboardImageFormat::Png;
  if (HasPrefix(data, size, "\xFF\xD8\xFF", 3))
    return ClipboardImageFormat::Jpeg;
  if (HasPrefix(data, size, "GIF87a", 6) || HasPrefix(data, size, "GIF89a", 6))
    return ClipboardImageFormat::Gif;
  if (HasPrefix(data, size, "BM", 2))
    return ClipboardImageFormat::Bmp;
  if (HasPrefix(data, size, "II*\0", 4) || HasPrefix(data, size, "MM\0*", 4))
    return ClipboardImageFormat::Tiff;
  if (size >= 6 && data[0] == 0 && data[1] == 0 && data[2] == 1 &&
      data[3] == 0 && (data[4] != 0 || data[5] != 0))
    return ClipboardImageFormat::Ico;
  if (size >= 12 && std::memcmp(data, "RIFF", 4) == 0 &&
      std::memcmp(data + 8, "WEBP", 4) == 0)
    return ClipboardImageFormat::Webp;
  return ClipboardImageFormat::Unknown;
}

const wchar_t* ImageFormatExtension(ClipboardImageFormat format) {
  switch (format) {
    case ClipboardImageFormat::Png:
      return L"png";
    case ClipboardImageFormat::Jpeg:
      return L"jpg";
    case ClipboardImageFormat::Gif:
      return L"gif";
    case ClipboardImageFormat::Bmp:
      return L"bmp";
    case ClipboardImageFormat::Tiff:
      return L"tif";
    case ClipboardImageFormat::Ico:
      return L"ico";
    case ClipboardImageFormat::Webp:
      return L"webp";
    default:
      return L"";
  }
}

const wchar_t* ImageFormatLabel(ClipboardImageFormat format) {
  switch (format) {
    case ClipboardImageFormat::Png:
      return L"PNG";
    case ClipboardImageFormat::Jpeg:
      return L"JPG";
    case ClipboardImageFormat::Gif:
      return L"GIF";
    case ClipboardImageFormat::Bmp:
      return L"BMP";
    case ClipboardImageFormat::Tiff:
      return L"TIF";
    case ClipboardImageFormat::Ico:
      return L"ICO";
    case ClipboardImageFormat::Webp:
      return L"WEBP";
    default:
      return L"";
  }
}

bool ReadFileBytesLimited(const std::wstring& path,
                          size_t max_bytes,
                          std::vector<unsigned char>* out) {
  if (!out)
    return false;
  const DWORD attributes = GetFileAttributesW(path.c_str());
  if (attributes == INVALID_FILE_ATTRIBUTES ||
      (attributes & FILE_ATTRIBUTE_DIRECTORY))
    return false;
  HANDLE file = CreateFileW(path.c_str(), GENERIC_READ,
                            FILE_SHARE_READ | FILE_SHARE_WRITE |
                                FILE_SHARE_DELETE,
                            nullptr, OPEN_EXISTING,
                            FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN,
                            nullptr);
  if (file == INVALID_HANDLE_VALUE)
    return false;
  LARGE_INTEGER file_size = {};
  if (!GetFileSizeEx(file, &file_size) || file_size.QuadPart < 0 ||
      file_size.QuadPart > static_cast<long long>(max_bytes)) {
    CloseHandle(file);
    return false;
  }
  std::vector<unsigned char> bytes(static_cast<size_t>(file_size.QuadPart));
  size_t total = 0;
  while (total < bytes.size()) {
    DWORD read = 0;
    const DWORD chunk =
        static_cast<DWORD>((std::min)(bytes.size() - total,
                                      static_cast<size_t>(1u << 20)));
    if (!ReadFile(file, bytes.data() + total, chunk, &read, nullptr) ||
        read == 0)
      break;
    total += read;
  }
  CloseHandle(file);
  if (total != bytes.size())
    return false;
  out->swap(bytes);
  return true;
}

bool WriteFileBytes(const std::wstring& path, const void* data, size_t size) {
  HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr,
                            CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
  if (file == INVALID_HANDLE_VALUE)
    return false;
  const unsigned char* cursor = static_cast<const unsigned char*>(data);
  size_t total = 0;
  bool ok = true;
  while (total < size) {
    DWORD written = 0;
    const DWORD chunk =
        static_cast<DWORD>((std::min)(size - total,
                                      static_cast<size_t>(1u << 20)));
    if (!WriteFile(file, cursor + total, chunk, &written, nullptr) ||
        written == 0) {
      ok = false;
      break;
    }
    total += written;
  }
  CloseHandle(file);
  if (!ok)
    DeleteFileW(path.c_str());
  return ok;
}

ClipboardImageFormat DetectImageFileFormat(const std::wstring& path) {
  HANDLE file = CreateFileW(path.c_str(), GENERIC_READ,
                            FILE_SHARE_READ | FILE_SHARE_WRITE |
                                FILE_SHARE_DELETE,
                            nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL,
                            nullptr);
  if (file == INVALID_HANDLE_VALUE)
    return ClipboardImageFormat::Unknown;
  unsigned char header[32] = {};
  DWORD read = 0;
  const BOOL ok = ReadFile(file, header, sizeof(header), &read, nullptr);
  CloseHandle(file);
  if (!ok || read == 0)
    return ClipboardImageFormat::Unknown;
  return DetectImageFormat(header, read);
}

bool DecodeImageBytesToBitmap(const unsigned char* data,
                              size_t size,
                              int max_side,
                              HBITMAP* out_bitmap,
                              int* out_width,
                              int* out_height) {
  if (!out_bitmap)
    return false;
  *out_bitmap = nullptr;
  const ClipboardImageFormat format = DetectImageFormat(data, size);
  if (format == ClipboardImageFormat::Unknown ||
      size > kMaxImageBytes)
    return false;
  if (format == ClipboardImageFormat::Webp)
    return DecodeWithWebp(data, size, max_side, out_bitmap, out_width,
                          out_height);
  return DecodeWithGdiplus(data, size, max_side, out_bitmap, out_width,
                           out_height);
}

bool DecodeImageFileToBitmap(const std::wstring& path,
                             int max_side,
                             HBITMAP* out_bitmap,
                             int* out_width,
                             int* out_height) {
  std::vector<unsigned char> bytes;
  if (!ReadFileBytesLimited(path, kMaxImageBytes, &bytes) || bytes.empty())
    return false;
  return DecodeImageBytesToBitmap(bytes.data(), bytes.size(), max_side,
                                  out_bitmap, out_width, out_height);
}

bool BuildBmpFromDib(const void* dib, size_t size,
                     std::vector<unsigned char>* out) {
  if (!dib || !out || size < sizeof(BITMAPCOREHEADER))
    return false;
  const unsigned char* bytes = static_cast<const unsigned char*>(dib);
  const DWORD header_size = *reinterpret_cast<const DWORD*>(bytes);
  if (header_size < sizeof(BITMAPCOREHEADER) || header_size > size)
    return false;
  DWORD palette_bytes = 0;
  DWORD mask_bytes = 0;
  if (header_size == sizeof(BITMAPCOREHEADER)) {
    const BITMAPCOREHEADER* core =
        reinterpret_cast<const BITMAPCOREHEADER*>(bytes);
    if (core->bcBitCount <= 8)
      palette_bytes = 3u * (1u << core->bcBitCount);
  } else if (header_size >= sizeof(BITMAPINFOHEADER)) {
    const BITMAPINFOHEADER* info =
        reinterpret_cast<const BITMAPINFOHEADER*>(bytes);
    if (info->biBitCount <= 8) {
      const DWORD entries = info->biClrUsed ? info->biClrUsed
                                            : (1u << info->biBitCount);
      palette_bytes = 4u * entries;
    }
    if (header_size == sizeof(BITMAPINFOHEADER)) {
      if (info->biCompression == BI_BITFIELDS)
        mask_bytes = 12;
      else if (info->biCompression == BI_ALPHABITFIELDS)
        mask_bytes = 16;
    }
  } else {
    return false;
  }
  const size_t offset = sizeof(BITMAPFILEHEADER) + header_size +
                        mask_bytes + palette_bytes;
  if (offset > sizeof(BITMAPFILEHEADER) + size ||
      size > 0x7FFFFFFFu - sizeof(BITMAPFILEHEADER))
    return false;
  BITMAPFILEHEADER file_header = {};
  file_header.bfType = 0x4D42;  // "BM"
  file_header.bfSize = static_cast<DWORD>(sizeof(BITMAPFILEHEADER) + size);
  file_header.bfOffBits = static_cast<DWORD>(offset);
  out->resize(sizeof(BITMAPFILEHEADER) + size);
  std::memcpy(out->data(), &file_header, sizeof(BITMAPFILEHEADER));
  std::memcpy(out->data() + sizeof(BITMAPFILEHEADER), bytes, size);
  return true;
}

bool DecodeDibToBitmap(const void* dib,
                       size_t size,
                       HBITMAP* out_bitmap,
                       int* out_width,
                       int* out_height) {
  if (!dib || !out_bitmap || size < sizeof(BITMAPCOREHEADER))
    return false;
  const unsigned char* bytes = static_cast<const unsigned char*>(dib);
  const DWORD header_size = *reinterpret_cast<const DWORD*>(bytes);
  if (header_size >= sizeof(BITMAPINFOHEADER) && header_size <= size) {
    const BITMAPINFOHEADER* info =
        reinterpret_cast<const BITMAPINFOHEADER*>(bytes);
    // Some applications put a complete JPEG / PNG stream into CF_DIB.
    if (info->biCompression == BI_JPEG || info->biCompression == BI_PNG) {
      const size_t offset = header_size;
      if (offset < size &&
          DetectImageFormat(bytes + offset, size - offset) !=
              ClipboardImageFormat::Unknown)
        return DecodeImageBytesToBitmap(bytes + offset, size - offset, 0,
                                        out_bitmap, out_width, out_height);
    }
  }
  std::vector<unsigned char> bmp;
  if (!BuildBmpFromDib(dib, size, &bmp))
    return false;
  if (DecodeWithGdiplus(bmp.data(), bmp.size(), 0, out_bitmap, out_width,
                        out_height))
    return true;
  // Fallback for uncommon headers GDI+ rejected: the legacy CreateDIBitmap
  // path (works for plain bottom-up BI_RGB DIBs).
  if (header_size < sizeof(BITMAPINFOHEADER) || header_size > size)
    return false;
  const BITMAPINFOHEADER* header =
      reinterpret_cast<const BITMAPINFOHEADER*>(bytes);
  size_t palette = header->biClrUsed;
  if (palette == 0 && header->biBitCount <= 8)
    palette = static_cast<size_t>(1) << header->biBitCount;
  const size_t pixels_offset =
      header->biSize + palette * sizeof(RGBQUAD);
  if (pixels_offset >= size)
    return false;
  HDC dc = GetDC(nullptr);
  HBITMAP bitmap =
      dc ? CreateDIBitmap(dc, header, CBM_INIT, bytes + pixels_offset,
                          reinterpret_cast<const BITMAPINFO*>(bytes),
                          DIB_RGB_COLORS)
         : nullptr;
  if (dc)
    ReleaseDC(nullptr, dc);
  if (!bitmap)
    return false;
  BITMAP info = {};
  if (!GetObjectW(bitmap, sizeof(info), &info)) {
    DeleteObject(bitmap);
    return false;
  }
  *out_bitmap = bitmap;
  if (out_width)
    *out_width = info.bmWidth;
  if (out_height)
    *out_height = info.bmHeight;
  return true;
}

}  // namespace weasel
