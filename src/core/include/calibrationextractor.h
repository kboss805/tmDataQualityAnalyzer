/**
 * @file calibrationextractor.h
 * @brief Drives a single-stream raw extraction over a calibration Chapter 10
 *        file and builds per-channel non-linear calibration profiles (US5.3).
 *
 * Reuses the production pipeline (Ch10PacketReader + FrameProcessor) on its own
 * worker threads, but configures the word map with unit slope / zero offset so
 * the per-channel output is the raw count averaged over a short window, sized
 * from the frame rate (kFramesPerExtractWindow frames) and clamped to 100 to
 * 200 ms.
 * StepDetector then turns each channel's raw series into a CalibrationProfile.
 *
 * A plain class. Lifecycle: construct, call start() with a `ProcessingEvents` sink,
 * wait for `processingFinished`, then read results() and summary(). The sink is called from the
 * extraction's own threads - the thread inside start() for a failure before anything runs, the
 * reader thread for its log lines and progress, and the driver thread for the worker's lines, the
 * channel lines and the end - so it must be safe to call from any of them. The C ABI's sink
 * (`abi_events.h`) passes each call straight to the host's callbacks, which `tmdq_abi.h` documents as
 * called from the library's own threads. `processingFinished` is always the LAST call,
 * and nothing in the extraction is still running when it arrives except the driver returning.
 *
 * Step detection runs on the driver thread, not on the caller's, so a modal progress dialog stays
 * responsive while it works.
 */

#ifndef CALIBRATIONEXTRACTOR_H
#define CALIBRATIONEXTRACTOR_H

#include <atomic>
#include <filesystem>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "calibrationprofile.h"
#include "framesync.h"
#include "processedstreamdata.h"
#include "processingevents.h"
#include "processingparams.h"
#include "stepdetector.h"

class Ch10PacketReader;
class FrameProcessor;
class FrameSetup;
class PacketQueue;

/// @brief Per-channel outcome of a calibration extraction run.
///
/// What step detection found is inherited whole from `StepDetector::Result` (the profile, the plateau
/// counts, the outcome, the thresholds, the saturation and unresolved steps, the sweep length), so the
/// two cannot drift apart; this adds only which channel it describes and whether it had data.
struct CalibrationChannelResult : StepDetector::Result
{
    std::string name;            ///< Parameter/channel name (e.g. "L_RCVR1"), UTF-8.
    int         word = -1;       ///< Zero-based word index within the minor frame.
    bool        hadData = false; ///< Whether any samples were extracted for this channel.
};

/// @brief Extracts non-linear calibration profiles from a calibration Ch10 file.
class CalibrationExtractor
{
    friend struct CalibrationExtractorTestAccess;   ///< Reaches the reader and the queue to act at a chosen moment.

public:
    /// @brief Inputs for one extraction run, gathered from the Extract Calibration dialog.
    struct Request
    {
        std::filesystem::path calFilename;   ///< Calibration .ch10 file.
        int     timeChannelId = -1;          ///< Time channel ID (from the parent dialog).
        int     pcmChannelId = -1;           ///< PCM channel ID of the stream being calibrated.
        /// How the bits are recovered: sync pattern and mask, frame length, code format, data rate
        /// and the file-level byte order. MUST match the main run or the extracted raw counts
        /// won't line up with it - which is why both build their parameters from this one
        /// description (`applyAcquisition`), including the byte order, which is raw-affecting.
        Acquisition acquisition;
        /// Word-map TOML; callers resolve the shipped default.toml here so the map matches the main run (empty only if
        /// that file is missing).
        std::filesystem::path receiverParamsToml;
        /// True when receiverParamsToml is that shipped default rather than a file the user named: an unusable default
        /// is then passed over for the sequential grid, with a warning, exactly as the main run passes it over.
        bool    receiverParamsIsDefault = false;
        int     numReceivers = 0;            ///< Sequential-grid fallback, used only when receiverParamsToml is empty.
        int     receiverChannels = 0;        ///< Sequential-grid fallback, used only when receiverParamsToml is empty.
        std::vector<StepDefinition> steps;   ///< Expected steps parsed from the step-config TOML.
        /// Seconds of the cal recording to ignore at the START before step detection (skip signal-generator turn-on
        /// transients).
        double  clipStartSec = 0.0;
        /// Seconds of the cal recording to ignore at the END before step detection.
        double  clipEndSec = 0.0;
    };

    CalibrationExtractor();
    /// Cancels a run still in flight and waits for it to end.
    ~CalibrationExtractor();

    CalibrationExtractor(const CalibrationExtractor&) = delete;
    CalibrationExtractor& operator=(const CalibrationExtractor&) = delete;

