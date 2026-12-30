/**
 * @file csvserieswriter.h
 * @brief Writer of the application's CSV export; the inverse of CsvSeriesParser.
 *
 * Both directions of the format live in the core (plan step 1.2), so what is written and what is
 * read back are the same bytes through one implementation. The plot hands over the
 * series it holds as a list of `CsvColumn`s (viewing its own storage, copying nothing).
 */

#ifndef CSVSERIESWRITER_H
#define CSVSERIESWRITER_H

#include <filesystem>
#include <span>
#include <string>

#include "metrictype.h"

/// One column to write: the series' identity (which decides its header) and its samples. The
/// spans only need to outlive the call.
struct CsvColumn
{
    MetricType metricType = MetricType::SNR;
    std::string name;                     ///< The series' name (UTF-8), as the plot shows it.
    int sourceId = 0;                     ///< Source the series came from; 0 is written unqualified.
    std::span<const double> xValues;      ///< Elapsed seconds from the recording's first sample.
    std::span<const double> yValues;      ///< One value per x.
};

/// Where elapsed time zero falls on the clock, so the time column can read as a day and time of day.
struct CsvTimeBase
{
    int baseDay = 0;
    double baseTimeOffset = 0.0;
};

/**
 * @brief Writes columns as the CSV the importer reads.
 *
 * Layout: a header line "Time (DOY:HH:MM:SS.mmm)" followed by each column's header
 * (`SeriesColumnSchema::columnHeader`), then one line per distinct time of any column, in time
 * order: the stamp, then each column's value (to six decimals; an error rate in scientific
 * notation), or nothing where that column has no
 * sample at that time.
 *
 * Each column is written on its own time grid, the clock rounded to its sample period: the median
 * gap between its times to the millisecond, snapped to the nearest of 1, 2, 5, 10, 20, 50 ... ms up
 * to 100 s. A column with no steady rate (under three distinct times, fewer than two thirds of its
 * gaps within half a median of the median, or a median gap over 100 s) gets 1 ms: its times are
 * kept to the millisecond. So does a column whose period does not survive its own grid, one that
 * put on it would read as another period: a 3 ms median snaps to 2 ms, whose slots sit 4 ms apart,
 * which snaps to 5 ms. That rule makes an export read back and exported again the same bytes.
 * Channels of one recording whose windows end a few milliseconds apart share one row per
 * period (a 1 s column on whole seconds, a 100 ms one on tenths) instead of one row each. A time
 * rounds to the millisecond, then to the nearest multiple of the period, halves away from zero
 * each time; where one column has several samples in a slot the last wins. Columns of different
 * rates share a row where their grids meet. Lines end in CR LF and the text is UTF-8 without a
 * byte-order mark, as the application has always written it on Windows.
 */
class CsvSeriesWriter
{
public:
    /// @return false if there are no columns or the file cannot be created or fully written, with which, and the
    ///         system's reason (`textfile::lastFileError`), in @p reason when one is given.
    static bool write(const std::filesystem::path& path, std::span<const CsvColumn> columns, const CsvTimeBase& base,
                      std::string* reason = nullptr);
};

#endif // CSVSERIESWRITER_H
