using System;
using System.Collections.Generic;
using System.Threading;
using Bulbul;
using Cysharp.Threading.Tasks;
using KanKikuchi.AudioManager;
using UnityEngine;
using UnityEngine.Networking;

namespace NetEasePlaylistImport
{
    internal static class RemoteAudioService
    {
        private sealed class CacheEntry
        {
            public long SongId;
            public AudioClip Clip;
            public LinkedListNode<long> Node;
        }

        private sealed class CachedUrl
        {
            public string Url;
            public DateTime ExpiresAtUtc;
        }

        private sealed class PendingLoad
        {
            public readonly UniTaskCompletionSource<AudioClip> Completion = new UniTaskCompletionSource<AudioClip>();
            public CancellationTokenSource Cancellation;
        }

        private sealed class ResolvedAudioUrl
        {
            public string Url;
            public bool FromCache;
        }

        private static readonly Dictionary<long, CacheEntry> CachedClips = new Dictionary<long, CacheEntry>();
        private static readonly LinkedList<long> LruOrder = new LinkedList<long>();
        private static readonly Dictionary<long, CachedUrl> CachedUrls = new Dictionary<long, CachedUrl>();
        private static readonly Dictionary<long, PendingLoad> PendingLoads = new Dictionary<long, PendingLoad>();
        private static readonly List<AudioClip> DeferredDestroyClips = new List<AudioClip>();
        private static readonly HashSet<AudioClip> StaleClips = new HashSet<AudioClip>();

        private static int _maxCachedClips = 3;

        public static void Initialize(int maxCachedClips)
        {
            Shutdown();
            _maxCachedClips = Mathf.Clamp(maxCachedClips, 1, 8);
        }

        public static void Shutdown()
        {
            foreach (var pair in new List<KeyValuePair<long, PendingLoad>>(PendingLoads))
            {
                try
                {
                    pair.Value.Cancellation?.Cancel();
                    pair.Value.Completion.TrySetCanceled();
                }
                catch (Exception)
                {
                }
            }

            PendingLoads.Clear();
            CachedUrls.Clear();

            DestroyDeferredClips();
            foreach (KeyValuePair<long, CacheEntry> pair in CachedClips)
            {
                if (pair.Value != null && pair.Value.Clip != null)
                {
                    UnityEngine.Object.Destroy(pair.Value.Clip);
                }
            }

            CachedClips.Clear();
            LruOrder.Clear();
            StaleClips.Clear();
        }

        public static void ClearAll()
        {
            foreach (var pair in new List<KeyValuePair<long, PendingLoad>>(PendingLoads))
            {
                try
                {
                    pair.Value.Cancellation?.Cancel();
                    pair.Value.Completion.TrySetCanceled();
                }
                catch (Exception)
                {
                }
            }

            PendingLoads.Clear();
            CachedUrls.Clear();

            MusicService service = MusicServiceBridge.CurrentService;
            DestroyDeferredClips();
            List<CacheEntry> entries = new List<CacheEntry>(CachedClips.Values);
            CachedClips.Clear();
            LruOrder.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                CacheEntry entry = entries[i];
                AudioClip clip = entry != null ? entry.Clip : null;
                if (clip != null)
                {
                    MarkStale(clip);
                    ReleaseClip(service, clip, preservePlaying: true);
                }
            }
        }

        public static void CacheUrl(long songId, PlayUrlInfo info)
        {
            if (songId <= 0 || info == null || string.IsNullOrEmpty(info.Url))
            {
                return;
            }

            int ttl = Mathf.Clamp(info.ExpiSeconds - 60, 30, 600);
            CachedUrls[songId] = new CachedUrl
            {
                Url = info.Url,
                ExpiresAtUtc = DateTime.UtcNow.AddSeconds(ttl)
            };
            CleanupDeferredClips();
        }

        public static void InvalidateUrl(long songId)
        {
            CachedUrls.Remove(songId);
        }

