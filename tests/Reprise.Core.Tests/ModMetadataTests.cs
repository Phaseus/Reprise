using System.Text;
using System.Text.Json;

namespace Reprise.Core.Tests;

public sealed class ModMetadataTests
{
    [Fact]
    public void ModVersionIsOptionalAndIndependentOfFormatVersion()
    {
        byte[] old = """{"Name":"Mix","Version":1}"""u8.ToArray();
        var original = ModMetadata.Parse(ModMetadata.EntryName(old), old);
        Assert.Null(original.ModVersion);
        Assert.DoesNotContain("ModVersion", JsonSerializer.Serialize(original));
        foreach (var label in new[] { "2026.12", "v1.0.0-rc.1", "Summer Edition", new string('a', 64) })
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(original with { ModVersion = label });
            var restored = ModMetadata.Parse(ModMetadata.EntryName(bytes), bytes);
            Assert.Equal(1, restored.Version);
            Assert.Equal(label, restored.ModVersion);
        }
        foreach (var invalid in new[] { " ", "v1\n2", new string('a', 65) })
            Assert.Throws<InvalidDataException>(() => new ModMetadata(ModVersion: invalid).Validate());
    }

    [Theory]
    [InlineData("file:///private")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://author:password@example.org/mod")]
    [InlineData("https://example.org/ bad")]
    [InlineData("https://example.org/\n")]
    public void RejectsInvalidDownloadPages(string address)
    {
        Assert.Throws<InvalidDataException>(() => new ModMetadata(DownloadSource: address).Validate());
    }

    [Fact]
    public void RefusesMalformedOrUnboundedDetails()
    {
        foreach (var value in new ModMetadata[] { new(Version: 2), new(ImageRgba: "bad"), new(new string('a', 121)),
                     new(Author: "two\nlines"), new(DownloadSource: "https://example.org/" + new string('x', 2048)) })
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(value);
            Assert.Throws<InvalidDataException>(() => ModMetadata.Parse(ModMetadata.EntryName(data), data));
        }
        foreach (var json in new[] { "{", "null", "{\"Name\":\"A\",\"Name\":\"B\"}", "{\"Script\":\"bad\"}" })
        {
            byte[] data = Encoding.UTF8.GetBytes(json);
            Assert.Throws<InvalidDataException>(() => ModMetadata.Parse(ModMetadata.EntryName(data), data));
        }
    }

    [Fact]
    public async Task OnlyAllowsOneFinalCanonicalMetadataEntry()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new ModMetadata("Test"));
            string name = ModMetadata.EntryName(data);
            using var audio = new MemoryStream([1, 2, 3]);
            using var details = new MemoryStream(data);
            using var oversized = new MemoryStream(new byte[ModMetadata.MaxBytes + 1]);
            PakV3.Input song = new("Media/1.wem", audio);
            PakV3.Input entry = new(name, details);
            PakV3.Input other = new("Reprise/00000000000000000000000000000000.json", details);
            foreach (var inputs in new PakV3.Input[][] { [entry, song], [song, other, entry], [song, new(name, oversized)],
                         [song, new("Reprise/details.json", details)], [song, other], [entry] })
            {
                var path = Path.Combine(root.FullName, Guid.NewGuid() + ".pak");
                await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
                    await PakV3.WriteAsync(output, OmegaStrikersPackage.Mount, inputs, default);
                Assert.Throws<InvalidDataException>(() => OmegaStrikersPackage.ReadMetadata(path));
            }
        }
        finally { root.Delete(true); }
    }
}
