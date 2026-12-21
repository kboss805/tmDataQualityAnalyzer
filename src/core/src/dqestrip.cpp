/**
 * @file dqestrip.cpp
 * @brief Strip DQM/DQE Header: see dqestrip.h.
 */

#include "dqestrip.h"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <format>
#include <fstream>
#include <map>
#include <stdexcept>
#include <system_error>
#include <utility>

#include "dqe.h"
#include "processingevents.h"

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
        const std::size_t colon = tmats.find(':', at);
        if (colon != std::string::npos && colon < end)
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
        if (code.starts_with("R-") && code.find("\\TK1-") != std::string::npos &&
            tmats.substr(span.first, span.second) == std::to_string(channelId))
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

void swapPairs(std::vector<std::uint8_t>& bytes)
{
    for (std::size_t i = 0; i + 1 < bytes.size(); i += 2)
    {
        std::swap(bytes[i], bytes[i + 1]);
    }
}

} // namespace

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
    const std::string text = tmats.substr(rate->second.first, rate->second.second);
    char* end = nullptr;
    const unsigned long parsed = std::strtoul(text.c_str(), &end, 10);
    if (end == text.c_str() || parsed == 0)
    {
        return false;
    }
    oldRate = static_cast<std::uint32_t>(parsed);
    newRate = static_cast<std::uint32_t>(std::llround(static_cast<double>(oldRate) * numerator / denominator));
    tmats.replace(rate->second.first, rate->second.second, std::to_string(newRate));
    return true;
}

bool removeTmatsDataTypeFormat(std::string& tmats, int channelId)
{
    const auto spans = attributeSpans(tmats);
    const auto [record, index] = dataSource(tmats, spans, channelId);
    if (record.empty())
    {
        return false;
    }
    const auto marker = spans.find(record + "\\PDTF-" + index);
    // Only the DQE marker: a Format 1 channel's (1) describes the stripped channel as well as the original.
    if (marker == spans.end() ||
        tmats.substr(marker->second.first, marker->second.second) != std::to_string(dqe::kTmatsDataTypeFormatDqe))
    {
        return false;
    }
    const std::size_t at = tmats.find(record + "\\PDTF-" + index + ":");
    std::size_t end = tmats.find(';', at);
    end = end == std::string::npos ? tmats.size() : end + 1;
    // The attribute and the line break after it, so the text keeps one attribute a line.
    while (end < tmats.size() && (tmats[end] == '\r' || tmats[end] == '\n'))
    {
        ++end;
    }
    tmats.erase(at, end - at);
    return true;
}

bool stripFormat2(std::uint32_t specWord, std::span<const std::uint8_t> data, std::vector<std::uint8_t>& out,
                  std::uint64_t& headers, std::uint64_t& bySpacing)
{
    const dqe::Format2Spec spec = dqe::decodeFormat2Spec(specWord);
    std::vector<std::uint8_t> frames;
    if (!dqe::unpackFormat2(spec, data, frames).ok)
    {
        return false;
    }
    const std::size_t frameBytes = (dqe::kHeaderBits + spec.payloadBits) / 8;
    const std::uint8_t hi = static_cast<std::uint8_t>(dqe::kSyncWord >> 8);
    const std::uint8_t lo = static_cast<std::uint8_t>(dqe::kSyncWord & 0xFF);
    for (std::size_t at = 0; at < frames.size(); at += frameBytes)
    {
        const std::size_t payload = std::min(frames.size(), at + dqe::kHeaderBytes);
        const std::size_t frameEnd = std::min(frames.size(), at + frameBytes);
        ++headers;
        // The sync word in the packet's order, swapped or not, plain or inverted.
        const auto is = [&](std::uint8_t a, std::uint8_t b) { return frames[at] == a && frames[at + 1] == b; };
        const auto inv = [](std::uint8_t v) { return static_cast<std::uint8_t>(~v); };
        const bool found =
            payload - at >= 2 && (is(hi, lo) || is(lo, hi) || is(inv(hi), inv(lo)) || is(inv(lo), inv(hi)));
        if (!found)
        {
            ++bySpacing;
        }
        out.insert(out.end(), frames.begin() + static_cast<std::ptrdiff_t>(payload),
                   frames.begin() + static_cast<std::ptrdiff_t>(frameEnd));
    }
    return true;
}

