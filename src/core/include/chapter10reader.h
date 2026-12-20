/**
 * @file chapter10reader.h
 * @brief Reads IRIG 106 Chapter 10 file metadata and lists its channels.
 *
 * Code largely taken from irig106utils github.
 * Created by Lap Doan
 */

#ifndef CHAPTER10READER_H
#define CHAPTER10READER_H

#include <cstdint>
#include <filesystem>
#include <map>
#include <string>
#include <utility>
#include <vector>

#include "irig106ch10.h"
#include "i106_time.h"
#include "i106_decode_tmats.h"

#include "channeldata.h"


/**
 * @brief Reads IRIG 106 Chapter 10 file metadata and lists its channels.
 *
 * Wraps the irig106utils C library to open .ch10 files, enumerate time and PCM
 * channels from the TMATS record, and provide channel/time accessors. PCM frame
 * extraction is handled by FrameProcessor.
 *
 * A plain class: text is UTF-8 `std::string`, the path is a
 * `std::filesystem::path`, and a failed load leaves its reason in lastError():
 * loading is synchronous, on the caller's thread, so the caller already knows when
 * to look. A host reads the channel lists through the C ABI.
 */
class Chapter10Reader
{
public:
    Chapter10Reader();
    /// Frees the decoded TMATS tree, which irig106 allocates and only gives back when asked.
    ~Chapter10Reader();

    // Rule of 5: Delete copy/move operations to manage resources safely
    Chapter10Reader(const Chapter10Reader&) = delete;
    Chapter10Reader& operator=(const Chapter10Reader&) = delete;
    Chapter10Reader(Chapter10Reader&&) = delete;
    Chapter10Reader& operator=(Chapter10Reader&&) = delete;

    /// Empties the channels and the lists that name them.
    void clearSettings();

    /**
     * @brief Scans the file for TMATS metadata and catalogs all channels.
     *
     * Replaces whatever a previous load left behind (the channels and the lists that name them) once
     * the new file has opened; a file that fails to open leaves the old contents alone.
     *
     * @param[in] filename Path to the .ch10 file, opened in the process code page (the
     *            UTF-8 manifest makes that UTF-8, which is what lets a non-ASCII folder open).
     * @return true if channels were loaded successfully. On failure lastError() says why.
     */
    bool loadChannels(const std::filesystem::path& filename);

    /// @return Why the last loadChannels() failed, or empty if it succeeded (or none ran).
    const std::string& lastError() const { return m_last_error; }

    /// @return (channel ID, bare name) for every PCM channel, in list order.
    std::vector<std::pair<int, std::string>> getPCMChannelList() const;
    /// @return (channel ID, bare name) for every time channel, in channel-id order.
    std::vector<std::pair<int, std::string>> getTimeChannelList() const;

    /**
     * @brief Returns the TMATS-declared bit rate for a PCM channel.
     * @param[in] channel_id PCM channel ID to look up.
     * @return Bit rate in bits/second, or 0 if not found in TMATS.
     */
    double getTmatsDataRateBps(int channel_id) const;

    /**
     * @brief Returns a PCM channel's TMATS data type format (R-x\PDTF-n, IRIG 106-22 Chapter 9).
     * @param[in] channel_id PCM channel ID to look up.
     * @return 2 for a channel of DQE packets (dqe::kTmatsDataTypeFormatDqe), 1 for PCM Format 1; 0 if TMATS gives none
     *         (as every recording before 106-22 does), one that is not a whole number from 0 to 99, or no such channel.
     */
    int getTmatsDataTypeFormat(int channel_id) const;

    int getFirstTimeChannelID() const; ///< @return Channel ID of the first time channel, or -1 if none.
    int getFirstPCMChannelID() const;  ///< @return Channel ID of the first PCM channel, or -1 if none.

private:
    /// Closes the Chapter 10 file a load opened, if it is still open. The caller holds the setup lock (irig106lock.h).
    void closeFile();
    /// (channel ID, bare name) for each of @p channel_ids, in their order.
    std::vector<std::pair<int, std::string>> channelList(const std::vector<int>& channel_ids) const;
    void applyTmatsNames();
    void categorizeChannels();

    Irig106::EnI106Status m_status;                             ///< Last irig106 API return status.
    int m_file_handle;                                          ///< irig106 file handle.
    /// m_file_handle is open and is this reader's to close.
    bool m_file_open = false;
    std::string m_last_error;                                   ///< Reason the last load failed; empty on success.

    Irig106::SuI106Ch10Header m_header;                         ///< Reusable packet header buffer.
    std::vector<uint8_t> m_buffer;                              ///< Packet data read buffer.
    Irig106::SuTmatsInfo m_tmats_info;                          ///< TMATS info structure.

    std::map<int, ChannelData> m_channel_data; ///< All channels discovered in the file, by id.
    std::vector<int> m_time_channels;          ///< Ids of channels with type "TIMEIN", in id order.
    std::vector<int> m_pcm_channels;           ///< Ids of channels with type "PCMIN", in id order.
};

#endif // CHAPTER10READER_H
