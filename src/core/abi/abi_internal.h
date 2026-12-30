/**
 * @file abi_internal.h
 * @brief What the files behind tmdq_abi.h share: the per-thread error, the exception guard, and the
 *        reading and writing of versioned structs. Not part of the ABI.
 */

#ifndef TMDQ_ABI_INTERNAL_H
#define TMDQ_ABI_INTERNAL_H

#include <algorithm>
#include <cstddef>
#include <cstring>
#include <exception>
#include <filesystem>
#include <string>

#include "metrictype.h"
#include "textfile.h"
#include "tmdq_abi.h"

namespace tmdq {

/// The size of tmdq_callbacks as first released: what a run or an extraction accepts from a host.
inline constexpr std::size_t kCallbacksMinimum = sizeof(tmdq_callbacks);

// The core's MetricType is numbered as the ABI's.
static_assert(static_cast<int>(MetricType::SNR) == TMDQ_METRIC_SNR);
static_assert(static_cast<int>(MetricType::FrameSyncLock) == TMDQ_METRIC_FRAME_SYNC_LOCK);
static_assert(static_cast<int>(MetricType::AccumulatedMissedFrames) == TMDQ_METRIC_ACCUMULATED_MISSED_FRAMES);
static_assert(static_cast<int>(MetricType::Bep) == TMDQ_METRIC_BEP);
static_assert(static_cast<int>(MetricType::AccumulatedBitErrors) == TMDQ_METRIC_ACCUMULATED_BIT_ERRORS);
static_assert(static_cast<int>(MetricType::BitErrorRate) == TMDQ_METRIC_BIT_ERROR_RATE);
static_assert(static_cast<int>(MetricType::CountedBitErrors) == TMDQ_METRIC_COUNTED_BIT_ERRORS);

/// A wire metric as the core's, or false for a number that is none.
inline bool toMetricType(int32_t value, MetricType& out)
{
    switch (value)
    {
        case TMDQ_METRIC_SNR:                       out = MetricType::SNR; return true;
        case TMDQ_METRIC_FRAME_SYNC_LOCK:           out = MetricType::FrameSyncLock; return true;
        case TMDQ_METRIC_ACCUMULATED_MISSED_FRAMES: out = MetricType::AccumulatedMissedFrames; return true;
        case TMDQ_METRIC_BEP:                       out = MetricType::Bep; return true;
        case TMDQ_METRIC_ACCUMULATED_BIT_ERRORS:    out = MetricType::AccumulatedBitErrors; return true;
        case TMDQ_METRIC_BIT_ERROR_RATE:            out = MetricType::BitErrorRate; return true;
        case TMDQ_METRIC_COUNTED_BIT_ERRORS:        out = MetricType::CountedBitErrors; return true;
        default:                                    return false;
    }
}

/// Records the calling thread's last error (what tmdq_last_error returns) / clears it. Neither throws: a failure's
/// reason is recorded on the way out of an `extern "C"` call, and with no memory left for it the reason is dropped.
void setError(const std::string& message) noexcept;
void clearError() noexcept;
/// setError() of the four parts joined, built inside its own guard: what a catch handler calls, where a string put
/// together in the handler could throw a second time and leave the export.
void setErrorOf(const char* first, const char* second, const char* third, const char* fourth) noexcept;

/// How a call fails: @p message as the last error, and @p status to return.
inline int32_t fail(int32_t status, const std::string& message) noexcept
{
    setError(message);
    return status;
}

/// The same for a literal, which is most of them: no string is made of it in the caller, outside any guard.
inline int32_t fail(int32_t status, const char* message) noexcept
{
    setErrorOf(message, "", "", "");
    return status;
}

/// How a call that hands back a handle begins: the last error cleared, and @p out checked and set to NULL, so
/// that a failure leaves the host nothing to free. @return false, with the last error set, for a NULL @p out.
template <typename T>
bool beginHandleOut(T** out)
{
    clearError();
    if (!out)
    {
        setError("null output");
        return false;
    }
    *out = nullptr;
    return true;
}

/// Runs @p body, which returns a tmdq_status, and turns anything it throws into TMDQ_ERR_INTERNAL with
/// the reason as the last error: unwinding across a C ABI into managed code is undefined, and a crash
/// there would be blamed on P/Invoke. @p what names the call for the message.
template <typename Body>
int32_t guarded(const char* what, Body&& body)
{
    try
    {
        return body();
    }
    catch (const std::exception& e)
    {
        setErrorOf("exception in ", what, ": ", e.what());
    }
    catch (...)
    {
        setErrorOf("unknown exception in ", what, "", "");
    }
    return TMDQ_ERR_INTERNAL;
}

/// @p text as a string; a NULL pointer reads as empty.
inline std::string textOf(const char* text) { return text ? std::string(text) : std::string(); }

/// Writes @p text into the caller's @p buffer, snprintf-style: returns its length (not counting the NUL), and
/// a buffer that is too small gets a truncated, terminated copy. A NULL buffer with a capacity of zero just
/// measures. @return -1 if the buffer and capacity do not make sense.
inline int32_t copyText(const std::string& text, char* buffer, int32_t capacity)
{
    if (capacity < 0 || (capacity > 0 && !buffer))
    {
        return -1;
    }
    if (capacity > 0)
    {
        const std::size_t room = static_cast<std::size_t>(capacity) - 1;
        const std::size_t count = std::min(room, text.size());
        std::memcpy(buffer, text.data(), count);
        buffer[count] = '\0';
    }
    return static_cast<int32_t>(text.size());
}

/// A path from UTF-8 text by the standard's UTF-8 conversion, not the process code page's: the core's own
/// (`textfile::pathFromUtf8`), with a NULL read as empty.
inline std::filesystem::path pathFromUtf8(const char* utf8)
{
    return textfile::pathFromUtf8(utf8 ? std::string(utf8) : std::string());
}

/// Copies a struct the host filled in. The host may have been built against an older revision, so only
/// the first @p in->struct_size bytes are read; the rest of @p out keeps its defaults. @return false if
/// @p in is NULL or its struct_size is below @p minimum (the size of the struct as first released).
template <typename T>
bool readStruct(const T* in, std::size_t minimum, T& out)
{
    if (!in || in->struct_size < minimum)
    {
        return false;
    }
    const std::size_t known = std::min<std::size_t>(in->struct_size, sizeof(T));
    std::memcpy(&out, in, known);
    out.struct_size = static_cast<uint32_t>(sizeof(T));
    return true;
}

/// Writes @p value into a struct the host owns, no further than the host's own struct_size. @return
/// false if @p out is NULL or its struct_size is below @p minimum.
template <typename T>
bool writeStruct(const T& value, std::size_t minimum, T* out)
{
    if (!out || out->struct_size < minimum)
    {
        return false;
    }
    const std::size_t host = std::min<std::size_t>(out->struct_size, sizeof(T));
    T copy = value;
    copy.struct_size = static_cast<uint32_t>(host);
    std::memcpy(out, &copy, host);
    return true;
}

/// writeStruct as every getter ends: TMDQ_OK, or the one last error and TMDQ_ERR_BADARG for a NULL output or a
/// struct_size below @p minimum.
template <typename T>
int32_t writeOut(const T& value, std::size_t minimum, T* out)
{
    if (writeStruct(value, minimum, out))
    {
        return TMDQ_OK;
    }
    return fail(TMDQ_ERR_BADARG, "null output or a struct_size that is too small");
}

/// True when @p index names one of @p size items: a negative index wraps to a huge size_t, so one comparison refuses
/// both ends.
inline bool inRange(int32_t index, std::size_t size) { return static_cast<std::size_t>(index) < size; }

/// The host's callbacks into @p out: none given is fine, one with a struct_size that is too small is not.
inline bool readCallbacks(const tmdq_callbacks* in, tmdq_callbacks& out)
{
    return !in || readStruct(in, kCallbacksMinimum, out);
}

/// True, with @p message as the last error, when the calling thread is inside one of @p handle's own callbacks: a
/// wait or a free from there would join the caller, or a thread that is waiting for the callback to return.
template <typename Handle>
bool refusedFromOwnCallback(const Handle* handle, const char* message)
{
    if (handle && handle->events && handle->events->delivering())
    {
        setError(message);
        return true;
    }
    return false;
}

} // namespace tmdq

#endif // TMDQ_ABI_INTERNAL_H
