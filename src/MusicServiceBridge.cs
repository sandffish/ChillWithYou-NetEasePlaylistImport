using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Bulbul;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using NestopiSystem;
using ObservableCollections;
using R3;
using UnityEngine;

namespace NetEasePlaylistImport
{
    internal sealed class ImportApplyResult
    {
        public int Added;
        public int Updated;
        public int VisibleAdded;
        public int MetadataChanged;
    }

    internal static class MusicServiceBridge
    {
        private static readonly FieldInfo AllMusicListField = AccessTools.Field(typeof(MusicService), "_allMusicList");
        private static readonly FieldInfo ShuffleListField = AccessTools.Field(typeof(MusicService), "shuffleList");
        private static readonly MethodInfo AddMusicEntryMethod = AccessTools.Method(typeof(MusicService), "AddMusicEntry");
        private static readonly MethodInfo ChangePauseUiMethod = AccessTools.Method(typeof(FacilityMusic), "ChangePauseUI");
        private static readonly FieldInfo FacilityMainStateField = AccessTools.Field(typeof(FacilityMusic), "_mainState");
        private static readonly FieldInfo MusicUiDirtyField = AccessTools.Field(typeof(MusicUI), "isPlaylistDirty");
        private static readonly FieldInfo RemoveLocalMusicSubjectField = AccessTools.Field(typeof(MusicService), "onRemoveLocalMusic");
        private static readonly MethodInfo IsMusicVisibleMethod = AccessTools.Method(typeof(MusicService), "IsMusicVisible");
        private static readonly PropertyInfo DirtyForImportProperty = AccessTools.Property(typeof(MusicService), "IsPlayListDirtyForLocalImport");
        private static readonly PropertyInfo DirtyForRemoveProperty = AccessTools.Property(typeof(MusicService), "IsPlayListDirtyForLocalRemove");

        private static MusicService _currentService;
        private static FacilityMusic _facilityMusic;
        private static IDisposable _playMusicSubscription;
        private static bool _pendingInitialPause;
        private static CancellationTokenSource _playbackCancellation;

        public static MusicService CurrentService => _currentService;

        public static void Attach(FacilityMusic facility)
        {
            DetachSubscriptionOnly();
            _facilityMusic = facility;
            _currentService = facility != null ? facility.MusicService : null;

            if (_currentService == null)
            {
                _pendingInitialPause = false;
                return;
            }

            _playMusicSubscription = _currentService.OnPlayMusic.Subscribe(OnPlayMusic);
            _pendingInitialPause = _currentService.PlayingMusic == null;
        }

        public static void Detach()
        {
            CancelPlaybackOperation();
            DetachSubscriptionOnly();
            _facilityMusic = null;
            _currentService = null;
            _pendingInitialPause = false;
        }

        public static void NotifyUserPlayIntent()
        {
            _pendingInitialPause = false;
        }

        public static bool IsPendingInitialPause(FacilityMusic facility)
        {
            return _pendingInitialPause && facility != null && facility == _facilityMusic;
        }

        private static void DetachSubscriptionOnly()
        {
            if (_playMusicSubscription != null)
            {
                _playMusicSubscription.Dispose();
                _playMusicSubscription = null;
            }
        }

        private static void OnPlayMusic(GameAudioInfo info)
        {
            if (!_pendingInitialPause || _currentService == null || info == null)
            {
                return;
            }

            _pendingInitialPause = false;
            if (_currentService.PlayingMusic == info)
            {
                _currentService.Pause();
            }
        }

