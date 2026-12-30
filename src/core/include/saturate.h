/**
 * @file saturate.h
 * @brief A double as an integer when it may be anything: a file's number, a view's width, a time far off.
 *
 * `static_cast<int>(x)` is undefined when the truncated @c x does not fit, and for a NaN. MSVC x64 gives a wrong
 * number there (INT_MIN), other compilers what they like. These give the nearest value the type holds, and 0 for a
 * NaN, and the same number as the cast everywhere the cast was defined.
 */

#ifndef SATURATE_H
#define SATURATE_H

#include <cstdint>
#include <limits>

namespace saturate {

/// @p value truncated toward zero as an int; the nearest int when it is past one, 0 for a NaN.
constexpr int toInt(double value) noexcept
{
    if (value != value)
    {
        return 0;
    }
    if (value <= static_cast<double>(std::numeric_limits<int>::min()))
    {
        return std::numeric_limits<int>::min();
    }
    if (value >= static_cast<double>(std::numeric_limits<int>::max()))
    {
        return std::numeric_limits<int>::max();
    }
    return static_cast<int>(value);
}

/// @p value truncated toward zero as a 64-bit integer; the nearest one when it is past one, 0 for a NaN.
constexpr std::int64_t toInt64(double value) noexcept
{
    // 2^63 as a double: INT64_MAX itself has no double, and rounds up to this.
    constexpr double kTwoTo63 = 9223372036854775808.0;
    if (value != value)
    {
        return 0;
    }
    if (value <= -kTwoTo63)
    {
        return std::numeric_limits<std::int64_t>::min();
    }
    if (value >= kTwoTo63)
    {
        return std::numeric_limits<std::int64_t>::max();
    }
    return static_cast<std::int64_t>(value);
}

} // namespace saturate

#endif // SATURATE_H
