using System;
using System.Collections.Generic;
using System.IO;

namespace ClipSave
{
    // Detect the format from its actual container. Never decode pixels, rewrite
    // metadata or discard the video appended to a motion photo.
    internal static class PhotoFormat
    {
        const string Invalid = "图片格式不支持或文件不完整，请重新下载。";
        static void Check(bool valid)
        {
            if (!valid) throw new InvalidDataException(Invalid);
        }

        internal static string Inspect(string path)
        {
            long ignored;
            return Inspect(path, out ignored);
        }

        internal static string Inspect(string path, out long end)
        {
            int width, height;
            return Inspect(path, out end, out width, out height);
        }

        internal static bool TryDimensions(string path, out int width, out int height)
        {
            width = height = 0;
            try
            {
                long end;
                Inspect(path, out end, out width, out height);
                return width > 0 && height > 0;
            }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
        }

        internal static string Inspect(string path, out long end, out int width, out int height)
        {
            bool animated;
            return Inspect(path, out end, out width, out height, out animated);
        }

        internal static string Inspect(string path, out long end, out int width, out int height, out bool animated)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            {
                var reader = new Reader(file);
                string extension = reader.Inspect();
                end = file.Position;
                width = reader.Width;
                height = reader.Height;
                animated = reader.Animated;
                return extension;
            }
        }

        sealed class Reader
        {
            readonly Stream file;
            readonly long length;
            int remaining = 250000;
            public int Width, Height;
            public bool Animated;
            public Reader(Stream file) { this.file = file; length = file.Length; }
            void Canvas(long width, long height)
            {
                Check(width > 0 && height > 0);
                if (Width != 0 || width > Int32.MaxValue || height > Int32.MaxValue) return;
                Width = (int)width;
                Height = (int)height;
            }
            int Byte()
            {
                int b = file.ReadByte();
                Check(b >= 0);
                return b;
            }
            int BE16() { return (Byte() << 8) | Byte(); }
            int LE16() { return Byte() | (Byte() << 8); }
            int LE24() { return LE16() | (Byte() << 16); }
            uint BE32() { return ((uint)BE16() << 16) | (uint)BE16(); }
            uint LE32() { return (uint)LE16() | ((uint)LE16() << 16); }
            string Tag() { return new String(new[] { (char)Byte(), (char)Byte(), (char)Byte(), (char)Byte() }); }
            void Skip(long size)
            {
                Check(size >= 0 && size <= length - file.Position);
                file.Position += size;
            }
            void Step() { Check(--remaining >= 0); }

            public string Inspect()
            {
                Check(length >= 12);
                uint first = BE32();
                string next = Tag();
                file.Position = 0;
                if (first >> 8 == 0xffd8ff) { Jpeg(); return ".jpg"; }
                if (first == 0x89504e47 && next == "\r\n\x1a\n") { Png(); return ".png"; }
                if (first == 0x52494646) { WebP(); return ".webp"; }
                if (first == 0x47494638) { Gif(); return ".gif"; }
                if (next == "ftyp") return ImageBoxes();
                throw new InvalidDataException(Invalid);
            }

            void Jpeg()
            {
                Skip(2);
                bool frame = false, scan = false, data = false;
                while (true)
                {
                    int value = Byte();
                    if (scan)
                    {
                        while (value != 255) { data = true; value = Byte(); }
                    }
                    Check(value == 255);
                    int marker;
                    do { marker = Byte(); } while (marker == 255);
                    if (scan && (marker == 0 || (marker >= 0xd0 && marker <= 0xd7)))
                    { data = true; continue; }
                    Step();
                    if (marker == 0xd9) { Check(frame && data); return; }
                    scan = false;
                    Check(marker >= 0xc0 && (marker < 0xd0 || marker > 0xd8));
                    int size = BE16() - 2;
                    if (marker < 0xd0 && marker != 0xc4 && marker != 0xc8 && marker != 0xcc)
                    {
                        Check(size >= 9 && Byte() != 0);
                        int height = BE16();
                        Canvas(BE16(), height);
                        int components = Byte();
                        Check(components > 0 && size == 6 + components * 3);
                        size -= 6;
                        frame = true;
                    }
                    else if (marker == 0xda)
                    {
                        Check(frame && size >= 6 && size == 4 + Byte() * 2);
                        size--;
                        scan = true;
                    }
                    Skip(size);
                }
            }

