using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bulbul;
using BepInEx;
using Newtonsoft.Json;

namespace NetEasePlaylistImport
{
    [Serializable]
    internal sealed class RemoteTrackRecord
    {
        public long SongId;
        public string Uuid = "";
        public string Title = "";
        public string Artist = "";
        public string PlaylistId = "";
        public string PlaylistName = "";
        public bool IsTrial;
    }

    [Serializable]
    internal sealed class ModStateFile
    {
        public int Version = 1;
        public List<RemoteTrackRecord> Tracks = new List<RemoteTrackRecord>();
    }

    internal static class RemoteTracks
    {
        public const string UuidPrefix = "netease-";
        public const string LocalPathPrefix = "netease://song/";

        public static string BuildUuid(long songId)
        {
            return UuidPrefix + songId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string BuildLocalPath(long songId)
        {
            return LocalPathPrefix + songId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static bool IsRemote(GameAudioInfo info)
        {
            if (info == null)
            {
                return false;
            }

            return (!string.IsNullOrEmpty(info.UUID) && info.UUID.StartsWith(UuidPrefix, StringComparison.Ordinal))
                || (!string.IsNullOrEmpty(info.LocalPath) && info.LocalPath.StartsWith(LocalPathPrefix, StringComparison.Ordinal));
        }

        public static bool TryGetSongId(GameAudioInfo info, out long songId)
        {
            songId = 0;
            if (info == null)
            {
                return false;
            }

            string value = null;
            if (!string.IsNullOrEmpty(info.LocalPath) && info.LocalPath.StartsWith(LocalPathPrefix, StringComparison.Ordinal))
            {
                value = info.LocalPath.Substring(LocalPathPrefix.Length);
            }
            else if (!string.IsNullOrEmpty(info.UUID) && info.UUID.StartsWith(UuidPrefix, StringComparison.Ordinal))
            {
                value = info.UUID.Substring(UuidPrefix.Length);
            }

            return !string.IsNullOrEmpty(value)
                && long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out songId)
                && songId > 0;
        }

        public static GameAudioInfo CreateGameAudioInfo(RemoteTrackRecord record, Func<string, AudioTag> tagResolver)
        {
            string uuid = string.IsNullOrEmpty(record.Uuid) ? BuildUuid(record.SongId) : record.Uuid;
            return new GameAudioInfo
            {
                IsUnlocked = true,
                IsManualUnlocked = false,
                PathType = AudioMode.Normal,
                AudioClip = null,
                Tag = tagResolver != null ? tagResolver(uuid) : AudioTag.Local,
                Title = string.IsNullOrEmpty(record.Title) ? "网易云歌曲 " + record.SongId : record.Title,
                Credit = FormatCredit(record.Artist, record.IsTrial),
                LocalPath = BuildLocalPath(record.SongId),
                UUID = uuid,
                OverwriteTitleForMobile = null,
                OverwriteCreditForMobile = null
            };
        }

        public static string FormatCredit(string artist, bool isTrial)
        {
            string cleanArtist = string.IsNullOrWhiteSpace(artist) ? "未知艺人" : artist.Trim();
            return isTrial ? cleanArtist + " · 试听30秒" : cleanArtist;
        }
    }

    internal static class RemoteTrackStore
    {
        private static readonly object SyncRoot = new object();
        private static readonly List<RemoteTrackRecord> Tracks = new List<RemoteTrackRecord>();

        public static string StatePath
        {
            get { return Path.Combine(Paths.ConfigPath, "NetEasePlaylistImport", "state.json"); }
        }

        public static void Initialize()
        {
            lock (SyncRoot)
            {
                Tracks.Clear();
                try
                {
                    string path = StatePath;
                    if (!File.Exists(path))
                    {
                        return;
                    }

                    string json = File.ReadAllText(path);
                    ModStateFile state = JsonConvert.DeserializeObject<ModStateFile>(json);
                    if (state == null || state.Tracks == null)
                    {
                        return;
                    }

                    HashSet<long> seenSongIds = new HashSet<long>();
                    foreach (RemoteTrackRecord record in state.Tracks)
                    {
                        if (record == null || record.SongId <= 0 || !seenSongIds.Add(record.SongId))
                        {
                            continue;
                        }

                        record.Uuid = string.IsNullOrEmpty(record.Uuid) ? RemoteTracks.BuildUuid(record.SongId) : record.Uuid;
                        record.Title = string.IsNullOrEmpty(record.Title) ? "网易云歌曲 " + record.SongId : record.Title;
                        record.Artist = record.Artist ?? "";
                        record.PlaylistId = record.PlaylistId ?? "";
                        record.PlaylistName = record.PlaylistName ?? "";
                        Tracks.Add(record);
                    }

                    NetEasePlaylistPlugin.Log.LogInfo("Loaded remote track state: " + Tracks.Count + " entries");
                }
                catch (Exception ex)
                {
                    Tracks.Clear();
                    NetEasePlaylistPlugin.Log.LogWarning("Remote track state was unreadable and has been ignored: " + ex.GetType().Name);
                }
            }
        }

