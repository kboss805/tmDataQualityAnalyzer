// dqe: the DQE header's bits and the DQM's conversion to and from a bit error probability (IRIG 106 Chapter 2,
// Appendix 2-G), the pieces version 4.0's DQM/DQE analysis, its test-data generator and its strip command share.

#include <array>
#include <cmath>
#include <cstdint>
#include <algorithm>
#include <cstddef>
#include <limits>
#include <span>
#include <vector>

#include "doctest.h"
#include "dqe.h"

TEST_CASE("dqe: the DQM's anchor points are the standard's")
{
    CHECK(dqe::bepFromDqm(0) == doctest::Approx(0.5));
    // 32767 is 1e-6 and 43690 is 1e-8, give or take the one count floor() takes off.
    CHECK(dqe::bepFromDqm(32767) == doctest::Approx(1e-6).epsilon(0.001));
    CHECK(dqe::bepFromDqm(43690) == doctest::Approx(1e-8).epsilon(0.001));
    CHECK(dqe::bepFromDqm(65535) == doctest::Approx(1e-12).epsilon(0.001));

    CHECK(dqe::dqmFromBep(0.5) == 0);
    CHECK(dqe::dqmFromBep(1e-2) == 10898);  // LR is 0.0101 here, not 0.01: BEP and LR part company near 0.5
    CHECK(dqe::dqmFromBep(1e-4) == 21845);
    CHECK(dqe::dqmFromBep(1e-6) == 32767);
    CHECK(dqe::dqmFromBep(1e-8) == 43690);
    CHECK(dqe::dqmFromBep(1e-10) == 54613);
    CHECK(dqe::dqmFromBep(1e-12) == 65535);  // 65536 by the formula, capped
}

TEST_CASE("dqe: a BEP outside the DQM's range is held to its ends")
{
    CHECK(dqe::dqmFromBep(0.75) == 0);
    CHECK(dqe::dqmFromBep(1.0) == 0);
    CHECK(dqe::dqmFromBep(std::numeric_limits<double>::quiet_NaN()) == 0);
    CHECK(dqe::dqmFromBep(0.0) == dqe::kMaxDqm);
    CHECK(dqe::dqmFromBep(-1.0) == dqe::kMaxDqm);
    CHECK(dqe::dqmFromBep(1e-15) == dqe::kMaxDqm);
}

TEST_CASE("dqe: every DQM comes back from its own BEP")
{
    int off = 0;
    for (std::uint32_t dqm = 0; dqm <= dqe::kMaxDqm; ++dqm)
    {
        const auto back = dqe::dqmFromBep(dqe::bepFromDqm(static_cast<std::uint16_t>(dqm)));
        // floor() of a value computed back from an exact count may land one below it, never further.
        if (back != dqm)
        {
            ++off;
            REQUIRE_MESSAGE(back + 1 == dqm, "DQM " << dqm << " came back as " << back);
        }
    }
    // And the BEP falls as the DQM rises.
    CHECK(dqe::bepFromDqm(1000) > dqe::bepFromDqm(1001));
}

TEST_CASE("dqe: the payload sizes the standard allows")
{
    CHECK(dqe::isValidPayloadBits(1024));
    CHECK(dqe::isValidPayloadBits(1056));
    CHECK(dqe::isValidPayloadBits(4096));
    CHECK(dqe::isValidPayloadBits(16384));
    CHECK_FALSE(dqe::isValidPayloadBits(0));
    CHECK_FALSE(dqe::isValidPayloadBits(992));
    CHECK_FALSE(dqe::isValidPayloadBits(1040));   // not a multiple of 32
    CHECK_FALSE(dqe::isValidPayloadBits(16416));  // past the most
}

TEST_CASE("dqe: the header's 48 bits, most significant first")
{
    dqe::Header header;
    header.dqm = 0x1234;
    CHECK(dqe::encodeHeader(header) == std::array<std::uint8_t, 6>{0xFA, 0xC4, 0x00, 0x01, 0x12, 0x34});

    header.reserved = 0xABC;
    header.version  = 5;
    const auto bytes = dqe::encodeHeader(header);
    CHECK(bytes == std::array<std::uint8_t, 6>{0xFA, 0xC4, 0xAB, 0xC5, 0x12, 0x34});
    CHECK(dqe::decodeHeader(bytes) == header);

    // Bits past a field's width are dropped, not carried into its neighbor.
    dqe::Header wide;
    wide.reserved = 0xF123;
    wide.version  = 0x1F;
    const dqe::Header narrow = dqe::decodeHeader(dqe::encodeHeader(wide));
    CHECK(narrow.reserved == 0x123);
    CHECK(narrow.version == 0xF);
    CHECK(narrow.sync == dqe::kSyncWord);
}

