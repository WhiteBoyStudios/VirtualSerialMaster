// SPDX-License-Identifier: Artistic-2.0
using System.Text;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.Core.Tests;

public sealed class FramingAndConfigTests
{
    private static List<Frame> Split(FrameSplitter splitter, byte[] data, int chunk = 1)
    {
        var frames = new List<Frame>();
        foreach (var piece in data.Chunk(chunk))
            splitter.Push(piece, frames);
        return frames;
    }

    private static byte[] Hex(string hex) => Convert.FromHexString(hex.Replace(" ", ""));
    private static IEnumerable<string> Describe(IEnumerable<Frame> frames) => frames.Select(f => (f.IsComplete ? "" : "!") + Convert.ToHexString(f.Data));

    [Theory]
    [InlineData("FEFE88E003FD", "FEFE88E003FD")]
    [InlineData("FEFEFEFEFE88E01801FD", "FEFEFEFEFE88E01801FD")]          // Power-on: the long preamble is kept.
    [InlineData("0102FEFE88E003FD", "!0102 FEFE88E003FD")]                 // Noise before a frame.
    [InlineData("FEFE88E005FEFE88E003FD", "!FEFE88E005 FEFE88E003FD")]     // Cut off by a new frame.
    [InlineData("FE88E003FD", "!FE88E003FD")]                              // Only one FE.
    [InlineData("FEFE88FD", "!FEFE88FD")]                                  // Too short.
    [InlineData("FEFE88E003FDFEFE88E004FD", "FEFE88E003FD FEFE88E004FD")]
    public void CiV(string input, string expected)
    {
        for (var chunk = 1; chunk <= 12; chunk++)
            Assert.Equal(expected.Split(' '), Describe(Split(new CiVSplitter(), Hex(input), chunk)));
    }

    [Fact]
    public void CiV_NeverGrowsWithoutLimit()
    {
        var frames = Split(new CiVSplitter(), [0xFE, 0xFE, .. new byte[20000]], 500);
        Assert.All(frames, f => Assert.False(f.IsComplete));
        Assert.True(frames.Sum(f => f.Data.Length) >= 20002 - FrameSplitter.MaxFrameLength);
    }

    [Fact]
    public void Delimiters_UnderstandEscapes()
    {
        var splitter = FrameSplitter.Create(new FramingConfig { Type = FramingType.Delimiter, Delimiters = [@"\r\n", @"\x03"] });
        Assert.Equal(["AT\r\n", "B\rC\u0003"], Split(splitter, Encoding.ASCII.GetBytes("AT\r\nB\rC\u0003")).Select(f => Encoding.ASCII.GetString(f.Data)));
    }

    [Theory]
    [InlineData("FEFE88E003FD", "FEFEE0880300400714FD", true)]
    [InlineData("FEFE88E00500FD", "FEFEE088FBFD", true)]
    [InlineData("FEFE88E00500FD", "FEFEE088FAFD", true)]
    [InlineData("FEFE88E003FD", "FEFEE08804FD", false)]     // Another command.
    [InlineData("FEFE88E003FD", "FEFEE1880300FD", false)]   // Another controller.
    [InlineData("FEFE88E003FD", "FEFE00880300FD", false)]   // Sent to everyone.
    [InlineData("FEFE88E01A050112FD", "FEFEE0881A05011300FD", false)]
    public void CiVReplies(string request, string frame, bool expected) =>
        Assert.Equal(expected, new CiVReplyMatcher().IsReply(Hex(request), Hex(frame)));

    [Theory]
    [InlineData("FA;", "FA00014074000;", true)]
    [InlineData("fa;", "FA00014074000;", true)]
    [InlineData("FA;", "?;", true)]
    [InlineData("FA;", "FB00014074000;", false)]
    public void KenwoodReplies(string request, string frame, bool expected) =>
        Assert.Equal(expected, new KenwoodReplyMatcher().IsReply(Encoding.ASCII.GetBytes(request), Encoding.ASCII.GetBytes(frame)));

    private static MappingConfig Good => new() { Name = "a", Device = new() { Port = "COM4" }, Clients = [new() { Port = "COM40" }] };

    [Fact]
    public void Config_SurvivesARoundTrip()
    {
        var path = Path.GetTempFileName();
        try
        {
            var config = new SplitterConfig { Mappings = [Good with { Mode = SharingMode.Broadcast, RepliesToAll = true }] };
            config.Save(path);
            Assert.Equal(config.ToJson(), SplitterConfig.Load(path).ToJson());
            Assert.Contains("\"Broadcast\"", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    public static TheoryData<string, MappingConfig> BadMappings => new()
    {
        { "1 to 10", Good with { Clients = [] } },
        { "1 to 10", Good with { Clients = [.. Enumerable.Range(0, 11).Select(i => new ClientConfig { Port = "COM" + (40 + i) })] } },
        { "used twice", Good with { Clients = [new() { Port = "com4" }] } },
        { "only one", Good with { Clients = [new() { Port = "COM40", Lines = LinePolicy.Master }, new() { Port = "COM41", Lines = LinePolicy.Master }] } },
        { "can't be mixed", Good with { Clients = [new() { Port = "COM40", Lines = LinePolicy.Master }, new() { Port = "COM41", Lines = LinePolicy.OrCombined }] } },
        { "escape", Good with { Framing = new() { Type = FramingType.Delimiter, Delimiters = [@"\q"] } } },
    };

    [Theory]
    [MemberData(nameof(BadMappings))]
    public void Config_RejectsMistakes(string expected, MappingConfig mapping) =>
        Assert.Contains(expected, Assert.Throws<InvalidDataException>(mapping.Validate).Message);

    [Fact]
    public void Config_RejectsAPortSharedByTwoMappings_AndUnknownSettings()
    {
        Assert.Throws<InvalidDataException>(() => new SplitterConfig { Mappings = [Good, Good with { Device = new() { Port = "COM5" } }] }.Validate());
        Assert.Throws<InvalidDataException>(() => SplitterConfig.Parse("""{ "mappings": [], "speling": 1 }"""));
    }
}
