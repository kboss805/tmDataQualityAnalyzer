/**
 * @file streammode.h
 * @brief How a single PCM stream is processed.
 *
 * Its own header so the core's input (ProcessingParams) can name a mode without pulling in
 * anything else.
 */

#ifndef STREAMMODE_H
#define STREAMMODE_H

/**
 * @brief How a single PCM stream should be processed.
 *
 * - ReceiverChannelInfo: extracts calibrated receiver-channel (SNR) values from
 *   the minor frame using a Receiver Parameters TOML (word map + calibration).
 * - FrameSyncLockStats: only measures frame-sync lock percentage; no receiver
 *   parameters required.
 * - DqmDqe: reads the Data Quality Metric of each Data Quality Encapsulation block (IRIG 106 Chapter 2,
 *   Appendix 2-G) and gives each window's bit error probability (version 4.0).
 */
enum class StreamMode
{
    ReceiverChannelInfo = 0,
    FrameSyncLockStats  = 1,
    DqmDqe              = 2,
};

#endif // STREAMMODE_H