        public static List<RemoteTrackRecord> Snapshot()
        {
            lock (SyncRoot)
            {
                return Tracks.Select(Clone).ToList();
            }
        }

        public static bool Contains(long songId)
        {
            lock (SyncRoot)
            {
                return Tracks.Any(x => x.SongId == songId);
            }
        }

        public static void Upsert(RemoteTrackRecord record)
        {
            if (record == null || record.SongId <= 0)
            {
                return;
            }

            lock (SyncRoot)
            {
                record.Uuid = string.IsNullOrEmpty(record.Uuid) ? RemoteTracks.BuildUuid(record.SongId) : record.Uuid;
                int index = Tracks.FindIndex(x => x.SongId == record.SongId);
                if (index >= 0)
                {
                    Tracks[index] = Clone(record);
                }
                else
                {
                    Tracks.Add(Clone(record));
                }
            }
        }

        public static bool Remove(long songId)
        {
            lock (SyncRoot)
            {
                return Tracks.RemoveAll(x => x.SongId == songId) > 0;
            }
        }

        public static int Count
        {
            get { lock (SyncRoot) return Tracks.Count; }
        }

        public static void ClearWithBackup()
        {
            lock (SyncRoot)
            {
                if (Tracks.Count == 0) return;
                string path = StatePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string backup = Path.Combine(Path.GetDirectoryName(path), "state.before-clear.json");
                string temp = path + ".clear.tmp";
                // Include unsaved imports. Commit the empty state only after the backup succeeds.
                var previous = new ModStateFile { Version = 1, Tracks = Tracks };
                File.WriteAllText(temp, JsonConvert.SerializeObject(previous, Formatting.Indented));
                if (File.Exists(backup)) File.Replace(temp, backup, null);
                else File.Move(temp, backup);
                File.WriteAllText(temp, JsonConvert.SerializeObject(new ModStateFile { Version = 1 }));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                Tracks.Clear();
            }
        }

        public static bool Save()
        {
            List<RemoteTrackRecord> snapshot;
            lock (SyncRoot)
            {
                snapshot = Tracks.Select(Clone).ToList();
            }

            string path = StatePath;
            string directory = Path.GetDirectoryName(path);
            string tempPath = path + ".tmp";
            try
            {
                Directory.CreateDirectory(directory);
                ModStateFile state = new ModStateFile { Version = 1, Tracks = snapshot };
                File.WriteAllText(tempPath, JsonConvert.SerializeObject(state, Formatting.Indented));
                if (File.Exists(path))
                {
                    File.Replace(tempPath, path, null);
                }
                else
                {
                    File.Move(tempPath, path);
                }

                return true;
            }
            catch (Exception ex)
            {
                NetEasePlaylistPlugin.Log.LogWarning("Failed to save remote track state: " + ex.GetType().Name);
                try
                {
                    if (File.Exists(tempPath))
                    {
                        if (File.Exists(path))
                        {
                            File.Copy(tempPath, path, true);
                        }
                        else
                        {
                            File.Move(tempPath, path);
                        }

                        File.Delete(tempPath);
                        return true;
                    }
                }
                catch (Exception)
                {
                }

                return false;
            }
        }

        private static RemoteTrackRecord Clone(RemoteTrackRecord source)
        {
            if (source == null)
            {
                return null;
            }

            return new RemoteTrackRecord
            {
                SongId = source.SongId,
                Uuid = source.Uuid ?? "",
                Title = source.Title ?? "",
                Artist = source.Artist ?? "",
                PlaylistId = source.PlaylistId ?? "",
                PlaylistName = source.PlaylistName ?? "",
                IsTrial = source.IsTrial
            };
        }
    }
}

