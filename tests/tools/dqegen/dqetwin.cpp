// The DQE twin of a real recording (see dqegen.h): the channels asked for wrapped in DQE frames, the rest copied as it
// is.
//
// Pass 1 runs the app's own reader (Ch10PacketReader) once over the recording, a stream a channel, and the app's Frame
// Sync scan (FrameProcessor::scanBits) over each channel on its own thread, a block's worth of bits at a time, keeping
// whether every bit of each block was counted in lock. Pass 2 copies the recording packet by packet: the TMATS with
// each channel's bit rate raised by (N + 48) / N, those channels' PCM packets with a header inserted before each block
// (DQM goodDqm for a block wholly in lock, a damaged header for any other), and every other packet byte for byte.
// Every packet keeps its time tag; the bits a packet held keep their times.

#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <format>
#include <fstream>
#include <memory>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

#include "ch10packetreader.h"
#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "constants.h"
#include "dqe.h"
#include "dqegen.h"
#include "frameprocessor.h"
#include "framesetup.h"
#include "framesync.h"
#include "packetqueue.h"
#include "processingparams.h"

/// FrameProcessor's scan, reached a block at a time (frameprocessor.h befriends it).
struct DqeGenScanAccess
{
    using State = FrameProcessor::ScanState;

    /// The scan's state as FrameProcessor::process seeds it from the reader's resolved attributes. Windows are never
    /// closed here, so the lock counters only grow: a block's share is the difference across it.
    static State makeState(const ResolvedPcmAttrs& attrs)
    {
        State s;
        s.sync_pat       = attrs.syncPat;
        s.sync_mask      = attrs.syncMask;
        s.word_mask      = attrs.wordMask;
        s.sync_pat_len   = attrs.syncPatLen;
        s.bits_in_frame  = attrs.bitsInFrame;
        s.words_in_frame = attrs.wordsInFrame;
        s.word_len       = attrs.wordLen;
        s.min_syncs      = attrs.minSyncs;
        s.frame_words.assign(s.words_in_frame, 0);
        return s;
    }

    static void scan(FrameProcessor& processor, State& s, const std::uint8_t* data, std::uint64_t from,
                     std::uint64_t to)
    {
        static const std::vector<const ParameterInfo*> none;
        processor.scanBits(s, data, from, to, none);
    }

    static std::uint64_t validBits(const State& s) { return s.valid_bits_in_window; }
};

