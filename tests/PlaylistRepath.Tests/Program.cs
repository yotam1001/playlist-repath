using System.Text;
using PlaylistRepath.Core;

var root = Path.Combine(Path.GetTempPath(), "PlaylistRepath-tests-" + Guid.NewGuid().ToString("N"));
try
{
    var music = Path.Combine(root, "new-library");
    var album = Path.Combine(music, "Artist", "Album");
    Directory.CreateDirectory(album);
    File.WriteAllText(Path.Combine(album, "song.mp3"), "audio");
    Directory.CreateDirectory(Path.Combine(music, "Other"));
    File.WriteAllText(Path.Combine(music, "Other", "same.mp3"), "one");
    Directory.CreateDirectory(Path.Combine(music, "More"));
    File.WriteAllText(Path.Combine(music, "More", "same.mp3"), "two");
    File.WriteAllText(Path.Combine(music, "lonely.flac"), "three");
    var source = Path.Combine(root, "list.m3u8");
    var input = "#EXTM3U\r\n#EXTINF:1,Song\r\nD:\\Old\\Artist\\Album\\song.mp3\r\n" +
        "D:\\Old\\same.mp3\r\nD:\\Old\\lonely.flac\r\nhttps://example.org/radio\r\n" +
        "D:\\Old\\not-found.mp3\r\n";
    File.WriteAllText(source, input, new UTF8Encoding(true));
    var index = MediaIndex.Build(music);
    Assert(index.FileCount == 4, "media index count");
    var plan = PlaylistPlan.Create(source, index);
    Assert(plan.Entries.Count == 5, "track entry count");
    Assert(plan.Entries[0].Kind == MatchKind.Suggested && plan.Entries[0].Apply, "confident suffix match");
    Assert(plan.Entries[1].Kind == MatchKind.Ambiguous && !plan.Entries[1].Apply, "ambiguous paths unselected");
    Assert(plan.Entries[2].Kind == MatchKind.Review && !plan.Entries[2].Apply, "basename-only match needs review");
    Assert(plan.Entries[3].Kind == MatchKind.External, "network URL untouched");
    Assert(plan.Entries[4].Kind == MatchKind.Missing, "missing file reported");
    plan.Entries[1].Choose(Path.Combine(music, "Other", "same.mp3"));
    plan.Entries[2].Apply = true;
    var destinationFolder = Path.Combine(root, "exports");
    var output = plan.Export(destinationFolder);
    var repaired = File.ReadAllText(output);
    Assert(repaired.Contains("../new-library/Artist/Album/song.mp3\r\n"), "confident path rewritten");
    Assert(repaired.Contains("../new-library/Other/same.mp3\r\n"), "manual choice rewritten");
    Assert(repaired.Contains("../new-library/lonely.flac\r\n"), "reviewed path rewritten");
    Assert(repaired.Contains("https://example.org/radio\r\n"), "stream retained");
    Assert(repaired.Contains("D:\\Old\\not-found.mp3\r\n"), "unresolved entry retained");
    Assert(repaired.StartsWith("#EXTM3U\r\n#EXTINF:1,Song\r\n"), "comments and CRLF retained");
    Assert(File.ReadAllBytes(output).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "UTF-8 BOM retained");
    Assert(File.ReadAllText(source) == input, "original untouched");
    Assert(plan.Export(destinationFolder) != output, "existing export never overwritten");

    var relative = Path.Combine(root, "relative.m3u");
    var relativeText = "#EXTM3U\nnew-library/Artist/Album/song.mp3\nfile:///C:/no-longer-here/Artist/Album/song.mp3\n";
    File.WriteAllText(relative, relativeText, new UTF8Encoding(false));
    var relativePlan = PlaylistPlan.Create(relative, index);
    Assert(relativePlan.Entries[0].Kind == MatchKind.Existing, "working relative path retained");
    Assert(relativePlan.Entries[1].Kind == MatchKind.Suggested, "file URL resolved and suggested");
    var relativeOutput = File.ReadAllText(relativePlan.Export(destinationFolder));
    Assert(relativeOutput.Contains("new-library/Artist/Album/song.mp3\n"), "working path unchanged");

    var latin = Path.Combine(root, "legacy.m3u");
    var latinBytes = Encoding.Latin1.GetBytes("# caf\u00e9\r\nD:\\Old\\missing.mp3\r\n");
    File.WriteAllBytes(latin, latinBytes);
    var latinPlan = PlaylistPlan.Create(latin, index);
    Assert(File.ReadAllBytes(latinPlan.Export(destinationFolder)).AsSpan().SequenceEqual(latinBytes), "legacy bytes retained when no fix chosen");
    Console.WriteLine("All PlaylistRepath checks passed.");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, true);
}

static void Assert(bool condition, string description)
{
    if (!condition) throw new Exception("Failed: " + description);
}
