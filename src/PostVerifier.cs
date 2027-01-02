using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace ClipSave
{
    // No saved login is needed to check the public share record. Only
    // metadata is read here. Never call Save or follow media URLs.
    internal static class PostVerifier
    {
        internal static void Verify(IList<ProfilePost> posts, Action<int,int> progress, CancellationToken token)
        {
            Verify(posts, progress, token, new Transport(), 450);
        }

        internal static void Verify(IList<ProfilePost> posts, Action<int,int> progress, CancellationToken token,
            ITransport transport, int delay)
        {
            token.ThrowIfCancellationRequested();
            var groups = posts.Where(p => p != null && !p.Confirmed &&
                Regex.IsMatch(p.Id ?? "", @"\A[0-9]{15,21}\z")).GroupBy(p => p.Id).ToList();
            var reader = new Downloader(transport, null, token);
            int completed = 0, errors = 0;
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                if (completed > 0 && delay > 0 && token.WaitHandle.WaitOne(delay)) token.ThrowIfCancellationRequested();
                try
                {
                    // A desktop album list already supplies a minimum slide
                    // count. Check the actual slides without relying on a
                    // second, often incomplete mobile preview.
                    int images=group.Where(p=>p.IsGallery).Select(p=>p.PreviewImages).DefaultIfEmpty(0).Max();
                    ProfilePost found = images>0 ? reader.CheckSlides(group.Key,images) : reader.CheckType(group.Key);
                    token.ThrowIfCancellationRequested();
                    if (found != null) foreach (var post in group) post.MergeKind(found);
                    errors = 0;
                }
                catch (VerificationPaused) { throw; }
                catch (WebException) { ++errors; }
                catch (IOException) { ++errors; }
                catch (UserError) { ++errors; }
                token.ThrowIfCancellationRequested();
                if (errors >= 3) throw new UserError("连续读取作品详情失败，已暂停核验，请稍后重试。");
                ++completed;
                if (progress != null) progress(completed, groups.Count);
            }
        }
    }

    internal sealed class VerificationPaused : UserError
    {
        internal VerificationPaused() : base("平台暂未允许继续读取作品详情，已保留核验结果。") { }
    }

    internal sealed partial class Downloader
    {
        internal ProfilePost CheckSlides(string id, int minimum)
        {
            if (!Regex.IsMatch(id ?? "", @"\A[0-9]{15,21}\z")) return null;
            var provider = network as IPublicGallery;
            var full = network is Transport ? PublicProfile.InspectSlides(id,token,false) :
                provider == null ? null : provider.ReadGallery(id, token);
            token.ThrowIfCancellationRequested();
            if (full == null || full.Unavailable || !full.IsGallery || full.MatchedPost == null ||
                full.Photos.Count == 0) return null;
            bool confirmed;
            var kind=ProfileData.Classify(full.MatchedPost,out confirmed);
            if (kind!=PostKind.Gallery && kind!=PostKind.LivePhoto) return null;
            if (full.Photos.Any(p=>p.Motion.Count>0))
            {
                kind=PostKind.LivePhoto;
                confirmed=true;
            }
            else if (kind==PostKind.Gallery)
                confirmed=full.Photos.Count>=minimum &&
                    full.Photos.All(p=>!p.Restricted && !p.MotionRestricted && p.Images.Count>0);
            return new ProfilePost{Id=id,Kind=kind,Confirmed=confirmed,HasImages=true,PreviewImages=full.Photos.Count};
        }

        internal ProfilePost CheckType(string id)
        {
            if (!Regex.IsMatch(id ?? "", @"\A[0-9]{15,21}\z")) return null;
            var page = new Uri("https://www.iesdouyin.com/share/video/" + id + "/");
            var info = PageParser.Parse(GetDocument(page, id, true), id);
            if (info.Unavailable || info.MatchedPost == null) return null;
            bool confirmed;
            var kind = ProfileData.Classify(info.MatchedPost, out confirmed);
            // The parser may have found a playable stream in a second record
            // for this same work even when the first record only says "text".
            if (kind == PostKind.Text && info.Urls.Count > 0) kind = PostKind.Video;
            if (kind == PostKind.Gallery || (kind == PostKind.LivePhoto && !confirmed))
            {
                if (info.Photos.Any(p => p.Motion.Count > 0))
                    return new ProfilePost { Id=id, Kind=PostKind.LivePhoto, Confirmed=true };
                // Mobile sometimes reports only the still previews. Check the
                // actual desktop slides before confirming a still-only album.
                var found=CheckSlides(id,info.Photos.Count);
                if (found!=null) return found;
                confirmed = false;
            }
            return new ProfilePost { Id=id, Kind=kind, Confirmed=confirmed, HasImages=info.Photos.Count > 0 };
        }
    }
}
