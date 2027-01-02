using System;
using System.IO;
using System.Linq;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// What <see cref="Library.Load"/> checks, and what it does when called again. The checks are separate functions
/// of plain values, because the real DLL always passes them and a process can load only one module: here they are
/// fed a DLL that reports the wrong thing. The failures of a first load are in <see cref="IsolatedLoadTests"/>,
/// which needs a process nothing has been loaded into.
/// </summary>
public class LibraryTests
{
    public LibraryTests()
    {
        Env.EnsureLoaded();
    }

    [Fact]
    public void TheVersionMustBeExactlyTheOneThisBindingWasWrittenFor()
    {
        Library.CheckVersion("x.dll", Library.ExpectedVersion, Library.MinimumRevision);

        Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("x.dll", Library.ExpectedVersion - 1, Library.MinimumRevision));
        InvalidOperationException newer = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("x.dll", Library.ExpectedVersion + 1, Library.MinimumRevision));
        Assert.Contains("x.dll", newer.Message);
        Assert.Contains($"version {Library.ExpectedVersion + 1}.", newer.Message);
        Assert.Contains($"needs version {Library.ExpectedVersion}", newer.Message);
    }

    [Fact]
    public void ALaterRevisionOfTheVersionIsFineAndAnEarlierOneIsNot()
    {
        Library.CheckVersion("x.dll", Library.ExpectedVersion, Library.MinimumRevision + 1);
        Library.CheckVersion("x.dll", Library.ExpectedVersion, Library.MinimumRevision + 40);
        Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("x.dll", Library.ExpectedVersion, Library.MinimumRevision - 1));
    }

    [Fact]
    public void ADllWithoutTheReceiverParameterFunctionsIsRefused()
    {
        // Revision 0 of version 2 has no tmdq_receiver_params_* (revision 1, plan step 4.1a): a binding that loaded it
        // would fail at the first Receiver SNR Load or Save instead of at start-up.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 0));
        Assert.Contains("old.dll", e.Message);
    }

    [Fact]
    public void ADllWithoutTheChartGeometryIsRefused()
    {
        // Revision 1 has no tmdq_chart_* (revision 2, plan step 4.3a): the chart would fail at its first draw.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 1));
        Assert.Contains("revision 13", e.Message);
    }

    [Fact]
    public void ADllWithoutTheSeriesIndexIsRefused()
    {
        // Revision 2 has no tmdq_series_index_* or tmdq_chart_geometry_indexed (revision 3): the chart would fail at
        // its first draw of a long series.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 2));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllWithoutThePhasedArrayLogIsRefused()
    {
        // Revision 3 has no tmdq_phased_array_parse (revision 4, US10.0): importing an antenna's log would fail at its
        // first use.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 3));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllWithoutDqmDqeIsRefused()
    {
        // Revision 4 has no DQM/DQE mode, and its stream info ends before bep (revision 5, version 4.0): a DQM/DQE
        // stream would be refused, and the binding would read past the end of what the DLL filled in.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 4));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllWhoseStripReportHasAFormat2FieldIsRefused()
    {
        // Revision 8's strip report has a format2 field where revision 9's has the locked flag: the binding would read
        // each flag from the field before it.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 8));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllWithoutTheDqeSeriesIsRefused()
    {
        // Revision 6 builds no series for a DQM/DQE stream and knows no metric past 2 (revision 7): a DQM/DQE run
        // would plot nothing, and an imported BEP column would be refused as a bad metric.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 6));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllWithoutTheBitErrorRateSeriesIsRefused()
    {
        // Revision 10 runs a Bit Error Rate stream and builds no series for it (revision 11): it would plot nothing.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 10));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllThatDoesNotSayWhetherAPatternFileCarriesInvertedIsRefused()
    {
        // Revision 11 leaves has_inverted 0: a file that says Inverted would be read as saying nothing.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 11));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllThatDoesNotTellAFileWithNoReadableRowApartIsRefused()
    {
        // Revision 12 answers Status.Prepare for one: the import would call it a file of the wrong kind.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 12));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void ADllWithoutTheStripIsRefused()
    {
        // Revision 7 has no tmdq_strip_*: File > Strip DQM/DQE Header would fail on its first call.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(
            () => Library.CheckVersion("old.dll", 2, 7));
        Assert.Contains("revision 13", e.Message);
        Library.CheckVersion("new.dll", 2, 13);
    }

    [Fact]
    public void TheLoadedDllPassesItsOwnChecks()
    {
        Assert.Equal(Library.ExpectedVersion, Library.AbiVersion);
        Assert.True(Library.AbiRevision >= Library.MinimumRevision);
        Library.CheckVersion("loaded", Library.AbiVersion, Library.AbiRevision);
        Library.CheckLayouts(Library.Mirrored, Native.tmdq_sizeof);
    }

    [Fact]
    public void EveryMirroredStructIsComparedAndEachOneWrongSizeIsRefusedByName()
    {
        // The table covers every struct id the binding declares, each paired with a type of that name...
        Assert.Equal(
            Enum.GetValues<StructId>().OrderBy(i => (int)i),
            Library.Mirrored.Select(m => m.Id).OrderBy(i => (int)i));
        Assert.All(Library.Mirrored, m => Assert.Equal(m.Id.ToString() + "Native", m.Type.Name));

        // ...and a DLL that disagrees about any one of them is refused, naming it and both sizes.
        foreach ((StructId id, Type _, int managed) in Library.Mirrored)
        {
            foreach (int wrong in new[] { managed - 8, managed + 8 })
            {
                InvalidOperationException e = Assert.Throws<InvalidOperationException>(
                    () => Library.CheckLayouts(Library.Mirrored,
                                               which => which == (int)id ? wrong : Native.tmdq_sizeof(which)));
                Assert.Contains($"for {id}:", e.Message);
                Assert.Contains($"managed {managed} bytes, native {wrong} bytes", e.Message);
            }
        }
    }

    [Fact]
    public void AskingTheNativeSideForSizesUsesTheIdsTheEnumNames()
    {
        // A swapped pair would still pass the size check on a DLL whose two structs happen to be the same size,
        // so the ids are pinned to the numbers the C header assigns.
        Assert.Equal(
            new[]
            {
                ("ChannelInfo", 1), ("CalPoint", 2), ("CalProfile", 3), ("StreamConfig", 4), ("RunRequest", 5),
                ("Callbacks", 6), ("StreamInfo", 7), ("ChannelSeries", 8), ("CalibrationRequest", 9),
                ("CalibrationInfo", 10), ("CalibrationChannel", 11), ("FrameSyncFileInfo", 12), ("MatchInfo", 13),
                ("CsvInfo", 14), ("CsvSeriesInfo", 15), ("CsvColumn", 16), ("SeriesSetInfo", 17), ("SeriesSpec", 18),
                ("StreamKey", 19), ("TimeBaseInfo", 20), ("ImportedSeries", 21), ("ReceiverParams", 22),
                ("ChartView", 23), ("GeometryInfo", 24), ("StripChannel", 25), ("StripRequest", 26), ("StripInfo", 27),
                ("StripChannelReport", 28)
            },
            Enum.GetValues<StructId>().Select(i => (i.ToString(), (int)i)));
    }

    [Fact]
    public void LoadingTheSameDllAgainIsHarmlessHoweverThePathIsSpelled()
    {
        string path = Env.DllPath();
        string loaded = Library.LoadedPath!;
        Assert.Equal(Path.GetFullPath(path), loaded);

        Library.Load(path);
        Library.Load(path.ToUpperInvariant());                                   // Windows paths do not care about case
        Library.Load(Path.GetRelativePath(Environment.CurrentDirectory, path));  // nor about being relative
        Assert.Equal(loaded, Library.LoadedPath);
    }

    [Fact]
    public void AnotherDllCannotBeLoadedBesideTheFirst()
    {
        string copy = TempFiles.NewPath("copy", ".dll");
        File.Copy(Env.DllPath(), copy);
        using var temp = new TempScope(copy);
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => Library.Load(copy));
        Assert.Contains("already loaded", e.Message);
        Assert.Contains(Library.LoadedPath!, e.Message);
        Assert.Contains(copy, e.Message);
    }

    [Fact]
    public void ABadPathIsRefusedWithoutDisturbingTheLoadedDll()
    {
        ArgumentException empty = Assert.Throws<ArgumentException>(() => Library.Load(""));
        Assert.Equal("dllPath", empty.ParamName);
        ArgumentException none = Assert.Throws<ArgumentNullException>(() => Library.Load(null!));
        Assert.Equal("dllPath", none.ParamName);

        string missing = Path.Combine("no", "such", "tmdq_core-" + Guid.NewGuid().ToString("N") + ".dll");
        FileNotFoundException e = Assert.Throws<FileNotFoundException>(() => Library.Load(missing));
        Assert.Equal(Path.GetFullPath(missing), e.FileName);

        Assert.Equal(Path.GetFullPath(Env.DllPath()), Library.LoadedPath);
    }

    [Fact]
    public void ALastErrorOnAThreadThatHasHadNoneIsEmpty()
    {
        string seen = "unset";
        var thread = new System.Threading.Thread(() => seen = Library.LastError());
        thread.Start();
        thread.Join();
        Assert.Equal(string.Empty, seen);
    }
}
