#include "stdafx.h"
#include "HandwritingEngine.h"

#include "../bamboo/handwriting/include/onnxruntime_c_api.h"

#ifdef min
#undef min
#endif
#ifdef max
#undef max
#endif

#include <algorithm>
#include <array>
#include <cerrno>
#include <climits>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <shellapi.h>
#include <unordered_map>
#include <utility>

namespace bamboo
{
namespace
{
constexpr int kFixedLen = 200;
constexpr int kFeatDim = 5;
constexpr int kPointsPerStroke = 8;
constexpr int kMaxPointsCursive = 40;
constexpr int kCursiveCorners = 5;
constexpr int kCornersPerEight = 4;
constexpr float kCornerTolerance = 0.05f;

std::string WideToUtf8(const std::wstring& value)
{
	if (value.empty()) return {};
	int size = WideCharToMultiByte(CP_UTF8, 0, value.data(), (int)value.size(), nullptr, 0, nullptr, nullptr);
	if (size <= 0) return {};
	std::string out((size_t)size, '\0');
	WideCharToMultiByte(CP_UTF8, 0, value.data(), (int)value.size(), &out[0], size, nullptr, nullptr);
	return out;
}

bool Utf8ToWide(const std::string& bytes, std::wstring* out)
{
	out->clear();
	if (bytes.empty()) return true;
	int size = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, bytes.data(), (int)bytes.size(), nullptr, 0);
	if (size <= 0) return false;
	out->resize((size_t)size);
	return MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, bytes.data(), (int)bytes.size(), &(*out)[0], size) == size;
}

bool ReadBytes(const std::wstring& path, std::string* out)
{
	std::ifstream file(path, std::ios::binary);
	if (!file) return false;
	file.seekg(0, std::ios::end);
	std::streamoff length = file.tellg();
	if (length < 0 || length > 64 * 1024 * 1024) return false;
	file.seekg(0, std::ios::beg);
	out->resize((size_t)length);
	return length == 0 || (bool)file.read(&(*out)[0], length);
}

std::wstring Trim(const std::wstring& value)
{
	size_t first = 0;
	while (first < value.size() && iswspace(value[first])) ++first;
	size_t last = value.size();
	while (last > first && iswspace(value[last - 1])) --last;
	return value.substr(first, last - first);
}

std::wstring JoinPath(const std::wstring& dir, const wchar_t* name)
{
	if (dir.empty()) return name;
	std::wstring out = dir;
	if (out.back() != L'\\' && out.back() != L'/') out.push_back(L'\\');
	out += name;
	return out;
}

bool ReadWideAsset(const std::wstring& path, std::wstring* out, std::wstring* error)
{
	std::string bytes;
	if (!ReadBytes(path, &bytes)) {
		if (error) *error = L"无法读取文件：" + path;
		return false;
	}
	if (!Utf8ToWide(bytes, out)) {
		if (error) *error = L"文件不是有效的 UTF-8：" + path;
		return false;
	}
	if (!out->empty() && (*out)[0] == 0xFEFF) out->erase(out->begin());
	return true;
}

// Parses the {"chars":[...]} shape used by the bundled model.  A small
// purpose-built decoder is preferable here to pulling a JSON library into the
// server: the file only needs strings and escapes, but must still tolerate a
// BOM and surrogate-pair escapes from other model builds.
bool ParseCharIndex(const std::wstring& text, std::vector<std::wstring>* chars, std::wstring* error)
{
	chars->clear();
	size_t pos = text.find(L"\"chars\"");
	if (pos == std::wstring::npos) {
		if (error) *error = L"char_index.json 缺少 chars 数组";
		return false;
	}
	pos = text.find(L'[', pos + 7);
	if (pos == std::wstring::npos) {
		if (error) *error = L"char_index.json 的 chars 不是数组";
		return false;
	}
	++pos;
	while (pos < text.size()) {
		while (pos < text.size() && (iswspace(text[pos]) || text[pos] == L',')) ++pos;
		if (pos >= text.size()) break;
		if (text[pos] == L']') break;
		if (text[pos] != L'"') {
			if (error) *error = L"char_index.json 含非字符串项";
			return false;
		}
		++pos;
		std::wstring value;
		bool closed = false;
		while (pos < text.size()) {
			wchar_t ch = text[pos++];
			if (ch == L'"') {
				closed = true;
				break;
			}
			if (ch != L'\\') {
				value.push_back(ch);
				continue;
			}
			if (pos >= text.size()) break;
			wchar_t esc = text[pos++];
			switch (esc) {
			case L'"': value.push_back(L'"'); break;
			case L'\\': value.push_back(L'\\'); break;
			case L'/': value.push_back(L'/'); break;
			case L'b': value.push_back(L'\b'); break;
			case L'f': value.push_back(L'\f'); break;
			case L'n': value.push_back(L'\n'); break;
			case L'r': value.push_back(L'\r'); break;
			case L't': value.push_back(L'\t'); break;
			case L'u': {
				if (pos + 4 > text.size()) {
					if (error) *error = L"char_index.json 的 Unicode 转义不完整";
					return false;
				}
				auto hex = [&](wchar_t c) -> int {
					if (c >= L'0' && c <= L'9') return c - L'0';
					if (c >= L'a' && c <= L'f') return c - L'a' + 10;
					if (c >= L'A' && c <= L'F') return c - L'A' + 10;
					return -1;
				};
				int code = 0;
				for (int i = 0; i < 4; ++i) {
					int digit = hex(text[pos + i]);
					if (digit < 0) {
						if (error) *error = L"char_index.json 的 Unicode 转义无效";
						return false;
					}
					code = code * 16 + digit;
				}
				pos += 4;
				value.push_back((wchar_t)code);
				if (code >= 0xD800 && code <= 0xDBFF && pos + 6 <= text.size() &&
				    text[pos] == L'\\' && text[pos + 1] == L'u') {
					int low = 0;
					bool valid = true;
					for (int i = 0; i < 4; ++i) {
						int digit = hex(text[pos + 2 + i]);
						if (digit < 0) {
							valid = false;
							break;
						}
						low = low * 16 + digit;
					}
					if (valid && low >= 0xDC00 && low <= 0xDFFF) {
						value.back() = (wchar_t)code;
						value.push_back((wchar_t)low);
						pos += 6;
					}
				}
				break;
			}
			default:
				if (error) *error = L"char_index.json 含不支持的转义";
				return false;
			}
		}
		if (!closed) {
			if (error) *error = L"char_index.json 的字符串未闭合";
			return false;
		}
		chars->push_back(value);
	}
	if (chars->empty()) {
		if (error) *error = L"char_index.json 的 chars 为空";
		return false;
	}
	return true;
}

