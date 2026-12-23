// dqegen.exe: the DQE test-data generator's command line (see dqegen.h).
//
//   dqegen synth <recording.ch10> <blocks.csv>
//       Writes the synthetic recording and its side file (the committed tests/data/dqe_synthetic.*).

#include <cstdio>
#include <exception>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#include "dqegen.h"

namespace {

int usage()
{
    std::fputs("usage: dqegen synth <recording.ch10> <blocks.csv>\n", stderr);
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
        return usage();
    }
    catch (const std::exception& e)
    {
        std::fprintf(stderr, "dqegen: %s\n", e.what());
        return 1;
    }
}