        public static void RemoveSong(long songId)
        {
            CachedUrls.Remove(songId);
            CancelPending(songId);

            CacheEntry entry;
            if (CachedClips.TryGetValue(songId, out entry))
            {
                RemoveCacheEntry(entry, preservePlaying: true);
            }

            CleanupDeferredClips();
        }

        public static void InvalidateCachedClip(long songId)
        {
            CancelPending(songId);

            CacheEntry entry;
            if (CachedClips.TryGetValue(songId, out entry))
            {
                RemoveCacheEntry(entry, preservePlaying: true);
            }

            CleanupDeferredClips();
        }

        public static void CleanupDeferredClips()
        {
            MusicService service = MusicServiceBridge.CurrentService;
            for (int i = DeferredDestroyClips.Count - 1; i >= 0; i--)
            {
                AudioClip clip = DeferredDestroyClips[i];
                if (clip == null)
                {
                    DeferredDestroyClips.RemoveAt(i);
                    continue;
                }

                if (IsProtected(clip))
                {
                    continue;
                }

                DeferredDestroyClips.RemoveAt(i);
                ClearClipReferences(service, clip, preservePlaying: false);
                StaleClips.Remove(clip);
                UnityEngine.Object.Destroy(clip);
            }
        }

        public static bool IsUsableClip(AudioClip clip)
        {
            return clip != null && !StaleClips.Contains(clip);
        }

        public static async UniTask<AudioClip> GetOrLoadAsync(GameAudioInfo info, long songId, CancellationToken ct)
        {
            if (info == null || songId <= 0)
            {
                return null;
            }

            ct.ThrowIfCancellationRequested();
            AudioClip current = info.AudioClip;
            if (!IsUsableClip(current))
            {
                if (current != null)
                {
                    info.AudioClip = null;
                }
            }
            else
            {
                Touch(songId);
                return current;
            }

            CleanupDeferredClips();

            AudioClip cached;
            if (TryGetCachedClip(songId, out cached))
            {
                cached.name = BuildClipName(info.Title);
                info.AudioClip = cached;
                return cached;
            }

            PendingLoad pending;
            if (!PendingLoads.TryGetValue(songId, out pending))
            {
                pending = new PendingLoad();
                pending.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(Application.exitCancellationToken);
                PendingLoads[songId] = pending;
                RunLoadAsync(songId, pending).Forget();
            }

            AudioClip clip = await pending.Completion.Task.AttachExternalCancellation(ct);
            if (IsUsableClip(clip))
            {
                clip.name = BuildClipName(info.Title);
                info.AudioClip = clip;
                return clip;
            }

            return null;
        }

        private static async UniTask RunLoadAsync(long songId, PendingLoad pending)
        {
            AudioClip clip = null;
            try
            {
                clip = await LoadClipCoreAsync(songId, pending.Cancellation.Token);
                if (clip != null && !pending.Cancellation.IsCancellationRequested)
                {
                    AddToCache(songId, clip);
                }
                else if (clip != null)
                {
                    UnityEngine.Object.Destroy(clip);
                    clip = null;
                }
            }
            catch (OperationCanceledException)
            {
                pending.Completion.TrySetCanceled();
                clip = null;
            }
            catch (Exception ex)
            {
                NetEasePlaylistPlugin.Log.LogWarning("Remote audio preparation failed for song " + songId + ": " + ex.GetType().Name);
                clip = null;
            }
            finally
            {
                PendingLoad currentPending;
                if (PendingLoads.TryGetValue(songId, out currentPending) && currentPending == pending)
                {
                    PendingLoads.Remove(songId);
                }

                pending.Cancellation?.Dispose();
                pending.Cancellation = null;
            }

            pending.Completion.TrySetResult(clip);
        }