// ---------------------------------------------------------------------------------------------------------------
// Format1Stripper

Format1Stripper::Format1Stripper(std::uint16_t syncWord, std::uint32_t payloadBits)
    : m_sync(syncWord), m_period(std::uint64_t{payloadBits} + dqe::kHeaderBits)
{
}

void Format1Stripper::push(std::span<const std::uint8_t> data)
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
            for (std::size_t i = from; i + 1 < stream.size(); i += 2)
            {
                std::swap(stream[i], stream[i + 1]);
            }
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

void Format1Stripper::finish()
{
    m_finished = true;
    advance(true);
}

bool Format1Stripper::bits16(int order, std::uint64_t at, std::uint16_t& value) const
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

bool Format1Stripper::syncAt(int order, bool inverted, std::uint64_t at) const
{
    std::uint16_t value = 0;
    return bits16(order, at, value) && value == (inverted ? static_cast<std::uint16_t>(~m_sync) : m_sync);
}

bool Format1Stripper::confirmed(int order, bool inverted, std::uint64_t at, bool final) const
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

bool Format1Stripper::tryLock(bool final)
{
    const std::uint64_t end  = streamEnd();
    const std::uint64_t need = (final ? 1 : 2) * m_period + dqe::kSyncBits;
    for (std::uint64_t p = std::max(m_scanFrom, m_decided); p + need <= end; ++p)
    {
        for (int order = 0; order < 2; ++order)
        {
            for (const bool inverted : {false, true})
            {
                if (!confirmed(order, inverted, p, final))
                {
                    continue;
                }
                m_locked   = true;
                m_order    = order;
                m_inverted = inverted;
                m_stream[1 - order].clear();
                m_stream[1 - order].shrink_to_fit();
                m_report.locked   = true;
                m_report.swapped  = order == 1;
                m_report.inverted = inverted;
                // The stretch before it, on the same spacing, as far back as it is still held.
                const std::uint64_t first = p - (p - m_decided) / m_period * m_period;
                for (std::uint64_t q = first; q < p; q += m_period)
                {
                    cut(q, !syncAt(order, inverted, q));
                }
                cut(p, false);
                m_expected = p + m_period;
                m_decided  = m_expected - m_period / 2;
                return true;
            }
        }
        m_scanFrom = p + 1;
    }
    return false;
}

void Format1Stripper::cut(std::uint64_t at, bool bySpacing)
{
    m_cuts.push_back(at);
    ++m_report.headersCut;
    if (bySpacing)
    {
        ++m_report.bySpacing;
    }
}

void Format1Stripper::advance(bool final)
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
            m_scanFrom = std::max(m_scanFrom, m_decided);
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

bool Format1Stripper::ready() const
{
    return !m_packets.empty() && (m_finished || m_packets.front().end <= m_decided);
}

unsigned Format1Stripper::readBits(std::uint64_t at, unsigned count) const
{
    const std::vector<std::uint8_t>& s = active();
    const std::uint64_t offset = at - m_base;
    const std::size_t   i      = static_cast<std::size_t>(offset / 8);
    const unsigned      shift  = static_cast<unsigned>(offset % 8);
    const unsigned      w      = (unsigned{s[i]} << 8) | (i + 1 < s.size() ? unsigned{s[i + 1]} : 0U);
    return (w >> (16 - shift - count)) & ((1U << count) - 1U);
}

