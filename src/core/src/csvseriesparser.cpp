/**
 * @file csvseriesparser.cpp
 * @brief Implementation of CsvSeriesParser — reads the app's CSV export back into series.
 *        Matched pair with CsvSeriesWriter.
 */

#include "csvseriesparser.h"

#include <algorithm>
#include <cmath>
#include <map>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "constants.h"
#include "dqe.h"
#include "linesource.h"
#include "seriescolumnschema.h"
#include "seriesrange.h"
#include "textparse.h"

using csvlines::LineSource;
using csvlines::splitKeepEmpty;

namespace {

/// The header line's fields, as `CsvSeriesWriter` writes them: a field in double quotes is its text as it is, a doubled
/// quote in it one quote (RFC 4180), and anything after its closing quote up to the comma is kept with it, less any
/// whitespace that ends the field; any other
/// field is its text trimmed of ASCII whitespace, as every field was before names were quoted. A quote that is never
/// closed runs to the end of the line. Only the header is read this way: a data row holds numbers.
std::vector<std::string> headerFields(std::string_view line)
{
    std::vector<std::string> fields;
    std::size_t at = 0;
    while (true)
    {
        std::size_t start = at;
        while (start < line.size() && textparse::isAsciiSpace(line[start]))
        {
            ++start;
        }
        if (start < line.size() && line[start] == '"')
        {
            std::string text;
            std::size_t i = start + 1;
            for (; i < line.size(); ++i)
            {
                if (line[i] == '"')
                {
                    if (i + 1 < line.size() && line[i + 1] == '"')
                    {
                        text += '"';
                        ++i;
                        continue;
                    }
                    ++i;
                    break;
                }
                text += line[i];
            }
            const std::size_t comma = std::min(line.find(',', i), line.size());
            std::size_t end = comma;
            while (end > i && textparse::isAsciiSpace(line[end - 1]))
            {
                --end;
            }
            text += line.substr(i, end - i);
            fields.push_back(std::move(text));
            at = comma;
        }
        else
        {
            const std::size_t comma = std::min(line.find(',', at), line.size());
            fields.emplace_back(textparse::trimmedView(line.substr(at, comma - at)));
            at = comma;
        }
        if (at >= line.size())
        {
            return fields;
        }
        ++at;   // past the comma: a line that ends in one has an empty last field
    }
}

}  // namespace