bool ParsePinyinTable(const std::wstring& text, std::unordered_map<std::wstring, std::wstring>* table)
{
	table->clear();
	size_t start = 0;
	while (start < text.size()) {
		size_t end = text.find(L'\n', start);
		if (end == std::wstring::npos) end = text.size();
		std::wstring line = text.substr(start, end - start);
		if (!line.empty() && line.back() == L'\r') line.pop_back();
		if (!line.empty() && line[0] != L'#') {
			size_t tab = line.find(L'\t');
			if (tab != std::wstring::npos && tab > 0) {
				std::wstring readings = Trim(line.substr(tab + 1));
				size_t slash = readings.find(L'/');
				if (slash != std::wstring::npos) readings = readings.substr(0, slash);
				readings = Trim(readings);
				if (!readings.empty()) (*table)[Trim(line.substr(0, tab))] = readings;
			}
		}
		start = end + 1;
	}
	return !table->empty();
}

int RoundToInt(float value)
{
	return (int)std::floor(value + 0.5f);
}

using Stroke = std::vector<HandwritingPoint>;

int CornerCount(const Stroke& stroke, float eps)
{
	if (stroke.size() < 3) return (int)stroke.size();
	std::vector<uint8_t> keep(stroke.size(), 0);
	keep.front() = keep.back() = 1;
	std::vector<std::pair<int, int>> stack;
	stack.emplace_back(0, (int)stroke.size() - 1);
	while (!stack.empty()) {
		int a = stack.back().first;
		int b = stack.back().second;
		stack.pop_back();
		if (b - a < 2) continue;
		const float ax = stroke[a].x;
		const float ay = stroke[a].y;
		const float vx = stroke[b].x - ax;
		const float vy = stroke[b].y - ay;
		float len = std::hypot(vx, vy);
		if (!(len > 0.0f)) len = 1.0f;
		float best = -1.0f;
		int at = -1;
		for (int i = a + 1; i < b; ++i) {
			const float px = stroke[i].x - ax;
			const float py = stroke[i].y - ay;
			const float d = std::fabs(vx * py - vy * px) / len;
			if (d > best) {
				best = d;
				at = i;
			}
		}
		if (best > eps && at > 0) {
			keep[at] = 1;
			stack.emplace_back(a, at);
			stack.emplace_back(at, b);
		}
	}
	return (int)std::count(keep.begin(), keep.end(), (uint8_t)1);
}

Stroke SampleStroke(const Stroke& stroke, int k)
{
	if ((int)stroke.size() <= k || k <= 1) return stroke;
	Stroke out;
	out.reserve((size_t)k);
	const float step = (float)(stroke.size() - 1) / (float)(k - 1);
	for (int i = 0; i < k; ++i) {
		int at = RoundToInt((float)i * step);
		at = std::max(0, std::min(at, (int)stroke.size() - 1));
		out.push_back(stroke[(size_t)at]);
	}
	return out;
}