        public static void InjectRemoteIntoLoadedList(MusicService service)
        {
            if (service == null)
            {
                return;
            }

            if (_currentService == null && _facilityMusic == null)
            {
                _currentService = service;
            }

            List<RemoteTrackRecord> records = RemoteTrackStore.Snapshot();
            if (records.Count == 0)
            {
                return;
            }

            List<GameAudioInfo> all = GetAllMusicList(service);
            if (all == null)
            {
                return;
            }

            MusicSettingV2 setting = GetMusicSetting();
            if (setting != null && setting.PlaylistOrder == null)
            {
                setting.PlaylistOrder = new List<string>();
            }

            HashSet<string> favorites = setting != null
                ? new HashSet<string>(setting.FavoriteAudioUUIDs ?? new List<string>(), StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> masterUuids = new HashSet<string>(
                all.Where(item => item != null
                    && !RemoteTracks.IsRemote(item)
                    && item.PathType != AudioMode.LocalPc
                    && !string.IsNullOrEmpty(item.UUID))
                    .Select(item => item.UUID),
                StringComparer.Ordinal);
            HashSet<string> existingUuids = new HashSet<string>(
                all.Where(item => item != null && !string.IsNullOrEmpty(item.UUID)).Select(item => item.UUID),
                StringComparer.Ordinal);
            bool changed = false;

            for (int i = 0; i < records.Count; i++)
            {
                RemoteTrackRecord record = records[i];
                if (record == null || record.SongId <= 0)
                {
                    continue;
                }

                string uuid = string.IsNullOrEmpty(record.Uuid) ? RemoteTracks.BuildUuid(record.SongId) : record.Uuid;
                if (!existingUuids.Add(uuid))
                {
                    continue;
                }

                GameAudioInfo info = RemoteTracks.CreateGameAudioInfo(record, u =>
                {
                    AudioTag tag = AudioTag.Local;
                    if (favorites.Contains(u))
                    {
                        tag |= AudioTag.Favorite;
                    }

                    return tag;
                });
                AddMusicEntry(service, info);
                changed = true;
            }

            if (setting != null)
            {
                foreach (RemoteTrackRecord record in records)
                {
                    if (record == null || record.SongId <= 0)
                    {
                        continue;
                    }

                    string uuid = string.IsNullOrEmpty(record.Uuid) ? RemoteTracks.BuildUuid(record.SongId) : record.Uuid;
                    if (!setting.PlaylistOrder.Contains(uuid))
                    {
                        setting.PlaylistOrder.Add(uuid);
                    }
                }
            }

            List<GameAudioInfo> ordered = ReorderByPlaylist(setting, all, masterUuids);
            all.Clear();
            all.AddRange(ordered);

            List<GameAudioInfo> shuffle = GetShuffleList(service);
            if (shuffle == null && ShuffleListField != null)
            {
                shuffle = new List<GameAudioInfo>();
                ShuffleListField.SetValue(service, shuffle);
            }

            if (shuffle != null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    GameAudioInfo item = all[i];
                    if (item != null && RemoteTracks.IsRemote(item) && !shuffle.Contains(item))
                    {
                        shuffle.Add(item);
                    }
                }
            }

            AudioTag currentTag = setting != null && setting.CurrentAudioTag != null
                ? setting.CurrentAudioTag.Value
                : AudioTag.All;
            IReadOnlyList<GameAudioInfo> source = service.IsShuffle && shuffle != null ? shuffle : all;
            service.CurrentPlayList.Clear();
            for (int i = 0; i < source.Count; i++)
            {
                GameAudioInfo item = source[i];
                if (item != null && currentTag.HasFlagFast(item.Tag) && IsMusicVisible(service, item))
                {
                    service.CurrentPlayList.Add(item);
                }
            }

            service.SetIsAllExcludedMusicFromPlaylist();
            if (changed)
            {
                MarkMusicUiDirty();
            }
        }

