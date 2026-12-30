using System;
using System.IO;
using System.Linq;
using System.Text;
using ClipSave;

internal static class Mp4Tests
{
    static int count;
    static string folder, scratch;
    static byte[] Ascii(string value) { return Encoding.ASCII.GetBytes(value); }
    static byte[] Cat(params byte[][] parts) { return parts.SelectMany(x => x).ToArray(); }
    static byte[] Big(int number)
    {
        var bytes = BitConverter.GetBytes(number);
        if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
        return bytes;
    }
    static byte[] Box(string tag, params byte[][] contents)
    {
        byte[] body = Cat(contents);
        return Cat(Big(body.Length + 8), Ascii(tag), body);
    }
    static byte[] Track(string type)
    {
        return Box("trak", Box("mdia", Box("hdlr", new byte[8], Ascii(type), new byte[12])));
    }
    static byte[] SizedTrack(string type, int version, int turns, int width, int height)
    {
        int a = new[] { 65536, 0, -65536, 0 }[turns];
        int b = new[] { 0, 65536, 0, -65536 }[turns];
        byte[] tkhd = Box("tkhd", Big(version << 24), new byte[version == 1 ? 48 : 36],
            Big(a), Big(b), Big(0), Big(-b), Big(a), Big(0), Big(0), Big(0), Big(1 << 30),
            Big(width << 16), Big(height << 16));
        byte[] mdia = Box("mdia", Box("hdlr", new byte[8], Ascii(type), new byte[12]));
        return turns == 3 ? Box("trak", mdia, tkhd) : Box("trak", tkhd, mdia);
    }
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("Failed " + name);
        count++;
    }
    static void Test(string name, bool expected, params byte[][] content)
    {
        File.WriteAllBytes(scratch, Cat(content));
        try { Mp4.Validate(scratch); Check(expected, name); }
        catch (InvalidDataException ex) { Check(!expected && ex.Message.Length > 0, name); }
    }
    static string Save(string title, string id)
    {
        File.WriteAllText(scratch, "test");
        var path = Mp4.Commit(scratch, folder, title, id);
        Check(Path.GetDirectoryName(path) == folder && Path.GetExtension(path) == ".mp4"
            && path.Length < 260 && File.Exists(path) && !File.Exists(scratch), "Save " + title);
        return Path.GetFileName(path);
    }
    public static void Main(string[] args)
    {
        folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mp4-" + Guid.NewGuid().ToString("N"));
        scratch = Path.Combine(folder, "video.part");
        Directory.CreateDirectory(folder);
        try
        {
            var ftyp = Box("ftyp", Ascii("isom"), Big(0), Ascii("mp42"));
            var moov = Box("moov", Track("soun"), Track("vide"));
            var mdat = Box("mdat", new byte[20]);
            var extended = Cat(Big(1), Ascii("mdat"), Big(0), Big(36), new byte[20]);
            Test("ordinary", true, ftyp, moov, mdat);
            Check(Mp4.Resolution(scratch) == "", "missing tkhd");
            int width, height;
            Check(!Mp4.TryDimensions(scratch, out width, out height) && width == 0 && height == 0, "missing dimensions");
            Check(Mp4.Resolution(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sample.mp4")) == "160×288", "sample size");
            for (int turn = 0; turn < 4; turn++)
            {
                var tracks = Box("moov", SizedTrack("soun", 0, 0, 320, 240), SizedTrack("vide", turn % 2, turn, 1920, 1080));
                Test("sized track " + turn, true, ftyp, tracks, mdat);
                Check(Mp4.Resolution(scratch) == (turn % 2 == 0 ? "1920×1080" : "1080×1920"), "turn " + turn);
                Check(Mp4.TryDimensions(scratch, out width, out height) && width == (turn % 2 == 0 ? 1920 : 1080)
                    && height == (turn % 2 == 0 ? 1080 : 1920), "numeric dimensions " + turn);
            }
            Test("sized QuickTime", false, Box("ftyp", Ascii("qt  "), Big(0)), Box("moov", SizedTrack("vide", 1, 3, 960, 720)), mdat);
            Check(Mp4.TryDimensions(scratch, out width, out height) && width == 720 && height == 960, "rotation in MOV");
            Test("unknown header version", true, ftyp, Box("moov", SizedTrack("vide", 2, 0, 620, 450)), mdat);
            Check(Mp4.Resolution(scratch) == "", "unknown header version size");
            Test("zero dimension", true, ftyp, Box("moov", SizedTrack("vide", 0, 0, 0, 1080)), mdat);
            Check(Mp4.Resolution(scratch) == "", "zero width");
            Test("mdat first", true, ftyp, mdat, moov);
            Test("extended", true, ftyp, extended, moov);
            Test("size 0", true, ftyp, moov, Big(0), Ascii("mdat"), new byte[4]);
            Test("compatible", true, Box("ftyp", Ascii("test"), Big(0), Ascii("mp42")), moov, mdat);
            Test("quicktime", false, Box("ftyp", Ascii("qt  "), Big(0)), moov, mdat);
            Test("no ftyp", false, moov, mdat);
            Test("audio", false, ftyp, Box("moov", Track("soun")), mdat);
            Test("no moov", false, ftyp, mdat);
            Test("fake handler", false, ftyp, Box("moov", Box("hdlr", new byte[8], Ascii("vide"))), mdat);
            Test("empty mdat", false, ftyp, moov, Box("mdat"));
            Test("truncated mdat", false, ftyp, moov, mdat.Take(10).ToArray());
            Test("oversized child", false, ftyp, moov, mdat, Box("moov", Big(9), Ascii("trak")));
            Test("invalid size", false, ftyp, moov, mdat, Big(3), Ascii("mdat"));
            Test("huge size", false, ftyp, moov, Big(1), Ascii("mdat"), Big(-1), Big(-1));
            Test("truncated large", false, ftyp, moov, Big(1), Ascii("mdat"));
            Test("empty", false, new byte[0]);
            Test("webpage", false, Ascii("<html><body>not a video</body></html>"));
            Check(Mp4.Resolution(scratch) == "", "malformed input size");
            Check(Mp4.Resolution(Path.Combine(folder, "absent.mp4")) == "", "missing file size");
            Check(Save("雨后.mp4", "123") == "雨后_123.mp4", "extension");
            File.WriteAllText(Path.Combine(folder, "雨后_123.mp4"), "keep");
            Check(Save("雨后", "123") == "雨后_123 (2).mp4", "duplicate");
            Check(File.ReadAllText(Path.Combine(folder, "雨后_123.mp4")) == "keep", "no overwrite");
            Check(Save(null, null) == "抖音视频.mp4", "default");
            Check(Save("CON.test", null) == "_CON.test.mp4", "device");
            Check(Save("LPT1", null) == "_LPT1.mp4", "device with number");
            Check(Save("A\u202eBC", "4") == "ABC_4.mp4", "bidi");
            Check(Save(new string('a',109) + "😄", null) == new string('a',109) + ".mp4", "emoji chop");
            Save("../..\\..//D:\\danger?*<:|\"", "..\\..\\x");
            Save(new string('好', 300), "123");
            foreach (string sample in args) { Mp4.Validate(sample); count++; }
            Console.WriteLine("Passed: " + count);
        }
        finally
        {
            foreach (var f in Directory.GetFiles(folder)) File.Delete(f);
            Directory.Delete(folder);
        }
    }
}
