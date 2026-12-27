using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Watted.Setup.Engine
{
    /// <summary>Jeden plik w paczce instalatora.</summary>
    public sealed class PayloadEntry
    {
        /// <summary>Część, do której należy plik: core, tests, tools, pawnio.</summary>
        public string Component = "";
        /// <summary>Ścieżka względna w folderze programu, np. "modules\Watted.Module.Tests.dll".</summary>
        public string Path = "";
        public long Size;
        public byte[] Sha256 = new byte[32];
        public List<PayloadChunk> Chunks = new List<PayloadChunk>();
        /// <summary>Początek danych pliku (od początku części z danymi).</summary>
        internal long DataOffset;
    }

    public struct PayloadChunk
    {
        public byte Method;
        public int RawLength;
        public int StoredLength;
    }

    /// <summary>
    /// Paczka instalatora (zasób "payload.bin" w Watted-Setup.exe): nagłówek z listą plików,
    /// potem dane w kawałkach po 64 MB. Każdy kawałek jest spakowany LZMS (kompresja wbudowana
    /// w Windows - ta sama co w obrazach instalacyjnych Windows) albo Deflate, gdy LZMS się nie opłaca.
    /// Format jest czytany przez instalator (.NET Framework) i zapisywany przez scripts\pack.
    /// </summary>
    public sealed class Payload
    {
        public const int ChunkSize = 64 << 20;   // jeden blok LZMS - większy blok to lepsza kompresja
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WATTEDPK");
        private const int FormatVersion = 1;

        public string Version = "";
        public string PawnIoVersion = "";
        public List<PayloadEntry> Entries = new List<PayloadEntry>();

        private Stream? _stream;
        private long _dataStart;

        public long SizeOf(string component) => Entries.Where(e => e.Component == component).Sum(e => e.Size);

        public IEnumerable<PayloadEntry> Of(string component) => Entries.Where(e => e.Component == component);

        // ------------------------------------------------------------------ odczyt

        /// <summary>Czyta nagłówek. Strumień musi pozwalać na przewijanie (zasób exe pozwala).</summary>
        public static Payload Open(Stream s)
        {
            var r = new BinaryReader(s, Encoding.UTF8, true);
            var magic = r.ReadBytes(Magic.Length);
            if (!magic.SequenceEqual(Magic)) throw new InvalidDataException("Not a Watted payload");
            int ver = r.ReadInt32();
            if (ver != FormatVersion) throw new InvalidDataException("Payload format " + ver);
            var p = new Payload { Version = r.ReadString(), PawnIoVersion = r.ReadString() };
            int count = r.ReadInt32();
            if (count < 0 || count > 10000) throw new InvalidDataException("Bad entry count");
            long offset = 0;
            for (int i = 0; i < count; i++)
            {
                var e = new PayloadEntry
                {
                    Component = r.ReadString(),
                    Path = r.ReadString(),
                    Size = r.ReadInt64(),
                    Sha256 = r.ReadBytes(32),
                    DataOffset = offset,
                };
                int chunks = r.ReadInt32();
                if (chunks < 0 || chunks > 100000) throw new InvalidDataException("Bad chunk count");
                long raw = 0;
                for (int c = 0; c < chunks; c++)
                {
                    var ch = new PayloadChunk { Method = r.ReadByte(), RawLength = r.ReadInt32(), StoredLength = r.ReadInt32() };
                    if (ch.RawLength < 0 || ch.StoredLength < 0 || ch.RawLength > ChunkSize) throw new InvalidDataException("Bad chunk");
                    e.Chunks.Add(ch);
                    offset += ch.StoredLength;
                    raw += ch.RawLength;
                }
                if (raw != e.Size) throw new InvalidDataException("Size mismatch: " + e.Path);
                if (!SafeRelative(e.Path)) throw new InvalidDataException("Unsafe path: " + e.Path);
                p.Entries.Add(e);
            }
            p._stream = s;
            p._dataStart = s.Position;
            return p;
        }

        /// <summary>Ścieżka względna bez wyjścia poza folder ("..", dysk, ścieżka bezwzględna).</summary>
        public static bool SafeRelative(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.IndexOf(':') >= 0 || path.StartsWith("\\") || path.StartsWith("/")) return false;
            foreach (var part in path.Split('\\', '/'))
                if (part.Length == 0 || part == "." || part == "..") return false;
            return path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) < 0;
        }

        /// <summary>Wypakowuje plik do strumienia, sprawdzając SHA-256. progress dostaje liczbę zapisanych bajtów (przyrost).</summary>
        public void Extract(PayloadEntry e, Stream output, Action<long>? progress, CancellationToken ct)
        {
            if (_stream == null) throw new InvalidOperationException("Payload not open");
            using (var sha = SHA256.Create())
            {
                long pos = _dataStart + e.DataOffset;
                byte[] packed = new byte[0], raw = new byte[0];
                foreach (var ch in e.Chunks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (packed.Length < ch.StoredLength) packed = new byte[ch.StoredLength];
                    if (raw.Length < ch.RawLength) raw = new byte[ch.RawLength];
                    lock (_stream)
                    {
                        _stream.Position = pos;
                        ReadExactly(_stream, packed, ch.StoredLength);
                    }
                    pos += ch.StoredLength;
                    Codec.Decompress(ch.Method, packed, ch.StoredLength, raw, ch.RawLength);
                    sha.TransformBlock(raw, 0, ch.RawLength, null, 0);
                    // zapis po kawałku - pasek postępu idzie płynnie także przy dużym pliku
                    for (int off = 0; off < ch.RawLength; off += WriteSlice)
                    {
                        int n = Math.Min(WriteSlice, ch.RawLength - off);
                        output.Write(raw, off, n);
                        progress?.Invoke(n);
                    }
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                if (!sha.Hash!.SequenceEqual(e.Sha256)) throw new InvalidDataException("Checksum mismatch: " + e.Path);
            }
        }

        private const int WriteSlice = 2 << 20;

        private static void ReadExactly(Stream s, byte[] buf, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, read, count - read);
                if (n <= 0) throw new EndOfStreamException();
                read += n;
            }
        }

        // ------------------------------------------------------------------ zapis (scripts\pack)

        /// <summary>Plik do spakowania.</summary>
        public sealed class Source
        {
            public string Component = "", Path = "", File = "";
        }

        /// <summary>
        /// Pakuje pliki. Kawałki są kompresowane równolegle; każdy kawałek LZMS jest od razu rozpakowywany
        /// i porównywany (gdyby coś było nie tak, zostaje Deflate). log dostaje opis każdego pliku.
        /// </summary>
        public static void Write(Stream output, string version, string pawnIoVersion, IList<Source> sources, Action<string>? log = null)
        {
            var entries = new List<(PayloadEntry Entry, List<byte[]> Data)>();
            foreach (var src in sources)
            {
                if (!SafeRelative(src.Path)) throw new ArgumentException("Unsafe path: " + src.Path);
                byte[] all = File.ReadAllBytes(src.File);
                var e = new PayloadEntry { Component = src.Component, Path = src.Path, Size = all.Length };
                using (var sha = SHA256.Create()) e.Sha256 = sha.ComputeHash(all);
                int n = Math.Max(1, (all.Length + ChunkSize - 1) / ChunkSize);
                if (all.Length == 0) n = 0;
                var parts = new byte[n][];
                var chunks = new PayloadChunk[n];
                System.Threading.Tasks.Parallel.For(0, n, i =>
                {
                    int start = i * ChunkSize, len = Math.Min(ChunkSize, all.Length - start);
                    var raw = new byte[len];
                    Buffer.BlockCopy(all, start, raw, 0, len);
                    var (method, packed) = Codec.Compress(raw);
                    parts[i] = packed;
                    chunks[i] = new PayloadChunk { Method = method, RawLength = len, StoredLength = packed.Length };
                });
                e.Chunks.AddRange(chunks);
                long stored = parts.Sum(p => (long)p.Length);
                log?.Invoke($"{src.Path,-44} {all.Length,12:N0} -> {stored,12:N0}  {string.Join(",", chunks.Select(c => Codec.Name(c.Method)).Distinct())}");
                entries.Add((e, parts.ToList()));
            }

            var w = new BinaryWriter(output, Encoding.UTF8, true);
            w.Write(Magic);
            w.Write(FormatVersion);
            w.Write(version);
            w.Write(pawnIoVersion);
            w.Write(entries.Count);
            foreach (var (e, _) in entries)
            {
                w.Write(e.Component);
                w.Write(e.Path);
                w.Write(e.Size);
                w.Write(e.Sha256);
                w.Write(e.Chunks.Count);
                foreach (var c in e.Chunks)
                {
                    w.Write(c.Method);
                    w.Write(c.RawLength);
                    w.Write(c.StoredLength);
                }
            }
            foreach (var (_, data) in entries)
                foreach (var d in data) w.Write(d);
            w.Flush();
        }
    }

    /// <summary>Kompresja kawałków: 0 = bez kompresji, 1 = Deflate, 2 = LZMS (Windows 8+).</summary>
    public static class Codec
    {
        public const byte Stored = 0, Deflate = 1, Lzms = 2;
        /// <summary>LZMS opłaca się dopiero przy większych kawałkach (duże okno słownika).</summary>
        private const int LzmsMin = 2 << 20;

        public static string Name(byte m) => m == Lzms ? "LZMS" : m == Deflate ? "Deflate" : "stored";

        /// <summary>Wyłącza LZMS (np. test na komputerze bez cabinet.dll).</summary>
        public static bool AllowLzms = true;

        public static (byte Method, byte[] Data) Compress(byte[] raw)
        {
            if (AllowLzms && raw.Length >= LzmsMin && WinCompression.IsAvailable)
            {
                try
                {
                    var packed = WinCompression.Compress(raw);
                    // weryfikacja od razu: ten sam kod rozpakuje to w instalatorze
                    var check = new byte[raw.Length];
                    WinCompression.Decompress(packed, packed.Length, check, raw.Length);
                    if (check.AsSpanEquals(raw) && packed.Length < raw.Length) return (Lzms, packed);
                }
                catch { /* Deflate niżej */ }
            }
            byte[] deflated;
            using (var ms = new MemoryStream())
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, true)) ds.Write(raw, 0, raw.Length);
                deflated = ms.ToArray();
            }
            return deflated.Length < raw.Length ? (Deflate, deflated) : (Stored, raw);
        }

        public static void Decompress(byte method, byte[] packed, int packedLength, byte[] raw, int rawLength)
        {
            switch (method)
            {
                case Stored:
                    if (packedLength != rawLength) throw new InvalidDataException("Stored length");
                    Buffer.BlockCopy(packed, 0, raw, 0, rawLength);
                    break;
                case Deflate:
                    using (var ds = new DeflateStream(new MemoryStream(packed, 0, packedLength), CompressionMode.Decompress))
                    {
                        int read = 0;
                        while (read < rawLength)
                        {
                            int n = ds.Read(raw, read, rawLength - read);
                            if (n <= 0) throw new InvalidDataException("Deflate data too short");
                            read += n;
                        }
                    }
                    break;
                case Lzms:
                    WinCompression.Decompress(packed, packedLength, raw, rawLength);
                    break;
                default:
                    throw new InvalidDataException("Unknown compression " + method);
            }
        }

        private static bool AsSpanEquals(this byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }

    /// <summary>Windows Compression API (cabinet.dll) - algorytm LZMS.</summary>
    public static class WinCompression
    {
        private const uint COMPRESS_ALGORITHM_LZMS = 5;
        private const int ERROR_INSUFFICIENT_BUFFER = 122;

        public static bool IsAvailable
        {
            get
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
                try
                {
                    if (!CreateDecompressor(COMPRESS_ALGORITHM_LZMS, IntPtr.Zero, out var h)) return false;
                    CloseDecompressor(h);
                    return true;
                }
                catch { return false; }
            }
        }

        public static byte[] Compress(byte[] raw)
        {
            if (!CreateCompressor(COMPRESS_ALGORITHM_LZMS, IntPtr.Zero, out var h))
                throw new InvalidOperationException("CreateCompressor " + Marshal.GetLastWin32Error());
            try
            {
                var buf = new byte[raw.Length + (raw.Length >> 3) + 65536];
                if (!Compress(h, raw, (UIntPtr)raw.Length, buf, (UIntPtr)buf.Length, out var size))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_INSUFFICIENT_BUFFER) throw new InvalidOperationException("Compress " + err);
                    buf = new byte[(long)size.ToUInt64()];
                    if (!Compress(h, raw, (UIntPtr)raw.Length, buf, (UIntPtr)buf.Length, out size))
                        throw new InvalidOperationException("Compress " + Marshal.GetLastWin32Error());
                }
                var result = new byte[(long)size.ToUInt64()];
                Buffer.BlockCopy(buf, 0, result, 0, result.Length);
                return result;
            }
            finally { CloseCompressor(h); }
        }

        public static void Decompress(byte[] packed, int packedLength, byte[] raw, int rawLength)
        {
            if (!CreateDecompressor(COMPRESS_ALGORITHM_LZMS, IntPtr.Zero, out var h))
                throw new InvalidOperationException("CreateDecompressor " + Marshal.GetLastWin32Error());
            try
            {
                if (!Decompress(h, packed, (UIntPtr)packedLength, raw, (UIntPtr)rawLength, out var size))
                    throw new InvalidDataException("Decompress " + Marshal.GetLastWin32Error());
                if ((long)size.ToUInt64() != rawLength) throw new InvalidDataException("LZMS size mismatch");
            }
            finally { CloseDecompressor(h); }
        }

        [DllImport("cabinet.dll", SetLastError = true)]
        private static extern bool CreateCompressor(uint algorithm, IntPtr allocationRoutines, out IntPtr handle);
        [DllImport("cabinet.dll", SetLastError = true)]
        private static extern bool Compress(IntPtr handle, byte[] data, UIntPtr dataSize, byte[] buffer, UIntPtr bufferSize, out UIntPtr compressedSize);
        [DllImport("cabinet.dll", SetLastError = true)]
        private static extern bool CloseCompressor(IntPtr handle);
        [DllImport("cabinet.dll", SetLastError = true)]
        private static extern bool CreateDecompressor(uint algorithm, IntPtr allocationRoutines, out IntPtr handle);
        [DllImport("cabinet.dll", SetLastError = true)]
        private static extern bool Decompress(IntPtr handle, byte[] data, UIntPtr dataSize, byte[] buffer, UIntPtr bufferSize, out UIntPtr uncompressedSize);
        [DllImport("cabinet.dll", SetLastError = true)]
        private static extern bool CloseDecompressor(IntPtr handle);
    }
}
