/**
 * @file channeldata.h
 * @brief Metadata for a single channel within a Chapter 10 recording.
 *
 * Created by Lap Doan
 */

#ifndef CHANNELDATA_H
#define CHANNELDATA_H

#include <string>

/**
 * @brief Stores metadata for one data channel found in a Chapter 10 file.
 *
 * Each channel has an ID, a type (e.g., "TIMEIN" or "PCMIN"), a human-readable
 * name from the TMATS record, and a packet count. Text is UTF-8 `std::string`;
 * the layers that show it convert at their own boundary.
 */
class ChannelData
{
public:
    /// @param[in] channel_id Numeric channel identifier from the Chapter 10 header.
    explicit ChannelData(int channel_id) : m_channel_id(channel_id) {}
    ~ChannelData() = default;
    ChannelData(const ChannelData&) = default;
    ChannelData& operator=(const ChannelData&) = default;
    ChannelData(ChannelData&&) = default;
    ChannelData& operator=(ChannelData&&) = default;

    int channelID() const { return m_channel_id; }                      ///< @return The channel identifier.
    const std::string& channelType() const { return m_channel_type; }  ///< @return The TMATS channel type string.
    const std::string& channelName() const { return m_channel_name; }  ///< @return The human-readable channel name.
    /// @return Packets read for this channel during channel discovery (see incrementChannelCount()).
    int channelCount() const { return m_channel_count; }

    /// @param[in] channel_type TMATS channel type (e.g., "PCMIN").
    void setChannelType(const std::string& channel_type) { m_channel_type = channel_type; }
    /// @param[in] channel_name Human-readable name from the TMATS data source.
    void setChannelName(const std::string& channel_name) { m_channel_name = channel_name; }
    /// @return A PCM channel's TMATS data type format (R-x\PDTF-n): 1 for PCM Format 1, 2 for DQE packets
    /// (dqe::kTmatsDataTypeFormatDqe); 0 when TMATS gives none, or one that is not a number.
    int dataTypeFormat() const { return m_data_type_format; }
    /// @param[in] format The TMATS data type format, 0 for none.
    void setDataTypeFormat(int format) { m_data_type_format = format; }
    /// Counts one more packet of this channel read by Chapter10Reader::loadChannels. That scan
    /// stops at the first TMATS packet that parses, so the count is normally 1 for the TMATS
    /// channel and 0 for every channel TMATS lists - not the channel's packets in the recording.
    void incrementChannelCount() { m_channel_count++; }

private:
    int m_channel_id;            ///< Numeric channel identifier.
    std::string m_channel_type;  ///< TMATS channel type string.
    std::string m_channel_name;  ///< Human-readable channel name.
    int m_channel_count = 0;     ///< Packets read for this channel during channel discovery.
    int m_data_type_format = 0;  ///< TMATS R-x\PDTF-n, 0 for none.
};

#endif // CHANNELDATA_H
