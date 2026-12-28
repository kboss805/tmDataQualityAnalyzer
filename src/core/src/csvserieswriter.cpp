/**
 * @file csvserieswriter.cpp
 * @brief Implementation of CsvSeriesWriter — writes the app's CSV export. Matched pair with
 *        CsvSeriesParser.
 */

#include "csvserieswriter.h"

#include <algorithm>
#include <cerrno>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <limits>
#include <span>
#include <string>
#include <utility>
#include <vector>

#include "clocktime.h"
#include "dqe.h"
#include "seriescolumnschema.h"
#include "textfile.h"
#include "textformat.h"
#include "textparse.h"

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

/// @p header added to @p out as one field of the header line: as it is, or in double quotes (each quote in it
/// doubled, as RFC 4180 has it) when it holds a comma or a quote, which would split it or open a quote, or starts or
/// ends with whitespace, which the importer trims from a field that is not quoted. A name a stream or channel takes
/// from TMATS or the user may hold any of these. A line break cannot be quoted: the importer reads the file a line at
/// a time.
void appendHeaderField(std::string& out, const std::string& header)
{
    const bool quote = header.find_first_of(",\"") != std::string::npos ||
                       (!header.empty() && (textparse::isAsciiSpace(header.front()) ||
                                            textparse::isAsciiSpace(header.back())));
    if (!quote)
    {
        out += header;
        return;
    }
    out += '"';
    for (const char ch : header)
    {
        if (ch == '"')
        {
            out += '"';
        }
        out += ch;
    }
    out += '"';
}

/// @p timeMs on the clock to the millisecond, then to the nearest multiple of @p periodMs: where a sample is written.
/// The millisecond comes first because it is all the file keeps, so a column read back is placed again from the very
/// times its period was chosen on (samplePeriodMs).
std::int64_t slotMs(double timeMs, std::int64_t periodMs)
{
    return onGrid(static_cast<double>(onGrid(timeMs, 1)), periodMs);
}

/// The period the median gap between successive distinct times of @p ms (milliseconds, sorted in place and made
/// distinct) reads as, snapped to the nearest of 1, 2, 5, 10, 20, 50 ... ms (nearest on a log scale, so 0.96 s and
/// 1.04 s are both 1 s), at most `kLongestPeriodMs`; 1 ms when there is no steady rate to read: fewer than three
/// distinct times, fewer than two thirds of the gaps within half a median of the median, or a median gap longer than
/// `kLongestPeriodMs`. The gaps are whole milliseconds, so the reading is exact.
std::int64_t periodOf(std::vector<std::int64_t>& ms)
{
    std::sort(ms.begin(), ms.end());
    ms.erase(std::unique(ms.begin(), ms.end()), ms.end());
    if (ms.size() < 3)
    {
        return 1;
    }
    std::vector<std::int64_t> gaps(ms.size() - 1);
    for (std::size_t i = 1; i < ms.size(); ++i)
    {
        gaps[i - 1] = ms[i] - ms[i - 1];
    }
    const auto middle = gaps.begin() + static_cast<std::ptrdiff_t>(gaps.size() / 2);
    std::nth_element(gaps.begin(), middle, gaps.end());
    const std::int64_t median = *middle;
    const auto steady = std::count_if(gaps.begin(), gaps.end(),
                                      [median](std::int64_t g) { return 2 * g >= median && 2 * g <= 3 * median; });
    if (static_cast<std::size_t>(steady) * 3 < gaps.size() * 2 || median > kLongestPeriodMs)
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
            const double distance =
                std::fabs(std::log(static_cast<double>(median) / static_cast<double>(period)));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = period;
            }
        }
    }
    return best;
}

/// A column's sample period in whole milliseconds: what its times, to the millisecond on the clock (@p baseOffset
/// seconds after midnight, then @p xs), read as (periodOf), if the column put on that period's grid reads as the same
/// period again; otherwise 1 ms. The second rule makes an export read back and exported again the same bytes: the
/// times read back are the grid's, and they read as the period that put them there. A period that does not survive
/// its own grid (a 3 ms median snaps to 2 ms, whose slots then sit 4 ms apart, which snaps to 5 ms) would move the
/// column again on each export. 1 ms always survives: it is the grid the times were read on.
std::int64_t samplePeriodMs(std::span<const double> xs, double baseOffset)
{
    std::vector<std::int64_t> ms;
    ms.reserve(xs.size());
    for (const double x : xs)
    {
        if (std::isfinite(x))
        {
            ms.push_back(onGrid((baseOffset + x) * 1000.0, 1));
        }
    }
    const std::int64_t period = periodOf(ms);
    if (period == 1)
    {
        return 1;
    }
    for (std::int64_t& t : ms)
    {
        t = onGrid(static_cast<double>(t), period);
    }
    return periodOf(ms) == period ? period : 1;
}


} // namespace

bool CsvSeriesWriter::write(const std::filesystem::path& path, std::span<const CsvColumn> columns,
                            const CsvTimeBase& base, std::string* reason)
{
    const auto because = [reason](std::string why) {
        if (reason)
        {
            *reason = std::move(why);
        }
        return false;
    };
    if (columns.empty())
    {
        return because("there is nothing to write");
    }

    errno = 0;
    std::ofstream file(path, std::ios::binary | std::ios::trunc);
    if (!file)
    {
        return because("the file could not be created: " + textfile::lastFileError());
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
        appendHeaderField(out, SeriesColumnSchema::columnHeader(c.metricType, c.name, c.sourceId));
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
        return slotMs((base.baseTimeOffset + c.xs[j]) * 1000.0, c.period);
    };
    std::vector<Cursor> cursors;
    cursors.reserve(columns.size());
    std::size_t total = 0;
    bool inTimeOrder = true;
    for (const CsvColumn& c : columns)
    {
        const std::size_t n = std::min(c.xValues.size(), c.yValues.size());
        const std::int64_t period = samplePeriodMs(c.xValues.first(n), base.baseTimeOffset);
        Cursor cursor{c.xValues.first(n), c.yValues.first(n), period, 0, 0};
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
        // An error rate's column holds the rate, which the series holds as its axis position, in scientific notation:
        // six places would write 1e-8 as 0.000000.
        if (isErrorRate(columns[static_cast<std::size_t>(col)].metricType))
        {
            textformat::appendScientific(out, dqe::bepFromAxis(value), 6);
        }
        else
        {
            textformat::appendFixed(out, value, 6);
        }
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
    return file ? true : because("the file could not be fully written: " + textfile::lastFileError());
}
