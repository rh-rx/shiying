using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ClipSave
{
    internal static class Mp4
    {
        const string Broken = "视频文件不完整或格式异常，请重新下载。";
        const string WrongType = "下载内容不是 MP4 视频，请检查链接。";

        // Check the container before giving a temporary download an .mp4 extension.
        // Skip media payloads by seeking, even for 64-bit box sizes.
        public static void Validate(string path)
        {
            if (InspectIsQuickTime(path)) throw new InvalidDataException(WrongType);
        }

        // Recognize a genuine QuickTime container separately from an MP4.
        // MIME alone is not sufficient to decide whether remuxing is needed.
        internal static bool InspectIsQuickTime(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                var check = new Container(stream);
                bool hasVideo = check.ReadBoxes(stream.Length, 0);
                if (!check.HasBrand && !check.QuickTime) throw new InvalidDataException(WrongType);
                if (!hasVideo) throw new InvalidDataException("未找到视频轨道，请确认链接指向视频作品。");
                if (!check.HasData) throw new InvalidDataException(Broken);
                return check.QuickTime;
            }
        }

        // Recognize an existing MP4/MOV payload without extracting it or changing
        // the photo. A random trailer after the image is not a motion clip.
        internal static bool HasEmbeddedMovie(string path, long start)
        {
            using (var stream = File.OpenRead(path))
            {
                if (start <= 0 || stream.Length - start < 24) return false;
                stream.Position = start + 4;
                if (stream.ReadByte() != 'f' || stream.ReadByte() != 't' ||
                    stream.ReadByte() != 'y' || stream.ReadByte() != 'p') return false;
                stream.Position = start;
                try
                {
                    var check = new Container(stream);
                    return check.ReadBoxes(stream.Length, 0) && check.HasData && (check.HasBrand || check.QuickTime);
                }
                catch (InvalidDataException) { return false; }
            }
        }

        internal static string Resolution(string path)
        {
            int width, height;
            return TryDimensions(path, out width, out height) ? width + "×" + height : "";
        }

        internal static bool TryDimensions(string path, out int width, out int height)
        {
            // Optional metadata must never cause a successful save to fail.
            width = height = 0;
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    var check = new Container(stream, true);
                    if (!check.ReadBoxes(stream.Length, 0) || !(check.HasBrand || check.QuickTime) ||
                        !check.HasData || check.Width == 0 || check.Height == 0) return false;
                    width = check.Width;
                    height = check.Height;
                    return true;
                }
            }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
        }

        sealed class Container
        {
            readonly Stream input;
            readonly byte[] buffer = new byte[8];
            readonly bool readSize;
            int boxes;
            public bool HasBrand, HasData, QuickTime;
            public int Width, Height;

            public Container(Stream input, bool readSize = false)
            {
                this.input = input;
                this.readSize = readSize;
            }

            void Read(int count)
            {
                int pos = 0;
                while (pos < count)
                {
                    int read = input.Read(buffer, pos, count - pos);
                    if (read == 0) throw new InvalidDataException(Broken);
                    pos += read;
                }
            }

            uint Number(int offset)
            {
                return ((uint)buffer[offset] << 24) | ((uint)buffer[offset + 1] << 16)
                     | ((uint)buffer[offset + 2] << 8) | buffer[offset + 3];
            }

            string FourCC(int offset) { return Encoding.ASCII.GetString(buffer, offset, 4); }

            void ReadBrand(long end)
            {
                long length = end - input.Position;
                if (length < 8 || length > 65536 || length % 4 != 0)
                    throw new InvalidDataException(Broken);
                while (input.Position < end)
                {
                    Read(4);
                    string brand = FourCC(0);
                    if (input.Position == end - length + 4 && brand == "qt  ") QuickTime = true;
                    if (brand == "isom" || (brand.StartsWith("iso", StringComparison.Ordinal)
                            && brand[3] >= '1' && brand[3] <= '9')
                        || brand == "mp41" || brand == "mp42" || brand == "avc1"
                        || brand == "M4V " || brand == "dash" || brand == "cmfc"
                        || brand == "hvc1" || brand == "hev1" || brand == "av01")
                        HasBrand = true;
                    if (input.Position == end - length + 4) input.Position += 4; // minor version
                }
            }

            void TrackSize(long end, out int width, out int height)
            {
                width = height = 0;
                long start = input.Position;
                if (end - start < 84) return;
                Read(1);
                int version = buffer[0];
                if (version > 1 || end - start < 84 + version * 12) return;
                // tkhd v1 extends the creation, modification and duration fields.
                long matrix = start + 40 + version * 12;
                input.Position = matrix;
                Read(8);
                uint a = Number(0), b = Number(4);
                input.Position = matrix + 12;
                Read(8);
                uint c = Number(0), d = Number(4);
                bool quarterTurn = a == 0 && d == 0 && b != 0 && c != 0;
                input.Position = matrix + 36;
                Read(8);
                long w = (Number(0) + 32768L) >> 16, h = (Number(4) + 32768L) >> 16;
                if (w == 0 || h == 0) return;
                width = (int)(quarterTurn ? h : w);
                height = (int)(quarterTurn ? w : h);
            }

            public bool ReadBoxes(long end, int depth)
            {
                bool video = false;
                int width = 0, height = 0;
                while (input.Position < end)
                {
                    long start = input.Position;
                    if (++boxes > 100000 || end - start < 8) throw new InvalidDataException(Broken);
                    Read(8);
                    ulong size = Number(0);
                    string type = FourCC(4);
                    if (size == 1)
                    {
                        if (end - start < 16) throw new InvalidDataException(Broken);
                        Read(8);
                        size = ((ulong)Number(0) << 32) | Number(4);
                    }
                    else if (size == 0) size = (ulong)(end - start);
                    if (size < (ulong)(input.Position - start) || size > (ulong)(end - start))
                        throw new InvalidDataException(depth == 0 && boxes == 1 && type != "ftyp" ? WrongType : Broken);
                    long next = start + (long)size;
                    if (depth == 0 && type == "ftyp") ReadBrand(next);
                    else if (depth == 0 && type == "mdat") HasData |= next > input.Position;
                    else if (depth == 2 && type == "tkhd" && readSize) TrackSize(next, out width, out height);
                    else if ((depth == 0 && type == "moov") || (depth == 1 && type == "trak")
                        || (depth == 2 && type == "mdia")) video |= ReadBoxes(next, depth + 1);
                    else if (depth == 3 && type == "hdlr")
                    {
                        if (next - input.Position < 12) throw new InvalidDataException(Broken);
                        input.Position += 8;
                        Read(4);
                        video |= FourCC(0) == "vide";
                    }
                    input.Position = next;
                }
                if (depth == 2 && video && Width == 0) { Width = width; Height = height; }
                return video;
            }
        }

        static string Clean(string text, int max)
        {
            if (String.IsNullOrEmpty(text) || max < 1) return "";
            var result = new StringBuilder();
            for (int i = 0; i < text.Length && result.Length < max; i++)
            {
                char ch = text[i];
                if (Char.IsSurrogate(ch))
                {
                    if (!Char.IsSurrogatePair(text, i)) continue;
                    if (result.Length + 2 > max) break;
                    result.Append(ch).Append(text[++i]);
                    continue;
                }
                if ((ch >= '\u202a' && ch <= '\u202e') || (ch >= '\u2066' && ch <= '\u2069')) continue;
                if (Char.IsControl(ch) || Char.IsWhiteSpace(ch) || "<>:\"/\\|?*".IndexOf(ch) >= 0)
                {
                    if (result.Length > 0 && result[result.Length - 1] != ' ') result.Append(' ');
                }
                else result.Append(ch);
            }
            return result.ToString().Trim(' ', '.');
        }

        static bool IsReserved(string name)
        {
            return Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static string Commit(string tempFile, string folder, string title, string id)
        {
            return Publish(tempFile, folder, title, id, ".mp4");
        }

        internal static string CommitMovie(string tempFile, string folder, string title, string id)
        {
            return Publish(tempFile, folder, title, id, ".mov");
        }

        internal static string CommitAlbum(string tempFile, string folder, string title, string id)
        {
            return Publish(tempFile, folder, title, id, ".zip");
        }

        internal static string CommitArticle(string tempFile, string folder, string title, string id)
        {
            return Publish(tempFile, folder, title, id, ".txt");
        }

        static string Publish(string tempFile, string folder, string title, string id, string extension)
        {
            folder = Path.GetFullPath(folder);
            int budget = Math.Min(110, 259 - Path.Combine(folder, extension).Length);
            title = Clean(title, 110);
            if (title.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                title = title.Substring(0, title.Length - extension.Length).TrimEnd(' ', '.');
            string fallback = extension == ".zip" ? "抖音图文" : extension == ".txt" ? "抖音文章" : "抖音视频";
            if (title.Length == 0) title = fallback;
            id = Clean(id, 32);
            if (title == id) id = "";
            for (int n = 1; n <= 9999; n++)
            {
                string suffix = n == 1 ? "" : " (" + n + ")";
                int available = budget - suffix.Length;
                if (available < 4) throw new PathTooLongException("保存路径过长，请选择层级较浅的文件夹。");
                string tag = id.Length > 0 && available >= id.Length + 6 ? "_" + id : "";
                string stem = Clean(title, available - tag.Length);
                if (stem.Length == 0) stem = fallback;
                if (IsReserved(stem)) stem = "_" + Clean(stem, available - tag.Length - 1);
                string path = Path.Combine(folder, stem + tag + suffix + extension);
                try
                {
                    // File.Move fails if another process published the same name first.
                    File.Move(tempFile, path);
                    return path;
                }
                catch (IOException)
                {
                    if (!File.Exists(path) && !Directory.Exists(path)) throw;
                }
            }
            throw new IOException("同名文件过多，请更换保存文件夹。");
        }
    }
}
