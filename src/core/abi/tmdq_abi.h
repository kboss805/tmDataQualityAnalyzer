/**
 * @file tmdq_abi.h
 * @brief Flat C ABI over the decommutation pipeline - the boundary of tmdq_core.dll.
 *
 * WHAT THIS IS FOR
 *
 * The Avalonia application keeps the
 * performance-critical core as native MSVC C++ and puts the developer-facing surface in
 * C#. This header is the boundary that makes that possible:
 *
 *   1. The pipeline is driven through a flat C ABI - plain C types, no C++ classes, no
 *      exceptions crossing.
 *   2. The struct layouts must agree between MSVC and the CLR. Get Pack wrong and you
 *      read plausible garbage at the wrong offsets, which is exactly the class of
 *      silent bug this project's domain invariants exist to catch - except here it
 *      would sit at a seam no other test looks at. Hence tmdq_sizeof_* below, so the
 *      managed side can ASSERT agreement rather than assume it.
 *   3. The boundary is cheap. A run's RESULTS cross as flat double arrays, worst
 *      realistic case ~34 MB once per run against a 640 MB recording that is read and
 *      scanned entirely on this side. From revision 2 the chart's geometry crosses too,
 *      on every redraw: a series' samples go in by pointer, read during the call only,
 *      and the line and band built from them (a point or so per pixel column) come back.
 *
 * STATE: version 2, the full ABI of plan step 2.2 (files, runs, calibration, the file
 * formats, series construction), with the revisions listed at TMDQ_ABI_REVISION below.
 * Version 1 was the interop spike's two calls, retired in plan step 2.3 (docs/changelog.md
 * records what the spike measured).
 *
 * The conventions every function follows are written out below, at the head of the
 * "files and runs" section. tmdq_last_error() is per-thread.
 */

#ifndef TMDQ_ABI_H
#define TMDQ_ABI_H

#include <stdint.h>

#if defined(TMDQ_ABI_STATIC)
#  define TMDQ_API   /* compiled straight into a test executable, not loaded as a DLL */
#elif defined(_WIN32)
#  if defined(TMDQ_ABI_BUILD)
#    define TMDQ_API __declspec(dllexport)
#  else
#    define TMDQ_API __declspec(dllimport)
#  endif
#else
#  define TMDQ_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

/// Bumped on any incompatible change to the structs or the function set. The managed
/// side checks it before doing anything else, so a stale DLL fails loudly instead of
/// being misread.
#define TMDQ_ABI_VERSION 2

/// Bumped when functions or struct fields are ADDED (nothing existing changes meaning). A host that
/// needs a feature checks `version == TMDQ_ABI_VERSION && revision >= N`. Revisions restart at 0 with each
/// version.
///   0  version 2: the file handle, runs of N streams, step files and
///      calibration extraction, the frame-sync pattern file, template matching, CSV import and export,
///      clock stamps, series construction, the shared time base, stream identity, imported stream orders.
///   1  the receiver-parameters file (read and save) and the words in a minor frame (plan step 4.1a).
///   2  the chart's geometry: transforms, a series' line and band, ticks (plan step 4.3a).
///   3  a series' index, and a series' geometry built with it (tmdq_series_index_*, tmdq_chart_geometry_indexed).
///   4  a phased array antenna's SNR log, read into the same series a CSV is (tmdq_phased_array_parse), and round
///      ticks for a value axis (tmdq_chart_round_ticks).
///   5  the DQM/DQE mode (version 4.0): TMDQ_MODE_DQM_DQE, a stream's DQE sync word and payload size
///      (tmdq_stream_config), and a finished stream's BEP and estimated bit errors (tmdq_stream_info).
///   6  withdrawn at revision 9 before any release (a channel's TMATS data type format, in tmdq_channel_info).
///   7  a DQM/DQE stream's series: TMDQ_METRIC_BEP (its BEP as a position on the error-rate axis; the CSV writes and
///      reads the BEP itself) and TMDQ_METRIC_ACCUMULATED_BIT_ERRORS, in a stream's series, a CSV's columns and an
///      imported series.
///   8  Strip DQM/DQE Header (version 4.0): tmdq_strip_*.
///   9  DQE frames are read only as PCM Format 1 throughput: tmdq_channel_info is its first revision's 24 bytes again,
///      and tmdq_strip_channel_report has no format2 field (neither of revisions 6 and 8 was released).
///  10  the Bit Error Rate mode (version 4.0): TMDQ_MODE_BIT_ERROR_RATE, a stream's PRN pattern (tmdq_stream_config),
///      and a finished stream's measured bit error rate and counted bit errors (tmdq_stream_info).
///  11  a Bit Error Rate stream's series: TMDQ_METRIC_BIT_ERROR_RATE (the rate as a position on the error-rate axis,
///      as TMDQ_METRIC_BEP is; the CSV writes and reads the rate) and TMDQ_METRIC_COUNTED_BIT_ERRORS, in a stream's
///      series, a CSV's columns and an imported series.
///  12  a pattern file says whether it carries Inverted (tmdq_frame_sync_file_info::has_inverted).
///  13  tmdq_csv_parse and tmdq_phased_array_parse return TMDQ_ERR_NO_ROWS for a file with the right header and no
///      readable row, which was TMDQ_ERR_PREPARE.
#define TMDQ_ABI_REVISION 13

typedef enum tmdq_status
{
    TMDQ_OK            = 0,
    TMDQ_ERR_BADARG    = 1,  ///< Null pointer, or a request field outside its range.
    TMDQ_ERR_PREPARE   = 2,  ///< The file would not open, or TMATS did not resolve.
    TMDQ_ERR_PROCESS   = 3,  ///< Reserved: no function returns it (a run that fails says so through its callbacks).
    TMDQ_ERR_NOSAMPLES = 4,  ///< Reserved: no function returns it.
    TMDQ_ERR_INTERNAL  = 5,  ///< An exception was caught at the boundary.
    TMDQ_ERR_JOB       = 6,  ///< A stream's (or a calibration's) settings were rejected; tmdq_last_error() says why.
    TMDQ_ERR_STATE     = 7,  ///< The call is not valid yet: a result was asked for while its run is still going.
    TMDQ_ERR_IO        = 8,  ///< A file could not be written.
    /// Revision 13: an imported file has the right header and data rows, and none of them could be read.
    TMDQ_ERR_NO_ROWS   = 9
} tmdq_status;

/// How a stream is processed (the values of the core's StreamMode).
typedef enum tmdq_stream_mode
{
    TMDQ_MODE_RECEIVER_CHANNEL_INFO = 0,   ///< Calibrated receiver-channel (SNR) values.
    TMDQ_MODE_FRAME_SYNC_LOCK       = 1,   ///< Frame-sync lock percentage only.
    TMDQ_MODE_DQM_DQE               = 2,   ///< Revision 5: each window's BEP from the DQE headers' DQM.
    /// Revision 10: each window's measured bit error rate, every bit compared with a PRN sequence. No frame sync.
    TMDQ_MODE_BIT_ERROR_RATE        = 3
} tmdq_stream_mode;

/// The sequence a Bit Error Rate stream carries (revision 10): the sequence's order.
typedef enum tmdq_prn_pattern
{
    TMDQ_PRN_11 = 11,   ///< x^11 + x^9 + 1, 2,047 bits a period.
    TMDQ_PRN_15 = 15    ///< x^15 + x^14 + 1, 32,767 bits a period.
} tmdq_prn_pattern;

/// Last error on the calling thread, UTF-8, owned by the library. Empty if none.
TMDQ_API const char* tmdq_last_error(void);

/// @return TMDQ_ABI_VERSION as compiled into this DLL.
TMDQ_API int32_t tmdq_abi_version(void);