TEST_CASE("dqe: a Format 2 channel-specific word, field by field")
{
    // Payload 4096 (bits 15-0), LDPC rate 3 and block 5 (19-16, 23-20), STC (24), 32-bit alignment (25).
    const dqe::Format2Spec spec = dqe::decodeFormat2Spec(0x0353'1000u);
    CHECK(spec.payloadBits == 4096);
    CHECK(spec.ldpcRate == 3);
    CHECK(spec.ldpcBlock == 5);
    CHECK(spec.stc);
    CHECK(spec.align32);

    // STC and the alignment mode apart: each its own bit.
    CHECK(dqe::decodeFormat2Spec(0x0100'1000u).stc);
    CHECK_FALSE(dqe::decodeFormat2Spec(0x0100'1000u).align32);
    CHECK_FALSE(dqe::decodeFormat2Spec(0x0200'1000u).stc);
    CHECK(dqe::decodeFormat2Spec(0x0200'1000u).align32);

    const dqe::Format2Spec plain = dqe::decodeFormat2Spec(1024);
    CHECK(plain == dqe::Format2Spec{1024, 0, 0, false, false});
    // Bits past 25 are no field's.
    CHECK(dqe::decodeFormat2Spec(0xFC00'0400u) == plain);
}

namespace {

/// Two Format 2 frames of a 1024-bit payload, each its header (DQM @p dqm and @p dqm + 1) and a payload of a counting
/// byte, with @p pad bytes of 0xEE after each sync word.
std::vector<std::uint8_t> twoFrames(std::uint16_t dqm, std::size_t pad)
{
    std::vector<std::uint8_t> out;
    for (int f = 0; f < 2; ++f)
    {
        dqe::Header h;
        h.dqm = static_cast<std::uint16_t>(dqm + f);
        const auto header = dqe::encodeHeader(h);
        out.insert(out.end(), header.begin(), header.begin() + 2);
        out.insert(out.end(), pad, 0xEE);
        out.insert(out.end(), header.begin() + 2, header.end());
        for (int i = 0; i < 1024 / 8; ++i)
        {
            out.push_back(static_cast<std::uint8_t>(f * 128 + i));
        }
    }
    return out;
}

} // namespace

TEST_CASE("dqe: a Format 2 packet's frames are laid end to end, the 32-bit mode's padding taken out")
{
    const std::vector<std::uint8_t> plain = twoFrames(100, 0);
    REQUIRE(plain.size() == 2 * (6 + 128));

    std::vector<std::uint8_t> out{0x55};   // appended to, not replaced
    dqe::Format2Frames got = dqe::unpackFormat2(dqe::Format2Spec{1024, 0, 0, false, false}, plain, out);
    CHECK(got.ok);
    CHECK(got.wholeFrames);
    REQUIRE(out.size() == 1 + plain.size());
    CHECK(std::equal(plain.begin(), plain.end(), out.begin() + 1));

    // The 32-bit mode: two bytes after each sync word, none of them kept.
    const std::vector<std::uint8_t> padded = twoFrames(100, dqe::kFormat2PadBytes);
    out.clear();
    got = dqe::unpackFormat2(dqe::Format2Spec{1024, 0, 0, false, true}, padded, out);
    CHECK(got.ok);
    CHECK(got.wholeFrames);
    CHECK(out == plain);
}

TEST_CASE("dqe: a Format 2 packet's part frame is kept, and its padding taken out when it reaches that far")
{
    const dqe::Format2Spec padded{1024, 0, 0, false, true};
    const std::vector<std::uint8_t> frames = twoFrames(7, dqe::kFormat2PadBytes);
    const std::size_t frame = 6 + 2 + 128;
    const std::vector<std::uint8_t> plain = twoFrames(7, 0);

    // A frame and ten bytes of the next: past its padding.
    std::vector<std::uint8_t> out;
    dqe::Format2Frames got = dqe::unpackFormat2(padded, std::span(frames).first(frame + 10), out);
    CHECK(got.ok);
    CHECK_FALSE(got.wholeFrames);
    CHECK(out == std::vector<std::uint8_t>(plain.begin(), plain.begin() + (6 + 128) + 8));

    // A frame and three bytes: the sync word and one byte of padding, which goes.
    out.clear();
    got = dqe::unpackFormat2(padded, std::span(frames).first(frame + 3), out);
    CHECK_FALSE(got.wholeFrames);
    CHECK(out == std::vector<std::uint8_t>(plain.begin(), plain.begin() + (6 + 128) + 2));

    // No data at all is a whole number of frames: none.
    out.clear();
    got = dqe::unpackFormat2(padded, std::span<const std::uint8_t>(), out);
    CHECK(got.ok);
    CHECK(got.wholeFrames);
    CHECK(out.empty());

    // Without padding a part frame is kept as it is.
    out.clear();
    got = dqe::unpackFormat2(dqe::Format2Spec{1024, 0, 0, false, false}, std::span(plain).first(140), out);
    CHECK_FALSE(got.wholeFrames);
    CHECK(out == std::vector<std::uint8_t>(plain.begin(), plain.begin() + 140));
}

TEST_CASE("dqe: a Format 2 word whose payload size is not the standard's gives no frames")
{
    const std::vector<std::uint8_t> frames = twoFrames(1, 0);
    for (std::uint32_t bits : {0u, 992u, 1040u, 16416u, 65535u})
    {
        INFO(bits);
        std::vector<std::uint8_t> out{1, 2};
        const dqe::Format2Frames got = dqe::unpackFormat2(dqe::Format2Spec{bits, 0, 0, false, false}, frames, out);
        CHECK_FALSE(got.ok);
        CHECK(out == std::vector<std::uint8_t>{1, 2});
    }
}
TEST_CASE("dqe: a BEP's place on the lock % axis is its DQM over 655.36, and back")
{
    // The standard's anchors land on the axis's round steps: 0% is BEP 0.5, 50% is 1e-6 and 100% is 1e-12.
    CHECK(dqe::axisFromBep(0.5) == 0.0);
    CHECK(dqe::bepFromAxis(0.0) == 0.5);
    CHECK(dqe::axisFromBep(dqe::bepFromAxis(50.0)) == doctest::Approx(50.0).epsilon(1e-12));
    CHECK(dqe::bepFromAxis(50.0) == doctest::Approx(1e-6 / (1.0 + 1e-6)).epsilon(1e-12));
    CHECK(dqe::bepFromAxis(25.0) == doctest::Approx(1e-3 / (1.0 + 1e-3)).epsilon(1e-12));
    CHECK(dqe::bepFromAxis(100.0) == doctest::Approx(1e-12 / (1.0 + 1e-12)).epsilon(1e-12));

    // Every DQM's BEP sits at that DQM's share of the axis (without the DQM's floor: the same place, unrounded).
    for (std::uint32_t d = 0; d <= dqe::kMaxDqm; d += 97)
    {
        const double bep = dqe::bepFromDqm(static_cast<std::uint16_t>(d));
        CHECK(dqe::axisFromBep(bep) == doctest::Approx(d / 655.36).epsilon(1e-9));
        CHECK(dqe::bepFromAxis(d / 655.36) == doctest::Approx(bep).epsilon(1e-9));
    }

    // Outside the axis it is held at its ends, and a lower BEP is never lower on the axis.
    CHECK(dqe::axisFromBep(0.75) == 0.0);
    CHECK(std::isnan(dqe::axisFromBep(std::numeric_limits<double>::quiet_NaN())));   // a CSV's gap stays a gap
    CHECK(dqe::axisFromBep(std::numeric_limits<double>::infinity()) == 0.0);
    CHECK(dqe::axisFromBep(-std::numeric_limits<double>::infinity()) == 100.0);
    CHECK(dqe::axisFromBep(0.0) == 100.0);
    CHECK(dqe::axisFromBep(-1.0) == 100.0);
    CHECK(dqe::axisFromBep(1e-20) == 100.0);
    CHECK(dqe::bepFromAxis(-5.0) == 0.5);
    CHECK(std::isnan(dqe::bepFromAxis(std::numeric_limits<double>::quiet_NaN())));
    CHECK(dqe::bepFromAxis(std::numeric_limits<double>::infinity()) == dqe::bepFromAxis(100.0));
    CHECK(dqe::bepFromAxis(-std::numeric_limits<double>::infinity()) == 0.5);
    CHECK(dqe::bepFromAxis(250.0) == dqe::bepFromAxis(100.0));
    double before = -1.0;
    for (double bep = 0.49; bep > 1e-13; bep /= 1.7)
    {
        const double at = dqe::axisFromBep(bep);
        CHECK(at >= before);
        before = at;
    }
}
