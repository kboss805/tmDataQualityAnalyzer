// The committed synthetic DQE recording (see dqegen.h): every block known beforehand.
//
// One time channel and five PCM channels, two seconds each at 500 kbps (the rate of the stream with its headers):
//
//   ch 2  Format 1, payload 4096: the DQM spread, a header corrupted every 50 blocks, a nonzero reserved field and
//         two other versions (blocks 30 to 32), a dropped header (block 100), 50,000 bits with no headers from 1.2 s,
//         and a gap with no packets from 1.504 s to 1.712 s (one 100 ms window holds no bits);
//   ch 3  Format 1, payload 1024, the standard's least: the spread, a header corrupted every 40 blocks;
//   ch 4  Format 1, payload 16,384, the standard's most: the spread, a header corrupted every 20 blocks;
//   ch 5  Format 1, payload 4096, every bit inverted (header included: its sync word reads 053B);
//   ch 6  Format 2 (DQE packets), payload 4096, two whole frames a packet: the spread, a header corrupted every 50.
//
// Payloads are a PRN15 sequence, one per channel, so a stripped channel can be checked bit for bit. The Format 1
// packets are 8000 bits (16 ms) of the stream, cut wherever that falls; the bytes are in the recorder's order (pairs
// swapped). Format 2's byte order is provisional until a lab recording settles it (the plan's Open questions): it is
// written the same way.
//
// The side file has a row a block: channel, block, the time of its first bit (the header's; the payload's for a
// dropped header) in IRIG seconds, the payload size, its state and its header's fields. A state is "good", "corrupted"
// (a damaged sync word: the analysis finds no header there), "dropped" (no header written), "lost" (some of its bits
// are in the gap) or "partial" (the recording ends inside it).

#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <format>
#include <string>
#include <vector>

#include "ch10packetwriter.h"
#include "dqe.h"
#include "dqegen.h"