/* ===========================================================================================
 * Files and runs.
 *
 * CONVENTIONS FOR EVERYTHING BELOW
 *
 *  - Handles are opaque pointers, created by a function that returns them through an out
 *    parameter and released by the matching *_free / *_close. A handle is never shared between
 *    two owners.
 *  - A struct a HOST fills in begins with `uint32_t struct_size`, set to sizeof the struct as the
 *    host was compiled. Fields are only ever appended, so a library newer than the host reads the
 *    fields the host knows about and defaults the rest. A struct the LIBRARY fills in has the same
 *    first field, set by the library.
 *  - Strings in are UTF-8, NUL-terminated, copied by the library before the call returns. A NULL
 *    string means "not given". Strings out are UTF-8 and owned by the handle they came from.
 *  - Arrays out are views into the handle they came from (no copy), valid until it is released.
 *  - Nothing throws across the boundary. A failure returns a tmdq_status and sets
 *    tmdq_last_error() for the calling thread.
 *  - Text a function returns with no handle to own it is written into a buffer the caller provides,
 *    snprintf-style: the return value is the length needed (not counting the NUL), and a buffer that is
 *    too small receives a truncated, terminated copy. A negative return is an error.
 * ======================================================================================== */

/// Which struct tmdq_sizeof() measures.
typedef enum tmdq_struct_id
{
    TMDQ_STRUCT_CHANNEL_INFO   = 1,
    TMDQ_STRUCT_CAL_POINT      = 2,
    TMDQ_STRUCT_CAL_PROFILE    = 3,
    TMDQ_STRUCT_STREAM_CONFIG  = 4,
    TMDQ_STRUCT_RUN_REQUEST    = 5,
    TMDQ_STRUCT_CALLBACKS      = 6,
    TMDQ_STRUCT_STREAM_INFO    = 7,
    TMDQ_STRUCT_CHANNEL_SERIES = 8,
    TMDQ_STRUCT_CALIBRATION_REQUEST = 9,
    TMDQ_STRUCT_CALIBRATION_INFO    = 10,
    TMDQ_STRUCT_CALIBRATION_CHANNEL = 11,
    TMDQ_STRUCT_FRAME_SYNC_FILE_INFO = 12,
    TMDQ_STRUCT_MATCH_INFO           = 13,
    TMDQ_STRUCT_CSV_INFO             = 14,
    TMDQ_STRUCT_CSV_SERIES_INFO      = 15,
    TMDQ_STRUCT_CSV_COLUMN           = 16,
    TMDQ_STRUCT_SERIES_SET_INFO      = 17,
    TMDQ_STRUCT_SERIES_SPEC          = 18,
    TMDQ_STRUCT_STREAM_KEY           = 19,
    TMDQ_STRUCT_TIME_BASE_INFO       = 20,
    TMDQ_STRUCT_IMPORTED_SERIES      = 21,
    TMDQ_STRUCT_RECEIVER_PARAMS      = 22,  ///< Revision 1.
    TMDQ_STRUCT_CHART_VIEW           = 23,  ///< Revision 2.
    TMDQ_STRUCT_GEOMETRY_INFO        = 24,  ///< Revision 2.
    TMDQ_STRUCT_STRIP_CHANNEL        = 25,  ///< Revision 8.
    TMDQ_STRUCT_STRIP_REQUEST        = 26,  ///< Revision 8.
    TMDQ_STRUCT_STRIP_INFO           = 27,  ///< Revision 8.
    TMDQ_STRUCT_STRIP_CHANNEL_REPORT = 28   ///< Revision 8.
} tmdq_struct_id;

/* Explicit packing on both sides of the boundary. x64 MSVC and the CLR both default to
 * natural alignment, so this changes nothing today - it is stated so that a future
 * change to either side is a compile-time decision rather than a silent offset shift. */
#pragma pack(push, 8)

/// One channel of a recording.
typedef struct tmdq_channel_info
{
    uint32_t    struct_size;
    int32_t     channel_id;
    /// PCM channels: the rate TMATS declares, 0 if it declares none. 0 for time channels.
    double      tmats_data_rate_bps;
    const char* name_utf8;            ///< The TMATS name, without the channel number. Owned by the file.
} tmdq_channel_info;

/// One measured calibration point: a raw count average and the true dB it stands for.
typedef struct tmdq_cal_point
{
    double raw_avg;
    double true_db;
} tmdq_cal_point;

/// A non-linear calibration profile for one receiver word.
typedef struct tmdq_cal_profile
{
    const tmdq_cal_point* points;     ///< point_count points, sorted ascending by raw_avg.
    int32_t               word_index; ///< Zero-based word within the minor frame.
    int32_t               point_count;
    int32_t               valid;      ///< 0/1. An invalid profile is ignored and the word is calibrated linearly.
    int32_t               reserved;
} tmdq_cal_profile;

/// One stream's settings, as the user gives them. The fields are those of the core's StreamJobConfig.
typedef struct tmdq_stream_config
{
    uint32_t    struct_size;
    int32_t     pcm_channel_id;
    const char* label_utf8;                 ///< Display label; NULL or empty = "Ch <id>".
    const char* sync_pattern_utf8;          ///< Frame-sync pattern as hex text.
    const char* sync_mask_utf8;             ///< Hex text; NULL or empty = every bit of the pattern.
    const char* receiver_params_toml_utf8;  ///< Receiver SNR: the word-map file; NULL or empty = the shipped default.
    /// calibration_count profiles (an array, stride sizeof(tmdq_cal_profile)); may be NULL. If two name the same word
    /// the first is used.
    const tmdq_cal_profile* calibration;
    double      data_rate_mbps;             ///< 0 = use the rate TMATS declares.
    double      scale_d_db_per_v;           ///< Receiver SNR: dB per volt.
    int32_t     mode;                       ///< tmdq_stream_mode.
    int32_t     bits_in_minor_frame;
    int32_t     randomized;                 ///< 0/1.
    int32_t     inverted;                   ///< 0/1.
    int32_t     sample_period_index;        ///< 0 = 1 s, 1 = 100 ms, 2 = 10 ms; any other value refuses the stream.
    int32_t     polarity_index;             ///< Receiver SNR.
    int32_t     slope_index;                ///< Receiver SNR.
    int32_t     num_receivers;              ///< Receiver SNR, used only when no word-map file is found.
    int32_t     receiver_channels;          ///< Receiver SNR, used only when no word-map file is found.
    int32_t     calibration_count;
    // Revision 5. A host built before it gives a struct_size that ends here: the stream is then not DQM/DQE.
    /// DQM/DQE: the payload bits of a block, 1024 to 16,384 in steps of 32; 0 = the standard's default, 4096.
    int32_t     dqe_payload_bits;
    int32_t     reserved_dqe;
    /// DQM/DQE: the DQE sync word, four hex digits; NULL or empty = the standard's, FAC4. The frame-sync fields above
    /// (pattern, mask, bits in a minor frame, randomized) are not read for a DQM/DQE stream.
    const char* dqe_sync_word_utf8;
    // Revision 10. A host built before it gives a struct_size that ends here: a Bit Error Rate stream is then refused
    // for want of a pattern.
    /// Bit Error Rate: tmdq_prn_pattern, required (any other value refuses the stream). Of the frame-sync fields above
    /// a Bit Error Rate stream reads randomized, inverted, data_rate_mbps and sample_period_index, and no other.
    int32_t     prn_pattern;
    int32_t     reserved_prn;
} tmdq_stream_config;

/// One run: a recording, and the streams to process over it, concurrently, with one read of the file.
typedef struct tmdq_run_request
{
    uint32_t    struct_size;
    int32_t     time_channel_id;            ///< Required, >= 0 (see tmdq_file_default_time_channel).
    const char* filename_utf8;
    /// Where settings/receiver_params/default.toml is looked for; NULL = none.
    const char* app_root_utf8;
    /// stream_count pointers, each to a struct that carries its own struct_size.
    const tmdq_stream_config* const* streams;
    int32_t     stream_count;               ///< At least 1.
    int32_t     source_id;                  ///< Id of this file within a multi-file session; carried into every result.
    int32_t     swap_bytes;                 ///< 0/1, file-scoped. An ordinary Chapter 10 recording needs 1.
    int32_t     reserved;
} tmdq_run_request;

