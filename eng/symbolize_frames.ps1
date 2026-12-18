<#
.SYNOPSIS
    Turns the frames of a crash report from a release into functions and source lines, with that release's symbols.

.DESCRIPTION
    The release is compiled with Native AOT, so a crash report (src\TmDq.App\Models\Logging\CrashReporter.cs) gives
    each frame as an offset in the exe: "tmDataQualityAnalyzer.exe+0x53c661". The exe's .pdb, in the release's
    symbols ZIP (deploy\build_package.ps1 makes it; it is attached to the GitHub release), maps such an offset to a
    function and a line. This asks Windows' own dbghelp.dll for them, so no debugger needs to be installed.

    -Exe is that release's tmDataQualityAnalyzer.exe (from its portable ZIP or an install) and -Symbols the folder
    the symbols ZIP was extracted into; a .pdb matches its exe by an id the build wrote into both, so the exe and
    the symbols must be of the same release. Give the report (-Report) to read every frame in it, or offsets
    (-Offset 0x53c661,0x1a2b). Frames given as IL offsets (IL_002a) are from a build run from IL, not a release, and
    are listed as they are. Works under Windows PowerShell 5.1 and PowerShell 7.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\symbolize_frames.ps1 -Exe <exe> -Symbols <folder>
                   (-Report <crash report> | -Offset <hex>,...)
#>
param(
    [Parameter(Mandatory = $true)] [string]$Exe,
    [Parameter(Mandatory = $true)] [string]$Symbols,
    [string]$Report,
    [string[]]$Offset
)
$ErrorActionPreference = 'Stop'
if (-not $Report -and -not $Offset) { throw 'give a crash report (-Report) or offsets (-Offset)' }
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { throw "no such exe: $Exe" }
if (-not (Test-Path -LiteralPath $Symbols -PathType Container)) { throw "no such folder: $Symbols" }
$Exe = (Resolve-Path -LiteralPath $Exe).ProviderPath
$Symbols = (Resolve-Path -LiteralPath $Symbols).ProviderPath

# C# 5 for Windows PowerShell 5.1's Add-Type. SYMBOL_INFOW: SizeOfStruct 88 at 0, NameLen at 76, MaxNameLen at 80, the
# name from 84.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TmDqSymbols {
    [DllImport("dbghelp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SymInitializeW(IntPtr h, string path, bool invade);
    [DllImport("dbghelp.dll", SetLastError = true)]
    static extern bool SymCleanup(IntPtr h);
    [DllImport("dbghelp.dll", SetLastError = true)]
    static extern uint SymSetOptions(uint options);
    [DllImport("dbghelp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern ulong SymLoadModuleExW(IntPtr h, IntPtr file, string image, string module, ulong baseOfDll,
                                         uint size, IntPtr data, uint flags);
    [DllImport("dbghelp.dll", SetLastError = true)]
    static extern bool SymFromAddrW(IntPtr h, ulong address, out ulong displacement, IntPtr info);
    [StructLayout(LayoutKind.Sequential)]
    struct Line { public uint SizeOfStruct; public IntPtr Key; public uint LineNumber; public IntPtr FileName;
                  public ulong Address; }
    [DllImport("dbghelp.dll", SetLastError = true)]
    static extern bool SymGetLineFromAddrW64(IntPtr h, ulong address, out uint displacement, ref Line line);

    const ulong Base = 0x10000000;
    static readonly IntPtr Session = new IntPtr(0x746d6471);

    public static void Open(string exe, string symbols) {
        SymSetOptions(0x2 | 0x10);   // SYMOPT_UNDNAME | SYMOPT_LOAD_LINES
        if (!SymInitializeW(Session, symbols, false))
            throw new InvalidOperationException("SymInitialize failed: " + Marshal.GetLastWin32Error());
        if (SymLoadModuleExW(Session, IntPtr.Zero, exe, null, Base, 0, IntPtr.Zero, 0) == 0)
            throw new InvalidOperationException("the exe's symbols could not be loaded: " +
                                                Marshal.GetLastWin32Error());
    }

    public static void Close() { SymCleanup(Session); }

    public static string Describe(ulong offset) {
        ulong address = Base + offset;
        string name;
        IntPtr info = Marshal.AllocHGlobal(88 + 2 * 1024);
        try {
            for (int i = 0; i < 88; i++) Marshal.WriteByte(info, i, 0);
            Marshal.WriteInt32(info, 0, 88);
            Marshal.WriteInt32(info, 80, 1024);
            ulong d;
            name = SymFromAddrW(Session, address, out d, info)
                ? Marshal.PtrToStringUni(new IntPtr(info.ToInt64() + 84), Marshal.ReadInt32(info, 76)) +
                  " +0x" + d.ToString("x")
                : "(no symbol)";
        } finally { Marshal.FreeHGlobal(info); }
        Line line = new Line();
        line.SizeOfStruct = (uint)Marshal.SizeOf(typeof(Line));
        uint ld;
        if (SymGetLineFromAddrW64(Session, address, out ld, ref line))
            name += "   " + Marshal.PtrToStringUni(line.FileName) + ":" + line.LineNumber;
        return name;
    }
}
'@

$frames = New-Object System.Collections.Generic.List[string]
if ($Report) {
    foreach ($text in Get-Content -LiteralPath $Report) {
        if ($text -match '^\s{2}\S+ (\S+\.exe\+0x[0-9a-fA-F]+|IL_\S+)\s*$') { $frames.Add($text.Trim()) }
    }
    if ($frames.Count -eq 0) { throw "no frames in $Report (the lines under 'Frames (to read with ...)')" }
}
foreach ($o in $Offset) { $frames.Add("tmDataQualityAnalyzer.exe+$o") }

[TmDqSymbols]::Open($Exe, $Symbols)
try {
    foreach ($frame in $frames) {
        if ($frame -match '\.exe\+0x([0-9a-fA-F]+)$') {
            $value = [Convert]::ToUInt64($Matches[1], 16)
            Write-Host $frame
            Write-Host ('    ' + [TmDqSymbols]::Describe($value))
        } else {
            Write-Host "$frame   (an IL offset: from a build run from IL, not a release)"
        }
    }
} finally {
    [TmDqSymbols]::Close()
}
