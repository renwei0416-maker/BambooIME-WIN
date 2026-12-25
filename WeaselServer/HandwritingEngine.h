#pragma once

#include <memory>
#include <string>
#include <vector>

namespace bamboo
{
struct HandwritingPoint
{
	float x = 0.0f;
	float y = 0.0f;
};

using HandwritingStroke = std::vector<HandwritingPoint>;

struct HandwritingCandidate
{
	std::wstring text;
	std::wstring pinyin;
	float score = 0.0f;
};

struct HandwritingPrefs
{
	int recognitionDelayMs = 700;
	int candidateCount = 8;
	bool showPinyin = true;
	int penWidth = 3;
};

// The display options live in <user data>\bamboo-handwriting.ini (the current
// profile directory, beside bamboo-statusbar.ini).  The settings program writes
// the file atomically; reading it for each popup keeps the server independent
// from any settings-channel plumbing.  `configDir` overrides the default
// install-directory lookup used by the standalone test.
HandwritingPrefs LoadHandwritingPrefs(
	const std::wstring& installDir, const std::wstring& configDir = std::wstring());

class HandwritingEngine
{
public:
	HandwritingEngine();
	~HandwritingEngine();

	HandwritingEngine(const HandwritingEngine&) = delete;
	HandwritingEngine& operator=(const HandwritingEngine&) = delete;

	// Loads the bundled model, class index and pinyin table from installDir.
	// The caller may retry after a failure.
	bool Initialize(const std::wstring& installDir, std::wstring* error = nullptr);
	void Release();
	bool IsReady() const;

	// Coordinates are canvas pixels.  The Android preprocessing recipe is
	// mirrored exactly, including its 200-point / 5-feature model contract.
	std::vector<HandwritingCandidate> Recognize(const std::vector<HandwritingStroke>& strokes, int topK);

	std::wstring PinyinFor(const std::wstring& text) const;

	// Builds the multi-segment word list in segment order, with a hard cap.
	// Exposed for the isolated self-test and used by the panel too.
	static std::vector<std::wstring> CombineCandidates(
		const std::vector<std::vector<std::wstring>>& segments, int cap);

private:
	struct Impl;
	std::unique_ptr<Impl> m_impl;
};

// Handles `/handwriting-engine-selftest` (also `/handwriting-selftest` when
// called directly).  Prints one `[PASS]` / `[FAIL]` line per engine check and
// a final `RESULT` line.  Returns -1 when argv is not this command, otherwise
// a process exit code.  Safe to call before the tray is created.
int RunHandwritingCommand(const std::wstring& commandLine);
} // namespace bamboo