// The exported ochwpro graph is fixed at 200 points (input [1, 200, 5]), so
// strokes are fitted into a global budget instead of being cut off at the
// first 200 flattened points.  Every stroke keeps its first and last point
// while the budget allows (up to 100 multi-point strokes); beyond that each
// stroke still gets one representative point, and the remaining budget
// promotes as many strokes as possible back to both endpoints.  Only when
// there are more strokes than model points (>200) are strokes sampled to fit,
// evenly across the drawing order, so no tail is silently dropped.
std::vector<Stroke> SimplifyStrokes(const std::vector<Stroke>& strokes)
{
	std::vector<Stroke> input;
	input.reserve(strokes.size());
	for (const auto& stroke : strokes) {
		if (!stroke.empty()) input.push_back(stroke);
	}
	if (input.empty()) return {};
	float minX = 0.0f, maxX = 0.0f, minY = 0.0f, maxY = 0.0f;
	bool any = false;
	for (const auto& stroke : input) {
		for (const auto& p : stroke) {
			if (!any) {
				minX = maxX = p.x;
				minY = maxY = p.y;
				any = true;
			} else {
				minX = std::min(minX, p.x);
				maxX = std::max(maxX, p.x);
				minY = std::min(minY, p.y);
				maxY = std::max(maxY, p.y);
			}
		}
	}
	const float width = maxX - minX;
	const float height = maxY - minY;
	const float size = std::max(std::max(width, height), 1.0f);

	// Per-stroke detail target: the corner-driven sampling used before.  The
	// target is always clamped to the stroke's own point count so a requested
	// count never exceeds the points available.
	const int count = (int)input.size();
	std::vector<int> targets((size_t)count, 1);
	size_t desiredTotal = 0;
	for (int i = 0; i < count; ++i) {
		const Stroke& stroke = input[(size_t)i];
		int points = 0;
		if (stroke.size() > 2) {
			const int corners = CornerCount(stroke, kCornerTolerance * size);
			if (corners <= kCursiveCorners) {
				points = kPointsPerStroke;
			} else {
				const int groups = (int)std::ceil((float)(corners - 1) / (float)kCornersPerEight);
				points = std::min(kMaxPointsCursive, kCornersPerEight * groups);
			}
		} else {
			points = (int)stroke.size();
		}
		targets[(size_t)i] = std::max(1, std::min(points, (int)stroke.size()));
		desiredTotal += (size_t)targets[(size_t)i];
	}

	auto fitted = [&](const std::vector<int>& counts) {
		std::vector<Stroke> out;
		out.reserve((size_t)count);
		for (int i = 0; i < count; ++i) {
			const Stroke& stroke = input[(size_t)i];
			if (counts[(size_t)i] >= 2) {
				out.push_back(SampleStroke(stroke, counts[(size_t)i]));
			} else {
				// A single point is the minimum that still marks the stroke;
				// the middle of the stroke represents it best.
				out.push_back(Stroke{stroke[stroke.size() / 2]});
			}
		}
		return out;
	};

	std::vector<int> counts = targets;
	if (desiredTotal <= (size_t)kFixedLen) return fitted(counts);

	int baseTotal = 0;
	for (int i = 0; i < count; ++i) {
		counts[(size_t)i] = std::min(targets[(size_t)i], 2);
		baseTotal += counts[(size_t)i];
	}
	if (baseTotal <= kFixedLen) {
		// Endpoints of every stroke are in place.  Share the remaining budget
		// in proportion to the extra points each stroke asked for, using
		// largest-remainder apportionment (ties go to the earlier stroke).
		int budget = kFixedLen - baseTotal;
		int64_t weightsTotal = 0;
		for (int i = 0; i < count; ++i) weightsTotal += targets[(size_t)i] - counts[(size_t)i];
		std::vector<std::pair<int64_t, int>> remainders;
		int used = 0;
		for (int i = 0; i < count; ++i) {
			const int weight = targets[(size_t)i] - counts[(size_t)i];
			if (weight <= 0 || weightsTotal <= 0) continue;
			const int64_t product = (int64_t)budget * (int64_t)weight;
			const int extra = (int)(product / weightsTotal);
			counts[(size_t)i] += extra;
			used += extra;
			remainders.emplace_back(product % weightsTotal, i);
		}
		std::stable_sort(remainders.begin(), remainders.end(),
			[](const std::pair<int64_t, int>& a, const std::pair<int64_t, int>& b) {
				if (a.first != b.first) return a.first > b.first;
				return a.second < b.second;
			});
		for (size_t k = 0; k < remainders.size() && used < budget; ++k, ++used) {
			++counts[(size_t)remainders[k].second];
		}
		return fitted(counts);
	}
	if (count <= kFixedLen) {
		// The two-point floor itself exceeds the budget (baseTotal > 200):
		// more than 100 multi-point strokes.  The previous loop promoted
		// strokes that already had two points and left the total above 200.
		// Start from one representative point per stroke and spend the
		// remaining budget on endpoints, preferring strokes that asked for
		// more detail.
		std::fill(counts.begin(), counts.end(), 1);
		int budget = kFixedLen - count;
		std::vector<int> order;
		for (int i = 0; i < count; ++i)
			if (targets[(size_t)i] > 1) order.push_back(i);
		std::stable_sort(order.begin(), order.end(), [&](int a, int b) {
			if (targets[(size_t)a] != targets[(size_t)b])
				return targets[(size_t)a] > targets[(size_t)b];
			return a < b;
		});
		for (size_t k = 0; k < order.size() && budget > 0; ++k, --budget)
			counts[(size_t)order[k]] = 2;
		return fitted(counts);
	}
	// Hard model limit: more strokes than model points.  Keep 200 strokes
	// spread evenly across the whole drawing (first and last included) rather
	// than dropping the tail; each is represented by its middle point.
	std::vector<Stroke> capped;
	capped.reserve((size_t)kFixedLen);
	for (int i = 0; i < kFixedLen; ++i) {
		const int at = (int)std::lround((double)i * (double)(count - 1) / (double)(kFixedLen - 1));
		const Stroke& stroke = input[(size_t)std::max(0, std::min(at, count - 1))];
		capped.push_back(Stroke{stroke[stroke.size() / 2]});
	}
	return capped;
}

struct ModelSequence
{
	std::array<float, kFixedLen * kFeatDim> data{};
	std::array<uint8_t, kFixedLen> mask{};
	int length = 0;
};

ModelSequence BuildSequence(const std::vector<Stroke>& strokes)
{
	ModelSequence out;
	std::vector<HandwritingPoint> points;
	std::vector<float> pen;
	for (const auto& stroke : strokes) {
		for (const auto& p : stroke) {
			points.push_back(p);
			pen.push_back(1.0f);
		}
		if (!pen.empty()) pen.back() = 0.0f;
	}
	if (points.empty()) return out;
	// Recognize() fits strokes with SimplifyStrokes() first.  Should a direct
	// caller ever exceed the budget, cut before doing any statistics so the
	// scaling, deltas and pen flags only ever describe the points the model
	// actually receives.
	const int len = std::min((int)points.size(), kFixedLen);
	points.resize((size_t)len);
	pen.resize((size_t)len);
	pen[(size_t)len - 1] = 0.0f;
	float minX = points[0].x, maxX = points[0].x, minY = points[0].y, maxY = points[0].y;
	for (const auto& p : points) {
		minX = std::min(minX, p.x);
		maxX = std::max(maxX, p.x);
		minY = std::min(minY, p.y);
		maxY = std::max(maxY, p.y);
	}
	const float rangeX = std::max(maxX - minX, 1.0f);
	const float rangeY = std::max(maxY - minY, 1.0f);
	for (int i = 0; i < len; ++i) {
		const int base = i * kFeatDim;
		out.data[base] = (points[i].x - minX) / rangeX;
		out.data[base + 1] = (points[i].y - minY) / rangeY;
		if (i > 0) {
			out.data[base + 2] = (points[i].x - points[i - 1].x) / rangeX;
			out.data[base + 3] = (points[i].y - points[i - 1].y) / rangeY;
		}
		out.data[base + 4] = pen[i];
		out.mask[i] = 1;
	}
	out.length = len;
	return out;
}

std::wstring ExeDirectory()
{
	std::wstring path(MAX_PATH, L'\0');
	for (;;) {
		DWORD count = GetModuleFileNameW(nullptr, &path[0], (DWORD)path.size());
		if (count == 0) return {};
		if (count < path.size()) {
			path.resize(count);
			break;
		}
		path.resize(path.size() * 2);
	}
	size_t slash = path.find_last_of(L"\\/");
	return slash == std::wstring::npos ? std::wstring() : path.substr(0, slash);
}

std::string ShapeText(const std::wstring& text)
{
	return WideToUtf8(text);
}

