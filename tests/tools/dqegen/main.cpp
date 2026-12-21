// dqegen.exe: the DQE test-data generator's command line (see dqegen.h).
//
//   dqegen synth <recording.ch10> <blocks.csv>
//       Writes the synthetic recording and its side file (the committed tests/data/dqe_synthetic.*).
//   dqegen twin <input.ch10> <output.ch10> <blocks.csv> [--channel 11[,12,...]] [--pattern 334AABBF] [--mask <hex>]
//              [--bits 32767] [--payload 4096] [--dqm 43690] [--no-swap] [--format 1]
//       Writes the DQE twin of a recording (eng/make_dqe_twin.ps1 runs it on the full PRN-AGC recording).
//       Only Format 1 is written: a Format 2 twin waits on a lab recording to settle that form's byte order.

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <exception>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#include "dqegen.h"

namespace {

int usage()
{
    std::fputs("usage: dqegen synth <recording.ch10> <blocks.csv>\n"
               "       dqegen twin <input.ch10> <output.ch10> <blocks.csv> [--channel N[,N...]] [--pattern HEX] "
               "[--mask HEX] [--bits N] [--payload N] [--dqm N] [--no-swap] [--format 1]\n",
               stderr);
    return 2;
}

bool writeFile(const std::filesystem::path& path, const void* data, std::size_t size)
{
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    out.write(static_cast<const char*>(data), static_cast<std::streamsize>(size));
    return static_cast<bool>(out);
}

std::filesystem::path pathArg(const char* arg)
{
    // The process code page is UTF-8 (the manifest), so a narrow argument is UTF-8.
    const std::string text(arg);
    return std::filesystem::path(std::u8string(text.begin(), text.end()));
}

} // namespace

int main(int argc, char** argv)
{
    try
    {
        const std::vector<std::string> args(argv + 1, argv + argc);
        if (args.size() == 3 && args[0] == "synth")
        {
            const dqegen::Recording r = dqegen::buildSynthetic();
            if (!writeFile(pathArg(argv[2]), r.bytes.data(), r.bytes.size()) ||
                !writeFile(pathArg(argv[3]), r.blocks.data(), r.blocks.size()))
            {
                std::fputs("dqegen: writing failed\n", stderr);
                return 1;
            }
            std::printf("dqegen: %zu bytes, side file %zu bytes\n", r.bytes.size(), r.blocks.size());
            return 0;
        }
        if (args.size() >= 4 && args[0] == "twin")
        {
            dqegen::TwinOptions options;
            options.input  = pathArg(argv[2]);
            options.output = pathArg(argv[3]);
            options.blocks = pathArg(argv[4]);
            for (std::size_t i = 4; i < args.size(); ++i)
            {
                const std::string& a = args[i];
                const bool hasValue = i + 1 < args.size();
                if (a == "--no-swap")
                {
                    options.swapBytes = false;
                }
                else if (a == "--channel" && hasValue)
                {
                    options.channels.clear();
                    const std::string& list = args[++i];
                    for (std::size_t at = 0; at <= list.size();)
                    {
                        const std::size_t comma = std::min(list.find(',', at), list.size());
                        options.channels.push_back(std::stoi(list.substr(at, comma - at)));
                        at = comma + 1;
                    }
                }
                else if (a == "--pattern" && hasValue)
                {
                    options.pattern = args[++i];
                }
                else if (a == "--mask" && hasValue)
                {
                    options.mask = args[++i];
                }
                else if (a == "--bits" && hasValue)
                {
                    options.bitsPerFrame = std::stoi(args[++i]);
                }
                else if (a == "--payload" && hasValue)
                {
                    options.payloadBits = static_cast<std::uint32_t>(std::stoul(args[++i]));
                }
                else if (a == "--dqm" && hasValue)
                {
                    options.goodDqm = static_cast<std::uint16_t>(std::stoul(args[++i]));
                }
                else if (a == "--format" && hasValue)
                {
                    if (args[++i] != "1")
                    {
                        std::fputs("dqegen: only a Format 1 twin is written; Format 2's byte order waits on a lab "
                                   "recording (docs/future_plans/v4-dqm-dqe.md)\n",
                                   stderr);
                        return 2;
                    }
                }
                else
                {
                    return usage();
                }
            }
            dqegen::TwinReport report;
            std::string error;
            const bool ok = dqegen::makeTwin(options, report, error, [](const std::string& line) {
                std::printf("%s\n", line.c_str());
                std::fflush(stdout);
            });
            if (!ok)
            {
                std::fprintf(stderr, "dqegen: %s\n", error.c_str());
                return 1;
            }
            for (const dqegen::TwinChannelReport& c : report.channels)
            {
                std::printf("dqegen: channel %d: %llu blocks (%llu good, %llu damaged), %llu packets wrapped\n",
                            c.channel, static_cast<unsigned long long>(c.blocks),
                            static_cast<unsigned long long>(c.goodBlocks),
                            static_cast<unsigned long long>(c.damagedBlocks),
                            static_cast<unsigned long long>(c.packetsWrapped));
            }
            std::printf("dqegen: %llu packets copied\n", static_cast<unsigned long long>(report.packetsCopied));
            return 0;
        }
        return usage();
    }
    catch (const std::exception& e)
    {
        std::fprintf(stderr, "dqegen: %s\n", e.what());
        return 1;
    }
}
