using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TwEtf.Core;

/// <summary>共用 HTTP：自動解壓、瀏覽器 UA、重試、Big5/UTF-8 自動判斷、檔案快取</summary>
public static class Http
{
    public const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    static readonly HttpClient Client = Create();

    static HttpClient Create()
    {
        var h = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 6,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 },
        };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(45) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(UA);
        c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-TW,zh;q=0.9,en;q=0.8");
        return c;
    }

    static Http() { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }

    public static async Task<string> GetStringAsync(string url, CancellationToken ct, string? postForm = null, string? postJson = null, string? referer = null, int retries = 2)
    {
        Exception? last = null;
        for (int i = 0; i <= retries; i++)
        {
            try
            {
                using var req = new HttpRequestMessage(postForm != null || postJson != null ? HttpMethod.Post : HttpMethod.Get, url);
                if (postForm != null) req.Content = new StringContent(postForm, Encoding.UTF8, "application/x-www-form-urlencoded");
                if (postJson != null) req.Content = new StringContent(postJson, Encoding.UTF8, "application/json");
                if (referer != null) req.Headers.Referrer = new Uri(referer);
                req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
                using var resp = await Client.SendAsync(req, ct);
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500)
                    throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode} {url}");
                return Decode(bytes, resp.Content.Headers.ContentType?.CharSet);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                last = ex;
                if (i < retries) await Task.Delay(1500 * (i + 1), ct);
            }
        }
        throw last ?? new Exception("下載失敗");
    }

    public static string Decode(byte[] b, string? charset)
    {
        if (!string.IsNullOrEmpty(charset))
        {
            var cs = charset.Trim('"').ToLowerInvariant();
            if (cs.Contains("big5") || cs.Contains("950")) return Encoding.GetEncoding(950).GetString(b);
            if (cs.Contains("utf")) return Encoding.UTF8.GetString(b);
        }
        var s = Encoding.UTF8.GetString(b);
        if (s.Contains('�') && s.IndexOf("big5", StringComparison.OrdinalIgnoreCase) >= 0) return Encoding.GetEncoding(950).GetString(b);
        return s;
    }

    /// <summary>有快取且未過期就讀快取；下載失敗時退回舊快取</summary>
    public static async Task<string?> CachedAsync(string file, TimeSpan maxAge, Func<Task<string>> download, Func<string, bool>? valid = null)
    {
        if (File.Exists(file) && (maxAge == TimeSpan.MaxValue || DateTime.Now - File.GetLastWriteTime(file) < maxAge))
            return await File.ReadAllTextAsync(file);
        try
        {
            var s = await download();
            if (valid == null || valid(s))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, s, Encoding.UTF8);
                return s;
            }
        }
        catch (OperationCanceledException) when (maxAge != TimeSpan.MaxValue) { throw; }
        catch (Exception) { if (!File.Exists(file)) return null; }
        return File.Exists(file) ? await File.ReadAllTextAsync(file) : null;
    }
}
