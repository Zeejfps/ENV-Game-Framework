namespace ZGF.Audio.Tests;

public class VorbisSyntheticTests
{
    public static TheoryData<string> Names => [.. VorbisSynthetic.Names];

    /// <summary>The committed streams are what the builders make, so their reference decodes are of these streams.
    /// make-fixtures.sh sets ZGF_WRITE_SYNTHETIC to the fixture folder to write them instead.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void The_committed_stream_is_the_builders(string name)
    {
        var made = VorbisSynthetic.Make(name);
        var into = Environment.GetEnvironmentVariable("ZGF_WRITE_SYNTHETIC");
        if (!string.IsNullOrEmpty(into))
        {
            File.WriteAllBytes(Path.Combine(into, name + ".ogg"), made);
            return;
        }

        Assert.Equal(made, File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg")));
    }
}