typedef struct tmdq_run tmdq_run;                       ///< A run in flight (or just ended).
typedef struct tmdq_stream_result tmdq_stream_result;   ///< One stream's finished result.

/// Where a run reports to. Any member may be NULL. The functions are called from the library's own
/// threads (see tmdq_run_start for which) and must not throw. A callback must NOT call tmdq_run_free
/// or tmdq_run_wait on its own run (they wait for the thread the callback is running on). From `progress` and
/// `finished`, which come from the reader's thread, tmdq_run_wait returns at once with the reason as the last error;
/// from a stream's thread it would wait for itself.
typedef struct tmdq_callbacks
{
    uint32_t struct_size;
    /// Passed back as the first argument of every call.
    void*    user;
    void (*log)(void* user, const char* message_utf8);
    void (*error)(void* user, const char* message_utf8);
    void (*progress)(void* user, int32_t percent);                    ///< 0..100, from the reader thread only.
    /// A stream completed. Ownership of @p result passes to the host: release it with
    /// tmdq_stream_result_free (from any thread, at any time). Called only for a stream that
    /// completed successfully in a run that was not canceled.
    void (*stream_done)(void* user, tmdq_stream_result* result);
    /// Once, last. success = at least one stream completed and no cancel.
    void (*finished)(void* user, int32_t success);
} tmdq_callbacks;

/// A finished stream, as the library describes it. The arrays are views into the result, each
/// sample_count long and parallel.
typedef struct tmdq_stream_info
{
    uint32_t       struct_size;
    int32_t        pcm_channel_id;
    const char*    label_utf8;
    const double*  times_sec;           ///< Absolute IRIG seconds per sample.
    const double*  lock_percent;        ///< 0..100; NULL when the stream has none (a receiver stream).
    const double*  missed_frames;       ///< Cumulative, monotonic; NULL when the stream has none.
    int32_t        job_index;           ///< Position of this stream in the request.
    int32_t        source_id;
    int32_t        mode;                ///< tmdq_stream_mode.
    int32_t        sample_count;
    int32_t        channel_count;       ///< Receiver series; 0 for a lock-only stream.
    int32_t        reserved;
    // Revision 5, written only into a struct_size that reaches them.
    const double*  bep;                 ///< DQM/DQE: each sample's bit error probability; NULL for the other modes.
    const double*  bit_errors;          ///< DQM/DQE: cumulative estimated bit errors; NULL for the other modes.
    // Revision 10, written only into a struct_size that reaches them.
    /// Bit Error Rate: each sample's measured bit error rate (a bit that could not be compared as half an error; 0.5
    /// for a sample with no bit that counts); NULL for the other modes.
    const double*  bit_error_rate;
    /// Bit Error Rate: cumulative bit errors counted (not a whole number: a bit that could not be compared adds a
    /// half); NULL for the other modes.
    const double*  counted_bit_errors;
} tmdq_stream_info;

/// One receiver-channel series of a finished stream.
typedef struct tmdq_channel_series
{
    uint32_t       struct_size;
    int32_t        word_index;          ///< Zero-based word within the minor frame.
    const char*    name_utf8;           ///< e.g. "L_RCVR1".
    const double*  values;              ///< sample_count of the stream; calibrated.
} tmdq_channel_series;

#pragma pack(pop)

/// @return TMDQ_ABI_REVISION as compiled into this DLL.
TMDQ_API int32_t tmdq_abi_revision(void);

/// @return The size, as the C compiler laid it out, of the struct @p which names; 0 for an unknown id.
TMDQ_API int32_t tmdq_sizeof(int32_t which);

/* --- the file --------------------------------------------------------------------------- */

typedef struct tmdq_file tmdq_file;   ///< A recording whose channels have been read.

/// Opens @p path_utf8 and reads its TMATS. Safe to call from several threads.
/// @return TMDQ_OK, TMDQ_ERR_BADARG or TMDQ_ERR_PREPARE (the file would not open; tmdq_last_error says why).
TMDQ_API int32_t tmdq_file_open(const char* path_utf8, tmdq_file** out);
TMDQ_API void    tmdq_file_close(tmdq_file* file);   ///< Safe on NULL.

TMDQ_API int32_t tmdq_file_time_channel_count(const tmdq_file* file);   ///< -1 for a NULL file.
TMDQ_API int32_t tmdq_file_pcm_channel_count(const tmdq_file* file);    ///< -1 for a NULL file.
/// The time channel the application selects first, or -1 if the file has none (or the file is NULL).
TMDQ_API int32_t tmdq_file_default_time_channel(const tmdq_file* file);
/// Fills @p out for the @p index'th time / PCM channel, in the order the application lists them.
/// @return TMDQ_OK, or TMDQ_ERR_BADARG for a NULL argument, an index out of range or a short struct_size.
TMDQ_API int32_t tmdq_file_time_channel(const tmdq_file* file, int32_t index, tmdq_channel_info* out);
TMDQ_API int32_t tmdq_file_pcm_channel(const tmdq_file* file, int32_t index, tmdq_channel_info* out);

/* --- runs ------------------------------------------------------------------------------- */

/// Builds a job for every stream (checking each, exactly as the application does), opens the
/// recording, and starts processing on the library's own threads; returns at once.
///
/// @p callbacks is copied. During this call `log` may be called, on the calling thread, with the
/// lines building the jobs produced. After a successful start: `log` and `error` come from the reader
/// thread or any stream's thread, in order per source; `progress` from the reader thread only;
/// `stream_done` from the thread of the stream it describes, after that stream's last log line;
/// `finished` from the reader thread, exactly once, LAST - after every other call and after every
/// thread has ended.
///
/// @return TMDQ_OK with *@p out set. TMDQ_ERR_BADARG for a NULL, an empty stream list or a short
/// struct_size; TMDQ_ERR_JOB when a stream's settings are rejected (the message names the stream and
/// the setting); TMDQ_ERR_PREPARE when the recording cannot be used. On any failure nothing is running,
/// *@p out is NULL and no callback but `log` has been called.
TMDQ_API int32_t tmdq_run_start(const tmdq_run_request* request, const tmdq_callbacks* callbacks, tmdq_run** out);

/// Asks the run to stop; it ends with `finished(0)`. Safe from any thread, including a callback.
TMDQ_API void    tmdq_run_cancel(tmdq_run* run);
/// 1 from a successful start until just before `finished` is delivered, else 0.
TMDQ_API int32_t tmdq_run_running(const tmdq_run* run);
/// Blocks until every thread of the run has ended (so every callback has returned). Not from one of the run's own
/// callbacks: that call is refused (it returns at once, with a last error), since it would wait for its caller.
TMDQ_API void    tmdq_run_wait(tmdq_run* run);
/// Cancels a run still in flight, waits for it, and releases it. Safe on NULL. Not from one of the run's own
/// callbacks: that call is refused with a last error and the run is NOT released; free it again from outside.
TMDQ_API void    tmdq_run_free(tmdq_run* run);

/// Describes @p result. @return TMDQ_OK, or TMDQ_ERR_BADARG for a NULL argument or a short struct_size.
TMDQ_API int32_t tmdq_stream_result_info(const tmdq_stream_result* result, tmdq_stream_info* out);
/// Describes the @p index'th receiver series of @p result. TMDQ_ERR_BADARG if @p index is out of range.
TMDQ_API int32_t tmdq_stream_result_channel(const tmdq_stream_result* result, int32_t index, tmdq_channel_series* out);
TMDQ_API void    tmdq_stream_result_free(tmdq_stream_result* result);   ///< Safe on NULL, and from any thread.