bool ParseIniInt(const std::wstring& raw, int* out)
{
	std::wstring value = Trim(raw);
	const size_t comment = value.find_first_of(L";#");
	if (comment != std::wstring::npos) value = Trim(value.substr(0, comment));
	if (value.size() >= 2 &&
	    ((value.front() == L'"' && value.back() == L'"') ||
	     (value.front() == L'\'' && value.back() == L'\''))) {
		value = Trim(value.substr(1, value.size() - 2));
	}
	if (value.empty()) return false;
	errno = 0;
	wchar_t* end = nullptr;
	const long parsed = wcstol(value.c_str(), &end, 10);
	if (errno == ERANGE || end != value.c_str() + value.size() ||
	    parsed < INT_MIN || parsed > INT_MAX) return false;
	*out = (int)parsed;
	return true;
}

bool ParseIniBool(const std::wstring& raw, bool* out)
{
	std::wstring value = Trim(raw);
	const size_t comment = value.find_first_of(L";#");
	if (comment != std::wstring::npos) value = Trim(value.substr(0, comment));
	if (value.size() >= 2 &&
	    ((value.front() == L'"' && value.back() == L'"') ||
	     (value.front() == L'\'' && value.back() == L'\''))) {
		value = Trim(value.substr(1, value.size() - 2));
	}
	if (value == L"1" || _wcsicmp(value.c_str(), L"true") == 0 ||
	    _wcsicmp(value.c_str(), L"yes") == 0 ||
	    _wcsicmp(value.c_str(), L"on") == 0) {
		*out = true;
		return true;
	}
	if (value == L"0" || _wcsicmp(value.c_str(), L"false") == 0 ||
	    _wcsicmp(value.c_str(), L"no") == 0 ||
	    _wcsicmp(value.c_str(), L"off") == 0) {
		*out = false;
		return true;
	}
	return false;
}
} // namespace

HandwritingPrefs LoadHandwritingPrefs(const std::wstring& installDir,
	const std::wstring& configDir)
{
	HandwritingPrefs prefs;
	const std::wstring ini = JoinPath(configDir.empty() ? installDir : configDir,
		L"bamboo-handwriting.ini");
	const wchar_t* section = L"handwriting";
	// The settings page replaces this file atomically.  Drop the Win32 profile
	// cache entry so a long-running server sees the new value on the next show.
	WritePrivateProfileStringW(nullptr, nullptr, nullptr, ini.c_str());
	auto read = [&](const wchar_t* key, std::wstring* value) {
		wchar_t buffer[512] = {0};
		const DWORD length = GetPrivateProfileStringW(section, key, L"", buffer, _countof(buffer), ini.c_str());
		if (length == 0 || length >= _countof(buffer)) return false;
		*value = buffer;
		return true;
	};
	std::wstring raw;
	int parsed = 0;
	bool flag = false;
	if (read(L"recognition_delay_ms", &raw) && ParseIniInt(raw, &parsed)) prefs.recognitionDelayMs = parsed;
	if (read(L"candidate_count", &raw) && ParseIniInt(raw, &parsed)) prefs.candidateCount = parsed;
	if (read(L"show_pinyin", &raw) && ParseIniBool(raw, &flag)) prefs.showPinyin = flag;
	if (read(L"pen_width", &raw) && ParseIniInt(raw, &parsed)) prefs.penWidth = parsed;
	// Match HandwritingSettings.SnapRecognitionDelay: clamp, then round to 50 ms.
	if (prefs.recognitionDelayMs <= 300) prefs.recognitionDelayMs = 300;
	else if (prefs.recognitionDelayMs >= 1500) prefs.recognitionDelayMs = 1500;
	else prefs.recognitionDelayMs = ((prefs.recognitionDelayMs + 25) / 50) * 50;
	prefs.recognitionDelayMs = std::max(300, std::min(1500, prefs.recognitionDelayMs));
	prefs.candidateCount = std::max(4, std::min(12, prefs.candidateCount));
	prefs.penWidth = std::max(1, std::min(8, prefs.penWidth));
	return prefs;
}

struct HandwritingEngine::Impl
{
	const OrtApi* api = nullptr;
	OrtEnv* env = nullptr;
	OrtSession* session = nullptr;
	OrtMemoryInfo* memory = nullptr;
	HMODULE runtime = nullptr;
	std::string inputNames[2];
	std::string outputName;
	std::vector<std::wstring> chars;
	std::unordered_map<std::wstring, std::wstring> pinyin;
};

HandwritingEngine::HandwritingEngine() : m_impl(new Impl())
{
}

HandwritingEngine::~HandwritingEngine()
{
	Release();
	if (m_impl->runtime) FreeLibrary(m_impl->runtime);
}

bool HandwritingEngine::IsReady() const
{
	return m_impl->session != nullptr && !m_impl->chars.empty();
}

void HandwritingEngine::Release()
{
	if (m_impl->api) {
		if (m_impl->session) m_impl->api->ReleaseSession(m_impl->session);
		if (m_impl->memory) m_impl->api->ReleaseMemoryInfo(m_impl->memory);
		if (m_impl->env) m_impl->api->ReleaseEnv(m_impl->env);
	}
	m_impl->session = nullptr;
	m_impl->memory = nullptr;
	m_impl->env = nullptr;
	m_impl->chars.clear();
	m_impl->pinyin.clear();
	m_impl->inputNames[0].clear();
	m_impl->inputNames[1].clear();
	m_impl->outputName.clear();
}

