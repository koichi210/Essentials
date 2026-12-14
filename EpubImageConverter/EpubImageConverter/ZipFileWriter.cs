using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace EpubImageConverter
{
    /// <summary>
    /// 最小限のzip書き出し。EPUBの決まり(最初の mimetype を「無圧縮(Stored)」で入れる)を守るために自前で書く。
    /// .NET Framework の ZipArchive は CompressionLevel.NoCompression でも圧縮方式を Deflate にしてしまい、
    /// 厳しいEPUBリーダーが mimetype を受け付けないことがある。画像(PNG/JPEG)はもう圧縮済みなので、無圧縮で入れるのが速くて小さい。
    /// 4GB を超えるzip(zip64)と、65,535 個を超えるファイルは作れない(超えたら IOException)
    /// </summary>
    internal sealed class ZipFileWriter : IDisposable
    {
        private const uint LocalHeaderSignature = 0x04034b50;
        private const uint CentralHeaderSignature = 0x02014b50;
        private const uint EndOfCentralSignature = 0x06054b50;
        private const ushort MethodStored = 0;
        private const ushort MethodDeflate = 8;
        private const ushort VersionNeeded = 20;
        private const ushort Utf8Flag = 0x0800;
        // zip64 を使わないので、これを超える位置には書けない(中央ディレクトリの分の余裕を見る)
        private const long MaxPosition = uint.MaxValue - 1024L * 1024;

        private static readonly uint[] _crcTable = BuildCrcTable();

        private readonly Stream _stream;
        private readonly List<Entry> _entries = new List<Entry>();
        private long _position;
        private bool _finished;

        private sealed class Entry
        {
            public byte[] NameBytes;
            public ushort Flags;
            public ushort Method;
            public ushort DosTime;
            public ushort DosDate;
            public uint Crc;
            public uint CompressedSize;
            public uint Size;
            public uint Offset;
        }

        public ZipFileWriter(Stream stream)
        {
            _stream = stream;
        }

        /// <summary>無圧縮で入れる(mimetype・画像など)</summary>
        public void AddStored(string name, byte[] data)
        {
            Add(name, data, data, MethodStored);
        }

        /// <summary>圧縮して入れる(XMLなど)。圧縮して小さくならないときは無圧縮で入れる</summary>
        public void AddCompressed(string name, byte[] data)
        {
            byte[] compressed;
            using (var buffer = new MemoryStream())
            {
                using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, true))
                {
                    deflate.Write(data, 0, data.Length);
                }
                compressed = buffer.ToArray();
            }
            if (compressed.Length >= data.Length)
            {
                Add(name, data, data, MethodStored);
            }
            else
            {
                Add(name, data, compressed, MethodDeflate);
            }
        }

        private void Add(string name, byte[] original, byte[] stored, ushort method)
        {
            if (_finished)
            {
                throw new InvalidOperationException("zipはもう閉じています");
            }
            if (_entries.Count >= ushort.MaxValue - 1)
            {
                throw new IOException("ファイルの数が多すぎてEPUBにできません(65,534 個まで)");
            }
            if (_position + stored.LongLength > MaxPosition)
            {
                throw new IOException("EPUBが4GBを超えるため作れません");
            }

            bool ascii = true;
            foreach (char c in name)
            {
                if (c > 0x7e || c < 0x20)
                {
                    ascii = false;
                    break;
                }
            }
            DateTime now = DateTime.Now;
            var entry = new Entry
            {
                NameBytes = ascii ? Encoding.ASCII.GetBytes(name) : new UTF8Encoding(false).GetBytes(name),
                Flags = ascii ? (ushort)0 : Utf8Flag,
                Method = method,
                DosTime = (ushort)((now.Hour << 11) | (now.Minute << 5) | (now.Second / 2)),
                DosDate = (ushort)(((Math.Max(now.Year, 1980) - 1980) << 9) | (now.Month << 5) | now.Day),
                Crc = Crc32(original),
                CompressedSize = (uint)stored.Length,
                Size = (uint)original.Length,
                Offset = (uint)_position,
            };

            var header = new MemoryStream();
            var writer = new BinaryWriter(header);
            writer.Write(LocalHeaderSignature);
            writer.Write(VersionNeeded);
            writer.Write(entry.Flags);
            writer.Write(entry.Method);
            writer.Write(entry.DosTime);
            writer.Write(entry.DosDate);
            writer.Write(entry.Crc);
            writer.Write(entry.CompressedSize);
            writer.Write(entry.Size);
            writer.Write((ushort)entry.NameBytes.Length);
            writer.Write((ushort)0);
            writer.Write(entry.NameBytes);
            writer.Flush();
            byte[] headerBytes = header.ToArray();
            _stream.Write(headerBytes, 0, headerBytes.Length);
            _stream.Write(stored, 0, stored.Length);
            _position += headerBytes.Length + stored.LongLength;
            _entries.Add(entry);
        }

        /// <summary>中央ディレクトリを書いてzipを完成させる(これを呼ばないとzipとして開けない)</summary>
        public void Finish()
        {
            if (_finished)
            {
                return;
            }
            _finished = true;

            long directoryStart = _position;
            var directory = new MemoryStream();
            var writer = new BinaryWriter(directory);
            foreach (Entry entry in _entries)
            {
                writer.Write(CentralHeaderSignature);
                writer.Write(VersionNeeded);
                writer.Write(VersionNeeded);
                writer.Write(entry.Flags);
                writer.Write(entry.Method);
                writer.Write(entry.DosTime);
                writer.Write(entry.DosDate);
                writer.Write(entry.Crc);
                writer.Write(entry.CompressedSize);
                writer.Write(entry.Size);
                writer.Write((ushort)entry.NameBytes.Length);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((uint)0);
                writer.Write(entry.Offset);
                writer.Write(entry.NameBytes);
            }
            long directorySize = directory.Length;
            if (directoryStart + directorySize + 22 > uint.MaxValue)
            {
                throw new IOException("EPUBが4GBを超えるため作れません");
            }
            writer.Write(EndOfCentralSignature);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)_entries.Count);
            writer.Write((ushort)_entries.Count);
            writer.Write((uint)directorySize);
            writer.Write((uint)directoryStart);
            writer.Write((ushort)0);
            writer.Flush();
            byte[] bytes = directory.ToArray();
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }

        public void Dispose()
        {
            _stream.Dispose();
        }

        public static uint Crc32(byte[] data)
        {
            uint crc = 0xffffffff;
            foreach (byte b in data)
            {
                crc = _crcTable[(crc ^ b) & 0xff] ^ (crc >> 8);
            }
            return crc ^ 0xffffffff;
        }

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint value = i;
                for (int bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? (0xedb88320 ^ (value >> 1)) : (value >> 1);
                }
                table[i] = value;
            }
            return table;
        }
    }
}
