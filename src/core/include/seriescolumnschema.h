/**
 * @file seriescolumnschema.h
 * @brief Single source of truth for the app's CSV column-header format.
 *
 * The application exports each plot series as a CSV column whose header encodes
 * the series' identity, and re-imports its own exports by parsing that header
 * back. Formatting (buildStreamSeries / CsvSeriesWriter) and parsing
 * (CsvSeriesParser) MUST stay inverses — historically they lived apart with a
 * "keep in lockstep" comment. This module owns both sides so they can't drift,
 * and is covered by a round-trip test (tests/core/test_seriescolumnschema.cpp).
 *
 * Part of the native core: text is UTF-8 `std::string`.
 */

#ifndef SERIESCOLUMNSCHEMA_H
#define SERIESCOLUMNSCHEMA_H

#include <string>

#include "metrictype.h"

namespace SeriesColumnSchema
{
    /// CSV export/import header tokens. The exporter (CsvSeriesWriter) and
    /// the importer (CsvSeriesParser) MUST agree on these so an exported file can be
    /// re-loaded. The first column is the combined day+time stamp; frame-sync series
    /// names are qualified per metric (the bare name is shared by a stream's lock and
    /// missed-frames series and would otherwise export as two identical headers).
    ///
    /// They are a serialization contract rather than plot presentation, and this file is
    /// the documented single source of truth for the CSV column format - so they belong
    /// here, next to the code that formats and parses them.
    inline constexpr const char* kTimeHeader          = "Time (DOY:HH:MM:SS.mmm)";
    inline constexpr const char* kLockSuffix          = " Lock (%)";
    inline constexpr const char* kMissedFramesSuffix  = " Accumulated Missed Frames";
    /// A DQM/DQE stream's BEP. The column holds the BEP itself (the series holds its axis position: the writer and
    /// the parser convert, dqe::bepFromAxis and dqe::axisFromBep).
    inline constexpr const char* kBepSuffix           = " BEP";
    inline constexpr const char* kBitErrorsSuffix     = " Accumulated Estimated Bit Errors";
    /// A Bit Error Rate stream's measured rate (the rate itself, as BEP's column) and its bit errors counted.
    inline constexpr const char* kBitErrorRateSuffix     = " Bit Error Rate";
    inline constexpr const char* kCountedBitErrorsSuffix = " Accumulated Bit Errors";

    /// Identity fields recovered from a data-column header. `channelIndex` is NOT
    /// here: it is a per-(stream, receiver) running count the parser assigns while
    /// walking columns left to right, not something a single header carries.
    struct ParsedColumn
    {
        MetricType  metricType = MetricType::SNR;
        std::string name;            ///< Presentation name (metric suffix AND source qualifier stripped).
        std::string streamLabel;     ///< Owning stream's label.
        int         streamOrder   = 0; ///< Source PCM channel id (SNR only; 0 otherwise).
        int         receiverIndex = 0; ///< 1-based receiver from "_RCVR<N>" (SNR only; 0 otherwise).
        int         sourceId      = 0; ///< Multi-file session source id recovered from a leading "S<n>| "
                                       ///< qualifier (see columnHeader()); 0 if the header carries none.
    };

    /// The in-memory display name for one Receiver-SNR channel series:
    /// "<pcmChannelId> - <streamLabel> <channelName>". The leading channel id keeps
    /// multiple SNR streams distinct in the legend and across a CSV round-trip.
    /// Used by buildStreamSeries() (seriesbuilder.cpp).
    std::string snrSeriesName(int pcmChannelId, const std::string& streamLabel,
                              const std::string& channelName);

    /// The CSV column header for a series: its name, plus a metric suffix for a
    /// stream's own metrics (lock, missed frames, an error rate, a total of bit errors),
    /// whose bare stream names would otherwise export as identical columns. SNR names already
    /// carry the channel and are unique, so they pass through unchanged.
    ///
    /// Multi-file input (docs/design/multi-file-input-design.md §7): a series from source
    /// 0 (the first/only source) exports with EXACTLY this format, unchanged --
    /// a single-source export stays byte-identical to every prior release, and
    /// every previously exported CSV still imports. A series from source 1+ gets a
    /// leading "S<n>| " qualifier (e.g. "S1| 40 - RCVR Data L_RCVR1") so two
    /// sources sharing a channel id/label never export as identical, ambiguous
    /// columns; parseColumnHeader() strips it back off before recovering identity.
    ///
    /// Takes the three fields that make up a header rather than a whole series.
    /// Used by CsvSeriesWriter::write().
    std::string columnHeader(MetricType metricType, const std::string& name, int sourceId);

    /// Whether a spreadsheet would run @p header as a formula, or whether it is one asFormulaText() has marked: past
    /// any spaces and apostrophes that lead it, it starts with '=', '+', '-' or '@'. A name comes from a recording, a
    /// template or an imported file, any of which someone else may have made.
    bool startsFormula(const std::string& header);

    /// @p header as a file holds it: an apostrophe before one that startsFormula(), which a spreadsheet then shows as
    /// text. fromFormulaText() takes it off again, so a name that has such an apostrophe of its own keeps it.
    std::string asFormulaText(const std::string& header);

    /// Inverse of asFormulaText(), for a header read from a file.
    std::string fromFormulaText(const std::string& cell);

    /// Inverse of columnHeader(): classify a data-column header and recover its
    /// identity fields, including sourceId from a leading "S<n>| " qualifier if
    /// present (stripped before the shape detection below, so it composes with
    /// every other case). An SNR-shaped header ("<digits> - …") always resolves as
    /// SNR; otherwise a recognized metric suffix picks its metric; anything else
    /// resolves as SNR with a bare name. Used by CsvSeriesParser::parse().
    ///
    /// Numbers are read with `textparse::parseInteger` (base 10): surrounding
    /// whitespace and a leading '+' are tolerated, junk or overflow reads as "not a
    /// number". Digits are ASCII only: v2.14 also treated Unicode digits as the start
    /// of an SNR id, which no export of this application produces.
    ParsedColumn parseColumnHeader(const std::string& header);
}

#endif // SERIESCOLUMNSCHEMA_H