bool HandwritingEngine::Initialize(const std::wstring& installDir, std::wstring* error)
{
	if (IsReady()) return true;
	Release();
	std::wstring localError;
	std::wstring charText, pinyinText;
	if (!ReadWideAsset(JoinPath(installDir, L"char_index.json"), &charText, &localError) ||
	    !ParseCharIndex(charText, &m_impl->chars, &localError)) {
		if (error) *error = localError;
		return false;
	}
	if (!ReadWideAsset(JoinPath(installDir, L"hanzi_pinyin.tsv"), &pinyinText, &localError) ||
	    !ParsePinyinTable(pinyinText, &m_impl->pinyin)) {
		if (localError.empty()) localError = L"无法解析 hanzi_pinyin.tsv";
		if (error) *error = localError;
		Release();
		return false;
	}

	if (!m_impl->runtime) {
		const std::wstring dll = JoinPath(installDir, L"onnxruntime.dll");
		m_impl->runtime = LoadLibraryW(dll.c_str());
		if (!m_impl->runtime) {
			if (error) *error = L"无法加载 onnxruntime.dll（错误 " + std::to_wstring(GetLastError()) + L"）";
			Release();
			return false;
		}
	}
	using GetBaseFn = const OrtApiBase*(ORT_API_CALL*)();
	GetBaseFn getBase = (GetBaseFn)GetProcAddress(m_impl->runtime, "OrtGetApiBase");
	const OrtApiBase* base = getBase ? getBase() : nullptr;
	const OrtApi* api = base ? base->GetApi(ORT_API_VERSION) : nullptr;
	if (!api) {
		if (error) *error = L"onnxruntime.dll 不支持 ORT API 28";
		Release();
		return false;
	}
	m_impl->api = api;
	auto fail = [&](const wchar_t* what, OrtStatus* status) -> bool {
		std::wstring message = what;
		if (status) {
			std::wstring detail;
			if (Utf8ToWide(api->GetErrorMessage(status), &detail)) message += L"：" + detail;
			api->ReleaseStatus(status);
		}
		if (error) *error = message;
		Release();
		return false;
	};

	OrtStatus* status = nullptr;
	OrtSessionOptions* options = nullptr;
	status = api->CreateEnv(ORT_LOGGING_LEVEL_WARNING, "BambooIME.Handwriting", &m_impl->env);
	if (status) return fail(L"创建推理环境失败", status);
	status = api->CreateSessionOptions(&options);
	if (status) return fail(L"创建会话选项失败", status);
	api->SetIntraOpNumThreads(options, 2);
	api->SetSessionGraphOptimizationLevel(options, ORT_ENABLE_ALL);
	status = api->CreateSession(m_impl->env, JoinPath(installDir, L"ochwpro.onnx").c_str(), options, &m_impl->session);
	api->ReleaseSessionOptions(options);
	if (status) return fail(L"加载手写模型失败", status);
	status = api->CreateCpuMemoryInfo(OrtArenaAllocator, OrtMemTypeDefault, &m_impl->memory);
	if (status) return fail(L"创建张量内存信息失败", status);

	size_t inputCount = 0;
	size_t outputCount = 0;
	status = api->SessionGetInputCount(m_impl->session, &inputCount);
	if (!status) status = api->SessionGetOutputCount(m_impl->session, &outputCount);
	if (status) return fail(L"查询模型输入失败", status);
	if (inputCount < 2 || outputCount < 1) return fail(L"手写模型输入输出数量不符", nullptr);
	OrtAllocator* allocator = nullptr;
	status = api->GetAllocatorWithDefaultOptions(&allocator);
	if (status) return fail(L"获取推理名称分配器失败", status);
	for (int i = 0; i < 2; ++i) {
		char* name = nullptr;
		status = api->SessionGetInputName(m_impl->session, (size_t)i, allocator, &name);
		if (status) return fail(L"读取模型输入名称失败", status);
		if (name) {
			m_impl->inputNames[i] = name;
			api->AllocatorFree(allocator, name);
		}
	}
	char* outName = nullptr;
	status = api->SessionGetOutputName(m_impl->session, 0, allocator, &outName);
	if (status) return fail(L"读取模型输出名称失败", status);
	if (outName) {
		m_impl->outputName = outName;
		api->AllocatorFree(allocator, outName);
	}
	if (m_impl->inputNames[0].empty() || m_impl->inputNames[1].empty() || m_impl->outputName.empty()) {
		return fail(L"手写模型输入或输出名称为空", nullptr);
	}
	return true;
}

std::wstring HandwritingEngine::PinyinFor(const std::wstring& text) const
{
	std::wstring out;
	for (wchar_t ch : text) {
		std::wstring key(1, ch);
		auto it = m_impl->pinyin.find(key);
		if (it == m_impl->pinyin.end()) continue;
		if (!out.empty()) out.push_back(L' ');
		out += it->second;
	}
	return out;
}

std::vector<std::wstring> HandwritingEngine::CombineCandidates(
	const std::vector<std::vector<std::wstring>>& segments, int cap)
{
	std::vector<std::wstring> acc;
	if (cap <= 0) return acc;
	acc.push_back(L"");
	for (const auto& segment : segments) {
		if (segment.empty()) continue;
		std::vector<std::wstring> next;
		for (const auto& base : acc) {
			for (const auto& piece : segment) {
				std::wstring candidate = base + piece;
				if (candidate.empty()) continue;
				if (std::find(next.begin(), next.end(), candidate) != next.end()) continue;
				next.push_back(std::move(candidate));
				if ((int)next.size() >= cap) break;
			}
			if ((int)next.size() >= cap) break;
		}
		acc.swap(next);
		if (acc.empty()) break;
	}
	if (acc.size() == 1 && acc[0].empty()) return {};
	return acc;
}

