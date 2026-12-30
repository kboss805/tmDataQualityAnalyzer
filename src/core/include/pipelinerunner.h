/**
 * @file pipelinerunner.h
 * @brief Runs the single-reader / parallel-worker processing pipeline.
 *
 * One `Ch10PacketReader` reads the recording once and fans each PCM packet out to a
 * `PacketQueue` per stream; one `FrameProcessor` per stream drains its queue on a thread of its
 * own. This class owns that whole arrangement - the queues, the reader, the threads, the order they
 * start and stop in, and what a stream's result is stamped with - so the C ABI over the core
 * (`abi_run.cpp`) is a thin wrapper around it instead of carrying its own copy.
 *
 * **Threading.** `start()` resolves the recording's TMATS synchronously on the calling thread and
 * returns at once; everything after that happens on the runner's own threads: one per stream, and
 * one that reads the file, which is also the thread that reports the end. The sink's methods are
 * called from those threads, so a sink that needs them somewhere else (the UI thread) does its own
 * hand-off. What a sink can rely on:
 *
 *  - `logMessage` / `errorOccurred`: from the reader thread or any stream's thread; per source, in
 *    the order they were raised.
 *  - `progressUpdated`: from the reader thread only.
 *  - `streamProcessed`: from the thread of the stream it describes, after that stream's last log
 *    line, and only for a stream that completed successfully in a run that was not canceled.
 *  - `processingFinished`: from the reader thread, once, LAST - after every `streamProcessed` and
 *    after every other thread has ended and every resource has been released. `success` is true if
 *    at least one stream completed, the run was not canceled, and none of its threads threw.
 *
 * **Exceptions.** None leaves a thread of the run (it would end the host process). One thrown by a
 * stream (its processing, or the sink's `streamProcessed`) is reported through `errorOccurred`, drops
 * that stream's result and closes its queue, so the other streams finish and deliver; one thrown on the
 * reader thread (the read, or a stream thread that could not start) is reported, closes every queue
 * and drops every result not yet delivered, since no stream was handed the whole recording.
 * Either way the run ends with `processingFinished(false)`. One thrown by `processingFinished` itself
 * is dropped.
 *
 * A sink must not call `start()` on the runner from inside one of these calls: that would join
 * the thread it is running on. The C ABI asks the same of a host's callbacks (`tmdq_abi.h`).
 */

#ifndef PIPELINERUNNER_H
#define PIPELINERUNNER_H

#include <atomic>
#include <cstddef>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "framesetup.h"
#include "processedstreamdata.h"
#include "processingevents.h"
#include "processingparams.h"

class Ch10PacketReader;
class FrameProcessor;
class PacketQueue;

/**
 * @brief One unit of work: a stream's parameters plus its frame parameter table.
 */
struct StreamJob
{
    ProcessingParams            params;     ///< Fully-validated parameters for this stream.
    std::shared_ptr<FrameSetup> frameSetup; ///< The word-map / calibration table; the runner keeps it alive
                                            ///< for as long as the stream can run. Shared so a job stays copyable.
};

/**
 * @brief Where a pipeline run reports to: the four `ProcessingEvents` calls, plus each stream's result.
 *
 * `processingFinished` here means the whole RUN is over (not one stream); see pipelinerunner.h
 * for which thread each call arrives on.
 */
class PipelineEvents : public ProcessingEvents
{
public:
    /// One stream's finished result, with `jobIndex` (its position in the job list) and `sourceId` set.
    virtual void streamProcessed(ProcessedStreamData data) = 0;
};

/**
 * @brief Runs a set of stream jobs over one recording, concurrently.
 */
class PipelineRunner
{
    friend struct PipelineRunnerTestAccess;   ///< Reaches a stream's processor to end it without a cancel.

public:
    PipelineRunner();
    /// Cancels a run still in flight and waits for it to end.
    ~PipelineRunner();

    PipelineRunner(const PipelineRunner&)            = delete;
    PipelineRunner& operator=(const PipelineRunner&) = delete;
    PipelineRunner(PipelineRunner&&)                 = delete;
    PipelineRunner& operator=(PipelineRunner&&)      = delete;

    /**
     * @brief Starts @p jobs over the recording @p source names.
     *
     * There is one reader, so the file and time channel are the run's, not each job's. A failure before any thread
     * starts - no jobs, a recording that cannot be opened, a stream whose channel the recording does not have -
     * returns false with the reason in @p error and reports nothing to @p events; the jobs and their frame setups are
     * released. Returns false too, with a reason, if a run is already in flight, and if the setup throws (the runner
     * is then as it was, and starts again).
     *
     * @param[in]  source The recording and its time channel.
     * @param[in]  jobs   The streams to process. Job i's result carries `jobIndex == i`.
     * @param[in]  events Where reports go; shared so it outlives the threads that call it.
     * @param[out] error  Why the run could not start.
     * @return true if the run started; then exactly one `processingFinished` will follow.
     */
    bool start(const RunSource& source, std::vector<StreamJob> jobs, std::shared_ptr<PipelineEvents> events,
               std::string& error);

    /// Requests a cooperative stop of the run in flight; it ends with `processingFinished(false)`.
    /// Safe from any thread; does nothing when no run is in flight.
    void cancel();

    /// @return True from a successful start() until just before `processingFinished` is reported.
    bool running() const { return m_running; }

    /// Blocks until the run's threads have all ended (immediately if there is none).
    void wait();

private:
    class Relay;

    /// start() after it has claimed the runner: the setup, which releases the claim itself on each failure it returns.
    bool startRun(const RunSource& source, std::vector<StreamJob> jobs, std::shared_ptr<PipelineEvents> events,
                  std::string& error);

    /// The reader thread's body: start the stream threads, read, wait for them, report the end.
    void drive();
    /// One stream's thread body: process, then deliver the result if it earned one.
    void runStream(std::size_t index);
    /// Ends the run: releases the pipeline, then reports. Called by drive() once every thread ended.
    void finish();
    /// Gives back the pipeline a run built (its processors, reader, queues and jobs, in that order), under the
    /// lock cancel() takes: what a failed start and the end of a run both do.
    void releasePipeline();
    /// Reports @p message as an error and marks the run failed: it ends with `processingFinished(false)`. What a run's
    /// thread does with an exception it caught (exceptionboundary.h) instead of letting it end the process.
    void failRun(const std::string& message);

    std::shared_ptr<PipelineEvents> m_events;

    mutable std::mutex m_mutex;                              ///< Guards the pipeline objects below against cancel().
    std::vector<StreamJob>                         m_jobs;
    std::vector<std::unique_ptr<PacketQueue>>      m_queues;   ///< One per job; params.packetQueue points here.
    std::vector<std::shared_ptr<FrameProcessor>>   m_workers;  ///< One per job.
    std::shared_ptr<Ch10PacketReader>              m_reader;

    std::atomic<bool> m_canceled{false};
    std::atomic<bool> m_any_success{false};
    std::atomic<bool> m_failed{false};                       ///< A thread of the run threw (failRun()).
    std::atomic<bool> m_read_failed{false};                  ///< The reader thread threw: no stream saw all the data.
    std::atomic<bool> m_running{false};
    std::thread       m_driver;                              ///< The reader thread, which also ends the run.
    std::mutex        m_wait_mutex;                          ///< Held by wait() across its join.
};

#endif // PIPELINERUNNER_H