        public static ImportApplyResult ImportRemoteRecords(IReadOnlyList<RemoteTrackRecord> records)
        {
            ImportApplyResult result = new ImportApplyResult();
            MusicService service = _currentService;
            if (service == null || records == null || records.Count == 0)
            {
                return result;
            }

            List<GameAudioInfo> all = GetAllMusicList(service);
            MusicSettingV2 setting = GetMusicSetting();
            if (all == null || setting == null)
            {
                return result;
            }

            AudioTag currentTag = setting.CurrentAudioTag != null ? setting.CurrentAudioTag.Value : AudioTag.All;
            Dictionary<long, GameAudioInfo> remoteBySongId = new Dictionary<long, GameAudioInfo>();
            bool shouldMarkUiDirty = false;

            for (int i = 0; i < all.Count; i++)
            {
                GameAudioInfo item = all[i];
                long songId;
                if (item != null && RemoteTracks.TryGetSongId(item, out songId))
                {
                    remoteBySongId[songId] = item;
                }
            }

            for (int i = 0; i < records.Count; i++)
            {
                RemoteTrackRecord record = records[i];
                if (record == null || record.SongId <= 0)
                {
                    continue;
                }

                record.Uuid = string.IsNullOrEmpty(record.Uuid) ? RemoteTracks.BuildUuid(record.SongId) : record.Uuid;
                GameAudioInfo existing;
                if (remoteBySongId.TryGetValue(record.SongId, out existing) && existing != null)
                {
                    string newTitle = string.IsNullOrEmpty(record.Title) ? "网易云歌曲 " + record.SongId : record.Title;
                    string newCredit = RemoteTracks.FormatCredit(record.Artist, record.IsTrial);
                    bool changed = !string.Equals(existing.Title, newTitle, StringComparison.Ordinal)
                        || !string.Equals(existing.Credit, newCredit, StringComparison.Ordinal);

                    bool favorite = existing.Tag.HasFlagFast(AudioTag.Favorite);
                    AudioTag newTag = AudioTag.Local;
                    if (favorite)
                    {
                        newTag |= AudioTag.Favorite;
                    }

                    if (changed)
                    {
                        existing.Title = newTitle;
                        existing.Credit = newCredit;
                    }

                    if (existing.Tag != newTag)
                    {
                        existing.Tag = newTag;
                        changed = true;
                    }

                    bool shouldShow = currentTag.HasFlagFast(existing.Tag) && IsMusicVisible(service, existing);
                    if (changed)
                    {
                        result.MetadataChanged++;
                        if (shouldShow)
                        {
                            shouldMarkUiDirty = true;
                        }
                    }

                    existing.IsUnlocked = true;
                    if (existing.PathType != AudioMode.Normal)
                    {
                        existing.PathType = AudioMode.Normal;
                    }

                    result.Updated++;
                    EnsureShuffleMembership(service, all, existing);
                    EnsureCurrentMembership(service, existing, shouldShow);
                    if (!setting.PlaylistOrder.Contains(existing.UUID))
                    {
                        setting.PlaylistOrder.Add(existing.UUID);
                    }

                    continue;
                }

                GameAudioInfo created = RemoteTracks.CreateGameAudioInfo(record, _ => AudioTag.Local);
                AddMusicEntry(service, created);
                remoteBySongId[record.SongId] = created;

                if (!setting.PlaylistOrder.Contains(created.UUID))
                {
                    setting.PlaylistOrder.Add(created.UUID);
                }

                List<GameAudioInfo> shuffle = GetShuffleList(service);
                if (shuffle != null && !shuffle.Contains(created))
                {
                    shuffle.Add(created);
                }

                bool shouldShowCreated = currentTag.HasFlagFast(created.Tag) && IsMusicVisible(service, created);
                if (shouldShowCreated)
                {
                    if (!service.CurrentPlayList.Contains(created))
                    {
                        service.CurrentPlayList.Add(created);
                    }

                    result.VisibleAdded++;
                }

                result.Added++;
            }

            service.SetIsAllExcludedMusicFromPlaylist();

            if (result.VisibleAdded > 0)
            {
                SetPropertyPrivate(DirtyForImportProperty, service, true);
            }

            if (shouldMarkUiDirty || result.VisibleAdded > 0)
            {
                MarkMusicUiDirty();
            }

            SaveMusicSetting();
            return result;
        }

        public static void PlayRemoteArgumentAsync(MusicService service, GameAudioInfo audioInfo, MusicChangeKind changeKind)
        {
            if (service == null || audioInfo == null)
            {
                return;
            }

            RunPlayOperationAsync(service, audioInfo, changeKind, false).Forget();
        }

        public static void PlayRemoteInPlaylistAsync(MusicService service, int index, GameAudioInfo target)
        {
            if (service == null || target == null)
            {
                return;
            }

            RunPlayOperationAsync(service, target, MusicChangeKind.Manual, true).Forget();
        }

        public static void ResumeRemoteAsync(MusicService service)
        {
            if (service == null)
            {
                return;
            }

            RunResumeOperationAsync(service).Forget();
        }

        public static bool TryPlayRemoteInPlaylist(MusicService service, int index, out GameAudioInfo target)
        {
            target = null;
            if (service == null || service.CurrentPlayList == null || index < 0 || index >= service.CurrentPlayList.Count)
            {
                return false;
            }

            GameAudioInfo info = service.CurrentPlayList[index];
            if (info == null || !RemoteTracks.IsRemote(info) || RemoteAudioService.IsUsableClip(info.AudioClip))
            {
                return false;
            }

            target = info;
            NotifyUserPlayIntent();
            return true;
        }