            void Png()
            {
                Skip(8);
                Check(BE32() == 13 && Tag() == "IHDR");
                Canvas(BE32(), BE32());
                int depth = Byte(), color = Byte();
                Check((depth == 1 || depth == 2 || depth == 4 || depth == 8 || depth == 16)
                    && (color == 0 || color == 2 || color == 3 || color == 4 || color == 6)
                    && Byte() == 0 && Byte() == 0 && Byte() <= 1);
                Skip(4); // CRC
                bool data = false;
                while (true)
                {
                    Step();
                    uint size = BE32();
                    string type = Tag();
                    Check(type != "IHDR" && size <= Int32.MaxValue);
                    if (type == "IEND") { Check(data && size == 0 && BE32() == 0xae426082); return; }
                    if (type == "IDAT" && size > 0) data = true;
                    if (type == "acTL" && size == 8 && !data) Animated = true;
                    Skip(size + 4L);
                }
            }

            void GifBlocks(bool needData)
            {
                int size = Byte();
                Check(!needData || size > 0);
                while (size > 0) { Skip(size); size = Byte(); }
            }

            void Gif()
            {
                Skip(4);
                int version = BE16();
                Check(version == 0x3761 || version == 0x3961);
                Canvas(LE16(), LE16());
                int flags = Byte();
                Skip(2);
                if ((flags & 128) != 0) Skip(6 << (flags & 7));
                bool frame = false;
                while (true)
                {
                    Step();
                    int type = Byte();
                    if (type == 0x3b) { Check(frame); return; }
                    if (type == 0x21) { Byte(); GifBlocks(false); continue; }
                    Check(type == 0x2c);
                    Skip(4);
                    Check(LE16() > 0 && LE16() > 0);
                    flags = Byte();
                    if ((flags & 128) != 0) Skip(6 << (flags & 7));
                    int codeSize = Byte();
                    Check(codeSize >= 1 && codeSize <= 8);
                    GifBlocks(true);
                    if (frame) Animated = true;
                    frame = true;
                }
            }

            void WebP()
            {
                Skip(4);
                long end = LE32() + 8L;
                Check(end <= length && Tag() == "WEBP");
                WebChunks(end, false);
            }

            void WebChunks(long end, bool nested)
            {
                bool image = false, animation = false;
                while (file.Position < end)
                {
                    Step();
                    Check(end - file.Position >= 8);
                    string type = Tag();
                    uint size = LE32();
                    long next = file.Position + size;
                    Check(next + (size & 1) <= end);
                    if (type == "VP8 ")
                    {
                        Check(size > 10 && (Byte() & 1) == 0);
                        Skip(2);
                        Check(Byte() == 0x9d && BE16() == 0x012a);
                        Canvas(LE16() & 0x3fff, LE16() & 0x3fff);
                        image = true;
                    }
                    else if (type == "VP8L")
                    {
                        Check(size > 5 && Byte() == 0x2f);
                        uint bits = LE32();
                        Check((bits >> 29) == 0);
                        Canvas(1 + (bits & 0x3fff), 1 + ((bits >> 14) & 0x3fff));
                        image = true;
                    }
                    else if (type == "VP8X")
                    {
                        // The canvas can be much larger than a single animation frame.
                        Check(!nested && size == 10);
                        animation = (Byte() & 2) != 0;
                        Skip(3);
                        Canvas(LE24() + 1, LE24() + 1);
                    }
                    else if (type == "ANMF")
                    {
                        Check(!nested && animation && size > 16);
                        Animated = true;
                        Skip(16);
                        WebChunks(next, true);
                        image = true;
                    }
                    file.Position = next + (size & 1);
                }
                Check(image);
            }

            long Box(long end, out string type)
            {
                Step();
                long start = file.Position;
                Check(end - start >= 8);
                long size = BE32();
                type = Tag();
                if (size == 1)
                {
                    Check(end - start >= 16);
                    size = ((long)BE32() << 32) | BE32();
                }
                else if (size == 0) size = end - start;
                Check(size >= file.Position - start && size <= end - start);
                return start + size;
            }