void Format1Stripper::pushBits(unsigned value, unsigned count)
{
    const unsigned used = static_cast<unsigned>(m_outBits % 8);
    if (used == 0)
    {
        m_out.push_back(static_cast<std::uint8_t>(value << (8 - count)));
    }
    else if (used + count <= 8)
    {
        m_out.back() = static_cast<std::uint8_t>(m_out.back() | (value << (8 - used - count)));
    }
    else
    {
        const unsigned rest = used + count - 8;
        m_out.back() = static_cast<std::uint8_t>(m_out.back() | (value >> rest));
        m_out.push_back(static_cast<std::uint8_t>((value & ((1U << rest) - 1U)) << (8 - rest)));
    }
    m_outBits += count;
}

void Format1Stripper::appendBits(std::uint64_t from, std::uint64_t to)
{
    if ((from - m_base) % 8 == 0 && m_outBits % 8 == 0)
    {
        // Both on a byte, as in a stream whose blocks start on one: the bytes as they are.
        const std::uint64_t whole = (to - from) / 8;
        const auto first = active().begin() + static_cast<std::ptrdiff_t>((from - m_base) / 8);
        m_out.insert(m_out.end(), first, first + static_cast<std::ptrdiff_t>(whole));
        m_outBits += 8 * whole;
        from += 8 * whole;
    }
    while (from < to)
    {
        const unsigned count = static_cast<unsigned>(std::min<std::uint64_t>(8, to - from));
        pushBits(readBits(from, count), count);
        from += count;
    }
}

std::vector<std::uint8_t> Format1Stripper::take()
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

    if (m_finished && m_packets.empty() && m_outBits % 16 != 0)
    {
        const std::uint64_t pad = 16 - m_outBits % 16;
        m_report.padBits += pad;
        m_outBits += pad;
        m_out.resize(static_cast<std::size_t>(m_outBits / 8), 0);
    }
    const std::size_t bytes = static_cast<std::size_t>(m_outBits / 16 * 2);
    std::vector<std::uint8_t> data(m_out.begin(), m_out.begin() + static_cast<std::ptrdiff_t>(bytes));
    m_out.erase(m_out.begin(), m_out.begin() + static_cast<std::ptrdiff_t>(bytes));
    m_outBits -= 8 * bytes;
    if (m_locked && m_order == 1)
    {
        swapPairs(data);
    }
    trim();
    return data;
}

