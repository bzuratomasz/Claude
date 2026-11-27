namespace FLExtractor.Tests;

public class ExtractorOptionsTests
{
    [Fact]
    public void Unquoted_words_form_the_query()
    {
        var o = ExtractorOptions.Parse(["benny", "benassi", "satisfaction", "--yes"])!;
        Assert.Equal("benny benassi satisfaction", o.Query);
        Assert.True(o.PickFirst);
    }

    [Fact]
    public void Rebuild_options_are_parsed()
    {
        var d = ExtractorOptions.Parse(["song"])!;
        Assert.True(d.Rebuild);
        Assert.Equal(2, d.ChopBars);
        Assert.Equal(0.92, d.Similarity);

        var o = ExtractorOptions.Parse(["song", "--chop-bars", "4", "--similarity", "0.85", "--no-rebuild"])!;
        Assert.False(o.Rebuild);
        Assert.Equal(4, o.ChopBars);
        Assert.Equal(0.85, o.Similarity);

        Assert.Throws<ArgumentException>(() => ExtractorOptions.Parse(["song", "--chop-bars", "3"]));
        Assert.Throws<ArgumentException>(() => ExtractorOptions.Parse(["song", "--similarity", "1.5"]));
    }

    [Fact]
    public void Options_are_parsed()
    {
        var o = ExtractorOptions.Parse(["song", "--library", @"D:\a", "--library", @"D:\b", "--out", @"D:\o",
            "--model", "htdemucs_6s", "--python", "py", "--bpm", "126.5", "--no-separate"])!;
        Assert.Equal([@"D:\a", @"D:\b"], o.LibraryDirs);
        Assert.Equal(@"D:\o", o.OutputDir);
        Assert.Equal("htdemucs_6s", o.Model);
        Assert.Equal("py", o.Python);
        Assert.Equal(126.5, o.Bpm);
        Assert.True(o.NoSeparate);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--yes")]
    public void Help_or_missing_query_returns_null(string arg) => Assert.Null(ExtractorOptions.Parse([arg]));

    [Theory]
    [InlineData("--bpm", "abc")]
    [InlineData("--bpm", "5")]
    [InlineData("--frobnicate", "x")]
    public void Invalid_input_throws(string a, string b) =>
        Assert.Throws<ArgumentException>(() => ExtractorOptions.Parse(["song", a, b]));

    [Fact]
    public void Missing_option_value_throws() =>
        Assert.Throws<ArgumentException>(() => ExtractorOptions.Parse(["song", "--out"]));

    [Theory]
    [InlineData(123.94, 124)]
    [InlineData(127.1, 127)]
    [InlineData(127.5, 127.5)]
    public void Tempo_snaps_only_when_close(double detected, double expected) =>
        Assert.Equal(expected, ProjectExporter.SnapTempo(detected));

    [Theory]
    [InlineData("AC/DC - T.N.T.", "AC_DC - T.N.T")]
    [InlineData("   ", "Song")]
    public void Folder_names_are_made_safe(string input, string expected) =>
        Assert.Equal(expected, ProjectExporter.MakeSafe(input));
}
