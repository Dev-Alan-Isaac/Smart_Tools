using Smart_Tools.WPF.Models;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Every note in one .zip that opens on any PC: notes.json and the pictures (what <see cref="ImportAllAsync"/> reads back)
    /// and notes.md to read. A note with its own password stays locked in it.
    /// </summary>
    public static partial class NotesManager
    {
        private const string ZipNotes = "notes.json", ZipText = "notes.md", ZipPictures = "pictures/";

        [GeneratedRegex(@"^[0-9a-f]{32}\.png$")]
        private static partial Regex PictureName();

        [GeneratedRegex(@"[0-9a-f]{32}\.png")]
        private static partial Regex PicturesIn();

        /// <summary>Saves every note (blank ones left out) and returns how many. Fails rather than leave out a picture it can't open.</summary>
        public static Task<int> ExportAllAsync(string path)
        {
            var notes = Notes.Where(n => !n.IsBlank).ToList();
            var records = notes.Select(ToRecord).ToList();
            string text = string.Join("\r\n\r\n---\r\n\r\n", notes.Select(ReadableText)) + "\r\n";
            string pictures = ImagesFolder;
            return Task.Run(() =>
            {
                string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Guid.NewGuid():N}.tmp");
                try
                {
                    using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                    {
                        Add(zip, ZipNotes, JsonSerializer.SerializeToUtf8Bytes(records, Json));
                        Add(zip, ZipText, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray());
                        foreach (string name in records.SelectMany(r => PicturesIn().Matches(r.Rich ?? "")).Select(m => m.Value).Distinct())
                            if (File.Exists(Path.Combine(pictures, name))) Add(zip, ZipPictures + name, ProtectedFile.ReadAllBytes(Path.Combine(pictures, name)));
                    }
                    File.Move(temp, path, overwrite: true);
                    return records.Count;
                }
                finally
                {
                    SafeFileOps.TryDelete(temp);
                }
            });

            static void Add(ZipArchive zip, string name, byte[] content)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(content);
            }
        }

        private static string ReadableText(NoteItem note)
        {
            string body = note.IsProtected ? Loc.T("Str_Notes_LockedSnippet", "Locked note") : note.Rich.Length > 0 ? ToMarkdown(note.Rich) : note.Text;
            string source = note.IsProtected || note.Source.Length == 0 ? "" : "\n\n" + Loc.F("Str_Notes_ExportSource", "Source: {0}", note.Source);
            return ("# " + note.DisplayTitle + "\n\n" + body + source).Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        /// <summary>
        /// Adds the notes of a saved .zip (or a plain notes.json). A note that is already here stays as it is.
        /// Call <see cref="Save"/> afterwards.
        /// </summary>
        /// <exception cref="InvalidDataException">Not a file with notes.</exception>
        public static async Task<(int Added, int AlreadyHere)> ImportAllAsync(string path)
        {
            EnsureLoaded();
            string pictures = ImagesFolder;
            var here = Notes.Select(n => n.Id).ToHashSet();
            var records = await Task.Run(() =>
            {
                try
                {
                    if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return Parse(ProtectedFile.ReadAllBytes(path));
                    using var zip = ZipFile.OpenRead(path);
                    var found = Parse(Bytes(zip.GetEntry(ZipNotes) ?? throw new InvalidDataException("There are no notes in it.")));
                    var wanted = found.Where(r => !here.Contains(r.Id)).SelectMany(r => PicturesIn().Matches(r.Rich ?? "")).Select(m => m.Value).ToHashSet();
                    foreach (var entry in zip.Entries.Where(e => e.FullName == ZipPictures + e.Name && PictureName().IsMatch(e.Name) && wanted.Contains(e.Name)))
                    {
                        string target = Path.Combine(pictures, entry.Name);
                        if (!File.Exists(target)) ProtectedFile.WriteAllBytes(target, Bytes(entry));
                    }
                    return found;
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("There are no notes in it.", ex);
                }
            });

            int added = 0;
            foreach (var note in records.Select(ToItem))
            {
                if (!here.Add(note.Id)) continue;
                Notes.Add(note);
                MoveToPlace(note);
                added++;
            }
            return (added, records.Count - added);

            static List<NoteRecord> Parse(byte[] json) =>
                (JsonSerializer.Deserialize<List<NoteRecord?>>(new MemoryStream(json), Json) ?? []).OfType<NoteRecord>().ToList();

            static byte[] Bytes(ZipArchiveEntry entry)
            {
                using var from = entry.Open();
                using var to = new MemoryStream();
                from.CopyTo(to);
                return to.ToArray();
            }
        }
    }
}
