/**
 * @file clocktime.cpp
 * @brief Implementation of clocktime::format — the "DDD:HH:MM:SS[.mmm]" stamp.
 */

#include "clocktime.h"

#include <cmath>
#include <format>
#include <iterator>

#include "constants.h"
#include "saturate.h"

namespace clocktime {

std::string format(int baseDay, double baseTimeOffset, double elapsed, bool includeMilliseconds)
{
    double total = baseTimeOffset + elapsed;
    if (!std::isfinite(total))
    {
        total = 0.0;   // no time at all (an imported file's, say): the base day's midnight, not a cast of it
    }

    // The day is counted in double and made an int at the end, saturated: a time of 1e300 s is days no int holds,
    // and the cast of them was undefined.
    double day = static_cast<double>(baseDay) + std::trunc(total / TimeConstants::kSecondsPerDay);
    total = std::fmod(total, static_cast<double>(TimeConstants::kSecondsPerDay));
    if (total < 0.0)
    {
        total += TimeConstants::kSecondsPerDay;
        day -= 1.0;
        // A time so little before midnight that the sum rounds to the whole day is midnight, not 24:00:00 the day
        // before.
        if (total >= static_cast<double>(TimeConstants::kSecondsPerDay))
        {
            total = 0.0;
            day += 1.0;
        }
    }

    // The fraction first: one that rounds up to a whole second (.9995 or more) carries into the seconds, and on into
    // the minutes, hours and day, and does not print as ".1000". Every other stamp is as v2.14.2's was, tie for tie.
    int msec = 0;
    if (includeMilliseconds)
    {
        // NOLINTNEXTLINE(bugprone-incorrect-roundings): the fraction is not negative, and v2.14.2 rounded it this way
        msec = static_cast<int>((total - std::floor(total)) * 1000.0 + 0.5);
        if (msec >= 1000)
        {
            msec = 0;
            total = std::floor(total) + 1.0;
            if (total >= static_cast<double>(TimeConstants::kSecondsPerDay))
            {
                total -= static_cast<double>(TimeConstants::kSecondsPerDay);
                day += 1.0;
            }
        }
    }

    const int hours   = static_cast<int>(total) / TimeConstants::kSecondsPerHour;
    const int minutes = (static_cast<int>(total) % TimeConstants::kSecondsPerHour) / TimeConstants::kSecondsPerMinute;
    const int seconds = static_cast<int>(total) % TimeConstants::kSecondsPerMinute;

    std::string result = std::format("{:03}:{:02}:{:02}:{:02}", saturate::toInt(day), hours, minutes, seconds);

    if (includeMilliseconds)
    {
        result += std::format(".{:03}", msec);
    }
    return result;
}

void appendMilliseconds(std::string& out, int baseDay, std::int64_t milliseconds)
{
    constexpr std::int64_t kMsPerDay = std::int64_t{TimeConstants::kSecondsPerDay} * 1000;
    std::int64_t days = milliseconds / kMsPerDay;
    std::int64_t rest = milliseconds % kMsPerDay;
    if (rest < 0)
    {
        rest += kMsPerDay;
        days--;
    }
    // The day in 64 bits: as an int, a base day plus the days of a time far off overflowed.
    std::format_to(std::back_inserter(out), "{:03}:{:02}:{:02}:{:02}.{:03}", std::int64_t{baseDay} + days,
                   rest / 3'600'000, rest / 60'000 % 60, rest / 1000 % 60, rest % 1000);
}

std::string formatMilliseconds(int baseDay, std::int64_t milliseconds)
{
    std::string text;
    appendMilliseconds(text, baseDay, milliseconds);
    return text;
}

} // namespace clocktime
