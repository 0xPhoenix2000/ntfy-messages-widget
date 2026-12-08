using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace NtfyWidget;

// Turns an attachment (image or video) into a small JPEG preview, embedded in the card as a
// data: URI. The Widgets board then never fetches anything itself, logins keep working, and
// the card stays small. Videos get their first frame (from the Windows thumbnail handler)
// with a play symbol; the widget can't play video itself.
static class Media
{
    const int Width = 360;                         // preview width in pixels
    const long MaxImageBytes = 30L * 1024 * 1024;  // don't download anything bigger
    const long MaxVideoBytes = 80L * 1024 * 1024;

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    static readonly ConcurrentDictionary<string, string> Memory = new();   // url -> data URI ("" = failed)
    static readonly ConcurrentDictionary<string, Task> Pending = new();

    static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NtfyWidget", "thumbs");

    // Returns the preview if it is ready, otherwise null (and starts making it in the background;
    // onReady is called once it exists, so the widget can be refreshed).
    public static string? Preview(string url, string kind, Settings s, Action onReady)
    {
        if (Memory.TryGetValue(url, out var done)) return done == "" ? null : done;
        var file = Path.Combine(Dir, Hash(url) + ".jpg");
        if (File.Exists(file))
        {
            var uri = "data:image/jpeg;base64," + Convert.ToBase64String(File.ReadAllBytes(file));
            Memory[url] = uri;
            return uri;
        }
        Pending.GetOrAdd(url, u => Task.Run(async () =>
        {
            try
            {
                var jpg = await MakeAsync(u, kind, s);
                Directory.CreateDirectory(Dir);
                File.WriteAllBytes(file, jpg);
                Memory[u] = "data:image/jpeg;base64," + Convert.ToBase64String(jpg);
            }
            catch (Exception ex)
            {
                Memory[u] = "";
                Log.Write($"preview failed for {u}: {ex.Message}");
            }
            finally { Pending.TryRemove(u, out _); }
            onReady();
        }));
        return null;
    }

    // Removes previews nobody has needed for a week.
    public static void Prune()
    {
        try
        {
            foreach (var f in Directory.Exists(Dir) ? Directory.GetFiles(Dir) : Array.Empty<string>())
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) File.Delete(f);
        }
        catch { }
    }

    static async Task<byte[]> MakeAsync(string url, string kind, Settings s)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        // Send the ntfy login only to the ntfy server itself, never to other sites.
        if (NtfyClient.TryParseServerUrl(s.ServerUrl, out var baseUrl, out _) &&
            string.Equals(new Uri(url).Host, new Uri(baseUrl).Host, StringComparison.OrdinalIgnoreCase))
        {
            if (s.Auth == AuthMode.Token)
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Secret.Trim());
            else if (s.Auth == AuthMode.Password)
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(s.Username.Trim() + ":" + s.Secret)));
        }
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        long max = kind == "video" ? MaxVideoBytes : MaxImageBytes;
        if (resp.Content.Headers.ContentLength > max) throw new Exception("too big to preview");

        var tmp = Path.Combine(Path.GetTempPath(), "ntfywidget-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync())
            await using (var dst = File.Create(tmp))
            {
                var buf = new byte[1 << 16];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    total += n;
                    if (total > max) throw new Exception("too big to preview");
                    await dst.WriteAsync(buf.AsMemory(0, n));
                }
            }
            var ext = Sniff(tmp) ?? throw new Exception("not an image or video");
            File.Move(tmp, tmp + ext);
            tmp += ext;
            bool video = ext is ".mp4" or ".mov" or ".webm" or ".mkv";

            Bitmap? frame = null;
            if (!video)
            {
                try { using var img = Image.FromFile(tmp); frame = new Bitmap(img); }   // jpg, png, gif, bmp
                catch { frame = null; }
            }
            if (video)
            {
                try { frame = await VideoFrameAsync(tmp); }
                catch (Exception ex) { Log.Write("video frame: " + ex.Message); }
            }
            frame ??= await ShellThumbnailAsync(tmp, video);   // webp, avif, heic; videos as a last resort
            using (frame)
                return Encode(frame, video);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    // A frame a little way into the video (the very first one is often black or a fade).
    static async Task<Bitmap> VideoFrameAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        var clip = await MediaClip.CreateFromFileAsync(file);
        var comp = new MediaComposition();
        comp.Clips.Add(clip);
        var len = clip.OriginalDuration;
        var at = TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(2).Ticks, len.Ticks / 3));
        var props = clip.GetVideoEncodingProperties();
        int w = (int)Math.Max(1, props.Width), h = (int)Math.Max(1, props.Height);
        if (w > Width) { h = Math.Max(1, h * Width / w); w = Width; }
        using var st = await comp.GetThumbnailAsync(at, w, h, VideoFramePrecision.NearestFrame);
        using var s = st.AsStreamForRead();
        using var img = Image.FromStream(s);
        return new Bitmap(img);
    }

    static async Task<Bitmap> ShellThumbnailAsync(string path, bool video)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var thumb = await file.GetThumbnailAsync(video ? ThumbnailMode.VideosView : ThumbnailMode.PicturesView,
            Width, ThumbnailOptions.ResizeThumbnail);
        // An icon (no handler for this format) is not a preview.
        if (thumb == null || thumb.Size == 0 || thumb.Type != ThumbnailType.Image)
            throw new Exception("Windows has no preview for this file");
        using var st = thumb.AsStreamForRead();
        using var img = Image.FromStream(st);
        return new Bitmap(img);
    }

    static byte[] Encode(Bitmap src, bool video)
    {
        int w = Math.Min(Width, src.Width), h = Math.Max(1, src.Height * w / src.Width);
        if (h > Width) { h = Width; w = Math.Max(1, src.Width * h / src.Height); }   // tall pictures
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawImage(src, 0, 0, w, h);
            if (video)
            {
                int d = Math.Min(w, h) / 3;
                float x = (w - d) / 2f, y = (h - d) / 2f;
                using var disc = new SolidBrush(Color.FromArgb(160, 0, 0, 0));
                g.FillEllipse(disc, x, y, d, d);
                var tri = new[] { new PointF(x + d * 0.38f, y + d * 0.28f), new PointF(x + d * 0.38f, y + d * 0.72f), new PointF(x + d * 0.75f, y + d * 0.5f) };
                g.FillPolygon(Brushes.White, tri);
            }
        }
        var enc = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L);
        using var ms = new MemoryStream();
        bmp.Save(ms, enc, ps);
        return ms.ToArray();
    }

    // File type from its first bytes (the name or the server's word isn't trusted).
    static string? Sniff(string path)
    {
        var h = new byte[32];
        using (var f = File.OpenRead(path)) f.ReadExactly(h, 0, (int)Math.Min(32, f.Length));
        bool At(int o, string s) => Encoding.ASCII.GetString(h, o, s.Length) == s;
        if (h[0] == 0x89 && At(1, "PNG")) return ".png";
        if (h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return ".jpg";
        if (At(0, "GIF8")) return ".gif";
        if (At(0, "BM")) return ".bmp";
        if (At(0, "RIFF") && At(8, "WEBP")) return ".webp";
        if (At(4, "ftyp"))
        {
            var brand = Encoding.ASCII.GetString(h, 8, 4);
            if (brand is "avif" or "avis") return ".avif";
            if (brand is "heic" or "heix" or "mif1" or "msf1") return ".heic";
            return brand == "qt  " ? ".mov" : ".mp4";
        }
        if (h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3) return ".webm";
        return null;
    }

    static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..20];
}