    /**
     * @brief Begins an extraction. Ignored if one is already running.
     *
     * Everything that can fail before any work starts - no steps, a word map that cannot be
     * used, a recording that cannot be opened, a setup that throws - is reported before this returns, on the calling
     * thread: `errorOccurred`, then `processingFinished(false)`. Otherwise the work runs on a
     * driver thread and this returns at once.
     *
     * @param[in] events Where reports go; shared so it outlives the driver thread.
     */
    void start(const Request& request, std::shared_ptr<ProcessingEvents> events);

    /// Requests a cooperative abort of the extraction in flight; it ends with
    /// `processingFinished(false)` and the summary "Calibration extraction canceled.".
    void cancel();

    /// @return True from start() until just before `processingFinished` is reported.
    bool running() const { return m_running; }

    /// Blocks until the extraction's driver thread has ended (at once if there is none). Not from a sink
    /// call: those arrive on that thread.
    void wait();

    /// @return Per-channel results (valid once `processingFinished` has been reported).
    const std::vector<CalibrationChannelResult>& results() const { return m_results; }
    /// @return Error message if the run failed (empty on success and on a cancel).
    std::string error() const;
    /// @return What the run came to, for the status line: "Calibrated N of M channel(s).", the
    ///         failure's reason, or the cancel notice. Valid once `processingFinished` arrives.
    std::string summary() const { return m_summary; }
    /// @return True if Clip Start + Clip End would have left nothing of the
    ///         recording, so both were ignored and the whole recording was used.
    ///         Reported because the dialog otherwise gives no sign the values the
    ///         operator typed had no effect.
    bool clipIgnored() const { return m_clip_ignored; }
    /// @return Length of the extracted recording in seconds (valid after the run finishes).
    double recordingSeconds() const { return m_recording_sec; }

    // The operator-facing report of the results is `calibrationReport` (calibrationreport.h).

private:
    class Relay;

    /// start() after it has claimed the extractor: the setup, then the driver thread.
    void startRun(const Request& request, std::shared_ptr<ProcessingEvents> events);
    bool buildFrameSetup(const Request& request, int wordsInMinorFrame, std::string& error);
    /// The driver thread's body: driveRun() inside the boundary that turns a throw into a failed extraction.
    void drive();
    /// Runs the reader (on @p reader_thread, which it starts) and the worker, waits for both, detects, reports.
    void driveRun(const std::shared_ptr<Ch10PacketReader>& reader, const std::shared_ptr<FrameProcessor>& worker,
                  PacketQueue* queue, std::thread& reader_thread);
    /// Marks the run failed by a throw (exceptionboundary.h), keeping @p reason if it is the first.
    void noteThrown(const std::string& reason);
    /// Makes the first throw's reason the run's error() and returns it.
    std::string adoptThrownReason();
    /// Turns the worker's raw series into per-channel results; reports a line per channel.
    int buildResults(const ProcessedStreamData& data);
    /// Ends the run: records @p summary, releases the pipeline, reports, and is last.
    void finish(bool success, const std::string& summary, bool is_error);

    EventReporter                     m_report;    ///< Where reports go; set by start().
    std::shared_ptr<Relay>            m_relay;     ///< What the reader and worker report to.

    mutable std::mutex m_mutex;                    ///< Guards the pipeline pointers and m_error.
    std::shared_ptr<Ch10PacketReader> m_reader;    ///< Shared with the reader thread's body.
    std::shared_ptr<FrameProcessor>   m_worker;    ///< Shared with the worker thread's body.
    std::unique_ptr<PacketQueue>      m_queue;
    std::unique_ptr<FrameSetup>       m_frame_setup;

    ProcessingParams  m_params;
    std::vector<StepDefinition> m_steps;
    double            m_sample_period_sec = 0.0;
    double            m_clip_start_sec = 0.0; ///< Cal seconds to ignore at the start before step detection.
    double            m_clip_end_sec = 0.0;   ///< Cal seconds to ignore at the end before step detection.
    bool              m_clip_ignored = false; ///< The clips exceeded the recording and were ignored.
    double            m_recording_sec = 0.0;  ///< Extracted recording length, in seconds.
    std::vector<CalibrationChannelResult> m_results;
    std::string       m_error;
    std::string       m_summary;
    std::atomic<bool> m_canceled{false};
    std::atomic<bool> m_worker_ok{false};
    std::atomic<bool> m_thrown{false};       ///< The reader or the driver threw: the run fails with m_thrown_reason.
    std::string       m_thrown_reason;       ///< Under m_mutex: what the first throw was.
    std::atomic<bool> m_running{false};
    std::thread       m_driver;
    std::mutex        m_wait_mutex;                ///< Held by wait() across its join.
};

#endif // CALIBRATIONEXTRACTOR_H