            // HEIF files can contain thumbnails, alpha planes and tiles. Only
            // trust the properties associated with the primary item via ipma.
            // Keep optional property parsing independent of format validation.
            void PrimarySize(uint primaryId, long start, long end)
            {
                long properties = 0, propertyEnd = 0;
                var indices = new HashSet<int>();
                file.Position = start;
                while (file.Position < end)
                {
                    string type;
                    long next = Box(end, out type);
                    if (type == "ipco")
                    {
                        if (properties != 0) return;
                        properties = file.Position;
                        propertyEnd = next;
                    }
                    else if (type == "ipma")
                    {
                        Check(next - file.Position >= 8);
                        uint header = BE32(), entries = BE32();
                        int version = (int)(header >> 24);
                        if (version > 1) return;
                        bool wide = (header & 1) != 0;
                        for (uint i = 0; i < entries; i++)
                        {
                            Step();
                            Check(next - file.Position >= (version == 0 ? 3 : 5));
                            uint id = version == 0 ? (uint)BE16() : BE32();
                            int count = Byte(), bytes = count * (wide ? 2 : 1);
                            Check(next - file.Position >= bytes);
                            if (id != primaryId) { Skip(bytes); continue; }
                            for (int j = 0; j < count; j++)
                            {
                                Step();
                                indices.Add(wide ? BE16() & 0x7fff : Byte() & 0x7f);
                            }
                        }
                    }
                    file.Position = next;
                }
                if (properties == 0 || indices.Count == 0) return;
                file.Position = properties;
                uint width = 0, height = 0;
                bool swap = false;
                for (int index = 1; file.Position < propertyEnd; index++)
                {
                    string type;
                    long next = Box(propertyEnd, out type);
                    if (indices.Contains(index))
                    {
                        if (type == "ispe" && next - file.Position >= 12 && BE32() == 0)
                        {
                            if (width != 0) return;
                            width = BE32();
                            height = BE32();
                        }
                        if (type == "irot" && next > file.Position) swap = (Byte() & 1) != 0;
                    }
                    file.Position = next;
                }
                if (width != 0 && height != 0) Canvas(swap ? height : width, swap ? width : height);
            }

            string ImageBoxes()
            {
                string type;
                long end = Box(length, out type);
                long size = end - file.Position;
                Check(type == "ftyp" && size >= 8 && size <= 65536 && size % 4 == 0);
                bool avif = false, heic = false, heif = false;
                for (long i = 0; i < size; i += 4)
                {
                    string brand = Tag();
                    if (i == 4) continue;
                    avif |= brand == "avif" || brand == "avis";
                    heic |= brand == "heic" || brand == "heix" || brand == "hevc" || brand == "hevx"
                        || brand == "heim" || brand == "heis" || brand == "hevm" || brand == "hevs";
                    heif |= brand == "mif1" || brand == "msf1";
                }
                Check(avif || heic || heif);
                bool picture = false, data = false, primary = false, location = false;
                uint primaryId = 0;
                long propertyStart = 0, propertyEnd = 0;
                while (file.Position < length)
                {
                    end = Box(length, out type);
                    if (type == "mdat" && end > file.Position) data = true;
                    if (type == "meta")
                    {
                        Check(end - file.Position >= 4);
                        Skip(4);
                        while (file.Position < end)
                        {
                            long next = Box(end, out type);
                            long n = next - file.Position;
                            if (type == "hdlr" && n >= 12) { Skip(8); picture |= Tag() == "pict"; }
                            if (type == "pitm" && n >= 6)
                            {
                                primary = true;
                                uint version = BE32() >> 24;
                                if (version == 0) primaryId = (uint)BE16();
                                if (version == 1 && n >= 8) primaryId = BE32();
                            }
                            if (type == "iprp") { propertyStart = file.Position; propertyEnd = next; }
                            if (type == "iloc" && n >= 8) location = true;
                            if (type == "idat" && n > 0) data = true;
                            file.Position = next;
                        }
                    }
                    file.Position = end;
                }
                Check(picture && primary && location && data);
                if (primaryId != 0 && propertyStart > 0)
                {
                    try { PrimarySize(primaryId, propertyStart, propertyEnd); }
                    catch (InvalidDataException) { Width = Height = 0; }
                    finally { file.Position = length; }
                }
                return avif ? ".avif" : heic ? ".heic" : ".heif";
            }
        }
    }
}
