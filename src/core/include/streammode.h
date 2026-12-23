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
 * - BitErrorRate: compares every bit of a stream that carries PRN11 or PRN15 with the sequence and gives each
 *   window's measured bit error rate (version 4.0; prnbitcheck.h). No frame is searched for.
 */
enum class StreamMode
{
    ReceiverChannelInfo = 0,
    FrameSyncLockStats  = 1,
    DqmDqe              = 2,
    BitErrorRate        = 3,
};

/// The sequence a Bit Error Rate stream carries. The values are the sequences' orders, as a host gives them.
enum class PrnPattern
{
    None  = 0,
    Prn11 = 11,   ///< x^11 + x^9 + 1: each bit the sum of the 9th and 11th before it; 2,047 bits a period.
    Prn15 = 15,   ///< x^15 + x^14 + 1: each bit the sum of the 14th and 15th before it; 32,767 bits a period.
};

#endif // STREAMMODE_H