/* ===========================================================================================
 * Step files and calibration extraction.
 * ======================================================================================== */

#pragma pack(push, 8)

/// How a channel's calibration came out (the core's CalibrationOutcome, numbered the same).
typedef enum tmdq_calibration_outcome
{
    TMDQ_CAL_CALIBRATED         = 0,   ///< A valid profile was built.
    TMDQ_CAL_NO_DATA            = 1,   ///< No samples for this channel (absent or disabled word).
    TMDQ_CAL_FLAT_NO_SIGNAL     = 2,   ///< Samples never moved: one level for the whole recording.
    TMDQ_CAL_TOO_FEW_PLATEAUS   = 3,   ///< Fewer confirmed plateaus than expected steps.
    TMDQ_CAL_NO_MONOTONIC_SWEEP = 4    ///< Enough plateaus, but no run of consecutive levels moving one way.
} tmdq_calibration_outcome;

/// One calibration to extract: the recording, the stream's settings as typed (which must be the values the
/// main run uses), the expected steps and the clips. The same fields the Extract Calibration dialog gathers.
typedef struct tmdq_calibration_request
{
    uint32_t    struct_size;
    int32_t     time_channel_id;
    const char* cal_filename_utf8;           ///< The calibration .ch10 file.
    /// Where settings/receiver_params/default.toml is looked for; NULL = none.
    const char* app_root_utf8;
    const char* sync_pattern_utf8;           ///< Hex text.
    const char* sync_mask_utf8;              ///< Hex text; NULL or empty = every bit of the pattern.
    const char* receiver_params_toml_utf8;   ///< NULL or empty = the shipped default word map, if the app root has one.
    const double* step_db;                   ///< step_count expected steps, in order (see tmdq_steps_parse).
    double      data_rate_mbps;              ///< 0 = use the TMATS rate.
    double      clip_start_sec;              ///< Seconds of the recording to ignore at the start.
    double      clip_end_sec;                ///< ... and at the end.
    int32_t     pcm_channel_id;
    int32_t     bits_in_minor_frame;
    int32_t     randomized;                  ///< 0/1.
    int32_t     inverted;                    ///< 0/1.
    int32_t     swap_bytes;                  ///< 0/1, file-scoped.
    int32_t     num_receivers;               ///< Sequential-grid fallback, used only when no word-map file is resolved.
    int32_t     receiver_channels;
    int32_t     step_count;
} tmdq_calibration_request;

/// What a finished calibration says overall.
typedef struct tmdq_calibration_info
{
    uint32_t    struct_size;
    int32_t     channel_count;
    /// The status line: "Calibrated N of M channel(s).", the failure's reason, or the cancel notice.
    const char* summary_utf8;
    const char* error_utf8;        ///< Why the run failed; empty on success and on a cancel.
    /// The operator-facing report: which receivers calibrated and why the others did not.
    const char* report_utf8;
    double      recording_seconds; ///< Length of the extracted recording.
    int32_t     clip_ignored;      ///< 0/1: the clips would have left nothing, so both were ignored.
    int32_t     reserved;
} tmdq_calibration_info;

/// One channel's outcome. The arrays are views into the calibration.
typedef struct tmdq_calibration_channel
{
    uint32_t              struct_size;
    int32_t               word_index;           ///< Zero-based word within the minor frame.
    const char*           name_utf8;            ///< e.g. "L_RCVR1".
    const tmdq_cal_point* points;               ///< The profile's points (point_count of them), sorted by raw_avg.
    const double*         plateau_levels;       ///< Settled averages of the plateaus found, in time order.
    const double*         unresolved_db;        ///< dB of every step no measured level could be paired with.
    double                edge_threshold;       ///< Raw-count edge threshold used to split plateaus.
    int32_t               point_count;
    int32_t               plateau_level_count;
    int32_t               unresolved_count;
    int32_t               valid;                ///< 0/1: the profile is usable. Pass such profiles to tmdq_run_start.
    int32_t               had_data;             ///< 0/1: any samples were extracted for this channel.
    int32_t               outcome;              ///< tmdq_calibration_outcome.
    int32_t               detected_plateaus;
    int32_t               extra_plateaus;       ///< 0/1: more plateaus than expected steps were found.
    int32_t               threshold_relaxed;    ///< 0/1: the nominal threshold could not resolve the sweep.
    int32_t               saturated;            ///< 0/1: the sweep ran off an end of the converter.
    int32_t               sweep_levels;
    int32_t               reserved;
} tmdq_calibration_channel;

#pragma pack(pop)

/* --- step files ------------------------------------------------------------------------- */

typedef struct tmdq_steps tmdq_steps;   ///< The expected steps read from a step-config TOML.

/// Parses an `[[Step]]` step-config file. @return TMDQ_OK, TMDQ_ERR_BADARG for a NULL, or TMDQ_ERR_PREPARE
/// when the file cannot be read or holds no valid step (tmdq_last_error has the parser's reason).
TMDQ_API int32_t       tmdq_steps_parse(const char* path_utf8, tmdq_steps** out);
TMDQ_API int32_t       tmdq_steps_count(const tmdq_steps* steps);   ///< -1 for NULL.
/// The step_count dB values, in file order; a view valid until tmdq_steps_free. NULL for NULL.
TMDQ_API const double* tmdq_steps_db(const tmdq_steps* steps);
TMDQ_API void          tmdq_steps_free(tmdq_steps* steps);          ///< Safe on NULL.

/// The step file the Extract Calibration dialog opens with: @p preferred if it names an existing file, else
/// `<app_root>/settings/rcvr_cals/default.toml` if that exists, else empty. Written into @p buffer as text
/// (see the conventions above); NULL strings read as empty.
TMDQ_API int32_t       tmdq_step_config_initial_path(const char* app_root_utf8, const char* preferred_utf8,
                                                     char* buffer, int32_t capacity);

/* --- calibration extraction ------------------------------------------------------------- */

typedef struct tmdq_calibration tmdq_calibration;   ///< An extraction in flight, or just ended.

/// Checks the request (decoding the sync text and resolving the word map exactly as the main run does) and
/// starts the extraction on the library's own threads; returns at once. @p callbacks is used as for a run,
/// except that `stream_done` is never called: `log` and `error` from the reader or worker or driver thread,
/// `progress` 0..100, and `finished` once, LAST. A failure the extractor can see before any work starts (no
/// steps, a word map it cannot use, a recording it cannot open) is reported through `error` then
/// `finished(0)` before this returns, and the handle is returned in its finished state.
/// @return TMDQ_OK with *@p out set; TMDQ_ERR_BADARG for a NULL, a short struct_size, no filename or a bad
/// step_count; TMDQ_ERR_JOB when the sync pattern or mask cannot be read ("Invalid frame sync pattern '...'.").
TMDQ_API int32_t tmdq_calibration_start(const tmdq_calibration_request* request, const tmdq_callbacks* callbacks,
                                        tmdq_calibration** out);
TMDQ_API void    tmdq_calibration_cancel(tmdq_calibration* calibration);          ///< Ends with finished(0).
TMDQ_API int32_t tmdq_calibration_running(const tmdq_calibration* calibration);  ///< 1 until just before `finished`.
/// As tmdq_run_wait: refused, with a last error, from one of the extraction's own callbacks.
TMDQ_API void    tmdq_calibration_wait(tmdq_calibration* calibration);
/// Cancels, waits, releases. Safe on NULL. As tmdq_run_free: refused, with a last error and nothing released, from
/// one of the extraction's own callbacks.
TMDQ_API void    tmdq_calibration_free(tmdq_calibration* calibration);

