// What the fuzz targets share (fuzz_targets.cpp holds the table of them and libFuzzer's entry points).

#ifndef FUZZ_SUPPORT_H
#define FUZZ_SUPPORT_H

#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <span>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

#include "tmdq_abi.h"

namespace fuzz {

/// Reads the input as a stream of bytes; past its end, every byte is 0.
class ByteReader
{
public:
    explicit ByteReader(std::vector<std::uint8_t> bytes) : m_bytes(std::move(bytes)) {}
    std::uint8_t u8() { return m_at < m_bytes.size() ? m_bytes[m_at++] : 0; }
    std::uint16_t u16() { const std::uint16_t lo = u8(); return static_cast<std::uint16_t>(lo | (u8() << 8)); }
    std::uint32_t u32() { const std::uint32_t lo = u16(); return lo | (static_cast<std::uint32_t>(u16()) << 16); }
    double f64()
    {
        std::uint64_t bits = u32();
        bits |= static_cast<std::uint64_t>(u32()) << 32;
        double d = 0.0;
        std::memcpy(&d, &bits, sizeof d);
        return d;
    }
    [[nodiscard]] bool atEnd() const { return m_at >= m_bytes.size(); }

private:
    std::vector<std::uint8_t> m_bytes;
    std::size_t m_at = 0;
};

/// A broken promise: the run stops here, so libFuzzer keeps the input.
inline void require(bool kept)
{
    if (!kept)
    {
        std::abort();
    }
}

inline std::vector<std::uint8_t> bytesOf(const std::filesystem::path& file)
{
    std::ifstream in(file, std::ios::binary);
    return {std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>()};
}

/// The settings a recording is processed with, in the input itself: its last kSettingsBytes bytes, when the four after
/// them are "TMDQ". They are cut off @p file, so what is left is the recording. An input without them (every seed
/// from before there were any) is all recording, and its settings read as zeros, which each target takes as the ones it
/// always had.
inline constexpr std::size_t      kSettingsBytes = 64;
inline constexpr std::string_view kSettingsMark  = "TMDQ";

inline ByteReader takeSettings(const std::filesystem::path& file)
{
    const std::vector<std::uint8_t> bytes = bytesOf(file);
    constexpr std::size_t kMark = kSettingsMark.size();
    constexpr std::size_t kTail = kSettingsBytes + kMark;
    if (bytes.size() < kTail ||
        std::memcmp(bytes.data() + bytes.size() - kMark, kSettingsMark.data(), kMark) != 0)
    {
        return ByteReader({});
    }
    const std::size_t recording = bytes.size() - kTail;
    std::filesystem::resize_file(file, recording);
    const auto from = bytes.begin() + static_cast<std::ptrdiff_t>(recording);
    return ByteReader({from, from + static_cast<std::ptrdiff_t>(kSettingsBytes)});
}

/// A path as UTF-8 text, the form the C ABI takes it in.
inline std::string utf8Of(const std::filesystem::path& path)
{
    const std::u8string text = path.generic_u8string();
    return {text.begin(), text.end()};
}

// fuzz_abi.cpp: the targets that go through the C ABI, as the application does.
void fuzzRun(const std::filesystem::path& file);
void fuzzChart(std::span<const std::uint8_t> bytes);
void fuzzClock(std::span<const std::uint8_t> bytes);

// fuzz_abi.cpp: the C ABI over a file a target has just read with the core, so that what the ABI adds to the
// core's reader (its checks, its handles, the views it hands out) is reached by the same inputs.
void abiSettingsFiles(const std::filesystem::path& file);
void abiOpen(const std::filesystem::path& file);
/// tmdq_csv_write of the columns the core's writer wrote as @p written: the same bytes.
void abiCsvWrite(const std::vector<tmdq_csv_column>& columns, std::int32_t base_day, double base_time_offset,
                 const std::filesystem::path& written);
void abiCalibration(const tmdq_calibration_request& request);
void abiStrip(const tmdq_strip_request& request, int cancel_after);

} // namespace fuzz

#endif // FUZZ_SUPPORT_H
