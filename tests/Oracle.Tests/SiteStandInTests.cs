using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using RecursiveAI.OneWebRuntime.Oracle.Sites;
using Xunit;

namespace Oracle.Tests;

// What the replay of a recorded page stands in for: a media player and an answer for a picture format never asked for.
public sealed class SiteStandInTests
{
    [Fact]
    public void Player_takes_size_and_duration_from_the_movie_header()
    {
        byte[] mvhd = new byte[100], tkhd = new byte[84];
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), 1000);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), 2500);
        BinaryPrimitives.WriteUInt16BigEndian(tkhd.AsSpan(76), 640);
        BinaryPrimitives.WriteUInt16BigEndian(tkhd.AsSpan(80), 272);
        byte[] movie = Box("moov", [.. Box("mvhd", mvhd), .. Box("trak", Box("tkhd", tkhd))]);

        var player = new StandInPlayback().CreatePlayer(null!);
        player.Open(new MemoryStream(movie));

        Assert.Equal((2.5, 640, 272, 4), (player.Duration, player.VideoWidth, player.VideoHeight, player.ReadyState));
    }

    [Fact]
    public void Only_one_recorded_picture_of_a_name_stands_in()
    {
        string directory = Directory.CreateTempSubdirectory("recording").FullName;
        Recording made = Recording.Create(directory);
        made.Add("GET", "https://a.example/i/one.x1.avif", null, 200, [], [1]);
        made.Add("GET", "https://a.example/i/two.x1.avif", null, 200, [], [2]);
        made.Add("GET", "https://a.example/i/two.x2.avif", null, 200, [], [3]);
        made.Save();
        Recording r = Recording.Load(directory);

        Assert.Equal(new byte[] { 1 }, r.Only("https://a.example/i/one.", ".avif")!.Body);
        Assert.Null(r.Only("https://a.example/i/two.", ".avif"));
        Assert.Null(r.Only("https://a.example/i/three.", ".avif"));
    }

    private static byte[] Box(string type, byte[] body)
    {
        byte[] box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        for (int i = 0; i < 4; i++)
        {
            box[4 + i] = (byte)type[i];
        }

        body.CopyTo(box, 8);
        return box;
    }
}
