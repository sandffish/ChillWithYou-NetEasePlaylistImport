using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace NetEasePlaylistImport
{
    internal sealed class RedirectProbeResult
    {
        public string Location;
        public string Body;
    }

    internal sealed class PlaylistTrackInfo
    {
        public long SongId;
        public string Title;
        public string Artist;
        public int Fee;
        public long DurationMs;
    }

    internal sealed class PlaylistDetails
    {
        public long PlaylistId;
        public string Name;
        public List<PlaylistTrackInfo> Tracks = new List<PlaylistTrackInfo>();
    }

    internal sealed class PlayUrlInfo
    {
        public long SongId;
        public string Url;
        public int Code;
        public bool IsTrial;
        public int ExpiSeconds;
    }

    internal static class NetEaseApi
    {
        public const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
        public const string Referer = "https://music.163.com/";

        private const int PlayUrlBatchSize = 100;
        private const int MaxTitleLength = 120;
        private const int MaxArtistLength = 120;

        public static async UniTask<RedirectProbeResult> ProbeRedirectAsync(string url, int timeoutSeconds, CancellationToken ct)
        {
            using (UnityWebRequest request = CreateRequest(url, timeoutSeconds, redirects: false))
            {
                try
                {
                    await request.SendWebRequest().ToUniTask(cancellationToken: ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                }

                string location = request.GetResponseHeader("Location");
                if (string.IsNullOrEmpty(location))
                {
                    location = request.GetResponseHeader("location");
                }

                string body = "";
                if (string.IsNullOrEmpty(location) && request.downloadHandler != null)
                {
                    body = request.downloadHandler.text ?? "";
                    if (body.Length > 200000)
                    {
                        body = body.Substring(0, 200000);
                    }
                }

                if (string.IsNullOrEmpty(location) && string.IsNullOrEmpty(body) && request.result == UnityWebRequest.Result.ConnectionError)
                {
                    NetEasePlaylistPlugin.Log.LogWarning("NetEase redirect probe failed: network error");
                    throw new NetEaseApiException("无法访问短链接，请检查网络或改用完整歌单链接。");
                }

                return new RedirectProbeResult
                {
                    Location = location ?? "",
                    Body = body
                };
            }
        }

        public static async UniTask<PlaylistDetails> FetchPlaylistAsync(long playlistId, int timeoutSeconds, CancellationToken ct)
        {
            string url = "https://music.163.com/api/v6/playlist/detail?id="
                + playlistId.ToString(CultureInfo.InvariantCulture)
                + "&n=1000&s=8";

            string text;
            using (UnityWebRequest request = CreateRequest(url, timeoutSeconds, redirects: true))
            {
                text = await SendAndReadAsync(request, timeoutSeconds, ct, "playlist detail");
            }

            JObject root;
            try
            {
                root = JObject.Parse(text);
            }
            catch (JsonException ex)
            {
                throw new NetEaseApiException("歌单数据解析失败，请稍后重试。", ex);
            }

            int code = ReadInt(root, "code", 200);
            if (code != 200)
            {
                if (code == 401 || code == 403)
                {
                    throw new NetEaseApiException("该歌单需要登录或无访问权限。");
                }

                if (code == 404)
                {
                    throw new NetEaseApiException("歌单不存在或已被删除。");
                }

                throw new NetEaseApiException("网易云接口返回错误（" + code.ToString(CultureInfo.InvariantCulture) + "）。");
            }

            JToken playlistToken = root["playlist"];
            if (playlistToken == null || playlistToken.Type != JTokenType.Object)
            {
                throw new NetEaseApiException("无法读取该歌单，可能歌单不存在或未公开。");
            }

            PlaylistDetails details = new PlaylistDetails
            {
                PlaylistId = playlistId,
                Name = SanitizeText(ReadString(playlistToken, "name"), 80, "网易云歌单")
            };

            List<long> orderedIds = new List<long>();
            HashSet<long> seenIds = new HashSet<long>();
            List<long> tracksOrder = new List<long>();
            Dictionary<long, JToken> trackMap = new Dictionary<long, JToken>();

            JArray tracksToken = playlistToken["tracks"] as JArray;
            if (tracksToken != null)
            {
                foreach (JToken trackNode in tracksToken)
                {
                    long id = ReadLong(trackNode, "id");
                    if (id <= 0)
                    {
                        continue;
                    }

                    trackMap[id] = trackNode;
                    if (!tracksOrder.Contains(id))
                    {
                        tracksOrder.Add(id);
                    }
                }
            }

            JArray trackIdsToken = playlistToken["trackIds"] as JArray;
            if (trackIdsToken != null)
            {
                foreach (JToken idNode in trackIdsToken)
                {
                    long id = 0;
                    if (idNode.Type == JTokenType.Integer)
                    {
                        id = idNode.Value<long>();
                    }
                    else if (idNode.Type == JTokenType.Object)
                    {
                        id = ReadLong(idNode, "id");
                    }

                    if (id > 0 && seenIds.Add(id))
                    {
                        orderedIds.Add(id);
                    }
                }
            }

            if (orderedIds.Count == 0)
            {
                orderedIds = tracksOrder;
            }

            if (orderedIds.Count == 0)
            {
                return details;
            }

            List<long> missingIds = orderedIds.Where(id => !trackMap.ContainsKey(id)).ToList();
            Dictionary<long, PlaylistTrackInfo> extraTracks = new Dictionary<long, PlaylistTrackInfo>();
            if (missingIds.Count > 0)
            {
                extraTracks = await FetchSongDetailsAsync(missingIds, timeoutSeconds, ct);
            }

            foreach (long id in orderedIds)
            {
                PlaylistTrackInfo info = null;
                JToken trackNode;
                if (trackMap.TryGetValue(id, out trackNode))
                {
                    info = ParseTrackNode(trackNode, id);
                }
                else if (extraTracks.TryGetValue(id, out PlaylistTrackInfo extra))
                {
                    info = extra;
                }

                if (info == null)
                {
                    info = new PlaylistTrackInfo
                    {
                        SongId = id,
                        Title = "网易云歌曲 " + id.ToString(CultureInfo.InvariantCulture),
                        Artist = "",
                        Fee = 0,
                        DurationMs = 0
                    };
                }

                details.Tracks.Add(info);
            }

            return details;
        }

        public static async UniTask<Dictionary<long, PlayUrlInfo>> FetchPlayUrlsAsync(
            IReadOnlyList<long> songIds,
            int timeoutSeconds,
            Action<int, int> onProgress,
            CancellationToken ct)
        {
            Dictionary<long, PlayUrlInfo> result = new Dictionary<long, PlayUrlInfo>();
            if (songIds == null || songIds.Count == 0)
            {
                return result;
            }

            int total = songIds.Count;
            int done = 0;
            for (int offset = 0; offset < total; offset += PlayUrlBatchSize)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(PlayUrlBatchSize, total - offset);
                List<long> batch = new List<long>(count);
                for (int i = 0; i < count; i++)
                {
                    batch.Add(songIds[offset + i]);
                }

                Dictionary<long, PlayUrlInfo> batchResult = await FetchPlayUrlsBatchAsync(batch, timeoutSeconds, ct);
                foreach (KeyValuePair<long, PlayUrlInfo> pair in batchResult)
                {
                    result[pair.Key] = pair.Value;
                }

                done += count;
                if (onProgress != null)
                {
                    onProgress(done, total);
                }

                if (done < total)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
            }

            return result;
        }

        public static async UniTask<PlayUrlInfo> FetchPlayUrlAsync(long songId, int timeoutSeconds, CancellationToken ct)
        {
            Dictionary<long, PlayUrlInfo> result = await FetchPlayUrlsBatchAsync(new List<long> { songId }, timeoutSeconds, ct);
            if (result.TryGetValue(songId, out PlayUrlInfo info))
            {
                return info;
            }

            return new PlayUrlInfo
            {
                SongId = songId,
                Url = "",
                Code = 404,
                IsTrial = false,
                ExpiSeconds = 0
            };
        }

        private static async UniTask<Dictionary<long, PlayUrlInfo>> FetchPlayUrlsBatchAsync(
            IReadOnlyList<long> songIds,
            int timeoutSeconds,
            CancellationToken ct)
        {
            Dictionary<long, PlayUrlInfo> result = new Dictionary<long, PlayUrlInfo>();
            if (songIds == null || songIds.Count == 0)
            {
                return result;
            }

            string idList = "[" + string.Join(",", songIds.Select(id => id.ToString(CultureInfo.InvariantCulture))) + "]";
            string url = "https://music.163.com/api/song/enhance/player/url/v1?ids="
                + Uri.EscapeDataString(idList)
                + "&level=standard&encodeType=mp3";

            string text;
            using (UnityWebRequest request = CreateRequest(url, timeoutSeconds, redirects: true))
            {
                text = await SendAndReadAsync(request, timeoutSeconds, ct, "play url");
            }

            JObject root;
            try
            {
                root = JObject.Parse(text);
            }
            catch (JsonException ex)
            {
                throw new NetEaseApiException("播放地址数据解析失败，请稍后重试。", ex);
            }

            int code = ReadInt(root, "code", 200);
            if (code != 200)
            {
                throw new NetEaseApiException("获取播放地址失败（" + code.ToString(CultureInfo.InvariantCulture) + "）。");
            }

            JToken data = root["data"];
            if (data is JArray array)
            {
                foreach (JToken item in array)
                {
                    PlayUrlInfo info = ParsePlayUrlItem(item);
                    if (info != null && info.SongId > 0)
                    {
                        result[info.SongId] = info;
                    }
                }
            }
            else if (data is JObject obj)
            {
                foreach (JProperty property in obj.Properties())
                {
                    PlayUrlInfo info = ParsePlayUrlItem(property.Value);
                    if (info == null || info.SongId <= 0)
                    {
                        long parsedId;
                        if (long.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out parsedId) && parsedId > 0)
                        {
                            info = new PlayUrlInfo { SongId = parsedId, Url = "", Code = 0, IsTrial = false, ExpiSeconds = 0 };
                        }
                    }

                    if (info != null && info.SongId > 0)
                    {
                        result[info.SongId] = info;
                    }
                }
            }

            return result;
        }

        private static async UniTask<Dictionary<long, PlaylistTrackInfo>> FetchSongDetailsAsync(
            IReadOnlyList<long> songIds,
            int timeoutSeconds,
            CancellationToken ct)
        {
            Dictionary<long, PlaylistTrackInfo> result = new Dictionary<long, PlaylistTrackInfo>();
            for (int offset = 0; offset < songIds.Count; offset += PlayUrlBatchSize)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(PlayUrlBatchSize, songIds.Count - offset);
                List<long> batch = new List<long>(count);
                for (int i = 0; i < count; i++)
                {
                    batch.Add(songIds[offset + i]);
                }

                string idList = "[" + string.Join(",", batch.Select(id => id.ToString(CultureInfo.InvariantCulture))) + "]";
                string url = "https://music.163.com/api/song/detail?ids=" + Uri.EscapeDataString(idList);
                string text;
                using (UnityWebRequest request = CreateRequest(url, timeoutSeconds, redirects: true))
                {
                    text = await SendAndReadAsync(request, timeoutSeconds, ct, "song detail");
                }

                try
                {
                    JObject root = JObject.Parse(text);
                    JArray songs = root["songs"] as JArray;
                    if (songs == null)
                    {
                        continue;
                    }

                    foreach (JToken node in songs)
                    {
                        long id = ReadLong(node, "id");
                        if (id > 0)
                        {
                            result[id] = ParseTrackNode(node, id);
                        }
                    }
                }
                catch (JsonException)
                {
                    NetEasePlaylistPlugin.Log.LogWarning("NetEase song detail response could not be parsed");
                }

                if (offset + count < songIds.Count)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
            }

            return result;
        }

        private static UnityWebRequest CreateRequest(string url, int timeoutSeconds, bool redirects)
        {
            UnityWebRequest request = UnityWebRequest.Get(url);
            request.timeout = Mathf.Clamp(timeoutSeconds, 5, 60);
            request.SetRequestHeader("User-Agent", BrowserUserAgent);
            request.SetRequestHeader("Referer", Referer);
            request.SetRequestHeader("Accept", "application/json, text/plain, */*");
            request.SetRequestHeader("Accept-Language", "zh-CN,zh;q=0.9");
            request.SetRequestHeader("Cookie", NetEasePlaylistPlugin.BuildCookieHeader());
            if (!redirects)
            {
                request.redirectLimit = 0;
            }

            return request;
        }

        private static async UniTask<string> SendAndReadAsync(UnityWebRequest request, int timeoutSeconds, CancellationToken ct, string operation)
        {
            try
            {
                await request.SendWebRequest().ToUniTask(cancellationToken: ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
            }

            if (request.result != UnityWebRequest.Result.Success)
            {
                long responseCode = request.responseCode;
                NetEasePlaylistPlugin.Log.LogWarning("NetEase request failed (" + operation + "): HTTP " + responseCode.ToString(CultureInfo.InvariantCulture) + ", result " + request.result);
                if (responseCode == 0)
                {
                    throw new NetEaseApiException("网络连接失败，请检查网络后重试。");
                }

                throw new NetEaseApiException("网易云接口暂时不可用（HTTP " + responseCode.ToString(CultureInfo.InvariantCulture) + "）。");
            }

            return request.downloadHandler != null ? (request.downloadHandler.text ?? "") : "";
        }

        private static PlaylistTrackInfo ParseTrackNode(JToken node, long id)
        {
            if (node == null)
            {
                return null;
            }

            string title = SanitizeText(ReadString(node, "name"), MaxTitleLength, "网易云歌曲 " + id.ToString(CultureInfo.InvariantCulture));
            string artist = "";
            JArray artists = node["ar"] as JArray ?? node["artists"] as JArray;
            if (artists != null)
            {
                List<string> names = new List<string>();
                foreach (JToken artistNode in artists)
                {
                    string name = SanitizeText(ReadString(artistNode, "name"), 60, "");
                    if (!string.IsNullOrEmpty(name) && !names.Contains(name))
                    {
                        names.Add(name);
                    }

                    if (names.Count >= 4)
                    {
                        break;
                    }
                }

                artist = SanitizeText(string.Join(" / ", names), MaxArtistLength, "");
            }

            return new PlaylistTrackInfo
            {
                SongId = id,
                Title = title,
                Artist = artist,
                Fee = ReadInt(node, "fee", 0),
                DurationMs = ReadLong(node, "dt")
            };
        }

        private static PlayUrlInfo ParsePlayUrlItem(JToken node)
        {
            if (node == null || node.Type != JTokenType.Object)
            {
                return null;
            }

            long songId = ReadLong(node, "id");
            if (songId <= 0)
            {
                return null;
            }

            string audioUrl = ReadString(node, "url");
            if (audioUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                audioUrl = "https://" + audioUrl.Substring(7);
            }
            else if (audioUrl.StartsWith("//", StringComparison.Ordinal))
            {
                audioUrl = "https:" + audioUrl;
            }

            Uri parsed;
            if (!string.IsNullOrEmpty(audioUrl) && (!Uri.TryCreate(audioUrl, UriKind.Absolute, out parsed) || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)))
            {
                audioUrl = "";
            }

            JToken trialToken = node["freeTrialInfo"];
            bool isTrial = trialToken != null && trialToken.Type != JTokenType.Null && trialToken.Type != JTokenType.Undefined;
            int expiSeconds = ReadInt(node, "expi", 1200);
            if (expiSeconds <= 0)
            {
                expiSeconds = 1200;
            }

            return new PlayUrlInfo
            {
                SongId = songId,
                Url = audioUrl ?? "",
                Code = ReadInt(node, "code", 0),
                IsTrial = isTrial,
                ExpiSeconds = expiSeconds
            };
        }

        private static int ReadInt(JToken node, string name, int fallback)
        {
            if (node == null)
            {
                return fallback;
            }

            JToken token = node[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return fallback;
            }

            int value;
            if (token.Type == JTokenType.Integer)
            {
                return token.Value<int>();
            }

            return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static long ReadLong(JToken node, string name)
        {
            if (node == null)
            {
                return 0;
            }

            JToken token = node[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return 0;
            }

            if (token.Type == JTokenType.Integer)
            {
                return token.Value<long>();
            }

            long value;
            return long.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static string ReadString(JToken node, string name)
        {
            if (node == null)
            {
                return "";
            }

            JToken token = node[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return "";
            }

            return token.ToString().Trim();
        }

        private static string SanitizeText(string value, int maxLength, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback ?? "";
            }

            string cleaned = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            while (cleaned.IndexOf("  ", StringComparison.Ordinal) >= 0)
            {
                cleaned = cleaned.Replace("  ", " ");
            }

            if (cleaned.Length > maxLength)
            {
                cleaned = cleaned.Substring(0, maxLength - 1) + "…";
            }

            return string.IsNullOrWhiteSpace(cleaned) ? (fallback ?? "") : cleaned;
        }
    }
}
