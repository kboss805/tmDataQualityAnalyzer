using TmDq.Core;

namespace TmDq.App.Models.Streams;

/// <summary>What a DQM/DQE stream starts with, and the limits on it: IRIG 106 Chapter 2 Appendix 2-G's (the core checks
/// the same, <c>dqe::isValidPayloadBits</c>).</summary>
public static class DqeDefaults
{
    /// <summary>The standard's DQE sync word.</summary>
    public const string SyncWord = "FAC4";

    /// <summary>The digits a sync word has: 16 bits.</summary>
    public const int SyncHexDigits = 4;

    /// <summary>The standard's default payload size.</summary>
    public const int PayloadBits = StreamConfig.DefaultDqePayloadBits;

    public const int MinPayloadBits = 1024;

    public const int MaxPayloadBits = 16384;

    /// <summary>A payload is a whole number of 32-bit words.</summary>
    public const int PayloadStepBits = 32;
}