void Format1Stripper::trim()
{
    std::uint64_t keep = m_packets.empty() ? streamEnd() : m_packets.front().start;
    keep = std::min(keep, m_decided);
    const std::uint64_t drop = (keep - m_base) / 8;
    if (drop == 0)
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

/// Reads one whole packet (header and body), or returns false at the end of the file. A last packet cut short comes
/// back as it is, unparsed (@p whole false). Throws on a header that does not parse.
bool readPacket(std::ifstream& in, std::vector<std::uint8_t>& packet, ch10write::ParsedHeader& parsed, bool& whole)
{
    packet.resize(ch10write::kHeaderBytes);
    in.read(reinterpret_cast<char*>(packet.data()), static_cast<std::streamsize>(ch10write::kHeaderBytes));
    const auto got = static_cast<std::size_t>(in.gcount());
    if (got == 0)
    {
        return false;
    }
    const auto header = got == ch10write::kHeaderBytes ? ch10write::parseHeader(packet) : std::nullopt;
    if (!header)
    {
        if (got < ch10write::kHeaderBytes)
        {
            packet.resize(got);
            whole = false;
            return true;
        }
        throw std::runtime_error("a packet header does not parse: is this a Chapter 10 recording?");
    }
    parsed = *header;
    packet.resize(parsed.packetLength);
    const auto body = static_cast<std::streamsize>(parsed.packetLength - ch10write::kHeaderBytes);
    in.read(reinterpret_cast<char*>(packet.data() + ch10write::kHeaderBytes), body);
    whole = in.gcount() == body;
    if (!whole)
    {
        packet.resize(ch10write::kHeaderBytes + static_cast<std::size_t>(in.gcount()));
    }
    return true;
}

std::uint32_t readLe32(const std::uint8_t* p)
{
    return std::uint32_t{p[0]} | (std::uint32_t{p[1]} << 8) | (std::uint32_t{p[2]} << 16) |
           (std::uint32_t{p[3]} << 24);
}

void appendLe32(std::vector<std::uint8_t>& out, std::uint32_t value)
{
    for (int i = 0; i < 4; ++i)
    {
        out.push_back(static_cast<std::uint8_t>(value >> (8 * i)));
    }
}

/// A packet waiting to be written in its turn: bytes ready, or a Format 1 channel's next stripped packet.
struct Entry
{
    std::vector<std::uint8_t> bytes;
    Format1Stripper*          stripper = nullptr;
    ch10write::PacketHeader   header;
    std::uint32_t             spec = 0;
};

/// The TMATS text with every requested channel's rate scaled and its DQE marker removed; channels in @p skip are
/// left as they are.
std::string strippedTmats(std::string tmats, const Request& request, std::vector<ChannelReport>& reports,
                          const std::vector<int>& skip)
{
    for (std::size_t i = 0; i < request.channels.size(); ++i)
    {
        const ChannelRequest& c = request.channels[i];
        if (std::find(skip.begin(), skip.end(), c.channelId) != skip.end())
        {
            reports[i].oldRate = reports[i].newRate = 0;
            continue;
        }
        if (!scaleTmatsBitRate(tmats, c.channelId, c.payloadBits, c.payloadBits + dqe::kHeaderBits,
                               reports[i].oldRate, reports[i].newRate))
        {
            reports[i].oldRate = reports[i].newRate = 0;
        }
        (void)removeTmatsDataTypeFormat(tmats, c.channelId);
    }
    return tmats;
}

std::vector<std::uint8_t> tmatsPacket(const ch10write::PacketHeader& header, std::uint32_t spec,
                                      const std::string& tmats)
{
    std::vector<std::uint8_t> body;
    appendLe32(body, spec);
    body.insert(body.end(), tmats.begin(), tmats.end());
    return ch10write::buildPacket(header, body);
}

void writeOrThrow(std::ofstream& out, std::span<const std::uint8_t> bytes)
{
    out.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
    if (!out)
    {
        throw std::runtime_error("writing the stripped recording failed: is the disk full?");
    }
}

/// The strip itself; throws on failure. False on a cancel.
bool stripInto(const Request& request, std::vector<ChannelReport>& reports, const std::atomic<bool>& cancel,
               const std::function<void(int)>& progress, std::ofstream& out)
{
    std::ifstream in(request.input, std::ios::binary);
    if (!in)
    {
        throw std::runtime_error("the recording would not open");
    }
    const std::uintmax_t total = std::max<std::uintmax_t>(std::filesystem::file_size(request.input), 1);

    reports.assign(request.channels.size(), ChannelReport{});
    std::map<int, std::size_t> wanted;   // channel -> its request's index
    std::vector<std::unique_ptr<Format1Stripper>> strippers(request.channels.size());
    for (std::size_t i = 0; i < request.channels.size(); ++i)
    {
        const ChannelRequest& c = request.channels[i];
        if (!dqe::isValidPayloadBits(c.payloadBits))
        {
            throw std::runtime_error(std::format(
                "Channel {}: the payload size {} is not one the standard allows (1024 to 16384, steps of 32)",
                c.channelId, c.payloadBits));
        }
        reports[i].channelId = c.channelId;
        wanted[c.channelId]  = i;
        strippers[i] = std::make_unique<Format1Stripper>(c.syncWord, c.payloadBits);
    }

    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    bool whole = true;
    if (!readPacket(in, packet, parsed, whole) || !whole || parsed.header.dataType != kDataTypeTmats ||
        parsed.dataLength < kChanSpecBytes)
    {
        throw std::runtime_error("the recording does not start with TMATS");
    }
    const ch10write::PacketHeader tmatsHeader = parsed.header;
    const std::uint32_t tmatsSpec = readLe32(packet.data() + ch10write::kHeaderBytes);
    const auto text = packet.begin() + static_cast<std::ptrdiff_t>(ch10write::kHeaderBytes + kChanSpecBytes);
    const std::string originalTmats(text, text + static_cast<std::ptrdiff_t>(parsed.dataLength - kChanSpecBytes));
    const std::vector<std::uint8_t> firstTmats =
        tmatsPacket(tmatsHeader, tmatsSpec, strippedTmats(originalTmats, request, reports, {}));
    writeOrThrow(out, firstTmats);

    std::deque<Entry> queue;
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
                std::vector<std::uint8_t> body;
                appendLe32(body, e.spec);
                const std::vector<std::uint8_t> data = e.stripper->take();
                body.insert(body.end(), data.begin(), data.end());
                writeOrThrow(out, ch10write::buildPacket(e.header, body));
            }
            else
            {
                writeOrThrow(out, e.bytes);
            }
            queue.pop_front();
        }
    };

    std::uintmax_t done = packet.size();
    int lastPercent = -1;
    while (readPacket(in, packet, parsed, whole))
    {
        if (cancel)
        {
            return false;
        }
        done += packet.size();
        const auto it = whole ? wanted.find(parsed.header.channelId) : wanted.end();
        const bool pcm = it != wanted.end() && parsed.dataLength >= kChanSpecBytes &&
                         (parsed.header.dataType == kDataTypePcmFormat1 ||
                          parsed.header.dataType == dqe::kDataTypePcmFormat2);
        if (pcm && (parsed.header.flags & ch10write::kFlagSecondaryHeader) != 0)
        {
            throw std::runtime_error(std::format(
                "Channel {}: a packet has a secondary header, which the strip does not write",
                parsed.header.channelId));
        }
        if (!pcm)
        {
            queue.push_back(Entry{packet, nullptr, {}, 0});
        }
        else
        {
            const std::size_t   index = it->second;
            const std::uint8_t* body  = packet.data() + ch10write::kHeaderBytes;
            const std::uint32_t spec  = readLe32(body);
            const std::span<const std::uint8_t> data(body + kChanSpecBytes, parsed.dataLength - kChanSpecBytes);
            if (parsed.header.dataType == dqe::kDataTypePcmFormat2)
            {
                ChannelReport& r = reports[index];
                r.format2 = true;
                std::vector<std::uint8_t> stripped;
                if (!stripFormat2(spec, data, stripped, r.headersCut, r.bySpacing))
                {
                    throw std::runtime_error(std::format(
                        "Channel {}: the DQE packets' payload size ({} bits) is not one the standard allows",
                        parsed.header.channelId, dqe::decodeFormat2Spec(spec).payloadBits));
                }
                ch10write::PacketHeader header = parsed.header;
                header.dataType = kDataTypePcmFormat1;
                std::vector<std::uint8_t> rebuilt;
                appendLe32(rebuilt, kFormat1ThroughputSpec);
                rebuilt.insert(rebuilt.end(), stripped.begin(), stripped.end());
                queue.push_back(Entry{ch10write::buildPacket(header, rebuilt), nullptr, {}, 0});
            }
            else
            {
                strippers[index]->push(data);
                queue.push_back(Entry{{}, strippers[index].get(), parsed.header, spec});
            }
        }
        flush();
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
    for (std::size_t i = 0; i < request.channels.size(); ++i)
    {
        if (!reports[i].format2)
        {
            const ChannelReport& f1 = strippers[i]->report();
            ChannelReport& r = reports[i];
            r.locked       = f1.locked;
            r.swapped      = f1.swapped;
            r.inverted     = f1.inverted;
            r.headersCut   = f1.headersCut;
            r.bySpacing    = f1.bySpacing;
            r.moves        = f1.moves;
            r.unlockedBits = f1.unlockedBits;
            r.padBits      = f1.padBits;
            if (r.headersCut == 0)
            {
                skip.push_back(r.channelId);
            }
        }
    }
    out.flush();
    if (!skip.empty())
    {
        // A channel with no header found keeps its rate and marker: the TMATS is written again with them.
        const std::vector<std::uint8_t> fixed =
            tmatsPacket(tmatsHeader, tmatsSpec, strippedTmats(originalTmats, request, reports, skip));
        if (fixed.size() == firstTmats.size())
        {
            out.seekp(0);
            writeOrThrow(out, fixed);
        }
        else
        {
            out.close();
            std::filesystem::path temp = request.output;
            temp += ".tmp";
            {
                std::ifstream written(request.output, std::ios::binary);
                std::ofstream copy(temp, std::ios::binary | std::ios::trunc);
                writeOrThrow(copy, fixed);
                written.seekg(static_cast<std::streamoff>(firstTmats.size()));
                copy << written.rdbuf();
                if (!copy)
                {
                    throw std::runtime_error("writing the stripped recording failed: is the disk full?");
                }
            }
            std::filesystem::rename(temp, request.output);
        }
    }
    progress(100);
    return true;
}

} // namespace