std::vector<HandwritingCandidate> HandwritingEngine::Recognize(const std::vector<HandwritingStroke>& strokes, int topK)
{
	std::vector<HandwritingCandidate> result;
	if (!IsReady() || topK <= 0) return result;
	const std::vector<Stroke> simplified = SimplifyStrokes(strokes);
	if (simplified.empty()) return result;
	ModelSequence sequence = BuildSequence(simplified);
	if (sequence.length <= 0) return result;
	const OrtApi* api = m_impl->api;
	const int64_t inputShape[3] = {1, kFixedLen, kFeatDim};
	const int64_t maskShape[2] = {1, kFixedLen};
	OrtValue* inputValue = nullptr;
	OrtValue* maskValue = nullptr;
	OrtStatus* status = api->CreateTensorWithDataAsOrtValue(
		m_impl->memory, sequence.data.data(), sequence.data.size() * sizeof(float), inputShape, 3,
		ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT, &inputValue);
	if (!status) {
		status = api->CreateTensorWithDataAsOrtValue(
			m_impl->memory, sequence.mask.data(), sequence.mask.size() * sizeof(uint8_t), maskShape, 2,
			ONNX_TENSOR_ELEMENT_DATA_TYPE_BOOL, &maskValue);
	}
	if (status) {
		if (inputValue) api->ReleaseValue(inputValue);
		if (maskValue) api->ReleaseValue(maskValue);
		api->ReleaseStatus(status);
		return result;
	}
	const char* inputNames[2] = {m_impl->inputNames[0].c_str(), m_impl->inputNames[1].c_str()};
	const OrtValue* inputs[2] = {inputValue, maskValue};
	const char* outputNames[1] = {m_impl->outputName.c_str()};
	OrtValue* output = nullptr;
	status = api->Run(m_impl->session, nullptr, inputNames, inputs, 2, outputNames, 1, &output);
	api->ReleaseValue(inputValue);
	api->ReleaseValue(maskValue);
	if (status) {
		api->ReleaseStatus(status);
		return result;
	}
	const int classCount = (int)m_impl->chars.size();
	// The model output is consumed as a vector of class logits.  Reject a
	// mismatched graph rather than reading past its output buffer.
	OrtTensorTypeAndShapeInfo* outputInfo = nullptr;
	bool validOutput = false;
	status = api->GetTensorTypeAndShape(output, &outputInfo);
	if (!status && outputInfo) {
		ONNXTensorElementDataType elementType = ONNX_TENSOR_ELEMENT_DATA_TYPE_UNDEFINED;
		size_t elementCount = 0;
		status = api->GetTensorElementType(outputInfo, &elementType);
		if (!status && elementType == ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT) {
			status = api->GetTensorShapeElementCount(outputInfo, &elementCount);
			if (!status && elementCount >= (size_t)classCount) validOutput = true;
		}
	}
	if (outputInfo) api->ReleaseTensorTypeAndShapeInfo(outputInfo);
	if (status) {
		api->ReleaseStatus(status);
		api->ReleaseValue(output);
		return result;
	}
	if (!validOutput) {
		api->ReleaseValue(output);
		return result;
	}
	float* logits = nullptr;
	status = api->GetTensorMutableData(output, (void**)&logits);
	if (status) {
		api->ReleaseStatus(status);
		api->ReleaseValue(output);
		return result;
	}
	const int wanted = std::min(classCount, std::max(topK * 5, topK));
	std::vector<std::pair<float, int>> ranked;
	ranked.reserve((size_t)classCount);
	for (int i = 0; i < classCount; ++i) {
		if (std::isfinite(logits[i])) ranked.emplace_back(logits[i], i);
	}
	api->ReleaseValue(output);
	std::partial_sort(ranked.begin(), ranked.begin() + std::min((size_t)wanted, ranked.size()), ranked.end(),
		[](const std::pair<float, int>& a, const std::pair<float, int>& b) {
			if (a.first != b.first) return a.first > b.first;
			return a.second < b.second;
		});
	size_t limit = std::min(ranked.size(), (size_t)wanted);
	for (size_t i = 0; i < limit && (int)result.size() < topK; ++i) {
		const std::wstring& text = m_impl->chars[(size_t)ranked[i].second];
		if (text.empty()) continue;
		bool duplicate = false;
		for (const auto& existing : result) {
			if (existing.text == text) {
				duplicate = true;
				break;
			}
		}
		if (duplicate) continue;
		HandwritingCandidate candidate;
		candidate.text = text;
		candidate.score = ranked[i].first;
		candidate.pinyin = PinyinFor(text);
		result.push_back(std::move(candidate));
	}
	return result;
}

