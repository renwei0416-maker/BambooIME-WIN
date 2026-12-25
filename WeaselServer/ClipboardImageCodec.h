#pragma once

#include <windows.h>

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace weasel {

// BambooIME n20: shared decoding helpers for clipboard images.  PNG / JPEG /
// GIF / BMP / TIFF / ICO go through GDI+; WebP is decoded by the bundled
// libwebp (1.5.0, BSD-3-Clause, see bamboo/libwebp/COPYING).  Everything is
// converted to a 32bpp HBITMAP for display and for the CF_DIB paste path.
enum class ClipboardImageFormat {
  Unknown = 0,
  Png,
  Jpeg,
  Gif,
  Bmp,
  Tiff,
  Ico,
  Webp,
};

// Content sniffing; never trusts a file extension.
ClipboardImageFormat DetectImageFormat(const unsigned char* data, size_t size);
ClipboardImageFormat DetectImageFileFormat(const std::wstring& path);

// "png" / "jpg" / "gif" / "bmp" / "tif" / "ico" / "webp" (empty for Unknown).
const wchar_t* ImageFormatExtension(ClipboardImageFormat format);
// Uppercase badge text: PNG / JPG / GIF / BMP / TIF / ICO / WEBP.
const wchar_t* ImageFormatLabel(ClipboardImageFormat format);

// Reads a regular file, refusing files larger than max_bytes.
bool ReadFileBytesLimited(const std::wstring& path,
                          size_t max_bytes,
                          std::vector<unsigned char>* out);
bool WriteFileBytes(const std::wstring& path, const void* data, size_t size);

// Decodes an encoded image (PNG/JPEG/GIF/BMP/TIFF/ICO/WebP).  When max_side is
// positive the bitmap is scaled down to fit max_side x max_side (used for row
// thumbnails).  width / height report the returned bitmap size.
bool DecodeImageBytesToBitmap(const unsigned char* data,
                              size_t size,
                              int max_side,
                              HBITMAP* out_bitmap,
                              int* out_width,
                              int* out_height);
bool DecodeImageFileToBitmap(const std::wstring& path,
                             int max_side,
                             HBITMAP* out_bitmap,
                             int* out_width,
                             int* out_height);

// Decodes CF_DIB / CF_DIBV5 bytes.  The DIB is wrapped in an in-memory BMP
// stream so GDI+ can honour bitfields, top-down rows and RLE compression; a
// legacy CreateDIBitmap path remains as fallback.  Empty / malformed buffers
// return false.
bool DecodeDibToBitmap(const void* dib,
                       size_t size,
                       HBITMAP* out_bitmap,
                       int* out_width,
                       int* out_height);

// Wraps a packed DIB (BITMAPINFOHEADER + palette + masks + pixels) into a
// complete .bmp file image (BITMAPFILEHEADER + DIB).
bool BuildBmpFromDib(const void* dib, size_t size,
                     std::vector<unsigned char>* out);

}  // namespace weasel