        public static int ClearImportedMusic()
        {
            var service = _currentService;
            var all = service == null ? null : GetAllMusicList(service);
            var setting = GetMusicSetting();
            if (all == null || service.CurrentPlayList == null || setting == null)
                throw new InvalidOperationException("Playlist unavailable");

            var records = RemoteTrackStore.Snapshot();
            if (records.Count == 0) return 0;
            var ids = new HashSet<long>(records.Select(r => r.SongId));
            var uuids = new HashSet<string>(ids.Select(RemoteTracks.BuildUuid), StringComparer.Ordinal);
            bool Matches(GameAudioInfo item) =>
                RemoteTracks.TryGetSongId(item, out long id) && ids.Contains(id);

            var shuffle = GetShuffleList(service);
            var removed = new HashSet<GameAudioInfo>(all.Where(Matches));
            if (shuffle != null) removed.UnionWith(shuffle.Where(Matches));
            foreach (var item in service.CurrentPlayList)
                if (Matches(item)) removed.Add(item);
            bool stop = Matches(service.PlayingMusic);
            if (stop) removed.Add(service.PlayingMusic);

            RemoteTrackStore.ClearWithBackup();
            CancelPlaybackOperation();
            if (stop) service.Stop();
            RemoteAudioService.ClearAll();
            all.RemoveAll(Matches);
            shuffle?.RemoveAll(Matches);
            for (int i = service.CurrentPlayList.Count - 1; i >= 0; i--)
                if (Matches(service.CurrentPlayList[i])) service.CurrentPlayList.RemoveAt(i);

            setting.FavoriteAudioUUIDs?.RemoveAll(uuids.Contains);
            setting.PlaylistOrder?.RemoveAll(uuids.Contains);
            setting.ExcludedFromPlaylistUUIDs?.RemoveAll(uuids.Contains);
            service.SetIsAllExcludedMusicFromPlaylist();
            SetPropertyPrivate(DirtyForRemoveProperty, service, true);
            MarkMusicUiDirty();
            SaveMusicSetting();

            var subject = RemoveLocalMusicSubjectField?.GetValue(service) as Subject<GameAudioInfo>;
            foreach (var item in removed)
            {
                try { subject?.OnNext(item); }
                catch (Exception ex) { NetEasePlaylistPlugin.Log.LogWarning("Removal notification: " + ex.GetType().Name); }
                try { item.Dispose(); }
                catch (Exception ex) { NetEasePlaylistPlugin.Log.LogWarning("Track cleanup: " + ex.GetType().Name); }
            }
            if (stop && _facilityMusic != null && _facilityMusic.MusicService == service && service.PlayingMusic == null)
                ShowPausedState();
            return records.Count;
        }

        public static void RemoveRemoteMusic(MusicService service, GameAudioInfo music)
        {
            if (service == null || music == null)
            {
                return;
            }

            bool wasPlaying = service.PlayingMusic == music;
            long songId;
            RemoteTracks.TryGetSongId(music, out songId);

            if (wasPlaying)
            {
                service.Stop();
            }

            List<GameAudioInfo> all = GetAllMusicList(service);
            List<GameAudioInfo> shuffle = GetShuffleList(service);
            if (all != null)
            {
                all.Remove(music);
            }

            if (shuffle != null)
            {
                shuffle.Remove(music);
            }

            service.CurrentPlayList.Remove(music);
            service.SetIsAllExcludedMusicFromPlaylist();

            MusicSettingV2 setting = GetMusicSetting();
            if (setting != null)
            {
                setting.FavoriteAudioUUIDs.Remove(music.UUID);
                setting.PlaylistOrder.Remove(music.UUID);
                setting.ExcludedFromPlaylistUUIDs.Remove(music.UUID);
            }

            SetPropertyPrivate(DirtyForRemoveProperty, service, true);
            SaveMusicSetting();

            Subject<GameAudioInfo> subject = RemoveLocalMusicSubjectField != null
                ? RemoveLocalMusicSubjectField.GetValue(service) as Subject<GameAudioInfo>
                : null;
            subject?.OnNext(music);

            if (songId > 0)
            {
                RemoteAudioService.RemoveSong(songId);
                if (RemoteTrackStore.Remove(songId))
                {
                    RemoteTrackStore.Save();
                }
            }
            else
            {
                RemoteAudioService.CleanupDeferredClips();
            }

            music.Dispose();
        }