        private static async UniTask<AudioClip> LoadClipCoreAsync(long songId, CancellationToken ct)
        {
            ResolvedAudioUrl resolved = await ResolveAudioUrlAsync(songId, ct, false);
            if (resolved == null || string.IsNullOrEmpty(resolved.Url))
            {
                return null;
            }

            AudioClip clip = await DownloadClipAsync(resolved.Url, ct);
            if (clip != null)
            {
                return clip;
            }

            InvalidateUrl(songId);
            if (!resolved.FromCache)
            {
                return null;
            }

            resolved = await ResolveAudioUrlAsync(songId, ct, true);
            if (resolved == null || string.IsNullOrEmpty(resolved.Url))
            {
                return null;
            }

            clip = await DownloadClipAsync(resolved.Url, ct);
            if (clip == null)
            {
                InvalidateUrl(songId);
            }

            return clip;
        }

        private static async UniTask<ResolvedAudioUrl> ResolveAudioUrlAsync(long songId, CancellationToken ct, bool forceRefresh)
        {
            CachedUrl cached;
            if (!forceRefresh && CachedUrls.TryGetValue(songId, out cached) && DateTime.UtcNow < cached.ExpiresAtUtc)
            {
                return new ResolvedAudioUrl
                {
                    Url = cached.Url,
                    FromCache = true
                };
            }

            PlayUrlInfo info = await NetEaseApi.FetchPlayUrlAsync(songId, NetEasePlaylistPlugin.RequestTimeoutSeconds, ct);
            if (info == null || string.IsNullOrEmpty(info.Url))
            {
                return null;
            }

            CacheUrl(songId, info);
            return new ResolvedAudioUrl
            {
                Url = info.Url,
                FromCache = false
            };
        }

        private static async UniTask<AudioClip> DownloadClipAsync(string url, CancellationToken ct)
        {
            using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(url, AudioType.MPEG))
            {
                DownloadHandlerAudioClip audioHandler = request.downloadHandler as DownloadHandlerAudioClip;
                if (audioHandler != null)
                {
                    audioHandler.streamAudio = false;
                }

                request.timeout = Mathf.Clamp(NetEasePlaylistPlugin.RequestTimeoutSeconds + 10, 10, 75);
                request.SetRequestHeader("User-Agent", NetEaseApi.BrowserUserAgent);
                request.SetRequestHeader("Referer", NetEaseApi.Referer);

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
                    NetEasePlaylistPlugin.Log.LogWarning("Remote audio download failed: HTTP " + request.responseCode + ", result " + request.result);
                    return null;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip == null || clip.length <= 0f)
                {
                    if (clip != null)
                    {
                        UnityEngine.Object.Destroy(clip);
                    }

                    NetEasePlaylistPlugin.Log.LogWarning("Remote audio payload was empty or invalid");
                    return null;
                }