std::uint32_t format2PayloadBits(const std::filesystem::path& path, int channelId)
{
    std::ifstream in(path, std::ios::binary);
    if (!in)
    {
        throw std::runtime_error("the recording would not open");
    }
    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    bool whole = true;
    std::uint64_t read = 0;
    const auto next = [&] {
        try
        {
            return readPacket(in, packet, parsed, whole) && whole;
        }
        catch (const std::runtime_error&)
        {
            return false;   // a header that does not parse ends the scan (fuzz, 2026-12-20)
        }
    };
    while (read < kPayloadScanBytes && next())
    {
        read += packet.size();
        if (parsed.header.channelId == channelId && parsed.header.dataType == dqe::kDataTypePcmFormat2 &&
            parsed.dataLength >= kChanSpecBytes)
        {
            const std::uint32_t bits =
                dqe::decodeFormat2Spec(readLe32(packet.data() + ch10write::kHeaderBytes)).payloadBits;
            return dqe::isValidPayloadBits(bits) ? bits : 0;
        }
    }
    return 0;
}

bool strip(const Request& request, std::vector<ChannelReport>& reports, std::string& error,
           const std::atomic<bool>& cancel, const std::function<void(int)>& progress)
{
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
    try
    {
        std::ofstream out(request.output, std::ios::binary | std::ios::trunc);
        if (!out)
        {
            throw std::runtime_error("the output file would not open");
        }
        ok = stripInto(request, reports, cancel, progress, out);
    }
    catch (const std::exception& e)
    {
        error = e.what();
        ok    = false;
    }
    if (!ok)
    {
        std::error_code ignored;
        std::filesystem::remove(request.output, ignored);
        std::filesystem::path temp = request.output;
        temp += ".tmp";
        std::filesystem::remove(temp, ignored);
    }
    return ok;
}