int RunHandwritingCommand(const std::wstring& commandLine)
{
	(void)commandLine;
	int argc = 0;
	LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
	if (!argv) return -1;
	// The panel-level `/handwriting-selftest` runs the UI checks; the engine
	// checks below are reached through their own verb so both groups stay
	// observable in separate, deterministic logs.  Accepting the panel verb
	// here too keeps the engine entry usable when invoked on its own.
	bool selftest = argc >= 2 &&
		(_wcsicmp(argv[1], L"/handwriting-engine-selftest") == 0 ||
		 _wcsicmp(argv[1], L"/handwriting-selftest") == 0);
	LocalFree(argv);
	if (!selftest) return -1;

	SetConsoleOutputCP(CP_UTF8);
	int passed = 0;
	int failed = 0;
	auto check = [&](bool ok, const char* label) {
		if (ok) ++passed;
		else ++failed;
		std::printf("[%s] %s\n", ok ? "PASS" : "FAIL", label);
	};

	// Parser test: an isolated INI with non-default values, one out-of-range
	// value, 50 ms snapping and the boolean spellings used by the settings page.
	wchar_t tempPath[MAX_PATH];
	GetTempPathW(MAX_PATH, tempPath);
	std::wstring tempDir = std::wstring(tempPath) + L"bamboo-hw-selftest";
	CreateDirectoryW(tempDir.c_str(), nullptr);
	const std::wstring ini = JoinPath(tempDir, L"bamboo-handwriting.ini");
	DeleteFileW(ini.c_str());
	HandwritingPrefs defaults = LoadHandwritingPrefs(tempDir);
	check(defaults.recognitionDelayMs == 700 && defaults.candidateCount == 8 && defaults.showPinyin && defaults.penWidth == 3,
		"default prefs");
	WritePrivateProfileStringW(L"handwriting", L"recognition_delay_ms", L"976", ini.c_str());
	WritePrivateProfileStringW(L"handwriting", L"candidate_count", L"99", ini.c_str());
	WritePrivateProfileStringW(L"handwriting", L"show_pinyin", L"off", ini.c_str());
	WritePrivateProfileStringW(L"handwriting", L"pen_width", L"0", ini.c_str());
	HandwritingPrefs custom = LoadHandwritingPrefs(tempDir);
	check(custom.recognitionDelayMs == 1000 && custom.candidateCount == 12 && !custom.showPinyin && custom.penWidth == 1,
		"prefs snap, clamp and boolean");
	DeleteFileW(ini.c_str());
	RemoveDirectoryW(tempDir.c_str());

	const std::vector<std::vector<std::wstring>> segments = {{L"\u4e1c", L"\u897f"}, {L"\u897f", L"\u5e0c"}, {L"\u4e1c"}};
	const std::vector<std::wstring> combined = HandwritingEngine::CombineCandidates(segments, 5);
	check(combined.size() == 4 && combined[0] == L"\u4e1c\u897f\u4e1c" && combined[1] == L"\u4e1c\u5e0c\u4e1c" &&
		combined[2] == L"\u897f\u897f\u4e1c" && combined[3] == L"\u897f\u5e0c\u4e1c", "combine candidates order and dedupe");
	check(HandwritingEngine::CombineCandidates({}, 5).empty(), "combine empty");

	// P2 regression group: the exported model is fixed at 200 points.  More
	// than 25 strokes used to overflow that budget after per-stroke sampling,
	// silently dropping the tail and normalizing with coordinates the model
	// never saw.  These structural checks exercise the fitting directly.
	auto penUps = [](const ModelSequence& seq) {
		int zeros = 0;
		for (int i = 0; i < seq.length; ++i)
			if (seq.data[(size_t)i * kFeatDim + 4] == 0.0f) ++zeros;
		return zeros;
	};
	auto extents = [](const ModelSequence& seq, float* loX, float* hiX, float* loY, float* hiY) {
		*loX = *loY = 1.0f;
		*hiX = *hiY = 0.0f;
		for (int i = 0; i < seq.length; ++i) {
			const float x = seq.data[(size_t)i * kFeatDim];
			const float y = seq.data[(size_t)i * kFeatDim + 1];
			*loX = std::min(*loX, x);
			*hiX = std::max(*hiX, x);
			*loY = std::min(*loY, y);
			*hiY = std::max(*hiY, y);
		}
	};
	auto makePlainStrokes = [](int count, int points, float baseY) {
		std::vector<HandwritingStroke> out;
		for (int s = 0; s < count; ++s) {
			HandwritingStroke stroke;
			for (int i = 0; i < points; ++i) {
				const float t = points > 1 ? (float)i / (float)(points - 1) : 0.0f;
				stroke.push_back({4.0f + 3.2f * (float)s + 2.0f * t, baseY + 80.0f * t});
			}
			out.push_back(stroke);
		}
		return out;
	};
	{
		const std::vector<HandwritingStroke> many = makePlainStrokes(26, 40, 6.0f);
		const std::vector<HandwritingStroke> fitted = SimplifyStrokes(many);
		size_t total = 0;
		bool allPresent = fitted.size() == many.size();
		bool endpointsKept = allPresent;
		bool allAtLeastTwo = allPresent;
		if (allPresent) {
			for (size_t i = 0; i < many.size(); ++i) {
				total += fitted[i].size();
				if (fitted[i].size() < 2) allAtLeastTwo = false;
				if (fitted[i].front().x != many[i].front().x || fitted[i].front().y != many[i].front().y ||
					fitted[i].back().x != many[i].back().x || fitted[i].back().y != many[i].back().y)
					endpointsKept = false;
			}
		}
		check(allPresent && total == (size_t)kFixedLen && allAtLeastTwo,
			"26 strokes fit the 200-point budget without losing a stroke");
		check(endpointsKept, "all 26 strokes keep their first and last point");
		const ModelSequence seq = BuildSequence(fitted);
		float loX = 0.0f, hiX = 0.0f, loY = 0.0f, hiY = 0.0f;
		extents(seq, &loX, &hiX, &loY, &hiY);
		check(seq.length == kFixedLen && penUps(seq) == 26 &&
			seq.data[(size_t)(kFixedLen - 1) * kFeatDim + 4] == 0.0f,
			"26-stroke sequence has one pen-up per stroke and ends pen-up");
		check(loX == 0.0f && std::fabs(hiX - 1.0f) < 1e-5f && loY == 0.0f && std::fabs(hiY - 1.0f) < 1e-5f,
			"normalization spans exactly the retained 200 points");
	}
	{
		// The 26th stroke lives far outside the box of the first 25.  With the
		// old code the tail stroke was cut after normalization, so the retained
		// points covered only ~0.01 of the y range.  Retaining it (and scaling
		// from retained points only) makes the retained maximum reach 1.0.
		std::vector<HandwritingStroke> many = makePlainStrokes(25, 40, 10.0f);
		HandwritingStroke tail;
		for (int i = 0; i < 40; ++i) {
			const float t = (float)i / 39.0f;
			tail.push_back({20.0f + 30.0f * t, 1000.0f + 40.0f * t});
		}
		many.push_back(tail);
		const std::vector<HandwritingStroke> fitted = SimplifyStrokes(many);
		const ModelSequence seq = BuildSequence(fitted);
		float loX = 0.0f, hiX = 0.0f, loY = 0.0f, hiY = 0.0f;
		extents(seq, &loX, &hiX, &loY, &hiY);
		check(fitted.size() == 26 && fitted.back().front().y == 1000.0f &&
			fitted.back().back().y == 1040.0f,
			"a far-away 26th stroke survives the point budget");
		check(seq.length == kFixedLen && penUps(seq) == 26 &&
			std::fabs(hiY - 1.0f) < 1e-5f && loY == 0.0f,
			"normalization includes the retained tail stroke");
	}
	{
		HandwritingStroke zigzag;
		for (int i = 0; i < 1200; ++i) {
			const float t = (float)i;
			zigzag.push_back({60.0f + 35.0f * (float)(i % 2) + t * 0.01f, 20.0f + t * 0.2f});
		}
		const std::vector<HandwritingStroke> fitted = SimplifyStrokes({zigzag});
		check(fitted.size() == 1 && fitted[0].size() >= 2 &&
			fitted[0].size() <= (size_t)kMaxPointsCursive,
			"a 1200-point zigzag stroke stays within its detail cap");
		check(fitted.size() == 1 && fitted[0].front().x == zigzag.front().x &&
			fitted[0].front().y == zigzag.front().y && fitted[0].back().x == zigzag.back().x &&
			fitted[0].back().y == zigzag.back().y,
			"the long stroke keeps its first and last point");
		const ModelSequence seq = BuildSequence(fitted);
		check(seq.length == (int)fitted[0].size() && penUps(seq) == 1 &&
			seq.data[(size_t)(seq.length - 1) * kFeatDim + 4] == 0.0f,
			"the long-stroke sequence carries its own length and one final pen-up");
	}
	{
		const std::vector<HandwritingStroke> many = makePlainStrokes(101, 12, 2.0f);
		const std::vector<HandwritingStroke> fitted = SimplifyStrokes(many);
		size_t total = 0;
		int bothEnds = 0;
		for (const auto& stroke : fitted) {
			total += stroke.size();
			if (stroke.size() == 2) ++bothEnds;
		}
		std::printf("detail=101-strokes size=%zu total=%zu bothEnds=%d first=%zu\n",
			fitted.size(), total, bothEnds, fitted.empty() ? 0 : fitted[0].size());
		check(fitted.size() == 101 && total == (size_t)kFixedLen && bothEnds == 99,
			"101 strokes: all present, 99 keep both endpoints, one representative each");
		const ModelSequence seq = BuildSequence(fitted);
		check(seq.length == kFixedLen && penUps(seq) == 101,
			"101-stroke sequence keeps one pen-up per represented stroke");
	}
	{
		// 101 tiny two-point strokes ask for exactly two points per stroke;
		// the same over-budget floor must still fit the model length.
		std::vector<HandwritingStroke> many;
		for (int s = 0; s < 101; ++s)
			many.push_back({{4.0f + 3.0f * (float)s, 2.0f}, {6.0f + 3.0f * (float)s, 40.0f}});
		const std::vector<HandwritingStroke> fitted = SimplifyStrokes(many);
		size_t total = 0;
		int bothEnds = 0;
		for (const auto& stroke : fitted) {
			total += stroke.size();
			if (stroke.size() == 2) ++bothEnds;
		}
		check(fitted.size() == 101 && total == (size_t)kFixedLen && bothEnds == 99,
			"101 two-point strokes fit the model length with 99 full pairs");
		const ModelSequence seq = BuildSequence(fitted);
		check(seq.length == kFixedLen && penUps(seq) == 101,
			"101 two-point strokes keep one pen-up per stroke");
	}
	{
		std::vector<HandwritingStroke> many;
		for (int s = 0; s < 250; ++s) {
			HandwritingStroke stroke;
			for (int i = 0; i < 6; ++i)
				stroke.push_back({1.0f + 2.0f * (float)i, 1.0f + 2.0f * (float)i + (float)s});
			many.push_back(stroke);
		}
		const std::vector<HandwritingStroke> fitted = SimplifyStrokes(many);
		size_t total = 0;
		for (const auto& stroke : fitted) total += stroke.size();
		check(fitted.size() == (size_t)kFixedLen && total == (size_t)kFixedLen,
			"more than 200 strokes is capped at 200 represented strokes");
		check(fitted.size() == 200 && many.size() == 250 && fitted.front()[0].y == many.front()[3].y &&
			fitted.back()[0].y == many.back()[3].y,
			"the stroke cap samples evenly across the whole drawing");
		const ModelSequence seq = BuildSequence(fitted);
		check(seq.length == kFixedLen && penUps(seq) == 200,
			"capped stroke sequence stays inside the model contract");
	}

	HandwritingEngine engine;
	std::wstring error;
	const std::wstring dir = ExeDirectory();
	const ULONGLONG start = GetTickCount64();
	const bool loaded = engine.Initialize(dir, &error);
	const ULONGLONG loadMs = GetTickCount64() - start;
	std::printf("engine=%s load_ms=%llu\n", loaded ? "ready" : "FAILED", (unsigned long long)loadMs);
	if (!loaded) std::printf("init_error=%s\n", ShapeText(error).c_str());
	check(loaded, "model, class index and pinyin initialize");
	if (loaded) {
		check(engine.PinyinFor(L"\u4eba") == L"r\u00e9n", "pinyin first reading");
		check(engine.PinyinFor(L"\u4e1c\u897f") == L"d\u014dng xi", "pinyin phrase");
		std::vector<HandwritingStroke> up;
		up.push_back({{40, 130}, {80, 130}, {130, 130}, {190, 130}});
		const ULONGLONG runStart = GetTickCount64();
		std::vector<HandwritingCandidate> cand = engine.Recognize(up, 5);
		const ULONGLONG runMs = GetTickCount64() - runStart;
		std::printf("sample=horizontal candidates=%zu inference_ms=%llu top=", cand.size(), (unsigned long long)runMs);
		for (size_t i = 0; i < cand.size(); ++i) std::printf("%s[%s %.2f]", i ? " | " : "", ShapeText(cand[i].text).c_str(), cand[i].score);
		std::printf("\n");
		check(cand.size() == 5, "single character returns requested candidates");
		check(cand.size() == 5 && cand[0].text == L"\u4e00", "horizontal line recognizes yi");
		check(cand.size() == 5 && cand[0].score >= cand[1].score && cand[1].score >= cand[2].score, "scores sorted");
		std::printf("candidate1_pinyin=%s\n", cand.empty() ? "" : ShapeText(cand[0].pinyin).c_str());

		std::vector<HandwritingStroke> two;
		two.push_back({{150, 90}, {170, 120}, {150, 160}, {100, 200}, {50, 230}});
		two.push_back({{150, 120}, {190, 160}, {230, 210}, {280, 240}});
		std::vector<HandwritingCandidate> cand2 = engine.Recognize(two, 8);
		std::printf("sample=ren candidates=%zu top=", cand2.size());
		for (size_t i = 0; i < cand2.size(); ++i) std::printf("%s[%s %.2f]", i ? " | " : "", ShapeText(cand2[i].text).c_str(), cand2[i].score);
		std::printf("\n");
		check(cand2.size() == 8, "two-stroke character returns 8 candidates");
		std::printf("ren_top=%s\n", cand2.empty() ? "" : ShapeText(cand2[0].text).c_str());

		// The full 26-stroke gesture must reach the exported graph (fixed
		// [1, 200, 5] input) and produce a normal candidate list.
		const std::vector<HandwritingStroke> many = makePlainStrokes(26, 40, 6.0f);
		const std::vector<HandwritingCandidate> cand3 = engine.Recognize(many, 8);
		std::printf("sample=26-stroke candidates=%zu top=", cand3.size());
		for (size_t i = 0; i < cand3.size(); ++i)
			std::printf("%s[%s %.2f]", i ? " | " : "", ShapeText(cand3[i].text).c_str(), cand3[i].score);
		std::printf("\n");
		check(cand3.size() == 8, "26-stroke gesture reaches the model and returns candidates");
	}
	std::printf("RESULT PASS=%d FAIL=%d\n", passed, failed);
	return failed == 0 ? 0 : 1;
}
} // namespace bamboo
