using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipSave;

internal static class AnimatedWebPTests
{
    static int count;
    static string input, output;
    // Synthetic 4x3 VP8L images. Each has one constant symbol per color channel.
    const string Red = "UklGRhYAAABXRUJQVlA4TAoAAAAvA4AAAIj+R/8D";
    const string Green50 = "UklGRhYAAABXRUJQVlA4TAoAAAAvA4AAEOh/RAED";
    const string Blue = "UklGRhYAAABXRUJQVlA4TAoAAAAvA4AAAIjof/8D";
    const string Clear = "UklGRhQAAABXRUJQVlA4TAgAAAAvA4AAEIiICA==";

    static byte[] Cat(params byte[][] parts) { return parts.SelectMany(x => x).ToArray(); }
    static byte[] Text(string s) { return Encoding.ASCII.GetBytes(s); }
    static byte[] U24(int n) { return BitConverter.GetBytes(n).Take(3).ToArray(); }
    static byte[] Chunk(string tag, params byte[][] parts)
    {
        var body = Cat(parts);
        return Cat(Text(tag), BitConverter.GetBytes(body.Length), body, new byte[body.Length & 1]);
    }
    static byte[] Frame(string payload, int x, int y, int ms, byte flags)
    {
        return Chunk("ANMF", U24(x / 2), U24(y / 2), U24(3), U24(2), U24(ms), new[] { flags },
            Convert.FromBase64String(payload).Skip(12).ToArray());
    }
    static byte[] Lossy(bool separateAlpha)
    {
        // A 1x1 solid gray VP8 keyframe and optional uncompressed ALPH plane.
        var vp8 = Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA");
        return Chunk("ANMF", U24(1), U24(1), U24(0), U24(0), U24(40), new byte[] { 2 },
            separateAlpha ? Chunk("ALPH", new byte[] { 0, 0 }) : new byte[0], vp8.Skip(12).ToArray());
    }
    static byte[] Movie(ushort loops, params byte[][] frames)
    {
        return Chunk("RIFF", Text("WEBP"), Chunk("VP8X", BitConverter.GetBytes(18), U24(5), U24(4)),
            Chunk("ANIM", new byte[4], BitConverter.GetBytes(loops)), Cat(frames));
    }
    static void Assert(bool ok, string desc)
    {
        if (!ok) throw new Exception("Failed: " + desc);
        count++;
    }
    static void Bad(string desc, byte[] data)
    {
        File.WriteAllBytes(input, data);
        bool failed = false;
        try { AnimatedWebP.ToGif(input, output, CancellationToken.None); }
        catch (InvalidDataException) { failed = true; }
        Assert(failed && !File.Exists(output), desc);
    }
    static byte[] Pixels(BitmapFrame frame)
    {
        var formatted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var buffer = new byte[6 * 5 * 4];
        formatted.CopyPixels(buffer, 6 * 4, 0);
        return buffer;
    }
    static void Pixel(byte[] p, int x, int y, int r, int g, int b, int a, string desc)
    {
        int start = (y * 6 + x) * 4;
        bool ok = p[start + 3] == a && (a == 0 || (Math.Abs(p[start] - b) < 5 &&
            Math.Abs(p[start + 1] - g) < 5 && Math.Abs(p[start + 2] - r) < 5));
        Assert(ok, desc + " BGRA=" + BitConverter.ToString(p, start, 4));
    }
    static void Inspect(byte[] gif, int loops, int[] delays)
    {
        int app = Encoding.ASCII.GetString(gif).IndexOf("NETSCAPE2.0", StringComparison.Ordinal);
        Assert(loops == 1 ? app < 0 : app > 0 && BitConverter.ToUInt16(gif, app + 13) == Math.Max(0, loops - 1), "loops " + loops);
        using (var ms = new MemoryStream(gif))
        {
            var decoder = new GifBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert(decoder.Frames.Count == delays.Length, "frame count");
            for (int i = 0; i < delays.Length; i++)
            {
                var frame = decoder.Frames[i];
                Assert(frame.PixelWidth == 6 && frame.PixelHeight == 5, "canvas");
                var meta = (BitmapMetadata)frame.Metadata;
                Assert(Convert.ToInt32(meta.GetQuery("/grctlext/Delay")) == delays[i], "frame delay " + i);
                Assert(Convert.ToInt32(meta.GetQuery("/grctlext/Disposal")) == 2, "full frame disposal");
            }
            if (delays.Length != 4) return;
            var a = Pixels(decoder.Frames[0]);
            Pixel(a, 0, 0, 255, 0, 0, 255, "first red");
            Pixel(a, 5, 4, 0, 0, 0, 0, "outside transparent");
            var b = Pixels(decoder.Frames[1]);
            Pixel(b, 0, 0, 255, 0, 0, 255, "carry previous pixels");
            Pixel(b, 3, 0, 127, 128, 0, 255, "source over blend");
            var c = Pixels(decoder.Frames[2]);
            Pixel(c, 0, 0, 255, 0, 0, 255, "disposal leaves neighboring area");
            Pixel(c, 3, 0, 0, 0, 0, 0, "dispose fragment");
            Pixel(c, 5, 4, 0, 0, 255, 255, "offset blue");
            var d = Pixels(decoder.Frames[3]);
            Pixel(d, 0, 0, 0, 0, 0, 0, "replace transparent");
            Pixel(d, 5, 4, 0, 0, 255, 255, "fourth retains blue");
        }
    }
    static byte[] ConvertGif(byte[] raw)
    {
        File.WriteAllBytes(input, raw);
        Assert(AnimatedWebP.IsAnimated(input), "animated detection");
        AnimatedWebP.ToGif(input, output, CancellationToken.None);
        Assert(raw.SequenceEqual(File.ReadAllBytes(input)), "input unchanged");
        var bytes = File.ReadAllBytes(output);
        File.Delete(output);
        return bytes;
    }
    public static int Main()
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "anim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        input = Path.Combine(folder, "input.part");
        output = Path.Combine(folder, "output.part");
        try
        {
            var a = Frame(Red, 0, 0, 50, 2);
            var b = Frame(Green50, 2, 0, 120, 1);
            var c = Frame(Blue, 2, 2, 80, 2);
            var d = Frame(Clear, 0, 0, 100, 2);
            byte[] movie = Movie(0, a, b, c, d);
            Inspect(ConvertGif(movie), 0, new[] { 5, 12, 8, 10 });
            Inspect(ConvertGif(Movie(1, a, c)), 1, new[] { 5, 8 });
            Inspect(ConvertGif(Movie(3, a, c)), 3, new[] { 5, 8 });
            Inspect(ConvertGif(Movie(0, Frame(Red, 0, 0, 25, 2), Frame(Blue, 0, 0, 25, 2))), 0, new[] { 3, 2 });
            var lossy = ConvertGif(Movie(0, Lossy(false), Lossy(true)));
            Inspect(lossy, 0, new[] { 4, 4 });
            using (var ms = new MemoryStream(lossy))
            {
                var gif = new GifBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Pixel(Pixels(gif.Frames[0]), 2, 2, 130, 130, 130, 255, "VP8 gray pixel");
                Pixel(Pixels(gif.Frames[1]), 2, 2, 0, 0, 0, 0, "VP8 with separate ALPH");
            }
            Bad("truncated animation", movie.Take(movie.Length - 1).ToArray());
            Bad("only one frame", Movie(0, a));
            Bad("frame outside canvas", Movie(0, a, Frame(Blue, 4, 0, 80, 0)));
            var oversized = (byte[])movie.Clone();
            oversized[26] = 128;
            Bad("oversized canvas", oversized);
            var wrong = (byte[])b.Clone();
            wrong[14] = 2;
            Bad("mismatched codec dimensions", Movie(0, a, wrong));
            var corrupt = (byte[])b.Clone();
            for (int i = 37; i < corrupt.Length; i++) corrupt[i] = 0;
            Bad("later frame decode failed", Movie(0, a, corrupt));
            Bad("static WebP", Convert.FromBase64String(Red));
            Assert(!AnimatedWebP.IsAnimated(input), "static detection");
            File.WriteAllBytes(input, movie);
            bool cancelled = false;
            try { AnimatedWebP.ToGif(input, output, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Assert(cancelled && !File.Exists(output), "cancel");
            File.WriteAllText(output, "keep");
            bool denied = false;
            try { AnimatedWebP.ToGif(input, output, CancellationToken.None); }
            catch (InvalidDataException) { denied = true; }
            Assert(denied && File.ReadAllText(output) == "keep", "do not overwrite");
            Console.WriteLine("Passed: " + count + " animated WebP checks");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.ToString()); return 1; }
        finally
        {
            File.Delete(input);
            File.Delete(output);
            Directory.Delete(folder);
        }
    }
}