namespace dqegen {

namespace {

/// Reads one whole packet (header and body) from @p in, or returns false at the end of the file. Throws on a header
/// that does not parse or a packet cut short.
bool readPacket(std::ifstream& in, std::vector<std::uint8_t>& packet, ch10write::ParsedHeader& parsed)
{
    packet.resize(ch10write::kHeaderBytes);
    in.read(reinterpret_cast<char*>(packet.data()), static_cast<std::streamsize>(ch10write::kHeaderBytes));
    if (in.gcount() == 0)
    {
        return false;
    }
    const auto header = ch10write::parseHeader(packet);
    if (in.gcount() != static_cast<std::streamsize>(ch10write::kHeaderBytes) || !header)
    {
        throw std::runtime_error("a packet header does not parse");
    }
    parsed = *header;
    packet.resize(parsed.packetLength);
    const std::streamsize body = static_cast<std::streamsize>(parsed.packetLength - ch10write::kHeaderBytes);
    in.read(reinterpret_cast<char*>(packet.data() + ch10write::kHeaderBytes), body);
    if (in.gcount() != body)
    {
        throw std::runtime_error("the recording ends inside a packet");
    }
    return true;
}

constexpr std::uint8_t kDataTypeTmats = 0x01;
constexpr std::uint8_t kDataTypePcmF1 = 0x09;
constexpr std::size_t  kChanSpecBytes = 4;

/// Whether the app's reader hands this packet to a channel's stream: PCM Format 1, the channel, some bits.
bool isChannelPcm(const ch10write::ParsedHeader& parsed, int channel)
{
    return parsed.header.dataType == kDataTypePcmF1 && parsed.header.channelId == channel &&
           parsed.dataLength > kChanSpecBytes;
}

/// The recording's TMATS text with each channel's rate raised; the rates go to @p report's channels.
std::string scaledTmats(const TwinOptions& options, TwinReport& report)
{
    std::ifstream in(options.input, std::ios::binary);
    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    if (!in || !readPacket(in, packet, parsed) || parsed.header.dataType != kDataTypeTmats ||
        parsed.dataLength < kChanSpecBytes)
    {
        throw std::runtime_error("the recording does not start with TMATS");
    }
    const auto text = packet.begin() + static_cast<std::ptrdiff_t>(ch10write::kHeaderBytes + kChanSpecBytes);
    std::string tmats(text, text + static_cast<std::ptrdiff_t>(parsed.dataLength - kChanSpecBytes));
    for (TwinChannelReport& c : report.channels)
    {
        if (!scaleTmatsBitRate(tmats, c.channel, options.payloadBits, c.oldRate, c.newRate))
        {
            throw std::runtime_error(std::format("the TMATS gives no bit rate (P-x\\D2) for channel {}", c.channel));
        }
    }
    return tmats;
}

/// One channel's pass 1: whether each block was wholly in lock on the original, and its header's time on the twin.
struct Classified
{
    ProcessingParams  params;
    PacketQueue       queue;
    double            twinBitPeriod = 0.0;
    std::vector<bool>   inLock;
    std::vector<double> times;
    std::string       error;
};

/// Scans one channel's packets off its queue until the reader closes it.
void scanChannel(Classified& c, std::uint64_t payloadBits)
{
    FrameProcessor processor;
    auto state = DqeGenScanAccess::makeState(c.params.resolvedAttrs);
    const std::uint64_t n = payloadBits;
    std::uint64_t bitsSeen = 0;
    std::vector<std::uint8_t> bytes;
    while (true)
    {
        PacketItem item = c.queue.dequeue();
        if (item.endOfStream)
        {
            break;
        }
        bytes.assign(item.payload->begin(), item.payload->end());
        if (c.params.resolvedAttrs.needsSwap)
        {
            (void)Irig106::SwapBytes_PcmF1(bytes.data(), static_cast<long>(bytes.size()));
        }
        std::uint64_t headersHere = 0;
        for (std::uint64_t a = 0; a < item.packetBits;)
        {
            const std::uint64_t block = (bitsSeen + a) / n;
            const std::uint64_t into  = (bitsSeen + a) % n;
            if (into == 0)
            {
                c.inLock.push_back(true);
                c.times.push_back(item.baseAbsSeconds +
                                  static_cast<double>(a + dqe::kHeaderBits * headersHere) * c.twinBitPeriod);
                ++headersHere;
            }
            const std::uint64_t b = std::min(item.packetBits, a + (n - into));
            const std::uint64_t before = DqeGenScanAccess::validBits(state);
            DqeGenScanAccess::scan(processor, state, bytes.data(), a, b);
            if (DqeGenScanAccess::validBits(state) - before != b - a)
            {
                c.inLock[static_cast<std::size_t>(block)] = false;
            }
            a = b;
        }
        bitsSeen += item.packetBits;
    }
}

/// Pass 1 over every channel at once: one reader, a scan a channel on its own thread (the queues are bounded, so each
/// needs its consumer running while the reader fills them).
void classify(const TwinOptions& options, std::vector<std::unique_ptr<Classified>>& channels,
              const TwinReport& report)
{
    Chapter10Reader meta;
    if (!meta.loadChannels(options.input))
    {
        throw std::runtime_error(meta.lastError());
    }
    const int timeChannel = meta.getFirstTimeChannelID();

    Acquisition acquisition;
    if (resolveFrameSync(options.pattern, options.mask, acquisition.sync) != FrameSyncError::None)
    {
        throw std::runtime_error("the frame sync pattern or mask is not hexadecimal");
    }
    acquisition.bitsInMinorFrame = options.bitsPerFrame;
    acquisition.swapBytes        = options.swapBytes;

    std::vector<ProcessingParams*> list;
    for (std::size_t i = 0; i < report.channels.size(); ++i)
    {
        auto c = std::make_unique<Classified>();
        c->twinBitPeriod = 1.0 / static_cast<double>(report.channels[i].newRate);
        ProcessingParams& params = c->params;
        params.filename      = options.input;
        params.timeChannelId = timeChannel;
        params.pcmChannelId  = report.channels[i].channel;
        applyAcquisition(params, acquisition);
        params.mode        = StreamMode::FrameSyncLockStats;
        params.packetQueue = &c->queue;
        list.push_back(&params);
        channels.push_back(std::move(c));
    }

    Ch10PacketReader reader;
    std::string error;
    if (!reader.prepare(options.input, timeChannel, list, error))
    {
        throw std::runtime_error(error);
    }
    std::vector<std::thread> scans;
    for (auto& c : channels)
    {
        scans.emplace_back([&c, &options]() {
            try
            {
                scanChannel(*c, options.payloadBits);
            }
            catch (const std::exception& e)
            {
                c->error = e.what();
                while (!c->queue.dequeue().endOfStream)
                {
                    // Drain, so the reader is never left waiting on a full queue.
                }
            }
        });
    }
    reader.run();
    for (std::thread& s : scans)
    {
        s.join();
    }
    for (const auto& c : channels)
    {
        if (!c->error.empty())
        {
            throw std::runtime_error(std::format("channel {}: {}", c->params.pcmChannelId, c->error));
        }
    }
}

} // namespace

bool makeTwin(const TwinOptions& options, TwinReport& report, std::string& error,
              const std::function<void(const std::string&)>& log)
{
    try
    {
        if (!dqe::isValidPayloadBits(options.payloadBits))
        {
            throw std::runtime_error("the payload size is not one the standard allows (1024 to 16384, steps of 32)");
        }
        if (options.channels.empty())
        {
            throw std::runtime_error("no channel to wrap");
        }
        report = {};
        for (int id : options.channels)
        {
            if (std::any_of(report.channels.begin(), report.channels.end(),
                            [id](const TwinChannelReport& c) { return c.channel == id; }))
            {
                throw std::runtime_error(std::format("channel {} is asked for twice", id));
            }
            report.channels.push_back(TwinChannelReport{.channel = id});
        }
        const std::string tmats = scaledTmats(options, report);
        for (const TwinChannelReport& c : report.channels)
        {
            log(std::format("Channel {}: bit rate {} -> {}.", c.channel, c.oldRate, c.newRate));
        }

        log("Pass 1: Frame Sync over the original...");
        std::vector<std::unique_ptr<Classified>> classified;
        classify(options, classified, report);
        for (std::size_t i = 0; i < report.channels.size(); ++i)
        {
            TwinChannelReport& c = report.channels[i];
            const std::vector<bool>& inLock = classified[i]->inLock;
            c.blocks        = inLock.size();
            c.goodBlocks    = static_cast<std::uint64_t>(std::count(inLock.begin(), inLock.end(), true));
            c.damagedBlocks = c.blocks - c.goodBlocks;
            log(std::format("Pass 1: channel {}: {} blocks, {} wholly in lock.", c.channel, c.blocks, c.goodBlocks));
        }

        dqe::Header good;
        good.dqm = options.goodDqm;
        const dqe::Header damaged = damagedHeader();

        log("Pass 2: writing the twin...");
        std::ifstream in(options.input, std::ios::binary);
        std::ofstream out(options.output, std::ios::binary | std::ios::trunc);
        if (!in || !out)
        {
            throw std::runtime_error("the input or the output would not open");
        }
        const auto total = std::filesystem::file_size(options.input);
        std::uint64_t done = 0;
        int lastTenth = 0;
        std::vector<Wrapper> wrappers(report.channels.size(), Wrapper(options.payloadBits));
        std::vector<std::uint8_t> packet;
        ch10write::ParsedHeader parsed;
        bool first = true;
        while (readPacket(in, packet, parsed))
        {
            done += packet.size();
            const std::span<const std::uint8_t> data(packet.data() + ch10write::kHeaderBytes, parsed.dataLength);
            std::size_t which = report.channels.size();
            for (std::size_t i = 0; i < report.channels.size() && !first; ++i)
            {
                if (isChannelPcm(parsed, report.channels[i].channel))
                {
                    which = i;
                }
            }
            if (first)
            {
                first = false;
                std::vector<std::uint8_t> body(data.begin(), data.begin() + kChanSpecBytes);
                body.insert(body.end(), tmats.begin(), tmats.end());
                const auto rebuilt = ch10write::buildPacket(parsed.header, body);
                out.write(reinterpret_cast<const char*>(rebuilt.data()), static_cast<std::streamsize>(rebuilt.size()));
            }
            else if (which < report.channels.size())
            {
                if ((parsed.header.flags & ch10write::kFlagSecondaryHeader) != 0)
                {
                    throw std::runtime_error("a PCM packet has a secondary header, which the twin does not write");
                }
                const std::vector<bool>& inLock = classified[which]->inLock;
                const auto headerFor = [&](std::uint64_t k) {
                    return k < inLock.size() && inLock[static_cast<std::size_t>(k)] ? good : damaged;
                };
                std::vector<std::uint8_t> stream(data.begin() + kChanSpecBytes, data.end());
                // SwapBytes_PcmF1 leaves an odd-length packet as it is; so does this, so the twin's bits are the ones
                // the app scanned.
                const bool swap = options.swapBytes && stream.size() % 2 == 0;
                if (swap)
                {
                    swapBytePairs(stream);
                }
                std::vector<std::uint8_t> wrapped = wrappers[which].wrap(stream, headerFor);
                if (swap)
                {
                    swapBytePairs(wrapped);
                }
                std::vector<std::uint8_t> body(data.begin(), data.begin() + kChanSpecBytes);
                body.insert(body.end(), wrapped.begin(), wrapped.end());
                const auto rebuilt = ch10write::buildPacket(parsed.header, body);
                out.write(reinterpret_cast<const char*>(rebuilt.data()), static_cast<std::streamsize>(rebuilt.size()));
                ++report.channels[which].packetsWrapped;
            }
            else
            {
                out.write(reinterpret_cast<const char*>(packet.data()), static_cast<std::streamsize>(packet.size()));
                ++report.packetsCopied;
            }
            const int tenth = static_cast<int>(done * 10 / std::max<std::uintmax_t>(total, 1));
            if (tenth != lastTenth)
            {
                lastTenth = tenth;
                log(std::format("Pass 2: {}0%", tenth));
            }
        }
        if (!out)
        {
            throw std::runtime_error("writing the twin failed");
        }
        for (std::size_t i = 0; i < report.channels.size(); ++i)
        {
            if (wrappers[i].blocksStarted() != report.channels[i].blocks)
            {
                throw std::runtime_error(std::format("channel {}: pass 1 saw {} blocks and pass 2 wrapped {}: the "
                                                     "passes disagree",
                                                     report.channels[i].channel, report.channels[i].blocks,
                                                     wrappers[i].blocksStarted()));
            }
        }

        std::ofstream side(options.blocks, std::ios::binary | std::ios::trunc);
        side << "channel,block,time_s,dqm\n";
        for (std::size_t i = 0; i < report.channels.size(); ++i)
        {
            const int id = report.channels[i].channel;
            const Classified& c = *classified[i];
            for (std::size_t k = 0; k < c.inLock.size(); ++k)
            {
                side << (c.inLock[k] ? std::format("{},{},{:.7f},{}\n", id, k, c.times[k], options.goodDqm)
                                     : std::format("{},{},{:.7f},missed\n", id, k, c.times[k]));
            }
        }
        if (!side)
        {
            throw std::runtime_error("writing the side file failed");
        }
        return true;
    }
    catch (const std::exception& e)
    {
        error = e.what();
        return false;
    }
}

} // namespace dqegen