CsvParseResult CsvSeriesParser::parse(const std::filesystem::path& path)
{
    CsvParseResult result;

    LineSource source(path);
    if (!source.isOpen())
    {
        return result;
    }

    // Parse header line: "Time (DOY:HH:MM:SS.mmm),series1,series2,..."
    std::string header_line;
    if (!source.next(header_line) || header_line.empty())
    {
        return result;
    }

    const std::vector<std::string> columns = headerFields(header_line);
    // Need the time column plus at least one series column, and no more columns than a file of series has.
    if (columns.size() < 2 || columns.size() > csvlines::kMaxColumns)
    {
        return result;
    }
    // Reject anything that isn't this app's export format (e.g. the legacy "Day,Time,..." layout), so
    // an unrecognized file fails cleanly rather than being mis-parsed into garbage series.
    if (columns[0] != SeriesColumnSchema::kTimeHeader)
    {
        return result;
    }

    // Build series list from columns 1..N (skip the time column).
    const int param_count = static_cast<int>(columns.size() - 1);
    std::vector<CsvSeries> series(static_cast<std::size_t>(param_count));

    // Count channels per (source, stream, receiver) for the channel index (SNR series only) - mirrors
    // the per-stream counting in buildStreamSeries (seriesbuilder.cpp), so multiple SNR streams that reuse
    // receiver numbers don't accumulate channel indices across the whole file. Keyed
    // [sourceId][streamOrder][receiverIndex]: a multi-source export can have two different sources
    // reuse the same streamOrder, so sourceId must be part of the key or their channel indices would
    // incorrectly accumulate together on import.
    std::map<int, std::map<int, std::map<int, int>>> stream_receiver_channel_count;

    for (int i = 0; i < param_count; ++i)
    {
        CsvSeries& s = series[static_cast<std::size_t>(i)];
        // Column identity (metric type, name, stream label/order, source, receiver) comes from the
        // shared schema - the exact inverse of the column headers CsvSeriesWriter writes.
        const SeriesColumnSchema::ParsedColumn col =
            SeriesColumnSchema::parseColumnHeader(
                SeriesColumnSchema::fromFormulaText(columns[static_cast<std::size_t>(i) + 1]));
        s.name          = col.name;
        s.streamLabel   = col.streamLabel;
        s.metricType    = col.metricType;
        s.streamOrder   = col.streamOrder;
        s.receiverIndex = col.receiverIndex;
        s.sourceId      = col.sourceId;

        // channelIndex is a per-(source, stream, receiver) running count assigned here as columns are
        // walked left to right (SNR series only).
        if (s.metricType == MetricType::SNR)
        {
            std::map<int, int>& receiver_channel_count = stream_receiver_channel_count[s.sourceId][s.streamOrder];
            int& count = receiver_channel_count[s.receiverIndex];
            s.channelIndex = count;
            ++count;
        }
    }

    // Estimate row count from the remaining file size for pre-allocation. No floor: every column reserves this many, so
    // a floor of 100 rows made a wide file with little data (a header of 100 000 columns) reserve 160 MB up front. As
    // it stands the reservation is at most about twice the file's size, however many columns it has.
    constexpr std::size_t kBytesPerRowEstimate = 20;
    const std::size_t estimated_rows =
        source.remaining() / (static_cast<std::size_t>(param_count) * 8 + kBytesPerRowEstimate);
    for (CsvSeries& s : series)
    {
        s.xValues.reserve(estimated_rows);
        s.yValues.reserve(estimated_rows);
    }

    // Parse data rows.
    bool have_first = false;
    double first_time = 0.0;
    int first_day = 0;
    bool has_any_data = false;
    bool has_rows = false;
    double x_max = 0.0;
    std::string line;
    std::vector<std::string_view> fields;
    while (source.next(line))
    {
        if (line.empty())
        {
            continue;
        }
        has_rows = true;

        splitKeepEmpty(line, ',', fields);
        if (fields.size() < static_cast<std::size_t>(param_count) + 1)
        {
            ++result.skippedRows;
            continue;
        }

        int day = 0;
        double time_seconds = 0.0;
        if (!parseCombinedTimestamp(fields[0], day, time_seconds))
        {
            ++result.skippedRows;
            continue;
        }

        // Convert DOY + time to elapsed seconds from the first sample. A flag, not a negative time, says whether there
        // is one: a stamp can read below zero ("001:00:-1:00.000"), and as the sentinel it re-seeded the base on the
        // next row.
        if (!have_first)
        {
            have_first            = true;
            first_day             = day;
            first_time            = time_seconds;
            result.baseDay        = day;
            result.baseTimeOffset = time_seconds;
        }

        // In double: the days are file-sourced ints, and their difference times 86400 passes INT_MAX past 24 855 days.
        const double elapsed =
            ((static_cast<double>(day) - first_day) * TimeConstants::kSecondsPerDay) + (time_seconds - first_time);

        for (int i = 0; i < param_count; ++i)
        {
            double value = 0.0;
            if (textparse::parseDouble(fields[static_cast<std::size_t>(i) + 1], value))
            {   // an empty cell (sparse series) parses as not-ok and is skipped
                CsvSeries& s = series[static_cast<std::size_t>(i)];
                if (isErrorRate(s.metricType))
                {
                    value = dqe::axisFromBep(value);   // the column holds the rate; the series its axis position
                }
                s.xValues.push_back(elapsed);
                s.yValues.push_back(value);
                s.yMin = runningMin(s.yMin, value);
                s.yMax = runningMax(s.yMax, value);
                // The largest time, not the last: a file's rows need not be in time order, and the span is what the
                // plot shows.
                x_max = std::max(x_max, elapsed);
                has_any_data = true;
            }
        }
    }

    if (!has_any_data)
    {
        result.noReadableRow = has_rows;
        return result;
    }

    result.series  = std::move(series);
    result.xMax    = x_max;
    result.success = true;
    return result;
}

bool CsvSeriesParser::parseCombinedTimestamp(std::string_view stamp, int& out_day, double& out_seconds)
{
    // Format: "DDD:HH:MM:SS.mmm", split at its first three colons in place (this runs once a row). A fourth colon is
    // left in the seconds, which then do not read as a number.
    std::string_view parts[4];
    std::size_t from = 0;
    for (int k = 0; k < 3; ++k)
    {
        const std::size_t colon = stamp.find(':', from);
        if (colon == std::string_view::npos)
        {
            return false;
        }
        parts[k] = stamp.substr(from, colon - from);
        from = colon + 1;
    }
    parts[3] = stamp.substr(from);

    int    day = 0;
    int    hours = 0;
    int    minutes = 0;
    double seconds = 0.0;   // "SS.mmm"
    if (!textparse::parseInteger(parts[0], day) ||
        !textparse::parseInteger(parts[1], hours) ||
        !textparse::parseInteger(parts[2], minutes) ||
        !textparse::parseDouble(parts[3], seconds) ||
        // A number, and no more than a day of seconds: "nan", "inf" and "1e300" read as doubles too, and one such
        // stamp first in a file made every time in it not a number. A NaN fails the comparison.
        !(std::abs(seconds) <= TimeConstants::kSecondsPerDay))
    {
        return false;
    }

    out_day     = day;
    // In double, as the hours and minutes are file-sourced ints: 596 524 hours is past INT_MAX seconds.
    out_seconds = (static_cast<double>(hours) * TimeConstants::kSecondsPerHour) +
                  (static_cast<double>(minutes) * TimeConstants::kSecondsPerMinute) + seconds;
    return true;
}
