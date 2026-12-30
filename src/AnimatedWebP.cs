using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipSave
{
    // Windows may only expose a poster frame for an animated WebP. Decode the
    // individual, bounded still-image payloads instead and composite them here.
    internal static class AnimatedWebP
    {
        const string Broken = "动态 WebP 文件不完整或帧数据异常。";
        const string Large = "动态 WebP 尺寸过大或帧数过多，无法安全转换。";
        const int MaxPixels = 10000000;
        const long MaxWork = 240000000;
        const int MaxFrames = 3000;
        const int MaxPacket = 32 * 1024 * 1024;

        static void Need(bool ok, string message = Broken)
        {
            if (!ok) throw new InvalidDataException(message);
        }
        static string Tag(BinaryReader r)
        {
            return Encoding.ASCII.GetString(r.ReadBytes(4));
        }
        static int U24(BinaryReader r)
        {
            return r.ReadUInt16() | r.ReadByte() << 16;
        }
        static void Write24(BinaryWriter w, int value)
        {
            w.Write((ushort)value);
            w.Write((byte)(value >> 16));
        }
        internal static bool IsAnimated(string path)
        {
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (r.BaseStream.Length < 21 || Tag(r) != "RIFF") return false;
                r.ReadUInt32();
                if (Tag(r) != "WEBP" || Tag(r) != "VP8X") return false;
                r.ReadUInt32();
                return (r.ReadByte() & 2) != 0;
            }
        }

        internal static void ToGif(string source, string destination, CancellationToken token)
        {
            bool owned = false, finished = false;
            try
            {
                token.ThrowIfCancellationRequested();
                using (var input = new BinaryReader(File.OpenRead(source)))
                {
                    var movie = new Movie(input, token);
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new BinaryWriter(output))
                    {
                        owned = true;
                        movie.Encode(input, writer, token);
                    }
                }
                token.ThrowIfCancellationRequested();
                finished = true;
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidDataException) { throw; }
            catch (Exception e)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException("无法将动态 WebP 完整转换为 GIF，请检查系统 WebP 解码器和保存位置。", e);
            }
            finally
            {
                if (owned && !finished)
                {
                    try { File.Delete(destination); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        sealed class Frame
        {
            public int X, Y, W, H, Milliseconds, Size;
            public bool Replace, Dispose, SeparateAlpha;
            public long Offset;
        }

        sealed class Movie
        {
            readonly List<Frame> frames = new List<Frame>();
            readonly int width, height;
            readonly byte[] background = new byte[4];
            ushort loops;
            int budget = 20000;

            long Chunk(BinaryReader r, long limit, out string tag)
            {
                Need(--budget >= 0, Large);
                Need(limit - r.BaseStream.Position >= 8);
                tag = Tag(r);
                long size = r.ReadUInt32();
                long end = r.BaseStream.Position + size;
                Need(end + (size & 1) <= limit);
                return end;
            }

            public Movie(BinaryReader r, CancellationToken token)
            {
                Stream s = r.BaseStream;
                Need(s.Length >= 30 && Tag(r) == "RIFF");
                long stop = 8L + r.ReadUInt32();
                Need(stop <= s.Length && Tag(r) == "WEBP");
                string tag;
                long hdr = Chunk(r, stop, out tag);
                Need(tag == "VP8X" && hdr - s.Position == 10 && (r.ReadByte() & 2) != 0);
                s.Position += 3;
                width = U24(r) + 1;
                height = U24(r) + 1;
                Need(width <= 16384 && height <= 16384 && (long)width * height <= MaxPixels, Large);
                bool anim = false;
                long work = 0;
                while (s.Position < stop)
                {
                    token.ThrowIfCancellationRequested();
                    long end = Chunk(r, stop, out tag);
                    if (tag == "ANIM")
                    {
                        Need(!anim && end - s.Position == 6);
                        anim = true;
                        for (int i = 0; i < 4; i++) background[i] = r.ReadByte();
                        for (int i = 0; i < 3; i++) background[i] = (byte)((background[i] * background[3] + 127) / 255);
                        loops = r.ReadUInt16();
                    }
                    else if (tag == "ANMF")
                    {
                        Need(anim && end - s.Position >= 24);
                        var f = new Frame {
                            X = U24(r) * 2, Y = U24(r) * 2, W = U24(r) + 1, H = U24(r) + 1, Milliseconds = U24(r)
                        };
                        int flags = r.ReadByte();
                        f.Replace = (flags & 2) != 0;
                        f.Dispose = (flags & 1) != 0;
                        Need(f.X + f.W <= width && f.Y + f.H <= height);
                        work += (long)width * height * (1 + f.Milliseconds / 655350);
                        Need(work <= MaxWork && frames.Count < MaxFrames, Large);
                        ReadPayload(r, end, f);
                        frames.Add(f);
                    }
                    s.Position = end + (end & 1);
                }
                Need(anim && frames.Count >= 2, "未找到完整的多帧 WebP 动画。");
            }

            // Validate codec dimensions before giving the compressed frame to WIC.
            void ReadPayload(BinaryReader r, long limit, Frame f)
            {
                Stream s = r.BaseStream;
                bool found = false;
                f.Offset = s.Position;
                while (s.Position < limit)
                {
                    string type;
                    long end = Chunk(r, limit, out type);
                    long n = end - s.Position;
                    if (type == "ALPH")
                    {
                        Need(!found && !f.SeparateAlpha && n > 0);
                        f.SeparateAlpha = true;
                    }
                    else if (type == "VP8L" || type == "VP8 ")
                    {
                        Need(!found);
                        if (type == "VP8L")
                        {
                            Need(!f.SeparateAlpha && n > 5 && r.ReadByte() == 0x2f);
                            uint dims = r.ReadUInt32();
                            Need((dims >> 29) == 0 && (dims & 16383) + 1 == f.W && ((dims >> 14) & 16383) + 1 == f.H);
                        }
                        else
                        {
                            Need(n > 10 && (U24(r) & 1) == 0 && U24(r) == 0x2a019d);
                            Need((r.ReadUInt16() & 16383) == f.W && (r.ReadUInt16() & 16383) == f.H);
                        }
                        found = true;
                        long size = end + (end & 1) - f.Offset;
                        Need(size <= MaxPacket, Large);
                        f.Size = (int)size;
                    }
                    else Need(found);
                    s.Position = end + (end & 1);
                }
                Need(found);
            }

            static byte[] Decode(BinaryReader r, Frame f)
            {
                using (var packet = new MemoryStream(f.Size + 30))
                using (var w = new BinaryWriter(packet))
                {
                    w.Write(Encoding.ASCII.GetBytes("RIFF"));
                    w.Write(4 + f.Size + (f.SeparateAlpha ? 18 : 0));
                    w.Write(Encoding.ASCII.GetBytes("WEBP"));
                    if (f.SeparateAlpha)
                    {
                        w.Write(Encoding.ASCII.GetBytes("VP8X"));
                        w.Write(10);
                        w.Write(16); // alpha, no animation
                        Write24(w, f.W - 1);
                        Write24(w, f.H - 1);
                    }
                    r.BaseStream.Position = f.Offset;
                    int start = (int)packet.Position;
                    packet.SetLength(start + f.Size);
                    for (int pos = 0; pos < f.Size; )
                    {
                        int n = r.Read(packet.GetBuffer(), start + pos, f.Size - pos);
                        Need(n > 0);
                        pos += n;
                    }
                    packet.Position = 0;
                    var decoder = BitmapDecoder.Create(packet, BitmapCreateOptions.PreservePixelFormat |
                        BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                    Need(decoder.Frames.Count == 1);
                    var bitmap = decoder.Frames[0];
                    Need(bitmap.PixelWidth == f.W && bitmap.PixelHeight == f.H);
                    var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
                    var pixels = new byte[f.W * f.H * 4];
                    converted.CopyPixels(pixels, f.W * 4, 0);
                    return pixels;
                }
            }

            void Clear(byte[] canvas, int x, int y, int w, int h)
            {
                for (int row = y; row < y + h; row++)
                {
                    int start = (row * width + x) * 4;
                    if (background[3] == 0) Array.Clear(canvas, start, w * 4);
                    else for (int i = start; i < start + w * 4; i++) canvas[i] = background[i & 3];
                }
            }

            void Draw(byte[] canvas, Frame f, byte[] fragment)
            {
                for (int row = 0; row < f.H; row++)
                {
                    int dst = ((row + f.Y) * width + f.X) * 4;
                    int src = row * f.W * 4;
                    if (f.Replace) Buffer.BlockCopy(fragment, src, canvas, dst, f.W * 4);
                    else for (int x = 0; x < f.W; x++, src += 4, dst += 4)
                    {
                        int inverse = 255 - fragment[src + 3];
                        if (inverse == 255) continue;
                        for (int j = 0; j < 4; j++)
                            canvas[dst + j] = (byte)(fragment[src + j] + (canvas[dst + j] * inverse + 127) / 255);
                    }
                }
            }

            public void Encode(BinaryReader input, BinaryWriter w, CancellationToken token)
            {
                w.Write(Encoding.ASCII.GetBytes("GIF89a"));
                w.Write((ushort)width);
                w.Write((ushort)height);
                w.Write(new byte[] { 0xf0, 0, 0, 0, 0, 0, 255, 255, 255 });
                if (loops != 1)
                {
                    w.Write(new byte[] { 0x21, 0xff, 11 });
                    w.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
                    w.Write(new byte[] { 3, 1 });
                    w.Write((ushort)(loops == 0 ? 0 : loops - 1));
                    w.Write((byte)0);
                }
                byte[] canvas = new byte[width * height * 4];
                Clear(canvas, 0, 0, width, height);
                int carry = 5;
                foreach (var f in frames)
                {
                    token.ThrowIfCancellationRequested();
                    Draw(canvas, f, Decode(input, f));
                    token.ThrowIfCancellationRequested();
                    int delay = Math.Max(1, (f.Milliseconds + carry) / 10);
                    carry = Math.Max(-5, f.Milliseconds + carry - 10 * delay);
                    using (var encoded = EncodeStill(canvas, width, height))
                    {
                        var bytes = encoded.GetBuffer();
                        int length = (int)encoded.Length;
                        // WIC's single-frame Indexed8 GIF has its own local palette.
                        // Take only that image block, never its screen or trailer.
                        Need(length > 24 && (bytes[10] & 128) == 0 && bytes[13] == 0x2c &&
                            (bytes[22] & 128) != 0 && bytes[length - 1] == 0x3b);
                        while (delay > 0)
                        {
                            int part = Math.Min(65535, delay);
                            w.Write(new byte[] { 0x21, 0xf9, 4, 9 });
                            w.Write((ushort)part);
                            w.Write((ushort)0); // transparent index 0 and block terminator
                            w.Write(bytes, 13, length - 14);
                            delay -= part;
                        }
                    }
                    if (f.Dispose) Clear(canvas, f.X, f.Y, f.W, f.H);
                }
                w.Write((byte)0x3b);
            }

            static MemoryStream EncodeStill(byte[] pixels, int width, int height)
            {
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
                var palette = new BitmapPalette(bitmap, 255);
                var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Indexed8, palette, 0);
                var indices = new byte[width * height];
                converted.CopyPixels(indices, width, 0);
                var colors = new List<Color> { Colors.Black };
                colors.AddRange(palette.Colors);
                Need(colors.Count >= 2 && colors.Count <= 256);
                for (int i = 0; i < indices.Length; ++i)
                    indices[i] = pixels[4 * i + 3] < 128 ? (byte)0 : (byte)(indices[i] + 1);
                var indexed = BitmapSource.Create(width, height, 96, 96, PixelFormats.Indexed8,
                    new BitmapPalette(colors), indices, width);
                var enc = new GifBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(indexed));
                var result = new MemoryStream();
                enc.Save(result);
                return result;
            }
        }
    }
}
