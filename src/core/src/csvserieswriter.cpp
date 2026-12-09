/**
 * @file csvserieswriter.cpp
 * @brief Implementation of CsvSeriesWriter — writes the app's CSV export. Matched pair with
 *        CsvSeriesParser.
 */

#include "csvserieswriter.h"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <limits>
#include <span>
#include <vector>

#include "clocktime.h"
#include "seriescolumnschema.h"
#include "textformat.h"

namespace {

/// One sample, placed on the time grid: milliseconds after midnight of the base day.
struct Cell
{
    std::int64_t ms;
    int column;
    double value;
};

/// The slowest sample period the export snaps a column to; a column slower than this is written to the millisecond.
constexpr std::int64_t kLongestPeriodMs = 100'000;

/// How far from exactly halfway between two slots, as a share of a period, a time still counts as halfway, and goes
/// the way halfway goes (up, away from zero). A column's times are made by adding its period over and over, so a time
/// that is exactly halfway in the recording is halfway only to within the noise of those sums (about 1e-8 of a
/// millisecond a sample, more over a long run): without this, such a column's samples fell to either side of the
/// halfway point by chance, two to one slot and none to the next, and the second of the two won. A time less than this
/// from halfway is rounded as halfway is; the width is far above the noise and far below any difference between two
/// real times (a millisecond is 0.01 of a 100 ms period).
constexpr double kTieTolerance = 1e-4;

/// A column's sample period in whole milliseconds: the median gap between its successive distinct times, snapped to
/// the nearest of 1, 2, 5, 10, 20, 50 ... ms (nearest on a log scale, so 0.96 s and 1.04 s are both 1 s), at least
/// 1 ms and at most `kLongestPeriodMs`. A column with no steady rate to read gets 1 ms, the grid that moves a time the
/// least: one with fewer than three distinct times, or fewer than two thirds of whose gaps lie within half a median of
/// the median, or whose median gap is longer than `kLongestPeriodMs`.
std::int64_t samplePeriodMs(std::span<const double> xs)
{
    std::vector<double> times;
    times.reserve(xs.size());
    for (const double x : xs)
    {
        if (std::isfinite(x))
        {
            times.push_back(x);
        }
    }
    if (!std::is_sorted(times.begin(), times.end()))
    {
        std::sort(times.begin(), times.end());
    }
    std::vector<double> gaps;
    gaps.reserve(times.size());
    for (std::size_t i = 1; i < times.size(); ++i)
    {
        if (times[i] > times[i - 1])
        {
            gaps.push_back(times[i] - times[i - 1]);
        }
    }
    if (gaps.size() < 2)
    {
        return 1;
    }
    const auto middle = gaps.begin() + static_cast<std::ptrdiff_t>(gaps.size() / 2);
    std::nth_element(gaps.begin(), middle, gaps.end());
    const double median = *middle;
    const auto steady = std::count_if(gaps.begin(), gaps.end(),
                                      [median](double g) { return g >= 0.5 * median && g <= 1.5 * median; });
    if (static_cast<std::size_t>(steady) * 3 < gaps.size() * 2)
    {
        return 1;
    }
    const double medianMs = median * 1000.0;
    if (medianMs > static_cast<double>(kLongestPeriodMs))
    {
        return 1;
    }

    std::int64_t best = 1;
    double bestDistance = std::numeric_limits<double>::infinity();
    for (std::int64_t decade = 1; decade <= kLongestPeriodMs; decade *= 10)
    {
        for (const std::int64_t step : { 1, 2, 5 })
        {
            const std::int64_t period = decade * step;
            if (period > kLongestPeriodMs)
            {
                continue;
            }
            const double distance = std::fabs(std::log(medianMs / static_cast<double>(period)));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = period;
            }
        }
    }
    return best;
}

/// @p timeMs (milliseconds after midnight of the base day) moved to the nearest multiple of @p periodMs, halves away
/// from zero, by adding or subtracting a half and truncating - as v2.14's export rounded to the millisecond, so with a
/// period of 1 even the values where that differs from `std::round` agree: -62.5 ms is -63, not -62.
std::int64_t onGrid(double timeMs, std::int64_t periodMs)
{
    const double periods = timeMs / static_cast<double>(periodMs);
    // NOLINTNEXTLINE(bugprone-incorrect-roundings): half away from zero, as v2.14.2 wrote it
    const std::int64_t whole = periods >= 0.0 ? static_cast<std::int64_t>(periods + 0.5 + kTieTolerance)
                                              : static_cast<std::int64_t>(periods - 0.5 - kTieTolerance);
    return whole * periodMs;
}

} // namespace