/// The overall outcome. Valid once `finished` has been delivered (or tmdq_calibration_wait returned);
/// TMDQ_ERR_STATE while the extraction is still running.
TMDQ_API int32_t tmdq_calibration_result(const tmdq_calibration* calibration, tmdq_calibration_info* out);
/// The @p index'th channel's outcome, in word order. TMDQ_ERR_STATE while running; TMDQ_ERR_BADARG for an
/// index out of range.
TMDQ_API int32_t tmdq_calibration_channel_result(const tmdq_calibration* calibration, int32_t index,
                                                 tmdq_calibration_channel* out);

/* --- Strip DQM/DQE Header (revision 8) ---------------------------------------------------------------------------
 *
 * Writes a recording again without the 48-bit DQE headers (version 4.0's plan, phase 7): every packet keeps its time
 * tag and loses only the header bits it held, and the TMATS bit rate falls by N / (N + 48) if it counted
 * them. Every other packet is copied byte for byte. Nothing is analyzed. */

#pragma pack(push, 8)

/// Revision 8. One channel to strip.
typedef struct tmdq_strip_channel
{
    uint32_t    struct_size;
    int32_t     channel_id;
    /// The DQE sync word, four hex digits; NULL or empty = the standard's, FAC4.
    const char* sync_word_utf8;
    /// The payload bits of a block, 1024 to 16,384 in steps of 32; 0 = 4096. It also scales the TMATS bit rate.
    int32_t     payload_bits;
    int32_t     reserved;
} tmdq_strip_channel;

/// Revision 8. A recording to strip.
typedef struct tmdq_strip_request
{
    uint32_t    struct_size;
    int32_t     channel_count;   ///< At least 1.
    const char* input_utf8;
    const char* output_utf8;     ///< Written new (replaced if there); never the input.
    /// channel_count pointers, each to a struct that carries its own struct_size.
    const tmdq_strip_channel* const* channels;
} tmdq_strip_request;

/// Revision 8. What a finished strip says overall.
typedef struct tmdq_strip_info
{
    uint32_t    struct_size;
    int32_t     channel_count;
    int32_t     succeeded;     ///< 0/1: the output was written.
    int32_t     canceled;      ///< 0/1: canceled, and its work file deleted.
    const char* error_utf8;    ///< Why it failed; empty on success and on a cancel.
} tmdq_strip_info;

/// Revision 8. What a finished strip did to one channel, in the request's order.
typedef struct tmdq_strip_channel_report
{
    uint32_t    struct_size;
    int32_t     channel_id;
    int32_t     locked;         ///< 0/1: a header was found.
    int32_t     swapped;        ///< 0/1: found with each pair of bytes swapped.
    int32_t     inverted;       ///< 0/1: found inverted.
    int32_t     reserved;       ///< Zero.
    int64_t     headers_cut;
    int64_t     by_spacing;     ///< Of those, cut where the spacing put them, no sync word there.
    int64_t     moves;          ///< Times the spacing moved to a header found off it.
    int64_t     unlocked_bits;  ///< Bits copied as they were, no header found near them.
    int64_t     pad_bits;       ///< Zero bits that end the channel's last packet on a word.
    uint32_t    old_rate;       ///< The TMATS bit rate before and after (equal: kept); 0 when it gives none.
    uint32_t    new_rate;
    const char* line_utf8;      ///< The log line the strip wrote for this channel.
} tmdq_strip_channel_report;

#pragma pack(pop)

typedef struct tmdq_strip tmdq_strip;   ///< A strip in flight, or just ended.

/// Revision 8. Checks the request and starts the strip on a thread of the library's own; returns at once.
/// @p callbacks as for a calibration: `log` (a line per channel, then the output's path, or the cancel notice),
/// `error`, `progress` 0..100, and `finished` once, LAST (success = the output was written). `stream_done` is never
/// called. @return TMDQ_OK with *@p out set; TMDQ_ERR_BADARG for a NULL, a short struct_size, no input or output, no
/// channels, a sync word that is not four hex digits, a payload size the standard does not allow or a channel asked
/// for more than once.
TMDQ_API int32_t tmdq_strip_start(const tmdq_strip_request* request, const tmdq_callbacks* callbacks,
                                  tmdq_strip** out);
/// Cancels: ends with finished(0), the strip's work file deleted. A file already of the output's name stays as it was.
TMDQ_API void    tmdq_strip_cancel(tmdq_strip* strip);
TMDQ_API int32_t tmdq_strip_running(const tmdq_strip* strip);   ///< 1 until just before `finished`.
/// As tmdq_run_wait: refused, with a last error, from one of the strip's own callbacks.
TMDQ_API void    tmdq_strip_wait(tmdq_strip* strip);
/// Cancels, waits, releases. Safe on NULL. Refused, with a last error and nothing released, from one of the strip's
/// own callbacks.
TMDQ_API void    tmdq_strip_free(tmdq_strip* strip);
/// The overall outcome; TMDQ_ERR_STATE while the strip is still running.
TMDQ_API int32_t tmdq_strip_result(const tmdq_strip* strip, tmdq_strip_info* out);
/// The @p index'th channel's outcome; TMDQ_ERR_STATE while running, TMDQ_ERR_BADARG for an index out of range.
TMDQ_API int32_t tmdq_strip_channel_result(const tmdq_strip* strip, int32_t index,
                                           tmdq_strip_channel_report* out);

/* ===========================================================================================
 * The formats.
 * ======================================================================================== */

#pragma pack(push, 8)

/// What a frame-sync pattern file says. The strings are views into the tmdq_frame_sync_file.
typedef struct tmdq_frame_sync_file_info
{
    uint32_t    struct_size;
    int32_t     has_bits_per_frame;     ///< 0/1: the file gives a usable frame length.
    int32_t     bits_per_frame;         ///< Meaningful only if has_bits_per_frame.
    int32_t     bits_from_legacy_key;   ///< 0/1: the length came from the older WordsInMinorFrame key.
    int32_t     inverted;               ///< Meaningful only if has_inverted.
    int32_t     has_randomized;         ///< 0/1: the file carries a Randomized key (older files do not).
    int32_t     randomized;             ///< Meaningful only if has_randomized.
    int32_t     has_inverted;           ///< 0/1: the file carries an Inverted key (revision 12; was reserved, 0).
    const char* pattern_utf8;           ///< FrameSync as written; empty if absent.
    const char* mask_utf8;              ///< FrameSyncMask as written; empty if absent.
} tmdq_frame_sync_file_info;

/// The scalar settings of a receiver-parameters file (revision 1). The file's word map is not here: it is read
/// when a stream is processed, and written by tmdq_receiver_params_save.
typedef struct tmdq_receiver_params
{
    uint32_t struct_size;
    int32_t  polarity_index;            ///< 0 positive, 1 negative; taken as the file writes it.
    int32_t  slope_index;               ///< Index into the voltage ranges (0..3 in the application); taken as written.
    int32_t  num_receivers;
    int32_t  receiver_channels;         ///< Channels per receiver.
    int32_t  reserved;
    double   scale_d_db_per_v;
} tmdq_receiver_params;

/// The outcome of matching a template's channel ids against a file's.
typedef struct tmdq_match_info
{
    uint32_t       struct_size;
    int32_t        ok;                  ///< 0/1: the two sets are identical.
    int32_t        missing_count;
    int32_t        extra_count;
    const int32_t* missing;             ///< Ids the template needs and the file lacks (sorted, each once).
    const int32_t* extra;               ///< Ids the file has and the template does not (sorted, each once).
} tmdq_match_info;

/// Which kind of measurement a CSV series carries (the core's MetricType, numbered the same).
typedef enum tmdq_metric_type
{
    TMDQ_METRIC_SNR                      = 0,
    TMDQ_METRIC_FRAME_SYNC_LOCK          = 1,
    TMDQ_METRIC_ACCUMULATED_MISSED_FRAMES = 2,
    TMDQ_METRIC_BEP                      = 3,   ///< Revision 7: a BEP's place on the error-rate axis, 0 to 100.
    TMDQ_METRIC_ACCUMULATED_BIT_ERRORS   = 4,   ///< Revision 7: a running total of estimated bit errors.
    TMDQ_METRIC_BIT_ERROR_RATE           = 5,   ///< Revision 11: a measured bit error rate, on the same axis.
    TMDQ_METRIC_COUNTED_BIT_ERRORS       = 6    ///< Revision 11: a running total of the bit errors counted.
} tmdq_metric_type;

