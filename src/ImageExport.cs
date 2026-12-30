using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipSave
{
    internal enum ImageChoice { Auto, Jpeg, Png }

    internal static class ImageExport
    {
        const string Failed = "无法转换图片，请检查 Windows 图像解码器，或重新获取作品链接。";
        const long PixelLimit = 64000000;

        // Preserve compatible files byte-for-byte. When the extension changes, the
        // converted file must exist and pass a second, content-based format check.
        internal static string Prepare(string source, string original, string destination, ImageChoice choice,
            CancellationToken token, bool convertStillGif = false)
        {
            token.ThrowIfCancellationRequested();
            if (original == ".jpg" && choice != ImageChoice.Png) return original;
            if (original == ".png" && (choice != ImageChoice.Jpeg || HasAnimationControl(source))) return original;
            // The gallery has already inspected the container. Only single-frame
            // GIFs should take the still-image path in the recommended mode.
            if (original == ".gif" && !convertStillGif) return original;
            string result;
            try
            {
                if (original == ".webp" && AnimatedWebP.IsAnimated(source))
                {
                    AnimatedWebP.ToGif(source, destination, token);
                    result = ".gif";
                }
                else
                {
                    try { result = EncodeStill(source, original, destination, choice, token); }
                    catch (Exception ex)
                    {
                        if (original != ".webp" || !CodecFailure(ex) || File.Exists(destination)) throw;
                        token.ThrowIfCancellationRequested();
                        string ff = Remux.FindTool();
                        if (ff == null) throw new InvalidDataException("无法解码 WebP。请安装 Windows WebP 图像扩展，或使用本机 FFmpeg。");
                        result = DecodeWithFFmpeg(ff, source, destination, choice, token);
                    }
                }
                token.ThrowIfCancellationRequested();
                if (result == original && result == ".png") return result; // Transparent PNG retained in JPEG mode.
                if ((result != ".png" && result != ".jpg" && result != ".gif") ||
                    !File.Exists(destination) || PhotoFormat.Inspect(destination) != result)
                    throw new InvalidDataException(Failed);
                return result;
            }
            catch (Exception ex)
            {
                token.ThrowIfCancellationRequested();
                if (CodecFailure(ex)) throw new InvalidDataException(Failed, ex);
                throw;
            }
        }

        static bool CodecFailure(Exception ex)
        {
            return ex is NotSupportedException || ex is FileFormatException || ex is COMException ||
                ex is ArgumentException || ex is InvalidOperationException;
        }

        // A PNG animation has acTL before the first IDAT. Never flatten it in JPEG mode.
        static bool HasAnimationControl(string source)
        {
            using (var input = File.OpenRead(source))
            using (var reader = new BinaryReader(input))
            {
                input.Position = 8;
                while (input.Length - input.Position >= 12)
                {
                    uint size = (uint)System.Net.IPAddress.NetworkToHostOrder(reader.ReadInt32());
                    uint tag = reader.ReadUInt32();
                    if (tag == 0x4c546361) return true; // acTL
                    if (tag == 0x54414449) return false; // IDAT
                    input.Position += size + 4L;
                }
                throw new InvalidDataException(Failed);
            }
        }

        static bool HasTransparency(BitmapSource picture, CancellationToken token)
        {
            if (picture.Format == PixelFormats.Bgr24 || picture.Format == PixelFormats.Bgr32 ||
                picture.Format == PixelFormats.Rgb24 || picture.Format == PixelFormats.Gray8) return false;
            BitmapSource bgra = picture.Format == PixelFormats.Bgra32 ? picture :
                new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = checked(w * 4);
            int rows = Math.Max(1, Math.Min(64, 1048576 / stride));
            byte[] block = new byte[stride * Math.Min(rows, h)];
            for (int y = 0; y < h; y += rows)
            {
                token.ThrowIfCancellationRequested();
                int n = Math.Min(rows, h - y);
                bgra.CopyPixels(new Int32Rect(0, y, w, n), block, stride, 0);
                for (int i = 3; i < n * stride; i += 4)
                    if (block[i] != 255) return true;
            }
            return false;
        }

        // PNG cannot rely on photo viewers honoring a JPEG orientation tag.
        static BitmapSource Oriented(BitmapFrame frame)
        {
            int direction = 1;
            try
            {
                var metadata = frame.Metadata as BitmapMetadata;
                if (metadata != null) direction = Convert.ToInt32(metadata.GetQuery("/app1/ifd/{ushort=274}"));
            }
            catch (Exception ex) { if (!CodecFailure(ex) && !(ex is FormatException)) throw; }
            if (direction < 2 || direction > 8) return frame;
            var m = Matrix.Identity;
            if (direction == 2 || direction == 5 || direction == 7) m.Scale(-1, 1);
            if (direction == 4) m.Scale(1, -1);
            if (direction == 3) m.Rotate(180);
            if (direction == 5 || direction == 8) m.Rotate(-90);
            if (direction == 6 || direction == 7) m.Rotate(90);
            return new TransformedBitmap(frame, new MatrixTransform(m));
        }

        static string EncodeStill(string source, string original, string destination, ImageChoice choice, CancellationToken token)
        {
            using (var input = File.OpenRead(source))
            {
                var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat |
                    BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
                if (decoder.Frames.Count != 1)
                    throw new InvalidDataException("此图片包含多个画面，已停止转换以免丢失动画。");
                BitmapFrame frame = decoder.Frames[0];
                if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 ||
                    (long)frame.PixelWidth * frame.PixelHeight > PixelLimit || frame.PixelWidth > 65535 || frame.PixelHeight > 65535)
                    throw new InvalidDataException("超出单张图片转换尺寸限制。");
                token.ThrowIfCancellationRequested();
                bool jpeg = choice == ImageChoice.Jpeg && !HasTransparency(frame, token);
                if (!jpeg && original == ".png") return ".png";
                BitmapSource pixels = original == ".jpg" ? Oriented(frame) : frame;
                if (jpeg)
                {
                    if (pixels.Format != PixelFormats.Bgr24)
                        pixels = new FormatConvertedBitmap(pixels, PixelFormats.Bgr24, null, 0);
                }
                else if (pixels.Format != PixelFormats.Bgr24 && pixels.Format != PixelFormats.Rgb24 &&
                    pixels.Format != PixelFormats.Bgra32 && pixels.Format != PixelFormats.Gray8 &&
                    pixels.Format != PixelFormats.Gray16 && pixels.Format != PixelFormats.Rgb48 &&
                    pixels.Format != PixelFormats.Rgba64)
                    pixels = new FormatConvertedBitmap(pixels, PixelFormats.Bgra32, null, 0);
                BitmapEncoder encoder = jpeg ? (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 95 } : new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(pixels, null, null, null));
                token.ThrowIfCancellationRequested();
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    encoder.Save(output);
                return jpeg ? ".jpg" : ".png";
            }
        }

        // Used only for a verified, single-image WebP on systems without the WIC codec.
        internal static string DecodeWithFFmpeg(string ff, string source, string destination, ImageChoice choice, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path = destination + ".png";
            var start = new ProcessStartInfo {
                FileName = ff, WorkingDirectory = Path.GetDirectoryName(ff),
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true,
                Arguments = "-hide_banner -v error -nostdin -xerror -n -protocol_whitelist file -f webp_pipe -max_pixels 64000000 -i \"" +
                    Path.GetFullPath(source) + "\" -map 0:v:0 -frames:v 1 -an -c:v png -f image2 -update 1 \"" + Path.GetFullPath(path) + "\""
            };
            const string error = "无法将 WebP 转为兼容图片，请检查本机图像解码器。";
            if (File.Exists(path)) throw new IOException("临时文件已存在。");
            try
            {
                using (var p = new Process { StartInfo = start })
                {
                    if (!p.Start()) throw new InvalidDataException(error);
                    try
                    {
                        p.ErrorDataReceived += delegate { };
                        p.BeginErrorReadLine();
                        var clock = Stopwatch.StartNew();
                        while (!p.WaitForExit(100))
                        {
                            token.ThrowIfCancellationRequested();
                            if (clock.Elapsed.TotalSeconds > 90) throw new InvalidDataException("转换图片超时。");
                        }
                        p.WaitForExit();
                        token.ThrowIfCancellationRequested();
                        if (p.ExitCode != 0 || !File.Exists(path) || PhotoFormat.Inspect(path) != ".png")
                            throw new InvalidDataException(error);
                    }
                    finally
                    {
                        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } }
                        catch (InvalidOperationException) { }
                    }
                }
                if (choice == ImageChoice.Jpeg && EncodeStill(path, ".png", destination, choice, token) == ".jpg") return ".jpg";
                File.Move(path, destination);
                return ".png";
            }
            catch (Win32Exception) { throw new InvalidDataException(error); }
            finally
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