std::string reportLine(const ChannelReport& r)
{
    std::string line = std::format("Channel {}", r.channelId);
    if (r.format2)
    {
        line += " (DQE packets, written as PCM Format 1)";
    }
    if (!r.format2 && !r.locked)
    {
        return line + ": no DQE header found; its bits are copied as they were.";
    }
    line += std::format(": {} headers cut ({} by spacing alone)", grouped(r.headersCut), grouped(r.bySpacing));
    if (!r.format2)
    {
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
    }
    line += r.oldRate != 0 ? std::format("; bit rate {} -> {}.", r.oldRate, r.newRate)
                           : "; the TMATS gives no bit rate to change.";
    return line;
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
        std::string error;
        const bool ok = strip(request, m_reports, error, m_cancel, [&](int percent) {
            events->progressUpdated(percent);
        });
        m_error       = error;
        m_wasCanceled = !ok && m_cancel;
        m_succeeded   = ok;
        if (ok)
        {
            for (const ChannelReport& r : m_reports)
            {
                events->logMessage(reportLine(r));
            }
            const std::u8string path = request.output.u8string();
            events->logMessage("Wrote " + std::string(path.begin(), path.end()) + ".");
        }
        else if (m_wasCanceled)
        {
            events->logMessage("Strip canceled; the partial file was deleted.");
        }
        else
        {
            events->errorOccurred("Strip DQM/DQE Header: " + error);
        }
        m_running = false;
        events->processingFinished(ok);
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
