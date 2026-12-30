using System;
using System.IO;
using System.Linq;
using System.Text;
using ClipSave;

internal static class PhotoFormatTests
{
    static int checks;
    static string path;
    static byte[] Cat(params byte[][] parts) { return parts.SelectMany(x => x).ToArray(); }
    static byte[] A(string text) { return Encoding.ASCII.GetBytes(text); }
    static byte[] Hex(string hex)
    {
        hex = hex.Replace(" ", "");
        return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
    }
    static byte[] Box(string type, params byte[][] parts)
    {
        var body = Cat(parts);
        return Cat(BitConverter.GetBytes(body.Length + 8).Reverse().ToArray(), A(type), body);
    }
    static byte[] Riff(string type, params byte[][] parts)
    {
        var body = Cat(parts);
        return Cat(A(type), BitConverter.GetBytes(body.Length), body, new byte[body.Length % 2]);
    }
    static void Check(string name, byte[] content, string want = null)
    {
        File.WriteAllBytes(path, content);
        string actual;
        try { actual = PhotoFormat.Inspect(path); }
        catch (InvalidDataException) { actual = null; }
        if (want != actual || !File.ReadAllBytes(path).SequenceEqual(content))
            throw new Exception("Failed: " + name + " expected " + want + " got " + actual);
        checks++;
    }
    static void Pair(string name, string ext, byte[] bytes)
    {
        Check(name, bytes, ext);
        Check("truncated " + name, bytes.Take(bytes.Length - 1).ToArray());
        Size(bytes.Take(bytes.Length - 1).ToArray(), 0, 0);
    }
    static void Size(byte[] bytes, int expectedWidth, int expectedHeight)
    {
        File.WriteAllBytes(path, bytes);
        int width, height;
        bool known = PhotoFormat.TryDimensions(path, out width, out height);
        if (known != (expectedWidth > 0) || width != expectedWidth || height != expectedHeight)
            throw new Exception("Failed dimensions " + width + "x" + height + " expected " + expectedWidth + "x" + expectedHeight);
        checks++;
    }
    static void Main()
    {
        path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "image-" + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            Check("empty", new byte[0]);
            Check("html", A("<html>access denied</html>"));
            Check("json", A("{\"error\":\"Not authorized\"}"));
            var frame = Hex("FFD8 FFE0 0004 FFD9 FFC0 000B 08 0001 0001 01 011100");
            var scan = Hex("FFDA 0008 01 0100 00 3F 00");
            var jpeg = Cat(frame, scan, Hex("11 FF00 01 FFD0 1234 FFD9"));
            Pair("jpeg", ".jpg", jpeg);
            Check("jpeg missing scan", Cat(frame, Hex("FFD9")));
            Check("jpeg damaged segment", Cat(Hex("FFD8 FFE1 FFFF"), jpeg));
            Check("jpeg empty scan", Cat(frame, scan, Hex("FFD9")));
            var progressive = (byte[])frame.Clone();
            progressive[9] = 0xc2;
            Pair("multi-scan", ".jpg", Cat(progressive, scan, Hex("11"), scan, Hex("12 FFD9")));
            var movie = Cat(Box("ftyp", A("isom"), new byte[4], A("mp42")), Box("moov"), Box("mdat", new byte[12]));
            Check("motion photo retains original video", Cat(jpeg, movie), ".jpg");
            Size(Cat(frame.Take(13).ToArray(), Hex("0780 0438"), frame.Skip(17).ToArray(), scan, Hex("11 FFD9"), movie), 1080, 1920);
            Check("MP4", movie);
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            Pair("png", ".png", png);
            Size(png, 1, 1);
            Check("png missing pixels", Cat(png.Take(33).ToArray(), png.Skip(png.Length - 12).ToArray()));
            var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==");
            Pair("gif", ".gif", gif);
            Size(Cat(gif.Take(6).ToArray(), Hex("2001 E001"), gif.Skip(10).ToArray()), 288, 480);
            Pair("animated gif", ".gif", Cat(gif.Take(gif.Length - 1).ToArray(), Hex("21F904000A000000"), gif.Skip(19).ToArray()));
            Check("gif invalid length", Cat(gif.Take(30).ToArray(), Hex("FF00 3B")));
            var vp8l = Riff("VP8L", Hex("2F00000000 07D0FFFE F7BFFF81 8800"));
            var vp8 = Riff("VP8 ", Hex("3001009D012A01000100 01402625A400037000FEFBFD5000"));
            Pair("webp lossless", ".webp", Riff("RIFF", A("WEBP"), vp8l));
            Pair("webp lossy", ".webp", Riff("RIFF", A("WEBP"), vp8));
            Size(Riff("RIFF", A("WEBP"), Riff("VP8 ", Hex("3001009D012AD042C08300"))), 720, 960);
            Size(Riff("RIFF", A("WEBP"), Riff("VP8L", Hex("2F"), BitConverter.GetBytes(1919 | (1079 << 14) | (1 << 28)), Hex("00"))), 1920, 1080);
            var anim = Cat(Riff("VP8X", Hex("02"), new byte[9]), Riff("ANIM", new byte[6]));
            Pair("animated webp", ".webp", Riff("RIFF", A("WEBP"), anim, Riff("ANMF", new byte[16], vp8l)));
            Size(Riff("RIFF", A("WEBP"), Riff("VP8X", Hex("02000000 370400 7F0700")),
                Riff("ANIM", new byte[6]), Riff("ANMF", new byte[16], vp8l)), 1080, 1920);
            Check("webp without frame", Riff("RIFF", A("WEBP"), anim));
            Check("webp fake", Riff("RIFF", A("WEBP"), Riff("VP8L", new byte[24])));
            Check("wav", Riff("RIFF", A("WAVE"), vp8));
            var meta = Box("meta", new byte[4], Box("hdlr", new byte[8], A("pict"), new byte[13]),
                Box("pitm", new byte[4], Hex("0001")), Box("iloc", new byte[10]));
            var data = Box("mdat", new byte[15]);
            var ftyp = Box("ftyp", A("avif"), new byte[4], A("mif1"));
            Pair("avif", ".avif", Cat(ftyp, meta, data));
            Pair("heic", ".heic", Cat(Box("ftyp", A("mif1"), new byte[4], A("heic")), meta, data));
            Pair("heif", ".heif", Cat(Box("ftyp", A("mif1"), new byte[4]), meta, data));
            Size(Cat(ftyp, meta, data), 0, 0);
            var properties = Box("ipco", Box("ispe", Hex("00000000 00000040 00000040")),
                Box("ispe", Hex("00000000 00000780 00000438")), Box("irot", Hex("03")));
            var assoc = Box("ipma", Hex("00000000 00000002 0002 01 01 0001 02 82 03"));
            var rotated = Cat(ftyp, Box("meta", meta.Skip(8).ToArray(), Box("iprp", properties, assoc)), data);
            Size(rotated, 1080, 1920);
            long end;
            if (PhotoFormat.Inspect(path, out end) != ".avif" || end != rotated.Length) throw new Exception("AVIF end");
            var wide = Box("ipma", Hex("01000001 00000001 00000001 01 8002"));
            Size(Cat(ftyp, Box("meta", meta.Skip(8).ToArray(), Box("iprp", wide, properties)), data), 1920, 1080);
            var broken = Cat(ftyp, Box("meta", meta.Skip(8).ToArray(), Box("iprp", properties, Box("ipma", Hex("00000000 FFFFFFFF")))), data);
            Check("damaged optional properties", broken, ".avif");
            Size(broken, 0, 0);
            Check("missing picture metadata", Cat(ftyp, data));
            Check("ISO with no data", Cat(ftyp, meta));
            Check("not photo brand", Cat(Box("ftyp", A("mp42"), new byte[4]), meta, data));
            Check("overflow", Cat(ftyp, meta, Hex("00000001"), A("mdat"), Hex("FFFFFFFFFFFFFFFF")));
            Console.WriteLine("Passed: " + checks + " photo checks");
        }
        finally { File.Delete(path); }
    }
}