/// A parsed CSV as a whole.
typedef struct tmdq_csv_info
{
    uint32_t struct_size;
    int32_t  series_count;
    int32_t  base_day;                  ///< Day of the first parsed row.
    int32_t  skipped_rows;              ///< Malformed data rows skipped.
    double   base_time_offset;          ///< Seconds after midnight of the first parsed row.
    double   x_max;
} tmdq_csv_info;

/// One column of a parsed CSV. The arrays are views into the tmdq_csv, point_count long.
typedef struct tmdq_csv_series_info
{
    uint32_t       struct_size;
    int32_t        metric_type;         ///< tmdq_metric_type.
    const char*    name_utf8;           ///< Column header, with any source qualifier removed.
    const char*    stream_label_utf8;   ///< Empty if the header names no stream.
    const double*  x_values;            ///< Elapsed seconds from the first row.
    const double*  y_values;
    double         y_min;
    double         y_max;
    int32_t        receiver_index;      ///< 1-based, from "_RCVR<N>"; 0 for a series that is not a receiver's.
    int32_t        channel_index;
    int32_t        stream_order;
    int32_t        source_id;
    int32_t        point_count;
    int32_t        reserved;
} tmdq_csv_series_info;

/// One column to write to a CSV: the series' identity (which decides its header) and its samples. The arrays
/// only need to outlive the call.
typedef struct tmdq_csv_column
{
    uint32_t       struct_size;
    int32_t        metric_type;         ///< tmdq_metric_type.
    const char*    name_utf8;           ///< The series' name as the plot shows it.
    const double*  x_values;            ///< Elapsed seconds from the recording's first sample.
    const double*  y_values;
    int32_t        source_id;           ///< 0 is written unqualified.
    int32_t        x_count;
    int32_t        y_count;
    int32_t        reserved;
} tmdq_csv_column;

#pragma pack(pop)

/* --- the frame-sync pattern file -------------------------------------------------------- */

typedef struct tmdq_frame_sync_file tmdq_frame_sync_file;

/// Reads a pattern file. A file that is missing, empty or unreadable reads as a file that says nothing (every
/// field empty or 0), as in the application, so this fails only for a NULL argument (TMDQ_ERR_BADARG).
TMDQ_API int32_t tmdq_frame_sync_file_read(const char* path_utf8, tmdq_frame_sync_file** out);
TMDQ_API int32_t tmdq_frame_sync_file_info_get(const tmdq_frame_sync_file* file, tmdq_frame_sync_file_info* out);
TMDQ_API void    tmdq_frame_sync_file_free(tmdq_frame_sync_file* file);   ///< Safe on NULL.
/// Writes a pattern file: the pattern and mask as given, the frame length and the two flags (Data Rate and
/// Sample Rate are deliberately not written). @return TMDQ_OK, TMDQ_ERR_BADARG for a NULL path, or TMDQ_ERR_IO.
TMDQ_API int32_t tmdq_frame_sync_file_write(const char* path_utf8, const char* pattern_utf8, const char* mask_utf8,
                                            int32_t bits_per_frame, int32_t inverted, int32_t randomized);

/* --- the receiver-parameters file (revision 1) -------------------------------------------- */

/// Reads a receiver-parameters file's scalar settings, as a Receiver SNR stream's setup dialog loads it
/// (readReceiverParams). A key the file does not carry keeps its value from @p defaults, so a host
/// passes what it is showing and gets back only what the file changes; a missing or unreadable file changes
/// nothing. The counts are read from [Receivers] (Count, ChannelsPerReceiver), else from the older [Parameters]
/// keys; a scale or a count that is not positive is ignored. @p defaults may be NULL for the application's defaults.
/// @return TMDQ_OK, or TMDQ_ERR_BADARG for a NULL path or output, or a struct_size that is too small.
TMDQ_API int32_t tmdq_receiver_params_read(const char* path_utf8, const tmdq_receiver_params* defaults,
                                           tmdq_receiver_params* out);
/// Writes a complete receiver-parameters file, as a Receiver SNR stream's setup dialog saves it
/// (saveReceiverParamsFile): the scalars, then a word map, which is @p word_map_source_utf8's when that
/// names a file that loads with at least one parameter in a frame of @p num_words_in_minor_frame words, and
/// otherwise the default map for @p params' receiver counts. NULL or empty means the default map. The file is
/// replaced, never merged. @return TMDQ_OK, TMDQ_ERR_BADARG (a NULL path or params, a struct_size that is too
/// small), or TMDQ_ERR_IO with the core's reason in tmdq_last_error(): no usable word map (for example more channels
/// than the frame has words), or the file could not be written.
TMDQ_API int32_t tmdq_receiver_params_save(const char* path_utf8, const tmdq_receiver_params* params,
                                           const char* word_map_source_utf8, int32_t num_words_in_minor_frame);
/// Words in a minor frame of @p bits_in_minor_frame bits, rounded up: a partly filled last word still takes a
/// slot (FrameSetup::wordsInMinorFrame). What tmdq_receiver_params_save's word count is made from.
TMDQ_API int32_t tmdq_words_in_minor_frame(int32_t bits_in_minor_frame);

/* --- template matching ------------------------------------------------------------------ */

typedef struct tmdq_match tmdq_match;

/// Compares a processing template's PCM channel ids with a file's as exact sets (order and repeats do not
/// matter; two empty sets match). @return TMDQ_OK with *@p out set; TMDQ_ERR_BADARG for a negative count or a
/// NULL array with a positive count.
TMDQ_API int32_t tmdq_template_match(const int32_t* template_ids, int32_t template_count, const int32_t* file_ids,
                                     int32_t file_count, tmdq_match** out);
TMDQ_API int32_t tmdq_match_info_get(const tmdq_match* match, tmdq_match_info* out);
TMDQ_API void    tmdq_match_free(tmdq_match* match);   ///< Safe on NULL.

/* --- CSV import and export -------------------------------------------------------------- */

typedef struct tmdq_csv tmdq_csv;

/// Parses the application's CSV export. @return TMDQ_OK with *@p out set; TMDQ_ERR_BADARG for a NULL;
/// TMDQ_ERR_NO_ROWS when the header is right and none of the data rows gives a sample, or TMDQ_ERR_PREPARE when the
/// file is unreadable, has the wrong header or has no data row.
TMDQ_API int32_t tmdq_csv_parse(const char* path_utf8, tmdq_csv** out);
/// Parses a phased array antenna's SNR log (revision 4, US10.0): "Time, Name, Polarity, Stream 1, ..." with an ISO
/// 8601 UTC time, three rows a sample (HPol, VPol, Comb). Each stream of each unit is three series, H, V and C:
/// `receiver_index` is the 1-based stream, `channel_index` the polarization (0, 1, 2) and `stream_order` the 1-based
/// unit. The result is read with the same tmdq_csv_info_get, tmdq_csv_series_get and tmdq_csv_free as tmdq_csv_parse's,
/// and `skipped_rows` counts the rows left out.
/// @return as tmdq_csv_parse.
TMDQ_API int32_t tmdq_phased_array_parse(const char* path_utf8, tmdq_csv** out);
TMDQ_API int32_t tmdq_csv_info_get(const tmdq_csv* csv, tmdq_csv_info* out);
TMDQ_API int32_t tmdq_csv_series_get(const tmdq_csv* csv, int32_t index, tmdq_csv_series_info* out);
TMDQ_API void    tmdq_csv_free(tmdq_csv* csv);   ///< Safe on NULL.
/// Writes @p count columns as the CSV the parser reads (CR LF, UTF-8 without a BOM, six decimals, one row per
/// distinct time, each column on the grid of its own sample period). @p columns is @p count pointers to structs that
/// carry their own struct_size; the time column reads as a day and time of day from @p base_day and
/// @p base_time_offset.
/// @return TMDQ_OK; TMDQ_ERR_BADARG for no columns, a NULL or short struct, a bad metric or counts that do not
/// match their arrays; TMDQ_ERR_IO when the file cannot be created or fully written.
TMDQ_API int32_t tmdq_csv_write(const char* path_utf8, const tmdq_csv_column* const* columns, int32_t count,
                                int32_t base_day, double base_time_offset);