namespace dqegen {

namespace {

constexpr std::uint32_t kBitRate          = 500'000;
constexpr std::uint64_t kStreamBits       = 1'000'000;  // two seconds a channel
constexpr std::uint64_t kF1PacketBits     = 8'000;      // 16 ms
constexpr std::uint64_t kTicksPerSecond   = 10'000'000;
constexpr std::uint64_t kStartTicks       = 1'000'000'000;
constexpr std::uint16_t kTimeChannel      = 1;
constexpr std::uint8_t  kDataTypeVersion  = 0x0B;  // IRIG 106-22
constexpr std::uint8_t  kFlagsChecksum16  = 0x02;
constexpr std::uint8_t  kFlagsChecksum32  = 0x03;
constexpr std::uint8_t  kDataTypeTmats    = 0x01;
constexpr std::uint8_t  kDataTypePcmF1    = 0x09;
constexpr std::uint8_t  kDataTypeTimeF1   = 0x11;
constexpr std::uint32_t kPcmF1Throughput  = 0x0010'0000;  // the channel-specific word's throughput-mode bit
constexpr std::uint64_t kNoiseStartBit    = 600'000;      // 1.2 s
constexpr std::uint64_t kNoiseBits        = 50'000;
constexpr std::uint64_t kGapFirstPacket   = 94;           // 1.504 s
constexpr std::uint64_t kGapEndPacket     = 107;          // 1.712 s: the window from 1.6 s to 1.7 s has no bits

/// One DQM after another, from the best to the worst: BEP 1e-12, 1e-10, 1e-8, 1e-6, 1e-4, 0.0099 (LR 1e-2), 0.5.
constexpr std::array<std::uint16_t, 7> kDqmSpread = {65535, 54613, 43690, 32767, 21845, 10922, 0};

/// The recording starts at 2026-12-18 12:00:00 UTC.
std::int64_t startSeconds()
{
    using namespace std::chrono;
    const sys_days day = year{2026} / December / 18;
    return duration_cast<seconds>(day.time_since_epoch()).count() + 12 * 3600;
}

/// The PRN15 sequence (x^15 + x^14 + 1), from all ones.
struct Prn15
{
    std::uint16_t state = 0x7FFF;
    bool next()
    {
        const bool bit = (((state >> 14) ^ (state >> 13)) & 1u) != 0;
        state = static_cast<std::uint16_t>(((state << 1) | (bit ? 1u : 0u)) & 0x7FFFu);
        return bit;
    }
};

struct Channel
{
    std::uint16_t id;
    const char*   name;
    std::uint32_t payloadBits;
    bool          inverted;
    int           format;       // 1 or 2
    std::uint64_t corruptEvery;
    std::uint64_t corruptAt;
    bool          extras;       // ch 2's: header fields, a dropped header, the stretch with no headers, the gap
};

constexpr std::array<Channel, 5> kChannels = {{
    {2, "DQE-F1-4096", 4096, false, 1, 50, 17, true},
    {3, "DQE-F1-1024", 1024, false, 1, 40, 7, false},
    {4, "DQE-F1-16384", 16384, false, 1, 20, 7, false},
    {5, "DQE-F1-4096-INVERTED", 4096, true, 1, 50, 17, false},
    {6, "DQE-F2-4096", 4096, false, 2, 50, 17, false},
}};

struct Block
{
    std::uint64_t index = 0;
    std::uint64_t start = 0;  // stream bit of the header (of the payload, for a dropped header)
    std::uint64_t end   = 0;  // one past the payload's last bit
    std::string   state;
    bool          hasHeader = true;
    dqe::Header   header;
};

/// One block's header and state, by the channel's schedule.
Block planBlock(const Channel& ch, std::uint64_t b)
{
    Block block;
    block.index = b;
    block.state = "good";
    block.header.dqm = kDqmSpread[b % kDqmSpread.size()];
    if (ch.extras)
    {
        if (b == 30)
        {
            block.header.reserved = 0x123;
        }
        else if (b == 31)
        {
            block.header.version = dqe::kVersion106_17;
        }
        else if (b == 32)
        {
            block.header.version = 7;  // no edition's
        }
        else if (b == 100)
        {
            block.hasHeader = false;
            block.state = "dropped";
        }
    }
    if (block.hasHeader && b % ch.corruptEvery == ch.corruptAt)
    {
        block.header = damagedHeader();
        block.state = "corrupted";
    }
    return block;
}

void pushFrame(BitBuffer& bits, const Block& block, std::uint32_t payloadBits, Prn15& prn)
{
    if (block.hasHeader)
    {
        const auto header = dqe::encodeHeader(block.header);
        bits.pushBytes(header);
    }
    for (std::uint32_t i = 0; i < payloadBits; ++i)
    {
        bits.pushBit(prn.next());
    }
}

/// A packet waiting for its place in the file: ordered by time, a time packet before the PCM of the same moment.
struct Pending
{
    std::uint64_t             ticks;
    int                       rank;
    std::uint16_t             channel;
    std::vector<std::uint8_t> bytes;
};

void putLe32(std::vector<std::uint8_t>& out, std::uint32_t value)
{
    for (int i = 0; i < 4; ++i)
    {
        out.push_back(static_cast<std::uint8_t>((value >> (8 * i)) & 0xFFu));
    }
}

void putLe16(std::vector<std::uint8_t>& out, unsigned value)
{
    out.push_back(static_cast<std::uint8_t>(value & 0xFFu));
    out.push_back(static_cast<std::uint8_t>((value >> 8) & 0xFFu));
}

/// A time packet (Time Format 1, IRIG-B, day-month-year) for whole second @p second of the recording.
Pending timePacket(std::uint64_t second, std::uint8_t sequence)
{
    using namespace std::chrono;
    const sys_seconds when{seconds{startSeconds() + static_cast<std::int64_t>(second)}};
    const sys_days day = floor<days>(when);
    const year_month_day ymd{day};
    const hh_mm_ss hms{when - day};
    const unsigned s = static_cast<unsigned>(hms.seconds().count());
    const unsigned m = static_cast<unsigned>(hms.minutes().count());
    const unsigned h = static_cast<unsigned>(hms.hours().count());
    const unsigned d = static_cast<unsigned>(ymd.day());
    const unsigned mo = static_cast<unsigned>(ymd.month());
    const unsigned y = static_cast<unsigned>(static_cast<int>(ymd.year()));

    std::vector<std::uint8_t> data;
    putLe32(data, 0x0201);  // external IRIG-B source, day-month-year
    putLe16(data, ((s % 10) << 8) | ((s / 10) << 12));
    putLe16(data, (m % 10) | ((m / 10) << 4) | ((h % 10) << 8) | ((h / 10) << 12));
    putLe16(data, (d % 10) | ((d / 10) << 4) | ((mo % 10) << 8) | ((mo / 10) << 12));
    putLe16(data, (y % 10) | (((y / 10) % 10) << 4) | (((y / 100) % 10) << 8) | ((y / 1000) << 12));

    ch10write::PacketHeader header;
    header.channelId       = kTimeChannel;
    header.dataTypeVersion = kDataTypeVersion;
    header.sequence        = sequence;
    header.flags           = kFlagsChecksum16;
    header.dataType        = kDataTypeTimeF1;
    header.relativeTime    = kStartTicks + second * kTicksPerSecond;
    return {header.relativeTime, 0, kTimeChannel, ch10write::buildPacket(header, data)};
}

std::string tmatsText()
{
    std::string t;
    const auto line = [&t](const std::string& text) { t += text + ";\r\n"; };
    line("G\\PN:tmDataQualityAnalyzer DQE synthetic");
    line("G\\TA:tests/tools/dqegen");
    line("G\\106:22");
    line("G\\OD:12-18-2026");
    line("G\\DSI\\N:1");
    line("G\\DSI-1:DATASOURCE");
    line("G\\DST-1:OTH");
    line("R-1\\ID:DATASOURCE");
    line("R-1\\RID:DQEGEN");
    line(std::format("R-1\\N:{}", kChannels.size() + 1));
    line("R-1\\DSI-1:IRIG-B");
    line("R-1\\TK1-1:1");
    line("R-1\\TK4-1:1");
    line("R-1\\CHE-1:T");
    line("R-1\\CDT-1:TIMEIN");
    line("R-1\\CDLN-1:TimeStream-1");
    line("R-1\\TTF-1:1");
    line("R-1\\TFMT-1:B");
    line("R-1\\TSRC-1:E");
    int n = 1;
    for (const Channel& ch : kChannels)
    {
        ++n;
        const int p = n - 1;
        const std::uint32_t frameBits = ch.payloadBits + dqe::kHeaderBits;
        line(std::format("R-1\\DSI-{}:{}", n, ch.name));
        line(std::format("R-1\\TK1-{}:{}", n, ch.id));
        line(std::format("R-1\\TK4-{}:{}", n, n));
        line(std::format("R-1\\CHE-{}:T", n));
        line(std::format("R-1\\CDT-{}:PCMIN", n));
        line(std::format("R-1\\CDLN-{}:DqeStream-{}", n, ch.id));
        line(std::format("R-1\\PDTF-{}:{}", n, ch.format));
        line(std::format("P-{}\\DLN:DqeStream-{}", p, ch.id));
        line(std::format("P-{}\\D1:NRZ-L", p));
        line(std::format("P-{}\\D2:{}", p, kBitRate));
        line(std::format("P-{}\\D3:U", p));
        line(std::format("P-{}\\D4:{}", p, ch.inverted ? "I" : "N"));
        line(std::format("P-{}\\TF:ONE", p));
        line(std::format("P-{}\\F1:16", p));
        line(std::format("P-{}\\F2:M", p));
        line(std::format("P-{}\\F3:NO", p));
        line(std::format("P-{}\\MF\\N:1", p));
        line(std::format("P-{}\\MF1:{}", p, frameBits / 16));
        line(std::format("P-{}\\MF2:{}", p, frameBits));
        line(std::format("P-{}\\MF3:FPT", p));
        line(std::format("P-{}\\MF4:16", p));
        line(std::format("P-{}\\MF5:1111101011000100", p));
        line(std::format("P-{}\\SYNC1:1", p));
    }
    return t;
}

std::string blockRow(const Channel& ch, const Block& block)
{
    const double seconds = static_cast<double>(startSeconds()) +
                           static_cast<double>(block.start) / static_cast<double>(kBitRate);
    if (!block.hasHeader)
    {
        return std::format("{},{},{:.7f},{},{},,,\n", ch.id, block.index, seconds, ch.payloadBits, block.state);
    }
    return std::format("{},{},{:.7f},{},{},{},{},{}\n", ch.id, block.index, seconds, ch.payloadBits, block.state,
                       block.header.dqm, block.header.reserved, block.header.version);
}

/// A Format 1 channel: the stream, cut into 8000-bit packets.
void formatOne(const Channel& ch, std::vector<Pending>& packets, std::string& rows)
{
    BitBuffer bits;
    Prn15 prn;
    std::vector<Block> blocks;
    bool noiseDone = !ch.extras;
    std::uint64_t b = 0;
    std::uint32_t lcg = 12345;
    while (bits.size() < kStreamBits)
    {
        if (!noiseDone && bits.size() >= kNoiseStartBit)
        {
            for (std::uint64_t i = 0; i < kNoiseBits; ++i)
            {
                lcg = lcg * 1664525u + 1013904223u;
                bits.pushBit(((lcg >> 16) & 1u) != 0);
            }
            noiseDone = true;
            continue;
        }
        Block block = planBlock(ch, b++);
        block.start = bits.size();
        pushFrame(bits, block, ch.payloadBits, prn);
        block.end = bits.size();
        blocks.push_back(block);
    }
    bits.truncate(kStreamBits);
    if (ch.inverted)
    {
        bits.invert();
    }

    const std::uint64_t gapStart = ch.extras ? kGapFirstPacket * kF1PacketBits : kStreamBits;
    const std::uint64_t gapEnd   = ch.extras ? kGapEndPacket * kF1PacketBits : kStreamBits;
    for (Block& block : blocks)
    {
        if (block.end > kStreamBits)
        {
            block.state = "partial";
        }
        else if (block.start < gapEnd && block.end > gapStart)
        {
            block.state = "lost";
        }
        rows += blockRow(ch, block);
    }

    std::uint8_t sequence = 0;
    const std::size_t packetBytes = kF1PacketBits / 8;
    for (std::uint64_t k = 0; k * kF1PacketBits < kStreamBits; ++k)
    {
        if (ch.extras && k >= kGapFirstPacket && k < kGapEndPacket)
        {
            continue;
        }
        std::vector<std::uint8_t> data;
        putLe32(data, kPcmF1Throughput);
        const auto from = bits.bytes().begin() + static_cast<std::ptrdiff_t>(k * packetBytes);
        data.insert(data.end(), from, from + static_cast<std::ptrdiff_t>(packetBytes));
        swapBytePairs(std::span<std::uint8_t>(data).subspan(4));

        ch10write::PacketHeader header;
        header.channelId       = ch.id;
        header.dataTypeVersion = kDataTypeVersion;
        header.sequence        = sequence++;
        header.flags           = kFlagsChecksum32;
        header.dataType        = kDataTypePcmF1;
        header.relativeTime    = kStartTicks + k * kF1PacketBits * kTicksPerSecond / kBitRate;
        packets.push_back({header.relativeTime, 1, ch.id, ch10write::buildPacket(header, data)});
    }
}

/// A Format 2 channel: whole DQE frames, two a packet.
void formatTwo(const Channel& ch, std::vector<Pending>& packets, std::string& rows)
{
    constexpr std::uint64_t kFramesPerPacket = 2;
    const std::uint64_t frameBits = ch.payloadBits + dqe::kHeaderBits;
    const std::uint64_t packetBits = kFramesPerPacket * frameBits;
    Prn15 prn;
    std::uint64_t b = 0;
    std::uint8_t sequence = 0;
    for (std::uint64_t k = 0; k * packetBits < kStreamBits; ++k)
    {
        BitBuffer bits;
        for (std::uint64_t f = 0; f < kFramesPerPacket; ++f)
        {
            Block block = planBlock(ch, b++);
            block.start = k * packetBits + bits.size();
            pushFrame(bits, block, ch.payloadBits, prn);
            block.end = k * packetBits + bits.size();
            rows += blockRow(ch, block);
        }
        std::vector<std::uint8_t> data;
        // The channel-specific word: the payload size in bits 15-0; no LDPC, no STC, 16-bit alignment (bit 25 clear).
        putLe32(data, ch.payloadBits);
        data.insert(data.end(), bits.bytes().begin(), bits.bytes().end());
        swapBytePairs(std::span<std::uint8_t>(data).subspan(4));

        ch10write::PacketHeader header;
        header.channelId       = ch.id;
        header.dataTypeVersion = kDataTypeVersion;
        header.sequence        = sequence++;
        header.flags           = kFlagsChecksum32;
        header.dataType        = dqe::kDataTypePcmFormat2;
        header.relativeTime    = kStartTicks + k * packetBits * kTicksPerSecond / kBitRate;
        packets.push_back({header.relativeTime, 1, ch.id, ch10write::buildPacket(header, data)});
    }
}

} // namespace

Recording buildSynthetic()
{
    Recording recording;
    recording.blocks = "channel,block,time_s,payload_bits,state,dqm,reserved,version\n";

    std::vector<Pending> packets;
    for (std::uint64_t second = 0; second <= kStreamBits / kBitRate; ++second)
    {
        packets.push_back(timePacket(second, static_cast<std::uint8_t>(second)));
    }
    for (const Channel& ch : kChannels)
    {
        if (ch.format == 1)
        {
            formatOne(ch, packets, recording.blocks);
        }
        else
        {
            formatTwo(ch, packets, recording.blocks);
        }
    }
    std::stable_sort(packets.begin(), packets.end(), [](const Pending& a, const Pending& b) {
        if (a.ticks != b.ticks)
        {
            return a.ticks < b.ticks;
        }
        if (a.rank != b.rank)
        {
            return a.rank < b.rank;
        }
        return a.channel < b.channel;
    });

    // TMATS first, as every reader requires.
    std::vector<std::uint8_t> tmats;
    putLe32(tmats, kDataTypeVersion);
    const std::string text = tmatsText();
    tmats.insert(tmats.end(), text.begin(), text.end());
    ch10write::PacketHeader header;
    header.channelId       = 0;
    header.dataTypeVersion = kDataTypeVersion;
    header.dataType        = kDataTypeTmats;
    header.relativeTime    = kStartTicks;
    ch10write::appendPacket(recording.bytes, header, tmats);
    for (const Pending& p : packets)
    {
        recording.bytes.insert(recording.bytes.end(), p.bytes.begin(), p.bytes.end());
    }
    return recording;
}

} // namespace dqegen