bool CsvSeriesWriter::write(const std::filesystem::path& path, std::span<const CsvColumn> columns,
                            const CsvTimeBase& base)
{
    if (columns.empty())
    {
        return false;
    }

    std::ofstream file(path, std::ios::binary | std::ios::trunc);
    if (!file)
    {
        return false;
    }

    constexpr const char* kLineEnd = "\r\n";

    // Header. Frame-sync series names are stored bare (no metric suffix) for the plot legend;
    // SeriesColumnSchema::columnHeader() qualifies them so the CSV columns are self-describing (a
    // stream's lock and missed-frames series share the same bare name and would otherwise export as
    // two identical headers) and stays the inverse of the import parser.
    std::string out = SeriesColumnSchema::kTimeHeader;
    for (const CsvColumn& c : columns)
    {
        out += ',';
        out += SeriesColumnSchema::columnHeader(c.metricType, c.name, c.sourceId);
    }
    out += kLineEnd;

    // Every sample goes on its column's own time grid (its sample period, on the clock: a 1 s column on whole
    // seconds, a 100 ms one on tenths), and there is one line per distinct time on a grid. Columns that sample at
    // the same rate share their rows, however far apart their samples fell within a period, and of a column's
    // samples in one slot the last given wins.
    struct Cursor
    {
        std::span<const double> xs;
        std::span<const double> ys;
        std::int64_t period;
        std::size_t at;
        std::int64_t ms;   ///< The slot of sample `at`, while there is one.
    };
    const auto slotOf = [&base](const Cursor& c, std::size_t j) {
        return onGrid((base.baseTimeOffset + c.xs[j]) * 1000.0, c.period);
    };
    std::vector<Cursor> cursors;
    cursors.reserve(columns.size());
    std::size_t total = 0;
    bool inTimeOrder = true;
    for (const CsvColumn& c : columns)
    {
        const std::size_t n = std::min(c.xValues.size(), c.yValues.size());
        Cursor cursor{c.xValues.first(n), c.yValues.first(n), samplePeriodMs(c.xValues.first(n)), 0, 0};
        // A column whose slots never step back can be written as it is read. One time that is not a number, or one
        // step back, and the whole export is sorted instead (below).
        std::int64_t before = std::numeric_limits<std::int64_t>::min();
        for (std::size_t j = 0; inTimeOrder && j < n; ++j)
        {
            if (!std::isfinite(cursor.xs[j]))
            {
                inTimeOrder = false;
                break;
            }
            const std::int64_t slot = slotOf(cursor, j);
            inTimeOrder = slot >= before;
            before = slot;
        }
        if (n > 0)
        {
            cursor.ms = slotOf(cursor, 0);
        }
        total += n;
        cursors.push_back(cursor);
    }

    int column = 0;
    const auto beginRow = [&](std::int64_t ms) {
        clocktime::appendMilliseconds(out, base.baseDay, ms);
        column = 0;
    };
    const auto cell = [&](int col, double value) {
        for (; column < col; ++column)
        {
            out += ',';
        }
        out += ',';
        textformat::appendFixed(out, value, 6);
        ++column;
    };
    const auto endRow = [&] {
        for (; column < static_cast<int>(columns.size()); ++column)
        {
            out += ',';
        }
        out += kLineEnd;

        if (out.size() > (1u << 20))
        {
            file.write(out.data(), static_cast<std::streamsize>(out.size()));
            out.clear();
        }
    };

    if (inTimeOrder)
    {
        // Each row is the earliest slot any column still has a sample in, and every column's last sample in it.
        // Nothing is gathered first: a long export held every sample three words wide, and sorted them all.
        while (true)
        {
            bool any = false;
            std::int64_t ms = 0;
            for (const Cursor& c : cursors)
            {
                if (c.at < c.xs.size() && (!any || c.ms < ms))
                {
                    ms = c.ms;
                    any = true;
                }
            }
            if (!any)
            {
                break;
            }
            beginRow(ms);
            for (std::size_t i = 0; i < cursors.size(); ++i)
            {
                Cursor& c = cursors[i];
                if (c.at >= c.xs.size() || c.ms != ms)
                {
                    continue;
                }
                std::size_t next = c.at + 1;
                std::int64_t nextMs = 0;
                while (next < c.xs.size() && (nextMs = slotOf(c, next)) == ms)
                {
                    ++next;
                }
                cell(static_cast<int>(i), c.ys[next - 1]);
                c.at = next;
                c.ms = nextMs;
            }
            endRow();
        }
    }
    else
    {
        // In column order and then sample order, so that a stable sort leaves a column's samples in one slot in the
        // order they were given.
        std::vector<Cell> cells;
        cells.reserve(total);
        for (std::size_t i = 0; i < cursors.size(); ++i)
        {
            const Cursor& c = cursors[i];
            for (std::size_t j = 0; j < c.xs.size(); ++j)
            {
                cells.push_back({slotOf(c, j), static_cast<int>(i), c.ys[j]});
            }
        }
        std::stable_sort(cells.begin(), cells.end(), [](const Cell& a, const Cell& b) {
            return a.ms != b.ms ? a.ms < b.ms : a.column < b.column;
        });

        std::size_t at = 0;
        while (at < cells.size())
        {
            const std::int64_t ms = cells[at].ms;
            beginRow(ms);
            while (at < cells.size() && cells[at].ms == ms)
            {
                // The last sample this column has in the millisecond.
                const int col = cells[at].column;
                std::size_t last = at;
                while (last + 1 < cells.size() && cells[last + 1].ms == ms && cells[last + 1].column == col)
                {
                    ++last;
                }
                cell(col, cells[last].value);
                at = last + 1;
            }
            endRow();
        }
    }

    file.write(out.data(), static_cast<std::streamsize>(out.size()));
    file.flush();
    return static_cast<bool>(file);
}