/* --- clock stamps ----------------------------------------------------------------------- */

/// @p elapsed seconds after the first sample as "DDD:HH:MM:SS" (with ".mmm" if @p include_milliseconds), the
/// first sample being at @p base_day, @p base_time_offset seconds after midnight. Text out, snprintf-style.
TMDQ_API int32_t tmdq_clock_time_format(int32_t base_day, double base_time_offset, double elapsed,
                                        int32_t include_milliseconds, char* buffer, int32_t capacity);

/* ===========================================================================================
 * Series construction.
 *
 * The data half of what the plot does with a processed stream: which series it yields and what they are
 * called, the elapsed-time axis they share and the clock it hangs from, and the order an imported CSV's
 * streams are given. The samples stay where the host keeps them; these functions describe and decide.
 * ======================================================================================== */

#pragma pack(push, 8)

/// A processed stream as series on the shared axis.
typedef struct tmdq_series_set_info
{
    uint32_t       struct_size;
    int32_t        series_count;   ///< The stream's mode's two series (Lock % and accumulated missed frames;
                                   ///< BEP and estimated bit errors; bit error rate and counted bit errors), or one
                                   ///< per receiver channel; a metric the stream has no data for is left out.
    int32_t        elapsed_count;
    int32_t        reserved;
    const double*  elapsed;        ///< Seconds from the shared base to each sample; shared by every series.
} tmdq_series_set_info;

/// One series a processed stream yields, before the host gives it a color, visibility and an id.
typedef struct tmdq_series_spec
{
    uint32_t       struct_size;
    int32_t        metric_type;       ///< tmdq_metric_type.
    const char*    name_utf8;         ///< The legend/CSV name.
    const char*    stream_label_utf8;
    /// A view of the stream's data, y_count long, parallel to the set's elapsed array.
    const double*  y_values;
    double         y_min;             ///< Smallest value, NaN-aware: a NaN sample makes it NaN until the next sample
                                      ///< replaces it; DBL_MAX if there is none.
    double         y_max;             ///< Largest value, NaN-aware: a NaN sample leaves it as it was; -DBL_MAX if there
                                      ///< is none.
    int32_t        receiver_index;    ///< From the parameter name's last "_RCVR<N>"; 0 for a series that is not a
                                      ///< receiver's.
    int32_t        channel_index;     ///< 0-based count within the receiver among this stream's SNR series.
    int32_t        stream_order;      ///< The stream's PCM channel id.
    int32_t        stream_sequence;   ///< The stream's job index, for ordering streams in the legend.
    int32_t        source_id;
    int32_t        y_count;
} tmdq_series_spec;

/// Which stream a series belongs to: the same stream run again replaces its earlier series. Two streams are the
/// same only if the source, the label and the channel all agree.
typedef struct tmdq_stream_key
{
    uint32_t    struct_size;
    int32_t     source_id;
    const char* label_utf8;       ///< A view into the result it came from.
    int32_t     channel;          ///< PCM channel id.
    int32_t     reserved;
} tmdq_stream_key;

/// The clock the shared elapsed axis hangs from.
typedef struct tmdq_time_base_info
{
    uint32_t struct_size;
    int32_t  base_day;            ///< Day of year of the base, 1-based; 0 when there is none.
    double   base_abs_seconds;    ///< Absolute IRIG seconds of elapsed zero.
    double   base_time_offset;    ///< Seconds after midnight of the base.
} tmdq_time_base_info;

/// One series of an imported CSV, as far as giving its stream an order is concerned.
typedef struct tmdq_imported_series
{
    uint32_t    struct_size;
    int32_t     metric_type;      ///< tmdq_metric_type.
    const char* stream_label_utf8;
    int32_t     source_id;
    int32_t     stream_order;     ///< In: what the file gave (the channel id, for an SNR series). Out: the order.
} tmdq_imported_series;

#pragma pack(pop)

/* --- a stream as series ----------------------------------------------------------------- */

typedef struct tmdq_series_set tmdq_series_set;

/// Builds the series of a finished stream against a time base at @p base_abs_seconds. The set keeps the
/// stream's data alive, so the result may be freed first. @return TMDQ_OK, or TMDQ_ERR_BADARG for a NULL.
TMDQ_API int32_t tmdq_stream_result_series(const tmdq_stream_result* result, double base_abs_seconds,
                                           tmdq_series_set** out);
TMDQ_API int32_t tmdq_series_set_info_get(const tmdq_series_set* set, tmdq_series_set_info* out);
/// The @p index'th series. TMDQ_ERR_BADARG for an index out of range.
TMDQ_API int32_t tmdq_series_set_spec(const tmdq_series_set* set, int32_t index, tmdq_series_spec* out);
TMDQ_API void    tmdq_series_set_free(tmdq_series_set* set);   ///< Safe on NULL.

/// The key of the stream @p result came from.
TMDQ_API int32_t tmdq_stream_result_key(const tmdq_stream_result* result, tmdq_stream_key* out);
/// @return 1 if the two keys name the same stream, 0 if not, -1 for a NULL or short struct.
TMDQ_API int32_t tmdq_stream_key_equal(const tmdq_stream_key* a, const tmdq_stream_key* b);

/* --- the shared time base --------------------------------------------------------------- */

typedef struct tmdq_time_base tmdq_time_base;

/// A base with no time: day 0, time 0, absolute 0.
TMDQ_API int32_t tmdq_time_base_create(tmdq_time_base** out);
TMDQ_API void    tmdq_time_base_free(tmdq_time_base* base);   ///< Safe on NULL.
TMDQ_API int32_t tmdq_time_base_info_get(const tmdq_time_base* base, tmdq_time_base_info* out);
TMDQ_API int32_t tmdq_time_base_reset(tmdq_time_base* base);
/// Sets the day and time of day directly, as an imported CSV states them; the absolute base is not touched.
TMDQ_API int32_t tmdq_time_base_set_clock(tmdq_time_base* base, int32_t day, double offset);
/// Whether a source spanning [new_min_abs, new_max_abs] absolute seconds touches the data already loaded, which
/// spans from the base for @p existing_max_elapsed seconds (touching at one instant counts). Writes 0/1 to *out.
TMDQ_API int32_t tmdq_time_base_overlaps(const tmdq_time_base* base, double new_min_abs, double new_max_abs,
                                         double existing_max_elapsed, int32_t* out);
/// A stream whose first absolute sample is @p first_abs_seconds is being added; @p has_series is whether any
/// series remain once the stream it replaces is gone. With none the base becomes this sample (so it can move
/// later); otherwise it moves only earlier. Writes the seconds to ADD to every existing series' elapsed values
/// (0 when the base did not move) to *shift.
TMDQ_API int32_t tmdq_time_base_adopt(tmdq_time_base* base, double first_abs_seconds, int32_t has_series,
                                      double* shift);
/// A source was removed. @p has_earliest says whether any remaining series has a sample, and @p earliest_elapsed
/// is the smallest first elapsed value among them, against the current base. If that is later than the base, the
/// base moves up to it. Writes the seconds to SUBTRACT from every remaining series' elapsed values to *shift.
TMDQ_API int32_t tmdq_time_base_advance(tmdq_time_base* base, int32_t has_earliest, double earliest_elapsed,
                                        double* shift);

