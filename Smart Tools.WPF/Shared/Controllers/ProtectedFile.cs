using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>A protected file that can't be opened: another Windows account wrote it, or it is damaged or cut short.</summary>
    public sealed class ProtectedFileException(string message, Exception? inner = null) : IOException(message, inner);

    /// <summary>
    /// The app's private files (notes, scan results, the PDF signature), encrypted so that only this Windows account can
    /// open them. A portable copy writes them plain, because it has to open on any PC. Reading takes both kinds.
    /// <para>
    /// Layout: <see cref="Magic"/>, the file's own random key locked with the account (<see cref="WindowsAccountKey"/>), then
    /// pieces of up to 1 MB, each sealed with AES-GCM under its number, and an empty piece that marks the end.
    /// </para>
    /// </summary>
    public static class ProtectedFile
    {
        private static readonly byte[] Magic = "STPROT1\n"u8.ToArray();
        private const int PieceSize = 1 << 20, TagSize = 16, KeySize = 32, MaxLockedKey = 4096;

        /// <summary>Whether new files are encrypted. Changeable for tests only.</summary>
        public static bool Enabled { get; set; } = !AppPaths.IsPortable;

        /// <summary>What to write into; the target stays open. Flush makes everything so far readable, even if the end never comes.</summary>
        public static Stream Writer(Stream target) => new SealingStream(target, Enabled);

        /// <summary>The readable content of a protected or a plain file.</summary>
        public static Stream OpenRead(string path, FileShare share = FileShare.Read)
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, share, 1 << 16);
            try
            {
                if (StartsWithMagic(file)) return new OpeningStream(file);
                file.Position = 0;
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        public static byte[] ReadAllBytes(string path)
        {
            using var stream = OpenRead(path);
            using var all = new MemoryStream();
            stream.CopyTo(all);
            return all.ToArray();
        }

        public static string ReadAllText(string path)
        {
            using var reader = new StreamReader(OpenRead(path), Encoding.UTF8);
            return reader.ReadToEnd();
        }

        /// <summary>The bytes to put on disk for this content.</summary>
        public static byte[] Seal(byte[] content)
        {
            using var file = new MemoryStream();
            using (var writer = Writer(file)) writer.Write(content);
            return file.ToArray();
        }

        public static void WriteAllBytes(string path, byte[] content) => AtomicFile.WriteAllBytes(path, Seal(content));

        public static void WriteAllText(string path, string content) => WriteAllBytes(path, new UTF8Encoding(false).GetBytes(content));

        /// <summary>Copies a file for use outside this account: a protected one is written plain.</summary>
        public static void CopyReadable(string from, string to)
        {
            if (!IsProtected(from)) { File.Copy(from, to); return; }
            using var source = OpenRead(from);
            using var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
            try
            {
                source.CopyTo(target);
            }
            catch (IOException)
            {
                target.Dispose();
                SafeFileOps.TryDelete(to);   // no half file
                throw;
            }
        }

        public static bool IsProtected(string path)
        {
            using var file = File.OpenRead(path);
            return StartsWithMagic(file);
        }

        // =================================================================
        //  Files from before
        // =================================================================

        private static readonly string[] PrivateFiles =
        [
            "notes.json", "notes.json.bak", "pdf-signature.png", "duplicate_results.json", "similar_results.json",
            "similar_moments.json", "similar_looks.txt", "similar_cache.bin", "similar_cache.bin.journal",
        ];
        private const long LargeFile = 32L * 1024 * 1024;

        /// <summary>
        /// Encrypts the private files older versions left plain. Call it before anything opens them; a very large one (only
        /// the scan cache gets there) is done in the background. A file that can't be done stays as it is until the next start.
        /// </summary>
        public static void ProtectExisting(string dataFolder)
        {
            if (!Enabled) return;
            var files = PrivateFiles.Select(name => Path.Combine(dataFolder, name)).Where(File.Exists).ToList();
            string pictures = Path.Combine(dataFolder, "note-images");
            if (Directory.Exists(pictures)) files.AddRange(Directory.GetFiles(pictures, "*.png"));

            foreach (string path in files)
            {
                if (new FileInfo(path).Length > LargeFile) _ = Task.Run(() => TryProtect(path));
                else TryProtect(path);
            }
        }

        /// <summary>Encrypts one plain file in place. The plain one is only replaced after the new one was read back and is the same.</summary>
        public static bool TryProtect(string path)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                if (IsProtected(path)) return true;
                var before = new FileInfo(path);
                using (var source = File.OpenRead(path))
                using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    using (var writer = Writer(target)) source.CopyTo(writer);
                    target.Flush(flushToDisk: true);
                }
                if (!SameContent(path, temp)) throw new ProtectedFileException("The encrypted copy did not read back the same.");

                var now = new FileInfo(path);
                if (now.Length != before.Length || now.LastWriteTimeUtc != before.LastWriteTimeUtc) throw new IOException("The file changed meanwhile.");
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SafeFileOps.TryDelete(temp);
                Log.Warn("Not encrypted yet: " + Path.GetFileName(path), ex);
                return false;
            }
        }

        private static bool SameContent(string plain, string sealedFile)
        {
            using var a = File.OpenRead(plain);
            using var b = OpenRead(sealedFile);
            return SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
        }

        // =================================================================
        //  The format
        // =================================================================

        private static bool StartsWithMagic(Stream file)
        {
            Span<byte> start = stackalloc byte[Magic.Length];
            return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual(Magic);
        }

        private static void Number(Span<byte> nonce, long piece) => BinaryPrimitives.WriteInt64LittleEndian(nonce, piece);

        /// <summary>A stream that only goes one way.</summary>
        private abstract class OneWay : Stream
        {
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        private sealed class SealingStream : OneWay
        {
            private readonly Stream _target;
            private readonly AesGcm? _aes;
            private readonly byte[] _piece = [], _sealed = [];
            private int _filled;
            private long _number;
            private bool _done;

            public SealingStream(Stream target, bool seal)
            {
                _target = target;
                if (!seal) return;
                byte[] key = RandomNumberGenerator.GetBytes(KeySize), locked = WindowsAccountKey.Protect(key);
                _aes = new AesGcm(key, TagSize);
                CryptographicOperations.ZeroMemory(key);
                (_piece, _sealed) = (new byte[PieceSize], new byte[PieceSize]);
                target.Write(Magic);
                target.Write(BitConverter.GetBytes(locked.Length));
                target.Write(locked);
            }

            public override bool CanRead => false;
            public override bool CanWrite => true;
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

            public override void Write(ReadOnlySpan<byte> data)
            {
                if (_aes == null) { _target.Write(data); return; }
                while (data.Length > 0)
                {
                    int take = Math.Min(data.Length, PieceSize - _filled);
                    data[..take].CopyTo(_piece.AsSpan(_filled));
                    _filled += take;
                    data = data[take..];
                    if (_filled == PieceSize) WritePiece();
                }
            }

            public override void Flush()
            {
                if (_filled > 0) WritePiece();
                _target.Flush();
            }

            private void WritePiece()
            {
                Span<byte> nonce = stackalloc byte[12], tag = stackalloc byte[TagSize];
                nonce.Clear();
                Number(nonce, _number++);
                var content = _sealed.AsSpan(0, _filled);
                _aes!.Encrypt(nonce, _piece.AsSpan(0, _filled), content, tag);
                _target.Write(BitConverter.GetBytes(_filled));
                _target.Write(tag);
                _target.Write(content);
                _filled = 0;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && !_done)
                {
                    _done = true;
                    try
                    {
                        Flush();
                        if (_aes != null) WritePiece();   // empty: the end
                        _target.Flush();
                    }
                    finally
                    {
                        _aes?.Dispose();
                        CryptographicOperations.ZeroMemory(_piece);
                    }
                }
                base.Dispose(disposing);
            }
        }

        private sealed class OpeningStream : OneWay
        {
            private readonly Stream _source;
            private readonly AesGcm _aes;
            private readonly byte[] _piece = new byte[PieceSize], _sealed = new byte[PieceSize];
            private int _at, _filled;
            private long _number;
            private bool _end;

            /// <param name="source">Just after the magic.</param>
            public OpeningStream(Stream source)
            {
                _source = source;
                int length = BitConverter.ToInt32(Exactly(new byte[4]));
                if (length is <= 0 or > MaxLockedKey) throw Damaged();
                byte[] key = WindowsAccountKey.Unprotect(Exactly(new byte[length]));
                if (key.Length != KeySize) throw Damaged();
                _aes = new AesGcm(key, TagSize);
                CryptographicOperations.ZeroMemory(key);
            }

            public override bool CanRead => true;
            public override bool CanWrite => false;
            public override void Flush() { }
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                if (buffer.Length == 0) return 0;
                if (_at == _filled && !_end) ReadPiece();
                int take = Math.Min(buffer.Length, _filled - _at);
                _piece.AsSpan(_at, take).CopyTo(buffer);
                _at += take;
                return take;
            }

            private void ReadPiece()
            {
                int length = BitConverter.ToInt32(Exactly(new byte[4]));
                if (length is < 0 or > PieceSize) throw Damaged();
                byte[] tag = Exactly(new byte[TagSize]), nonce = new byte[12];
                Fill(_sealed.AsSpan(0, length));
                Number(nonce, _number++);
                (_at, _filled) = (0, 0);
                try { _aes.Decrypt(nonce, _sealed.AsSpan(0, length), tag, _piece.AsSpan(0, length)); }
                catch (CryptographicException ex) { throw Damaged(ex); }
                _filled = length;
                _end = length == 0;
            }

            private byte[] Exactly(byte[] into)
            {
                Fill(into);
                return into;
            }

            private void Fill(Span<byte> into)
            {
                if (_source.ReadAtLeast(into, into.Length, throwOnEndOfStream: false) < into.Length) throw Damaged();
            }

            private static ProtectedFileException Damaged(Exception? inner = null) => new("The protected file is damaged or not complete.", inner);

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _aes.Dispose();
                    _source.Dispose();
                    CryptographicOperations.ZeroMemory(_piece);
                }
                base.Dispose(disposing);
            }
        }
    }
}