                return clip;
            }
        }

        private static bool TryGetCachedClip(long songId, out AudioClip clip)
        {
            clip = null;
            CacheEntry entry;
            if (!CachedClips.TryGetValue(songId, out entry) || entry == null || !IsUsableClip(entry.Clip))
            {
                if (entry != null)
                {
                    RemoveCacheEntry(entry, preservePlaying: true);
                }

                return false;
            }

            Touch(songId);
            clip = entry.Clip;
            return true;
        }

        private static void AddToCache(long songId, AudioClip clip)
        {
            if (songId <= 0 || !IsUsableClip(clip))
            {
                return;
            }

            CacheEntry existing;
            if (CachedClips.TryGetValue(songId, out existing))
            {
                if (existing.Clip == clip)
                {
                    Touch(songId);
                    return;
                }

                RemoveCacheEntry(existing, preservePlaying: true);
            }

            CacheEntry entry = new CacheEntry
            {
                SongId = songId,
                Clip = clip
            };
            entry.Node = LruOrder.AddFirst(songId);
            CachedClips[songId] = entry;
            EvictIfNeeded();
        }

        private static void Touch(long songId)
        {
            CacheEntry entry;
            if (!CachedClips.TryGetValue(songId, out entry) || entry.Node == null || entry.Node.List == null)
            {
                return;
            }

            LruOrder.Remove(entry.Node);
            entry.Node = LruOrder.AddFirst(songId);
        }

        private static void EvictIfNeeded()
        {
            while (CachedClips.Count > _maxCachedClips && LruOrder.Count > 0)
            {
                LinkedListNode<long> cursor = LruOrder.Last;
                CacheEntry candidate = null;
                while (cursor != null)
                {
                    CacheEntry entry;
                    if (CachedClips.TryGetValue(cursor.Value, out entry) && !IsProtected(entry.Clip))
                    {
                        candidate = entry;
                        break;
                    }

                    cursor = cursor.Previous;
                }

                if (candidate == null)
                {
                    break;
                }

                RemoveCacheEntry(candidate);
            }
        }

        private static bool IsProtected(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }

            MusicService service = MusicServiceBridge.CurrentService;
            if (service != null && service.PlayingMusic != null && service.PlayingMusic.AudioClip == clip)
            {
                return true;
            }

            try
            {
                MusicManager manager = SingletonMonoBehaviour<MusicManager>.Instance;
                if (manager != null && manager.GetPlayer(clip) != null)
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }

            return false;
        }

        private static void RemoveCacheEntry(CacheEntry entry, bool preservePlaying = false)
        {
            if (entry == null)
            {
                return;
            }

            CacheEntry current;
            if (CachedClips.TryGetValue(entry.SongId, out current) && current == entry)
            {
                CachedClips.Remove(entry.SongId);
            }

            if (entry.Node != null && entry.Node.List != null)
            {
                LruOrder.Remove(entry.Node);
            }

            AudioClip clip = entry.Clip;
            if (clip != null)
            {
                MarkStale(clip);
                ReleaseClip(MusicServiceBridge.CurrentService, clip, preservePlaying);
            }
        }

        private static void ReleaseClip(MusicService service, AudioClip clip, bool preservePlaying)
        {
            if (clip == null)
            {
                return;
            }

            if (preservePlaying && IsProtected(clip))
            {
                if (!DeferredDestroyClips.Contains(clip))
                {
                    DeferredDestroyClips.Add(clip);
                }

                ClearClipReferences(service, clip, preservePlaying: true);
                return;
            }

            ClearClipReferences(service, clip, preservePlaying: false);
            StaleClips.Remove(clip);
            UnityEngine.Object.Destroy(clip);
        }

        private static void ClearClipReferences(MusicService service, AudioClip clip, bool preservePlaying)
        {
            if (service == null || clip == null)
            {
                return;
            }

            IReadOnlyList<GameAudioInfo> list = service.AllMusicList;
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Count; i++)
            {
                GameAudioInfo item = list[i];
                if (item != null
                    && RemoteTracks.IsRemote(item)
                    && item.AudioClip == clip
                    && !(preservePlaying && service.PlayingMusic == item))
                {
                    item.AudioClip = null;
                }
            }
        }

        private static void CancelPending(long songId)
        {
            PendingLoad pending;
            if (!PendingLoads.TryGetValue(songId, out pending))
            {
                return;
            }

            PendingLoads.Remove(songId);
            try
            {
                pending.Cancellation?.Cancel();
                pending.Completion.TrySetCanceled();
            }
            catch (Exception)
            {
            }
        }

        private static void MarkStale(AudioClip clip)
        {
            if (clip != null)
            {
                StaleClips.Add(clip);
            }
        }

        private static void DestroyDeferredClips()
        {
            foreach (AudioClip clip in DeferredDestroyClips)
            {
                if (clip != null)
                {
                    StaleClips.Remove(clip);
                    UnityEngine.Object.Destroy(clip);
                }
            }

            DeferredDestroyClips.Clear();
        }

        private static string BuildClipName(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return "NetEase Track";
            }

            string cleaned = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return cleaned.Length > 80 ? cleaned.Substring(0, 80) : cleaned;
        }
    }
}