/* --- imported CSV streams --------------------------------------------------------------- */

/// Gives each imported series but SNR's the order of its stream (from the SNR series of the same label
/// in the same source, else a fresh order above every one in the file). SNR series are left as they are. Only
/// stream_order is written. @p series is @p count pointers to structs that carry their own struct_size.
/// @return TMDQ_OK; TMDQ_ERR_BADARG for a negative count, a NULL array with a positive count, a NULL or short
/// struct, or an unknown metric type.
TMDQ_API int32_t tmdq_assign_imported_stream_orders(tmdq_imported_series* const* series, int32_t count);

/* ===========================================================================================
 * Chart geometry (revision 2; a series' index, revision 3).
 *
 * What the plot draws, built by the core so every application strokes the same thing (plan decision D1): the
 * transforms between data and the plot area's pixels, a series' line (the samples in view only; above two samples a
 * pixel column, each column's mean) and the band from each column's minimum to its maximum, and the X ticks. A
 * series' index lets the band and the mean be looked up rather than walked.
 * The core's chartgeometry.h, translated by abi_chart.cpp.
 * ======================================================================================== */

#pragma pack(push, 8)

/// What a series is drawn against: the X range shown, the range of the Y axis the series is measured on, and the
/// plot area in pixels (screen Y grows downward; the area's bottom is top + height).
typedef struct tmdq_chart_view
{
    uint32_t struct_size;
    int32_t  reserved;
    double   x_lower;
    double   x_upper;
    double   y_lower;
    double   y_upper;
    double   left;
    double   top;
    double   width;
    double   height;
} tmdq_chart_view;

/// A series' geometry, in pixels.
typedef struct tmdq_geometry_info
{
    uint32_t      struct_size;
    int32_t       segment_count;
    const double* segments;      ///< segment_count x (x0, y0, x1, y1): the line, a gap having no segment across it.
    int32_t       band_count;    ///< Closed outlines, one per unbroken run of columns (tmdq_geometry_band).
    int32_t       decimated;     ///< 1 when drawn from the per-column envelope, 0 when sample by sample.
} tmdq_geometry_info;

#pragma pack(pop)

/// Which way tmdq_chart_transform converts.
typedef enum tmdq_chart_transform_kind
{
    TMDQ_X_TO_PIXEL = 0,   ///< An X value to a pixel column; the area's left edge for an X range that is not usable.
    TMDQ_PIXEL_TO_X = 1,   ///< A pixel column to an X value; the X range's lower end for an area with no width.
    /// A Y value to a pixel row, larger values higher; the area's bottom for an unusable Y range.
    TMDQ_Y_TO_PIXEL = 2,
    TMDQ_PIXEL_TO_Y = 3    ///< A pixel row to a Y value; the Y range's lower end for an area with no height.
} tmdq_chart_transform_kind;

typedef struct tmdq_geometry tmdq_geometry;

/// The line and band of the series (@p xs, @p ys), @p count samples, drawn in @p view. With @p sorted_x (see
/// tmdq_chart_sorted_x) only the samples in view, and one each side, are walked. The arrays are read during the call
/// only. @return TMDQ_OK with *@p out set; TMDQ_ERR_BADARG for a NULL output or view, a short view, a negative count,
/// or a NULL array with a positive count.
TMDQ_API int32_t tmdq_chart_geometry(const double* xs, const double* ys, int32_t count, int32_t sorted_x,
                                     const tmdq_chart_view* view, tmdq_geometry** out);
TMDQ_API int32_t tmdq_geometry_info_get(const tmdq_geometry* geometry, tmdq_geometry_info* out);
/// The @p index'th band: *@p points is *@p point_count (x, y) pairs, the columns' minima left to right and then their
/// maxima right to left. A view into the geometry. TMDQ_ERR_BADARG for an index out of range or a NULL.
TMDQ_API int32_t tmdq_geometry_band(const tmdq_geometry* geometry, int32_t index, const double** points,
                                    int32_t* point_count);
TMDQ_API void    tmdq_geometry_free(tmdq_geometry* geometry);   ///< Safe on NULL.

/// A series' values summarized once (revision 3), so that its per-pixel-column envelope is looked up rather than
/// walked: a zoomed-out view then costs time in proportion to the plot's width, not to the samples in view. It holds
/// no samples and depends on the values alone (not the times), so it outlives a shift of the series' times; it is
/// handed the values again with each geometry.
typedef struct tmdq_series_index tmdq_series_index;

/// Builds the index of @p count values @p ys, which are read during the call only. @return TMDQ_OK with *@p out set;
/// TMDQ_ERR_BADARG for a NULL output, a negative count or a NULL array with a positive count.
TMDQ_API int32_t tmdq_series_index_build(const double* ys, int32_t count, tmdq_series_index** out);
/// How many values @p index was built over; -1 for a NULL.
TMDQ_API int32_t tmdq_series_index_count(const tmdq_series_index* index);
TMDQ_API void    tmdq_series_index_free(tmdq_series_index* index);   ///< Safe on NULL.

/// tmdq_chart_geometry with an @p index built over the same @p count values @p ys (revision 3): the same line and
/// the same band, the envelope's columns and band exactly as walked and its mean line equal to rounding. The index is
/// used only with @p sorted_x; a NULL index is tmdq_chart_geometry. @return as tmdq_chart_geometry, and
/// TMDQ_ERR_BADARG for an index built over another count.
TMDQ_API int32_t tmdq_chart_geometry_indexed(const double* xs, const double* ys, int32_t count, int32_t sorted_x,
                                             const tmdq_series_index* index, const tmdq_chart_view* view,
                                             tmdq_geometry** out);

/// @return 1 when every time after the first is finite and none is smaller than the one before, else 0; -1 for a
/// negative count or a NULL array with a positive count.
TMDQ_API int32_t tmdq_chart_sorted_x(const double* xs, int32_t count);
/// @return 1 when [@p lower, @p upper] is a finite span of positive width, else 0.
TMDQ_API int32_t tmdq_chart_usable_range(double lower, double upper);
/// Converts @p value as @p kind says, against @p view, into *@p out. TMDQ_ERR_BADARG for a NULL, a short view or an
/// unknown kind.
TMDQ_API int32_t tmdq_chart_transform(const tmdq_chart_view* view, int32_t kind, double value, double* out);
/// @p count (at least 2) evenly spaced values from @p lower to @p upper, both ends included; none for a range that is
/// not usable. Written into @p ticks, snprintf-style: the return is how many there are, and at most @p capacity are
/// written. -1 for a negative capacity, a NULL buffer with a positive one, or a @p count above 65,536 (more than a
/// chart has pixels).
TMDQ_API int32_t tmdq_chart_ticks(double lower, double upper, int32_t count, double* ticks, int32_t capacity);
/// Round ticks for a value axis (revision 4): the multiples, inside [@p lower, @p upper], of the 1, 2 or 5 times a
/// power of ten nearest the span divided evenly into @p count (so about @p count of them, and the axis's own ends only
/// when they are such multiples); none for a range that is not usable. Written and refused as tmdq_chart_ticks is.
TMDQ_API int32_t tmdq_chart_round_ticks(double lower, double upper, int32_t count, double* ticks, int32_t capacity);
/// Ticks for a time axis: a round step at least the span divided evenly into @p count, on the round clock times inside
/// [@p lower, @p upper], @p origin being the clock time of x = 0 (below a second a tick, 1, 2 or 5 times a power of ten
/// down to 1 ms; below that, tmdq_chart_ticks). Written as tmdq_chart_ticks writes.
TMDQ_API int32_t tmdq_chart_time_ticks(double lower, double upper, int32_t count, double origin, double* ticks,
                                       int32_t capacity);

#ifdef __cplusplus
}
#endif

#endif /* TMDQ_ABI_H */
