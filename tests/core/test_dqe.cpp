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

TEST_CASE("dqe: a BEP's place on the error-rate axis is its DQM over 655.36, and back")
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
