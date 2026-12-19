// dqe: the DQE header's bits and the DQM's conversion to and from a bit error probability (IRIG 106 Chapter 2,
// Appendix 2-G), the pieces version 4.0's DQM/DQE analysis, its test-data generator and its strip command share.

#include <array>
#include <cmath>
#include <cstdint>
#include <limits>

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
