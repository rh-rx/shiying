using System;
using System.IO;

namespace ClipSave
{
    internal static class LoginStorageTests
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Login storage: " + reason);
        }

        static void Reject(Action attempt, string reason)
        {
            try { attempt(); }
            catch (UserError) { return; }
            throw new Exception("Login storage should reject " + reason);
        }

        static void Verify(string local)
        {
            var store = new LoginStorage.Store(local);
            var other = new LoginStorage.Store(local);
            string app = Path.Combine(local, "Shiying");
            string root = Path.Combine(app, "DouyinBrowser");
            string chrome = Path.Combine(local, "chrome.exe"), edge = Path.Combine(local, "msedge.exe");
            string destination = Path.Combine(local, "saved");
            string video = Path.Combine(destination, "test.mp4");
            string settings = Path.Combine(app, "folder.txt");
            Directory.CreateDirectory(destination);
            Directory.CreateDirectory(app);
            File.WriteAllText(settings, destination);
            File.WriteAllText(video, "sample");
            Check(store.Acquire(new[] { chrome }, true) == null && !Directory.Exists(root), "no creation for quality check");
            Check(!store.Clear(), "empty state");
            Reject(delegate { using (store.Acquire(new[] { Path.Combine(local, "other.exe") })) { } }, "other browser");

            string used;
            using (var profile = store.Acquire(new[] { edge }))
            {
                used = profile.Folder;
                Check(used == Path.Combine(root, "Edge") && profile.BrowserPath == edge, "Edge folder");
                Directory.CreateDirectory(Path.Combine(used, "Example"));
                File.WriteAllText(Path.Combine(used, "Example", "sample.txt"), "example");
                Reject(delegate { using (other.Acquire(new[] { chrome })) { } }, "second writer");
                Reject(delegate { other.Clear(); }, "clearing active session");
            }

            using (var profile = other.Acquire(new[] { chrome, edge }))
            {
                Check(profile.Folder == used && profile.BrowserPath == edge, "reuse previously selected browser");
                Check(File.Exists(Path.Combine(used, "Example", "sample.txt")), "persist after close");
            }
            using (var profile = other.Acquire(new[] { chrome, edge }, true))
                Check(profile != null && profile.Folder == used, "review reuses dedicated browser");
            Check(store.Acquire(new[] { chrome }, true) == null && !Directory.Exists(Path.Combine(root,"Chrome")),
                "review skips missing browser");
            string second = Path.Combine(root, "Chrome");
            Directory.CreateDirectory(second);
            string unknown = Path.Combine(second, "not-managed.txt");
            File.WriteAllText(unknown, "preserve");
            Reject(delegate { using (store.Acquire(new[] { chrome })) { } }, "unmarked folder");
            Reject(delegate { store.Clear(); }, "unmarked folder during clear");
            Check(File.Exists(unknown) && Directory.Exists(used), "preflight before deletion");
            File.Delete(unknown);
            Directory.Delete(second);

            using (var profile = store.Acquire(new[] { chrome }))
                Check(profile.Folder == second && profile.Folder != used, "isolated fallback");
            string keep = Path.Combine(root, "unrelated");
            Directory.CreateDirectory(keep);
            Check(other.Clear() && !store.Clear(), "explicit clear can be repeated");
            Check(!Directory.Exists(used) && !Directory.Exists(second), "both stores removed");
            Check(Directory.Exists(keep) && File.ReadAllText(settings) == destination &&
                File.ReadAllText(video) == "sample", "preserve unrelated data and saved files");
            using (var profile = store.Acquire(new[] { edge }))
                Check(!Directory.Exists(Path.Combine(profile.Folder, "Example")), "fresh after clear");
            Check(store.Clear(), "last cleanup");
        }

        public static int Main()
        {
            string parent = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            string name = "offline-login-" + Guid.NewGuid().ToString("N");
            string local = Path.GetFullPath(Path.Combine(parent, name));
            if (Directory.Exists(local)) throw new IOException("Test directory already exists");
            Directory.CreateDirectory(local);
            try
            {
                Verify(local);
                Console.WriteLine("Passed: login directory reuse, locking, ownership checks and isolated clearing");
                return 0;
            }
            catch (Exception e) { Console.WriteLine(e); return 1; }
            finally
            {
                if (Directory.Exists(local) &&
                    String.Equals(Path.GetDirectoryName(local), parent.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(local) == name && (File.GetAttributes(local) & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(local, true);
            }
        }
    }
}
