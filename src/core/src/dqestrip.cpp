/**
 * @file dqestrip.cpp
 * @brief Strip DQM/DQE Header: see dqestrip.h.
 */

#include "dqestrip.h"

#include <algorithm>
#include <array>
#include <cerrno>
#include <chrono>
#include <cmath>
#include <cstdlib>
#include <format>
#include <fstream>
#include <limits>
#include <map>
#include <random>
#include <stdexcept>
#include <system_error>
#include <thread>
#include <utility>

#include "ch10packetwriter.h"
#include "ch10setup.h"
#include "constants.h"
#include "exceptionboundary.h"
#include "processingevents.h"
#include "textfile.h"
#include "textparse.h"

namespace dqestrip {

namespace {

/// The TMATS attributes as code -> (offset of the value, its length); codes are unique in a well-formed TMATS.
std::map<std::string, std::pair<std::size_t, std::size_t>> attributeSpans(const std::string& tmats)
{
    std::map<std::string, std::pair<std::size_t, std::size_t>> spans;
    std::size_t at = 0;
    while (at < tmats.size())
    {
        const std::size_t end = tmats.find(';', at);
        if (end == std::string::npos)
        {
            break;
        }
        // Looked for inside the attribute alone: to the end of the text, a tail of semicolons with no colon cost the
        // square of its length.
        const auto name_end = std::find(tmats.begin() + static_cast<std::ptrdiff_t>(at),
                                        tmats.begin() + static_cast<std::ptrdiff_t>(end), ':');
        const auto colon = static_cast<std::size_t>(name_end - tmats.begin());
        if (colon < end)
        {
            std::size_t start = at;
            while (start < colon && (tmats[start] == '\r' || tmats[start] == '\n' || tmats[start] == ' '))
            {
                ++start;
            }
            spans[tmats.substr(start, colon - start)] = {colon + 1, end - colon - 1};
        }
        at = end + 1;
    }
    return spans;
}

/// The data source whose track number (R-x\TK1-n) is the channel: its record ("R-1") and index ("11"), or empty.
std::pair<std::string, std::string> dataSource(
    const std::string& tmats, const std::map<std::string, std::pair<std::size_t, std::size_t>>& spans, int channelId)
{
    for (const auto& [code, span] : spans)
    {
        int track = 0;
        if (code.starts_with("R-") && code.find("\\TK1-") != std::string::npos &&
            // Read as the analysis reads a track number: "011" and " 11" name channel 11.
            textparse::parseInteger(tmats.substr(span.first, span.second), track) && track == channelId)
        {
            return {code.substr(0, code.find('\\')), code.substr(code.find("\\TK1-") + 5)};
        }
    }
    return {};
}

/// Digits grouped by thousands, as the application's log writes counts.
std::string grouped(std::uint64_t value)
{
    std::string digits = std::to_string(value);
    for (std::ptrdiff_t at = static_cast<std::ptrdiff_t>(digits.size()) - 3; at > 0; at -= 3)
    {
        digits.insert(static_cast<std::size_t>(at), 1, ',');
    }
    return digits;
}

} // namespace

std::string repeatedChannelError(const std::vector<ChannelRequest>& channels)
{
    for (std::size_t i = 0; i < channels.size(); ++i)
    {
        for (std::size_t earlier = 0; earlier < i; ++earlier)
        {
            if (channels[earlier].channelId == channels[i].channelId)
            {
                return std::format("Channel {}: asked for more than once.", channels[i].channelId);
            }
        }
    }
    return {};
}

bool scaleTmatsBitRate(std::string& tmats, int channelId, std::uint32_t numerator, std::uint32_t denominator,
                       std::uint32_t& oldRate, std::uint32_t& newRate)
{
    const auto spans = attributeSpans(tmats);
    const auto [record, index] = dataSource(tmats, spans, channelId);
    if (record.empty())
    {
        return false;
    }
    // The data source's link name (R-x\CDLN-n), then the P record of that name (P-y\DLN) and its bit rate (P-y\D2).
    const auto linkSpan = spans.find(record + "\\CDLN-" + index);
    if (linkSpan == spans.end())
    {
        return false;
    }
    const std::string link = tmats.substr(linkSpan->second.first, linkSpan->second.second);
    std::string rateCode;
    for (const auto& [code, span] : spans)
    {
        if (code.starts_with("P-") && code.ends_with("\\DLN") && tmats.substr(span.first, span.second) == link)
        {
            rateCode = code.substr(0, code.size() - 4) + "\\D2";
            break;
        }
    }
    const auto rate = spans.find(rateCode);
    if (rateCode.empty() || rate == spans.end() || denominator == 0)
    {
        return false;
    }
    // As the analysis reads it (Chapter10Reader::getTmatsDataRateBps): a number, in exponent or decimal form too, and
    // nothing after it. One that rounds to no bit a second, or is past what the rate is held in, is no rate.
    const std::string text = tmats.substr(rate->second.first, rate->second.second);
    double stated = 0.0;
    if (!textparse::parseDouble(text, stated) || !(stated >= 0.5) ||
        stated > static_cast<double>(std::numeric_limits<std::uint32_t>::max()))
    {
        return false;
    }
    oldRate = static_cast<std::uint32_t>(std::llround(stated));
    newRate = static_cast<std::uint32_t>(std::llround(static_cast<double>(oldRate) * numerator / denominator));
    tmats.replace(rate->second.first, rate->second.second, std::to_string(newRate));
    return true;
}

void RateMeter::add(std::uint64_t bits, std::uint64_t relativeTime)
{
    // A packet's tag is its first bit's time, so its own bits fill the time to the next packet.
    if (m_any && relativeTime > m_time && m_bits != 0)
    {
        m_intervals.push_back({m_bits, relativeTime - m_time});
    }
    m_any  = true;
    m_bits = bits;
    m_time = relativeTime;
}

double RateMeter::bitsPerSecond() const
{
    if (m_intervals.size() < kMinIntervals)
    {
        return 0.0;
    }
    const auto rateOf = [](const Interval& i) {
        return static_cast<double>(i.bits) * PCMConstants::k100NsPerSecond / static_cast<double>(i.ticks);
    };
    std::vector<double> rates(m_intervals.size());
    std::transform(m_intervals.begin(), m_intervals.end(), rates.begin(), rateOf);
    const auto middle = rates.begin() + static_cast<std::ptrdiff_t>(rates.size() / 2);
    std::nth_element(rates.begin(), middle, rates.end());
    const double median = *middle;
    std::uint64_t bits = 0, ticks = 0;
    for (const Interval& i : m_intervals)
    {
        if (std::abs(rateOf(i) - median) <= median / 2)
        {
            bits  += i.bits;
            ticks += i.ticks;
        }
    }
    return static_cast<double>(bits) * PCMConstants::k100NsPerSecond / static_cast<double>(ticks);
}

bool rateLeavesHeadersOut(std::uint32_t statedRate, double measuredRate, std::uint32_t payloadBits)
{
    if (statedRate == 0 || payloadBits == 0)
    {
        return false;
    }
    // The headers' share of the payload: the two readings of a stated rate are this far apart, so half of it decides.
    const double overhead = static_cast<double>(dqe::kHeaderBits) / payloadBits;
    const double excess   = measuredRate / statedRate - 1.0;
    return std::abs(excess - overhead) < overhead / 2;
}

// ---------------------------------------------------------------------------------------------------------------
// ChannelStripper

ChannelStripper::ChannelStripper(const dqe::Settings& settings)
    : m_sync(settings.syncWord), m_period(std::uint64_t{settings.payloadBits} + dqe::kHeaderBits)
{
}

void ChannelStripper::push(std::span<const std::uint8_t> data)
{
    Packet packet;
    packet.start = streamEnd();
    packet.end   = packet.start + 8 * data.size();
    // As the app's reader: an odd-length packet is never swapped.
    packet.swap  = data.size() % 2 == 0;
    m_packets.push_back(packet);

    const auto append = [&](std::vector<std::uint8_t>& stream, bool swap) {
        const std::size_t from = stream.size();
        stream.insert(stream.end(), data.begin(), data.end());
        if (swap && packet.swap)
        {
            ch10write::swapBytePairs(std::span(stream).subspan(from));
        }
    };
    if (m_locked)
    {
        append(m_stream[m_order], m_order == 1);
    }
    else
    {
        append(m_stream[0], false);
        append(m_stream[1], true);
    }
    advance(false);
}

void ChannelStripper::finish()
{
    m_finished = true;
    advance(true);
}

bool ChannelStripper::bits16(int order, std::uint64_t at, std::uint16_t& value) const
{
    if (at < m_base)
    {
        return false;
    }
    const std::vector<std::uint8_t>& s = m_stream[order];
    const std::uint64_t offset = at - m_base;
    const std::size_t   i      = static_cast<std::size_t>(offset / 8);
    const unsigned      shift  = static_cast<unsigned>(offset % 8);
    if (i + (shift == 0 ? 2 : 3) > s.size())
    {
        return false;
    }
    std::uint32_t w = (std::uint32_t{s[i]} << 16) | (std::uint32_t{s[i + 1]} << 8);
    if (shift != 0)
    {
        w |= s[i + 2];
    }
    value = static_cast<std::uint16_t>(w >> (8 - shift));
    return true;
}

bool ChannelStripper::syncAt(int order, bool inverted, std::uint64_t at) const
{
    std::uint16_t value = 0;
    return bits16(order, at, value) && value == (inverted ? static_cast<std::uint16_t>(~m_sync) : m_sync);
}

bool ChannelStripper::confirmed(int order, bool inverted, std::uint64_t at, bool final) const
{
    if (!syncAt(order, inverted, at))
    {
        return false;
    }
    // Three headers a block apart; at the end of the stream, two when the third is past it. One is never enough: a
    // 16-bit word turns up by chance once in 65,536 places.
    for (std::uint64_t k = 1; k <= 2; ++k)
    {
        const std::uint64_t next = at + k * m_period;
        if (next + dqe::kSyncBits > streamEnd())
        {
            return final && k == 2;
        }
        if (!syncAt(order, inverted, next))
        {
            return false;
        }
    }
    return true;
}

bool ChannelStripper::tryLock(bool final)
{
    const std::uint64_t end     = streamEnd();
    const std::uint64_t need    = (final ? 1 : 2) * m_period + dqe::kSyncBits;
    const std::uint16_t inverse = static_cast<std::uint16_t>(~m_sync);
    std::uint64_t p = std::max(m_scan_from, m_decided);
    while (p + need <= end)
    {
        // The three bytes that hold every sync word starting in this one, in both orders. A block is more than three
        // bytes, so they are there wherever a header can still be confirmed.
        const std::size_t i = static_cast<std::size_t>((p - m_base) / 8);
        std::uint32_t window[2];
        for (int order = 0; order < 2; ++order)
        {
            const std::uint8_t* s = m_stream[order].data() + i;
            window[order] = (std::uint32_t{s[0]} << 16) | (std::uint32_t{s[1]} << 8) | s[2];
        }
        for (unsigned shift = static_cast<unsigned>((p - m_base) % 8); shift < 8 && p + need <= end; ++shift, ++p)
        {
            for (int order = 0; order < 2; ++order)
            {
                const std::uint16_t value = static_cast<std::uint16_t>(window[order] >> (8 - shift));
                if ((value == m_sync || value == inverse) && confirmed(order, value == inverse, p, final))
                {
                    lockAt(order, value == inverse, p);
                    return true;
                }
            }
        }
    }
    m_scan_from = p;
    return false;
}

void ChannelStripper::lockAt(int order, bool inverted, std::uint64_t at)
{
    m_locked   = true;
    m_order    = order;
    m_inverted = inverted;
    m_stream[1 - order].clear();
    m_stream[1 - order].shrink_to_fit();
    m_report.locked   = true;
    m_report.swapped  = order == 1;
    m_report.inverted = inverted;
    // The stretch before it, on the same spacing, as far back as it is still held.
    const std::uint64_t first = at - (at - m_decided) / m_period * m_period;
    for (std::uint64_t q = first; q < at; q += m_period)
    {
        cut(q, !syncAt(order, inverted, q));
    }
    cut(at, false);
    m_expected = at + m_period;
    m_decided  = m_expected - m_period / 2;
}

void ChannelStripper::cut(std::uint64_t at, bool bySpacing)
{
    m_cuts.push_back(at);
    ++m_report.headersCut;
    if (bySpacing)
    {
        ++m_report.bySpacing;
    }
}

void ChannelStripper::advance(bool final)
{
    const std::uint64_t half = m_period / 2;
    while (true)
    {
        if (!m_locked)
        {
            if (tryLock(final))
            {
                continue;
            }
            const std::uint64_t end  = streamEnd();
            const std::uint64_t hold = kHoldBlocks * m_period;
            const std::uint64_t release = final ? end : (end > m_decided + hold ? end - hold : m_decided);
            m_report.unlockedBits += release - m_decided;
            m_decided  = release;
            m_scan_from = std::max(m_scan_from, m_decided);
            return;
        }
        const std::uint64_t end = streamEnd();
        if (m_expected + dqe::kHeaderBits > end || (!final && m_expected + 3 * m_period + dqe::kSyncBits > end))
        {
            if (final)
            {
                m_decided = end;
            }
            return;
        }
        if (syncAt(m_order, m_inverted, m_expected))
        {
            cut(m_expected, false);
        }
        else
        {
            // The nearest header confirmed off the spacing within half a block, the earlier of two as near.
            std::uint64_t found = 0;
            bool          moved = false;
            for (std::uint64_t d = 1; d < half && !moved; ++d)
            {
                for (const std::uint64_t p : {m_expected - d, m_expected + d})
                {
                    if (p >= m_decided && p + dqe::kHeaderBits <= end && confirmed(m_order, m_inverted, p, final))
                    {
                        found = p;
                        moved = true;
                        break;
                    }
                }
            }
            const std::uint64_t early = m_expected + m_period - dqe::kHeaderBits;
            if (moved)
            {
                ++m_report.moves;
                m_expected = found;
                cut(found, false);
            }
            else if (early + dqe::kHeaderBits <= end && confirmed(m_order, m_inverted, early, final))
            {
                // The next header a payload on, not a block: this block has none (a dropped header). Nothing is cut
                // here; the spacing moves to that header.
                ++m_report.moves;
                m_expected = early;
                m_decided  = m_expected - half;
                continue;
            }
            else
            {
                cut(m_expected, true);
            }
        }
        m_expected += m_period;
        m_decided = m_expected - half;
    }
}

bool ChannelStripper::ready() const
{
    return !m_packets.empty() && (m_finished || m_packets.front().end <= m_decided);
}

void ChannelStripper::appendBits(std::uint64_t from, std::uint64_t to)
{
    // A header is six whole bytes, and both streams let go of whole bytes only, so a bit goes to the place in its byte
    // that it came from: the part of a byte it starts in, then whole bytes, then the part it ends in.
    const std::vector<std::uint8_t>& s = active();
    std::size_t    i     = static_cast<std::size_t>((from - m_base) / 8);
    const unsigned shift = static_cast<unsigned>((from - m_base) % 8);
    std::uint64_t  left  = to - from;
    m_out_bits += left;
    if (shift != 0)
    {
        const unsigned count = static_cast<unsigned>(std::min<std::uint64_t>(8 - shift, left));
        const unsigned mask  = (0xFFu >> shift) & ~(0xFFu >> (shift + count));
        m_out.back() = static_cast<std::uint8_t>(m_out.back() | (s[i] & mask));
        left -= count;
        ++i;
    }
    const auto        first = s.begin() + static_cast<std::ptrdiff_t>(std::min(i, s.size()));
    const std::size_t whole = static_cast<std::size_t>(left / 8);
    m_out.insert(m_out.end(), first, first + static_cast<std::ptrdiff_t>(whole));
    if (left % 8 != 0)
    {
        m_out.push_back(static_cast<std::uint8_t>(s[i + whole] & ~(0xFFu >> (left % 8))));
    }
}

std::vector<std::uint8_t> ChannelStripper::take()
{
    const Packet packet = m_packets.front();
    std::uint64_t at = packet.start;
    for (const std::uint64_t c : m_cuts)
    {
        if (c >= packet.end)
        {
            break;
        }
        const std::uint64_t cutEnd = c + dqe::kHeaderBits;
        if (cutEnd <= at)
        {
            continue;
        }
        if (c > at)
        {
            appendBits(at, c);
        }
        at = std::min(packet.end, cutEnd);
    }
    if (at < packet.end)
    {
        appendBits(at, packet.end);
    }
    m_packets.pop_front();
    while (!m_cuts.empty() && m_cuts.front() + dqe::kHeaderBits <= packet.end)
    {
        m_cuts.pop_front();
    }

    if (m_finished && m_packets.empty() && m_out_bits % 16 != 0)
    {
        const std::uint64_t pad = 16 - m_out_bits % 16;
        m_report.padBits += pad;
        m_out_bits += pad;
        m_out.resize(static_cast<std::size_t>(m_out_bits / 8), 0);
    }
    const std::size_t bytes = static_cast<std::size_t>(m_out_bits / 16 * 2);
    std::vector<std::uint8_t> data(m_out.begin(), m_out.begin() + static_cast<std::ptrdiff_t>(bytes));
    m_out.erase(m_out.begin(), m_out.begin() + static_cast<std::ptrdiff_t>(bytes));
    m_out_bits -= 8 * bytes;
    if (m_locked && m_order == 1)
    {
        ch10write::swapBytePairs(data);
    }
    trim();
    return data;
}

void ChannelStripper::trim()
{
    std::uint64_t keep = m_packets.empty() ? streamEnd() : m_packets.front().start;
    keep = std::min(keep, m_decided);
    const std::uint64_t drop = (keep - m_base) / 8;
    // Letting go moves every byte that stays, and before the first header that is kHoldBlocks of them (for a whole
    // recording, on a channel with no header): so wait until no more stays than goes, and a byte moves once or so.
    if (drop == 0 || drop < active().size() - drop)
    {
        return;
    }
    for (std::vector<std::uint8_t>& s : m_stream)
    {
        if (!s.empty())
        {
            s.erase(s.begin(), s.begin() + static_cast<std::ptrdiff_t>(std::min<std::uint64_t>(drop, s.size())));
        }
    }
    m_base += 8 * drop;
}

// ---------------------------------------------------------------------------------------------------------------
// The strip

namespace {

/// A packet's channel-specific word, as it is in the file.
using ChanSpec = std::array<std::uint8_t, ch10write::kChanSpecBytes>;

ChanSpec chanSpecOf(const std::vector<std::uint8_t>& packet)
{
    ChanSpec spec{};
    std::copy_n(packet.begin() + static_cast<std::ptrdiff_t>(ch10write::kHeaderBytes), spec.size(), spec.begin());
    return spec;
}

/// A packet waiting to be written in its turn: bytes ready, or a stripped channel's next packet.
struct Entry
{
    std::vector<std::uint8_t> bytes;
    ChannelStripper*          stripper = nullptr;
    ch10write::PacketHeader   header;
    ChanSpec                  spec{};
    std::size_t               size = 0;   ///< The packet's bytes as read: what it counts for while it waits.
};

/// The TMATS text with every requested channel's rate scaled. The channels in @p skip (no header found) and in @p keep
/// (a rate that never counted the headers) are left as they are; one in @p keep reports its rate, before and after.
std::string strippedTmats(std::string tmats, const Request& request, std::vector<ChannelReport>& reports,
                          const std::vector<int>& skip, const std::vector<int>& keep)
{
    for (std::size_t i = 0; i < request.channels.size(); ++i)
    {
        const ChannelRequest& c = request.channels[i];
        if (std::find(skip.begin(), skip.end(), c.channelId) != skip.end())
        {
            reports[i].oldRate = reports[i].newRate = 0;
            continue;
        }
        if (std::find(keep.begin(), keep.end(), c.channelId) != keep.end())
        {
            reports[i].newRate = reports[i].oldRate;
            continue;
        }
        if (!scaleTmatsBitRate(tmats, c.channelId, c.settings.payloadBits, c.settings.payloadBits + dqe::kHeaderBits,
                               reports[i].oldRate, reports[i].newRate))
        {
            reports[i].oldRate = reports[i].newRate = 0;
        }
    }
    return tmats;
}

/// A TMATS packet of @p tmats.
std::vector<std::uint8_t> tmatsPacket(const ch10write::PacketHeader& header, const ChanSpec& spec,
                                      const std::string& tmats)
{
    return ch10write::buildPacket(header, spec,
                                  {reinterpret_cast<const std::uint8_t*>(tmats.data()), tmats.size()});
}

/// Throws, with the system's reason (textfile::lastFileError), when a write to the output, or to the copy it is
/// finished through, has failed. The caller sets `errno` to 0 before the write.
void checkWritten(const std::ofstream& out)
{
    if (!out)
    {
        throw std::runtime_error("writing the stripped recording failed: " + textfile::lastFileError());
    }
}

/// Closes @p out, and throws when what the close flushed could not be written.
void closeOrThrow(std::ofstream& out)
{
    errno = 0;
    out.close();
    checkWritten(out);
}

/// Throws, with the system's reason, when @p file did not open. The caller sets `errno` to 0 before the open.
template <typename Stream>
void checkOpened(const Stream& file)
{
    if (!file)
    {
        throw std::runtime_error("the output file would not open: " + textfile::lastFileError());
    }
}

/// Whether @p operation, which sets the error code it is given, succeeds. Something else can hold a new file for a
/// moment (a virus scanner reading it), and a delete or a rename fails while it does: tried again for up to a second.
template <typename Operation>
bool retried(Operation operation)
{
    constexpr int kTries = 50;
    constexpr std::chrono::milliseconds kWait{20};
    std::error_code failed;
    for (int i = 0; i < kTries; ++i)
    {
        operation(failed);
        if (!failed)
        {
            return true;
        }
        std::this_thread::sleep_for(kWait);
    }
    return false;
}

/// Removes a file the strip made, or leaves it when something keeps it.
void removeOwnFile(const std::filesystem::path& file)
{
    retried([&](std::error_code& failed) { std::filesystem::remove(file, failed); });
}

/// A name beside @p output that no file has: the output's, sixteen random hex digits and ".part". The strip writes
/// there, so that every file it truncates or removes is one it made; a fixed name (".tmp", as version 4.0.0 had) could
/// be someone's file, the recording being stripped included.
std::filesystem::path workFileBeside(const std::filesystem::path& output)
{
    std::random_device random;
    for (int tries = 0; tries < 16; ++tries)
    {
        const std::uint64_t tag = (std::uint64_t{random()} << 32) | random();
        std::filesystem::path work = output;
        work += std::format(".{:016x}.part", tag);
        std::error_code failed;
        if (!std::filesystem::exists(work, failed) && !failed)
        {
            return work;
        }
    }
    throw std::runtime_error("the output file would not open: its folder cannot be read");
}

/// Puts @p work in the place of @p output, which it replaces if it is there.
void moveIntoPlace(const std::filesystem::path& work, const std::filesystem::path& output)
{
    if (!retried([&](std::error_code& failed) { std::filesystem::rename(work, output, failed); }))
    {
        throw std::runtime_error("the stripped recording could not be given its name: is a file of that name open in "
                                 "another program?");
    }
}

void writeOrThrow(std::ofstream& out, std::span<const std::uint8_t> bytes)
{
    errno = 0;
    out.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
    checkWritten(out);
}

/// Where the next packet begins at or after @p at, found as an analysis finds it (ch10setup::HeaderWalk): @p size, the
/// file's length, when there is none; @p at itself when an analysis would not search from there either (a header with a
/// bad checksum ends its read); nothing on a cancel.
std::optional<std::uint64_t> nextPacket(ch10setup::HeaderWalk& walk, std::uint64_t at, std::uint64_t size,
                                        const std::atomic<bool>& cancel)
{
    walk.seek(at);
    Irig106::SuI106Ch10Header header{};
    switch (walk.next(header, &cancel))
    {
    case ch10setup::NextHeader::Ok:
        return walk.position() - header.ulPacketLen;
    case ch10setup::NextHeader::End:
        return size;
    case ch10setup::NextHeader::Canceled:
        return std::nullopt;
    case ch10setup::NextHeader::BadChecksum:
        return at;
    case ch10setup::NextHeader::ReadError:
    case ch10setup::NextHeader::TooFar:   // only with a limit, which none is given here
        break;
    }
    throw std::runtime_error("the recording could not be read");
}

/// The strip itself, into @p out, which is open on @p work; throws on failure. False on a cancel. When the first TMATS
/// changes length the recording is copied into a second file: @p work is then that one, and every file made is in
/// @p made.
bool stripInto(const Request& request, std::vector<ChannelReport>& reports, const std::atomic<bool>& cancel,
               const std::function<void(int)>& progress, std::ofstream& out, std::filesystem::path& work,
               std::vector<std::filesystem::path>& made, std::uint64_t& skipped)
{
    std::ifstream in(request.input, std::ios::binary);
    if (!in)
    {
        throw std::runtime_error("the recording would not open");
    }
    const std::uintmax_t total = std::max<std::uintmax_t>(std::filesystem::file_size(request.input), 1);

    if (const std::string repeated = repeatedChannelError(request.channels); !repeated.empty())
    {
        throw std::runtime_error(repeated);
    }
    reports.assign(request.channels.size(), ChannelReport{});
    std::map<int, std::size_t> wanted;   // channel -> its request's index
    std::vector<std::unique_ptr<ChannelStripper>> strippers(request.channels.size());
    std::vector<RateMeter> meters(request.channels.size());
    for (std::size_t i = 0; i < request.channels.size(); ++i)
    {
        const ChannelRequest& c = request.channels[i];
        if (const std::string wrong = dqe::payloadBitsError(c.settings.payloadBits); !wrong.empty())
        {
            throw std::runtime_error(std::format("Channel {}: {}", c.channelId, wrong));
        }
        reports[i].channelId = c.channelId;
        wanted[c.channelId]  = i;
        strippers[i] = std::make_unique<ChannelStripper>(c.settings);
    }

    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    const std::string originalTmats = ch10write::readTmats(in, packet, parsed);
    const ch10write::PacketHeader tmatsHeader = parsed.header;
    const ChanSpec tmatsSpec = chanSpecOf(packet);
    const std::vector<std::uint8_t> firstTmats =
        tmatsPacket(tmatsHeader, tmatsSpec, strippedTmats(originalTmats, request, reports, {}, {}));
    writeOrThrow(out, firstTmats);

    std::deque<Entry> queue;
    std::uint64_t queued_bytes = 0;
    const auto flush = [&]() {
        while (!queue.empty())
        {
            Entry& e = queue.front();
            if (e.stripper)
            {
                if (!e.stripper->ready())
                {
                    return;
                }
                writeOrThrow(out, ch10write::buildPacket(e.header, e.spec, e.stripper->take()));
            }
            else
            {
                writeOrThrow(out, e.bytes);
            }
            queued_bytes -= e.size;
            queue.pop_front();
        }
    };

    std::uintmax_t done = packet.size();
    int lastPercent = -1;
    ch10setup::HeaderWalk walk;   // opened only where a packet is not where it should be
    while (true)
    {
        ch10write::PacketRead read;
        try
        {
            read = ch10write::readPacket(in, packet, parsed);
        }
        catch (const ch10write::NoPacketHeader& lost)
        {
            if (!walk.open(request.input))
            {
                throw std::runtime_error("the recording would not open");
            }
            const std::optional<std::uint64_t> next = nextPacket(walk, lost.at, total, cancel);
            if (!next)
            {
                return false;
            }
            if (*next == lost.at)
            {
                throw;
            }
            skipped += *next - lost.at;
            done += *next - lost.at;
            in.clear();
            in.seekg(static_cast<std::streamoff>(*next));
            continue;
        }
        if (read == ch10write::PacketRead::End)
        {
            break;
        }
        if (cancel)
        {
            return false;
        }
        done += packet.size();
        const auto it = read == ch10write::PacketRead::Whole ? wanted.find(parsed.header.channelId) : wanted.end();
        const bool pcm = it != wanted.end() && parsed.dataLength >= ch10write::kChanSpecBytes &&
                         parsed.header.dataType == ch10write::kDataTypePcmFormat1;
        if (pcm && (parsed.header.flags & ch10write::kFlagSecondaryHeader) != 0)
        {
            throw std::runtime_error(std::format(
                "Channel {}: a packet has a secondary header, which the strip does not write",
                parsed.header.channelId));
        }
        if (!pcm)
        {
            queue.push_back(Entry{packet, nullptr, {}, {}, packet.size()});
        }
        else
        {
            ChannelStripper& stripper = *strippers[it->second];
            stripper.push(std::span<const std::uint8_t>(packet).subspan(
                ch10write::kHeaderBytes + ch10write::kChanSpecBytes, parsed.dataLength - ch10write::kChanSpecBytes));
            meters[it->second].add(8 * std::uint64_t{parsed.dataLength - ch10write::kChanSpecBytes},
                                   parsed.header.relativeTime);
            queue.push_back(Entry{{}, &stripper, parsed.header, chanSpecOf(packet), packet.size()});
        }
        queued_bytes += packet.size();
        flush();
        // Packets are written in the recording's order, so one of a stripped channel that is not decided yet holds
        // every later packet back. A channel that stops part-way would hold the rest of the recording in memory.
        if (queued_bytes > request.maxQueuedBytes)
        {
            throw std::runtime_error(std::format(
                "Channel {} stops part-way through the recording, and more than {} MB of later packets wait behind "
                "its last ones: the strip keeps the packets in their order and holds no more",
                queue.front().header.channelId, request.maxQueuedBytes / (1024 * 1024)));
        }
        const int percent = static_cast<int>(done * 100 / total);
        if (percent != lastPercent)
        {
            lastPercent = percent;
            progress(std::min(percent, 100));
        }
    }
    for (const auto& s : strippers)
    {
        s->finish();
    }
    flush();
    if (!queue.empty())
    {
        throw std::runtime_error("a stripped packet was left unwritten");
    }

    std::vector<int> skip;
    std::vector<int> keep;
    for (std::size_t i = 0; i < request.channels.size(); ++i)
    {
        // What the cutting counted, with the channel and the rates the TMATS gave.
        ChannelReport r = strippers[i]->report();
        r.channelId = reports[i].channelId;
        r.oldRate   = reports[i].oldRate;
        r.newRate   = reports[i].newRate;
        reports[i]  = r;
        if (r.headersCut == 0)
        {
            skip.push_back(r.channelId);
        }
        else if (rateLeavesHeadersOut(r.oldRate, meters[i].bitsPerSecond(), request.channels[i].settings.payloadBits))
        {
            keep.push_back(r.channelId);
        }
    }
    // The last packets are in the stream's buffer until here: a disk that filled on them is seen now or never.
    errno = 0;
    out.flush();
    checkWritten(out);
    if (!skip.empty() || !keep.empty())
    {
        // Known only now that the recording has been read: the TMATS is written again with the rates that stay.
        const std::vector<std::uint8_t> fixed =
            tmatsPacket(tmatsHeader, tmatsSpec, strippedTmats(originalTmats, request, reports, skip, keep));
        if (fixed.size() == firstTmats.size())
        {
            out.seekp(0);
            writeOrThrow(out, fixed);
        }
        else
        {
            closeOrThrow(out);
            const std::filesystem::path first = work;
            const std::filesystem::path second = workFileBeside(request.output);
            {
                errno = 0;
                std::ofstream copy(second, std::ios::binary | std::ios::trunc);
                checkOpened(copy);
                made.push_back(second);   // from here on a failure removes it
                errno = 0;
                std::ifstream written(first, std::ios::binary);
                checkOpened(written);
                writeOrThrow(copy, fixed);
                written.seekg(static_cast<std::streamoff>(firstTmats.size()));
                errno = 0;
                copy << written.rdbuf();
                checkWritten(copy);
                closeOrThrow(copy);
            }
            work = second;
            removeOwnFile(first);
        }
    }
    progress(100);
    return true;
}

} // namespace

bool strip(const Request& request, std::vector<ChannelReport>& reports, std::string& error,
           const std::atomic<bool>& cancel, const std::function<void(int)>& progress, std::uint64_t* skippedBytes)
{
    std::uint64_t skipped = 0;
    error.clear();
    bool ok = false;
    try
    {
        if (std::filesystem::equivalent(request.input, request.output))
        {
            error = "the stripped recording cannot replace the one it is made from";
            return false;
        }
    }
    catch (const std::filesystem::filesystem_error&)
    {
        // The output does not exist yet: they are not one file.
    }
    // Every file the strip makes: what a cancel or a failure removes, and nothing else. The recording is written
    // under a name of its own and given the output's only once it is whole, so a file of that name, if there is one,
    // stays as it was until then (version 4.0.0 emptied it first, and a strip that failed lost it).
    std::vector<std::filesystem::path> made;
    try
    {
        std::error_code failed;
        if (std::filesystem::exists(request.output, failed))
        {
            // Asked now, not after the whole recording has been read: a file that cannot be written cannot be replaced.
            errno = 0;
            const std::fstream probe(request.output, std::ios::binary | std::ios::in | std::ios::out);
            checkOpened(probe);
        }
        std::filesystem::path work = workFileBeside(request.output);
        errno = 0;
        std::ofstream out(work, std::ios::binary | std::ios::trunc);
        checkOpened(out);
        made.push_back(work);
        ok = stripInto(request, reports, cancel, progress, out, work, made, skipped);
        // Closed here and checked, not left to the destructor: a TMATS written again over the first is flushed by
        // the close, and a close that fails is a recording that is not whole.
        if (ok && out.is_open())
        {
            closeOrThrow(out);
        }
        if (ok)
        {
            moveIntoPlace(work, request.output);
            std::erase(made, work);
        }
    }
    catch (const std::exception& e)
    {
        error = e.what();
        ok    = false;
    }
    for (const std::filesystem::path& file : made)
    {
        removeOwnFile(file);
    }
    if (skippedBytes != nullptr)
    {
        *skippedBytes = skipped;
    }
    return ok;
}

std::string reportLine(const ChannelReport& r)
{
    std::string line = std::format("Channel {}", r.channelId);
    if (!r.locked)
    {
        return line + ": no DQE header found; its bits are copied as they were.";
    }
    line += std::format(": {} headers cut ({} by spacing alone)", grouped(r.headersCut), grouped(r.bySpacing));
    line += std::format(", {} bits copied while unlocked", grouped(r.unlockedBits));
    if (r.moves != 0)
    {
        line += std::format(", the spacing moved {} times", grouped(r.moves));
    }
    if (r.inverted || r.swapped)
    {
        line += std::format(" (headers found{}{})", r.inverted ? " inverted" : "",
                            r.swapped ? (r.inverted ? ", bytes swapped" : " with bytes swapped") : "");
    }
    if (r.oldRate == 0)
    {
        return line + "; the TMATS gives no bit rate to change.";
    }
    if (r.newRate == r.oldRate)
    {
        return line + std::format("; bit rate {} kept, the headers were not counted in it.", r.oldRate);
    }
    return line + std::format("; bit rate {} -> {}.", r.oldRate, r.newRate);
}

Stripper::~Stripper()
{
    cancel();
    wait();
}

void Stripper::start(Request request, std::shared_ptr<ProcessingEvents> events)
{
    std::lock_guard lock(m_join);
    if (m_running || m_thread.joinable())
    {
        return;
    }
    m_running = true;
    m_thread = std::thread([this, request = std::move(request), events = std::move(events)]() {
        // Nothing may leave the thread (exceptionboundary.h): strip() contains what the strip throws, and this what
        // is thrown around it, a report that runs out of memory or a listener that throws.
        bool ok = false;
        containExceptions(
            [&]() {
                std::string error;
                std::uint64_t skipped = 0;
                ok = strip(request, m_reports, error, m_cancel, [&](int percent) {
                    events->progressUpdated(percent);
                }, &skipped);
                m_error       = error;
                m_was_canceled = !ok && m_cancel;
                m_succeeded   = ok;
                if (ok)
                {
                    for (const ChannelReport& r : m_reports)
                    {
                        events->logMessage(reportLine(r));
                    }
                    if (skipped > 0)
                    {
                        events->logMessage(std::format("WARNING: {} byte(s) between packets were not a packet and were "
                                                       "left out of the stripped recording: the recording is damaged "
                                                       "there.", skipped));
                    }
                    const std::u8string path = request.output.u8string();
                    events->logMessage("Wrote " + std::string(path.begin(), path.end()) + ".");
                }
                else if (m_was_canceled)
                {
                    events->logMessage("Strip canceled; the partial file was deleted.");
                }
                else
                {
                    events->errorOccurred("Strip DQM/DQE Header: " + error);
                }
            },
            [&](const char* what) {
                // The file, if the strip finished, stays: it is whole. The run is reported as failed all the same.
                ok          = false;
                m_succeeded = false;
                events->errorOccurred(std::string("Strip DQM/DQE Header: ") + what);
            });
        m_running = false;
        containExceptions([&]() { events->processingFinished(ok); }, [](const char*) {});
    });
}

void Stripper::wait()
{
    std::lock_guard lock(m_join);
    if (m_thread.joinable() && m_thread.get_id() != std::this_thread::get_id())
    {
        m_thread.join();
    }
}

} // namespace dqestrip
