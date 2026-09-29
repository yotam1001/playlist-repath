using System.Text;

namespace PlaylistRepath.Core;

public enum MatchKind { Existing, Suggested, Review, Ambiguous, Missing, External }

public sealed class PlanEntry
{
    internal PlanEntry(int lineIndex, string original, MatchKind kind, string? selectedPath,
        IReadOnlyList<string> candidates, string reason)
    {
        LineIndex = lineIndex;
        Original = original;
        Kind = kind;
        SelectedPath = selectedPath;
        Candidates = candidates;
        Reason = reason;
        Apply = kind == MatchKind.Suggested;
    }

    public int LineIndex { get; }
    public string Original { get; }
    public MatchKind Kind { get; private set; }
    public string? SelectedPath { get; private set; }
    public IReadOnlyList<string> Candidates { get; }
    public string Reason { get; private set; }
    public bool Apply { get; set; }

    public void Choose(string path)
    {
        if (!Candidates.Contains(path, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("The chosen file is not in this entry's candidate list.", nameof(path));
        SelectedPath = path;
        Kind = MatchKind.Review;
        Reason = "Chosen manually";
        Apply = true;
    }
}

public sealed class MediaIndex
{
    private readonly Dictionary<string, List<string>> byName = new(StringComparer.OrdinalIgnoreCase);
    public int FileCount { get; private set; }
    public List<string> Warnings { get; } = [];

    public static MediaIndex Build(string root, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var index = new MediaIndex();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Path.GetExtension(file).Equals(".m3u", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(file).Equals(".m3u8", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = Path.GetFileName(file);
                    if (!index.byName.TryGetValue(name, out var paths)) index.byName[name] = paths = [];
                    paths.Add(file);
                    index.FileCount++;
                }
                foreach (var child in Directory.EnumerateDirectories(folder))
                {
                    try
                    {
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        index.Warnings.Add($"Skipped {child}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                index.Warnings.Add($"Skipped {folder}: {ex.Message}");
            }
        }
        return index;
    }

    internal IReadOnlyList<string> Find(string name) => byName.TryGetValue(name, out var paths) ? paths : [];
}

public sealed class PlaylistPlan
{
    private readonly List<(string Content, string Ending)> lines;
    private readonly Encoding encoding;
    private readonly byte[] preamble;
    public string SourcePath { get; }
    public IReadOnlyList<PlanEntry> Entries { get; }

    private PlaylistPlan(string sourcePath, List<(string Content, string Ending)> lines,
        Encoding encoding, byte[] preamble, List<PlanEntry> entries)
    {
        SourcePath = sourcePath;
        this.lines = lines;
        this.encoding = encoding;
        this.preamble = preamble;
        Entries = entries;
    }

    public static PlaylistPlan Create(string playlistPath, MediaIndex media)
    {
        if (!File.Exists(playlistPath)) throw new FileNotFoundException("Playlist not found.", playlistPath);
        var bytes = File.ReadAllBytes(playlistPath);
        var (encoding, preamble) = DetectEncoding(bytes);
        var text = encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length);
        var lines = SplitLines(text);
        var entries = new List<PlanEntry>();
        var baseFolder = Path.GetDirectoryName(Path.GetFullPath(playlistPath))!;

        for (var i = 0; i < lines.Count; i++)
        {
            var raw = lines[i].Content.Trim();
            if (raw.Length == 0 || raw.StartsWith('#')) continue;
            var isFileUri = raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
            if (raw.Contains("://", StringComparison.Ordinal) && !isFileUri)
            {
                entries.Add(new PlanEntry(i, raw, MatchKind.External, null, [], "Network URL left unchanged"));
                continue;
            }

            var pathText = isFileUri && Uri.TryCreate(raw, UriKind.Absolute, out var fileUri) && fileUri.IsFile
                ? fileUri.LocalPath : raw.Replace('/', Path.DirectorySeparatorChar);
            string resolved;
            try { resolved = Path.GetFullPath(Path.IsPathRooted(pathText) ? pathText : Path.Combine(baseFolder, pathText)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                entries.Add(new PlanEntry(i, raw, MatchKind.Missing, null, [], "Invalid path"));
                continue;
            }
            if (File.Exists(resolved))
            {
                entries.Add(new PlanEntry(i, raw, MatchKind.Existing, null, [], "Original path works"));
                continue;
            }

            var name = Path.GetFileName(pathText.TrimEnd(Path.DirectorySeparatorChar));
            var candidates = media.Find(name);
            if (candidates.Count == 0)
            {
                entries.Add(new PlanEntry(i, raw, MatchKind.Missing, null, [], "No filename match"));
                continue;
            }
            var ranked = candidates.Select(path => (Path: path, Score: CommonTail(pathText, path)))
                .OrderByDescending(item => item.Score).ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var best = ranked[0].Score;
            var tied = ranked.Count(item => item.Score == best);
            var kind = tied > 1 ? MatchKind.Ambiguous : best >= 2 ? MatchKind.Suggested : MatchKind.Review;
            var reason = kind switch
            {
                MatchKind.Suggested => $"Unique match of {best} trailing path parts",
                MatchKind.Review => "Unique filename; confirm it is the right recording",
                _ => $"{tied} equally good matches; choose one manually"
            };
            entries.Add(new PlanEntry(i, raw, kind, tied == 1 ? ranked[0].Path : null,
                ranked.Select(item => item.Path).ToArray(), reason));
        }
        return new PlaylistPlan(Path.GetFullPath(playlistPath), lines, encoding, preamble, entries);
    }

    public string Export(string outputFolder)
    {
        outputFolder = Path.GetFullPath(outputFolder);
        Directory.CreateDirectory(outputFolder);
        var replacements = Entries.Where(entry => entry.Apply && entry.SelectedPath is not null)
            .ToDictionary(entry => entry.LineIndex);
        var output = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            var content = lines[i].Content;
            if (replacements.TryGetValue(i, out var entry))
            {
                var original = content.Trim();
                var at = content.IndexOf(original, StringComparison.Ordinal);
                var replacement = Path.GetRelativePath(outputFolder, entry.SelectedPath!).Replace('\\', '/');
                content = content[..at] + replacement + content[(at + original.Length)..];
            }
            output.Append(content).Append(lines[i].Ending);
        }
        var encoded = encoding.GetBytes(output.ToString());
        var stem = Path.GetFileNameWithoutExtension(SourcePath);
        var ext = Path.GetExtension(SourcePath);
        var number = 0;
        while (true)
        {
            var suffix = number == 0 ? "" : $"-{number}";
            var destination = Path.Combine(outputFolder, $"{stem}.repaired{suffix}{ext}");
            FileStream stream;
            try { stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (File.Exists(destination)) { number++; continue; }
            try
            {
                using (stream)
                {
                stream.Write(preamble);
                stream.Write(encoded);
                }
                return destination;
            }
            catch
            {
                stream.Dispose();
                File.Delete(destination);
                throw;
            }
        }
    }

    private static int CommonTail(string original, string candidate)
    {
        var left = original.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var right = candidate.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var count = 0;
        while (count < left.Length && count < right.Length &&
               string.Equals(left[^(count + 1)], right[^(count + 1)], StringComparison.OrdinalIgnoreCase)) count++;
        return count;
    }

    private static (Encoding Encoding, byte[] Preamble) DetectEncoding(byte[] data)
    {
        if (data.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) return (new UTF8Encoding(false, true), [0xEF, 0xBB, 0xBF]);
        if (data.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })) return (new UnicodeEncoding(false, false, true), [0xFF, 0xFE]);
        if (data.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })) return (new UnicodeEncoding(true, false, true), [0xFE, 0xFF]);
        var utf8 = new UTF8Encoding(false, true);
        try { utf8.GetString(data); return (utf8, []); }
        catch (DecoderFallbackException) { return (Encoding.Latin1, []); }
    }

    private static List<(string Content, string Ending)> SplitLines(string text)
    {
        var result = new List<(string, string)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\r' && text[i] != '\n') continue;
            var ending = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : text[i].ToString();
            result.Add((text[start..i], ending));
            i += ending.Length - 1;
            start = i + 1;
        }
        if (start < text.Length) result.Add((text[start..], ""));
        return result;
    }
}
