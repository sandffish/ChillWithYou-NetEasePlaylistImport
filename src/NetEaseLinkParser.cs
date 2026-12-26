using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace NetEasePlaylistImport
{
    internal sealed class NetEaseApiException : Exception
    {
        public NetEaseApiException(string message) : base(message)
        {
        }

        public NetEaseApiException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    internal sealed class PlaylistReference
    {
        public long PlaylistId;
        public string CanonicalUrl;
    }

    internal static class NetEaseLinkParser
    {
        private const int MaxRedirects = 5;

        private static readonly Regex UrlRegex = new Regex(
            @"https?://[^\s<>""'`]+|(?:[A-Za-z0-9-]+\.)*(?:music\.163\.com|163cn\.tv)/[^\s<>""'`]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex IdQueryRegex = new Regex(
            @"(?:[?&#])id=(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex IdPathRegex = new Regex(
            @"/playlist/(\d+)(?:[/?#]|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PlaylistRouteRegex = new Regex(
            @"(?:^|[/#])playlist(?:[/?#&]|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BodyPlaylistRegex = new Regex(
            @"https?:\\?/\\?/(?:y\.|m\.)?music\.163\.com\\?/(?:#/)?playlist\?(?:[^""'\s<>]*?&)?id=(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static async UniTask<PlaylistReference> ResolveAsync(string input, int timeoutSeconds, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                throw new NetEaseApiException("请先粘贴网易云歌单链接。");
            }

            Uri current = ExtractFirstOfficialUri(input);
            if (current == null)
            {
                throw new NetEaseApiException("未找到网易云歌单链接，请粘贴包含 playlist?id= 的链接。");
            }

            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                ct.ThrowIfCancellationRequested();
                long playlistId;
                if (TryParsePlaylistUri(current, out playlistId))
                {
                    return CreateReference(playlistId);
                }

                if (!IsOfficialHost(current.Host))
                {
                    throw new NetEaseApiException("仅支持网易云音乐官方歌单链接。");
                }

                if (IsDirectMusicHost(current.Host) && HadPlaylistRoute(current))
                {
                    throw new NetEaseApiException("链接中的歌单地址无效，或不是歌单链接（单曲链接暂不支持）。");
                }

                if (hop == MaxRedirects)
                {
                    break;
                }

                RedirectProbeResult probe = await NetEaseApi.ProbeRedirectAsync(current.AbsoluteUri, timeoutSeconds, ct);
                Uri next = null;
                if (!string.IsNullOrWhiteSpace(probe.Location))
                {
                    if (!Uri.TryCreate(current, probe.Location.Trim(), out next))
                    {
                        throw new NetEaseApiException("短链接跳转地址无效。");
                    }

                    if (!IsOfficialHost(next.Host))
                    {
                        throw new NetEaseApiException("短链接跳转到了非网易云官方域名，已拒绝访问。");
                    }
                }
                else if (!string.IsNullOrEmpty(probe.Body))
                {
                    Match bodyMatch = BodyPlaylistRegex.Match(probe.Body);
                    if (bodyMatch.Success && long.TryParse(bodyMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out playlistId) && playlistId > 0)
                    {
                        return CreateReference(playlistId);
                    }
                }

                if (next == null || string.Equals(next.AbsoluteUri, current.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = next;
            }

            if (HadPlaylistRoute(current))
            {
                throw new NetEaseApiException("链接中的歌单地址无效，或不是歌单链接（单曲链接暂不支持）。");
            }

            throw new NetEaseApiException("无法解析该短链接，请改用包含 playlist?id= 的完整歌单链接。");
        }

        private static PlaylistReference CreateReference(long playlistId)
        {
            return new PlaylistReference
            {
                PlaylistId = playlistId,
                CanonicalUrl = "https://music.163.com/playlist?id=" + playlistId.ToString(CultureInfo.InvariantCulture)
            };
        }

        private static Uri ExtractFirstOfficialUri(string input)
        {
            foreach (Match match in UrlRegex.Matches(input))
            {
                string candidate = TrimUrlPunctuation(match.Value);
                if (string.IsNullOrEmpty(candidate))
                {
                    continue;
                }

                string withScheme = candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? candidate
                    : "https://" + candidate;

                Uri uri;
                if (Uri.TryCreate(withScheme, UriKind.Absolute, out uri) && IsOfficialHost(uri.Host))
                {
                    if (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
                    {
                        uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
                    }

                    return uri;
                }
            }

            return null;
        }

        private static string TrimUrlPunctuation(string value)
        {
            if (value == null)
            {
                return "";
            }

            int end = value.Length;
            const string trailing = ".,;:!?)]}>，。；：！？）】》」』";
            while (end > 0 && trailing.IndexOf(value[end - 1]) >= 0)
            {
                end--;
            }

            return value.Substring(0, end);
        }

        private static bool TryParsePlaylistUri(Uri uri, out long playlistId)
        {
            playlistId = 0;
            if (uri == null || !IsOfficialHost(uri.Host))
            {
                return false;
            }

            string route = (uri.AbsolutePath ?? "") + (uri.Query ?? "") + (uri.Fragment ?? "");
            Match pathMatch = IdPathRegex.Match(route);
            if (pathMatch.Success)
            {
                return long.TryParse(pathMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out playlistId) && playlistId > 0;
            }

            if (!PlaylistRouteRegex.IsMatch(route))
            {
                return false;
            }

            Match queryMatch = IdQueryRegex.Match(route);
            return queryMatch.Success
                && long.TryParse(queryMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out playlistId)
                && playlistId > 0;
        }

        private static bool HadPlaylistRoute(Uri uri)
        {
            if (uri == null)
            {
                return false;
            }

            string route = (uri.AbsolutePath ?? "") + (uri.Query ?? "") + (uri.Fragment ?? "");
            return PlaylistRouteRegex.IsMatch(route) || route.IndexOf("/song", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsOfficialHost(string host)
        {
            if (string.IsNullOrEmpty(host))
            {
                return false;
            }

            return IsDirectMusicHost(host)
                || string.Equals(host, "163cn.tv", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "www.163cn.tv", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDirectMusicHost(string host)
        {
            return string.Equals(host, "music.163.com", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".music.163.com", StringComparison.OrdinalIgnoreCase);
        }
    }
}
