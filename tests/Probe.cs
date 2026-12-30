using System;
using System.Net;
using System.Threading;

namespace ClipSave
{
    class Probe
    {
        public static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var net = new Transport();
            string id;
            var downloader = new Downloader(net, p => Console.WriteLine(p.Message), CancellationToken.None);
            try
            {
                var info = downloader.Lookup(args[0], out id);
                if (info.IsGallery)
                {
                    Console.WriteLine("ID={0}  title={1}  photos={2}  motion={3}", id, info.Title,
                        info.Photos.Count, info.Photos.FindAll(p => p.Motion.Count > 0).Count);
                    return info.Photos.Count > 0 ? 0 : 1;
                }
                Console.WriteLine("ID={0}  title={1}  sources={2}", id, info.Title, info.Urls.Count);
                if (info.Urls.Count == 0) return 1;
                var uri = new Uri(info.Urls[0]);
                for (int i = 0; i < 6; i++)
                {
                    using (var reply = net.Request(uri, true, "HEAD", CancellationToken.None))
                    {
                        Console.WriteLine("{0} HEAD {1} {2} {3}", uri.Host, reply.Status, reply.ContentType, reply.Length);
                        if (reply.Redirect)
                        {
                            var next = new Uri(uri, reply.Location);
                            Console.WriteLine("Redirect: {0} {1} {2}", next.Scheme, next.Host, next.Port);
                            uri = Links.Safe(next, true);
                        }
                        else return reply.Status == 200 && (reply.ContentType.Contains("video/mp4") ||
                            reply.ContentType.Contains("video/quicktime")) && reply.Length > 0 ? 0 : 1;
                    }
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            return 1;
        }
    }
}