        private static async UniTask RunPlayOperationAsync(
            MusicService service,
            GameAudioInfo target,
            MusicChangeKind changeKind,
            bool playlistIndexMode)
        {
            CancellationTokenSource cancellation = BeginPlaybackOperation();
            CancellationToken token = cancellation.Token;
            try
            {
                long songId;
                if (!RemoteTracks.TryGetSongId(target, out songId))
                {
                    return;
                }

                AudioClip clip = await RemoteAudioService.GetOrLoadAsync(target, songId, token);
                if (clip == null)
                {
                    if (!token.IsCancellationRequested)
                    {
                        RecoverAfterPlaybackFailure(service, target, true);
                    }

                    return;
                }

                await UniTask.SwitchToMainThread();
                if (token.IsCancellationRequested || service != _currentService)
                {
                    return;
                }

                if (playlistIndexMode)
                {
                    int index = service.CurrentPlayList.IndexOf(target);
                    if (index >= 0)
                    {
                        service.PlayMusicInPlaylist(index);
                    }
                    else
                    {
                        service.PlayArugumentMusic(target, MusicChangeKind.Manual);
                    }
                }
                else
                {
                    service.PlayArugumentMusic(target, changeKind);
                }

                if (service.PlayingMusic != target || !RemoteAudioService.IsUsableClip(target.AudioClip))
                {
                    RecoverAfterPlaybackFailure(service, target, true);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                NetEasePlaylistPlugin.Log.LogWarning("Remote playback failed for song " + GetSafeSongId(target) + ": " + ex.GetType().Name);
                if (!token.IsCancellationRequested)
                {
                    RecoverAfterPlaybackFailure(service, target, true);
                }
            }
        }

        private static async UniTask RunResumeOperationAsync(MusicService service)
        {
            CancellationTokenSource cancellation = BeginPlaybackOperation();
            CancellationToken token = cancellation.Token;
            GameAudioInfo target = service != null ? service.PlayingMusic : null;
            try
            {
                if (target == null)
                {
                    return;
                }

                long songId;
                if (!RemoteTracks.TryGetSongId(target, out songId))
                {
                    return;
                }

                AudioClip clip = await RemoteAudioService.GetOrLoadAsync(target, songId, token);
                if (clip == null)
                {
                    if (!token.IsCancellationRequested)
                    {
                        RecoverAfterPlaybackFailure(service, target, true);
                    }

                    return;
                }

                await UniTask.SwitchToMainThread();
                if (token.IsCancellationRequested || service != _currentService || service.PlayingMusic != target)
                {
                    return;
                }

                service.UnPause();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                NetEasePlaylistPlugin.Log.LogWarning("Remote resume failed for song " + GetSafeSongId(target) + ": " + ex.GetType().Name);
                if (!token.IsCancellationRequested)
                {
                    RecoverAfterPlaybackFailure(service, target, true);
                }
            }
        }

        private static CancellationTokenSource BeginPlaybackOperation()
        {
            CancelPlaybackOperation();
            CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(Application.exitCancellationToken);
            _playbackCancellation = cts;
            return cts;
        }

        private static void CancelPlaybackOperation()
        {
            CancellationTokenSource cts = _playbackCancellation;
            _playbackCancellation = null;
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (Exception)
            {
            }

            cts.Dispose();
        }

        private static void RecoverAfterPlaybackFailure(MusicService service, GameAudioInfo target, bool restoreStartSetting)
        {
            if (service == null || _facilityMusic == null || _facilityMusic.MusicService != service)
            {
                return;
            }

            if (service.PlayingMusic == target && !RemoteAudioService.IsUsableClip(target.AudioClip))
            {
                service.Stop();
            }

            if (service.PlayingMusic != null)
            {
                return;
            }

            MusicSettingV2 setting = GetMusicSetting();
            if (restoreStartSetting && setting != null)
            {
                setting.IsGameStartPlayMusic = false;
                SaveMusicSetting();
            }

            ShowPausedState();
        }

        private static void ShowPausedState()
        {
            SetMainState(_facilityMusic, "Pause");
            if (ChangePauseUiMethod != null)
            {
                ChangePauseUiMethod.Invoke(_facilityMusic, null);
            }
        }

        private static void AddMusicEntry(MusicService service, GameAudioInfo info)
        {
            if (service == null || info == null || AddMusicEntryMethod == null)
            {
                return;
            }

            AddMusicEntryMethod.Invoke(service, new object[] { info });
        }

        private static List<GameAudioInfo> ReorderByPlaylist(
            MusicSettingV2 setting,
            List<GameAudioInfo> all,
            HashSet<string> masterUuids)
        {
            if (all == null || all.Count <= 1)
            {
                return all != null ? all.ToList() : new List<GameAudioInfo>();
            }

            List<string> order = setting != null ? setting.PlaylistOrder : null;
            return all
                .Select((item, index) => new
                {
                    Item = item,
                    Index = item != null && order != null ? order.IndexOf(item.UUID) : -1,
                    IsMaster = item != null && masterUuids != null && masterUuids.Contains(item.UUID),
                    Original = index
                })
                .OrderBy(x => x.Index)
                .ThenBy(x => x.IsMaster)
                .ThenBy(x => x.Original)
                .Select(x => x.Item)
                .ToList();
        }

        private static void EnsureShuffleMembership(MusicService service, List<GameAudioInfo> all, GameAudioInfo info)
        {
            List<GameAudioInfo> shuffle = GetShuffleList(service);
            if (shuffle != null && !shuffle.Contains(info))
            {
                shuffle.Add(info);
            }
        }

        private static void EnsureCurrentMembership(MusicService service, GameAudioInfo info, bool shouldShow)
        {
            if (service == null || info == null)
            {
                return;
            }

            if (shouldShow)
            {
                if (!service.CurrentPlayList.Contains(info))
                {
                    service.CurrentPlayList.Add(info);
                }
            }
            else if (service.CurrentPlayList.Contains(info))
            {
                service.CurrentPlayList.Remove(info);
            }
        }

        private static bool IsMusicVisible(MusicService service, GameAudioInfo music)
        {
            if (music == null || service == null || IsMusicVisibleMethod == null)
            {
                return true;
            }

            try
            {
                return (bool)IsMusicVisibleMethod.Invoke(service, new object[] { music });
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static List<GameAudioInfo> GetAllMusicList(MusicService service)
        {
            return service != null && AllMusicListField != null
                ? AllMusicListField.GetValue(service) as List<GameAudioInfo>
                : null;
        }

        private static List<GameAudioInfo> GetShuffleList(MusicService service)
        {
            return service != null && ShuffleListField != null
                ? ShuffleListField.GetValue(service) as List<GameAudioInfo>
                : null;
        }

        private static MusicSettingV2 GetMusicSetting()
        {
            return SaveDataManager.HasInstance ? SaveDataManager.Instance.MusicSetting : null;
        }

        private static void SaveMusicSetting()
        {
            if (SaveDataManager.HasInstance)
            {
                SaveDataManager.Instance.SaveMusicSetting();
            }
        }

        private static void SetPropertyPrivate(PropertyInfo property, object target, object value)
        {
            if (property == null || target == null)
            {
                return;
            }

            try
            {
                property.SetValue(target, value, null);
            }
            catch (Exception)
            {
            }
        }

        private static void SetMainState(FacilityMusic facility, string stateName)
        {
            if (facility == null || FacilityMainStateField == null)
            {
                return;
            }

            Type enumType = FacilityMainStateField.FieldType;
            if (enumType.IsEnum)
            {
                FacilityMainStateField.SetValue(facility, Enum.Parse(enumType, stateName));
            }
        }

        internal static void MarkMusicUiDirty()
        {
            if (MusicUiDirtyField == null)
            {
                return;
            }

            MusicUI[] components = Resources.FindObjectsOfTypeAll<MusicUI>();
            for (int i = 0; i < components.Length; i++)
            {
                MusicUI ui = components[i];
                if (ui != null && ui.gameObject != null && ui.gameObject.scene.IsValid())
                {
                    MusicUiDirtyField.SetValue(ui, true);
                }
            }
        }

        private static long GetSafeSongId(GameAudioInfo info)
        {
            long songId;
            return RemoteTracks.TryGetSongId(info, out songId) ? songId : 0;
        }
    }
}


