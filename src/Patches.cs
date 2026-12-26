using System;
using System.Threading;
using Bulbul;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace NetEasePlaylistImport
{
    [HarmonyPatch(typeof(GameAudioInfo), nameof(GameAudioInfo.GetAudioClip))]
    internal static class GameAudioInfoGetAudioClipPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(GameAudioInfo __instance, CancellationToken ct, ref UniTask<AudioClip> __result)
        {
            if (__instance == null)
            {
                return true;
            }

            long songId;
            if (!RemoteTracks.TryGetSongId(__instance, out songId))
            {
                return true;
            }

            __result = RemoteAudioService.GetOrLoadAsync(__instance, songId, ct);
            return false;
        }
    }

    [HarmonyPatch(typeof(GameAudioInfo), nameof(GameAudioInfo.UnloadAudioClip))]
    internal static class GameAudioInfoUnloadAudioClipPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(GameAudioInfo __instance)
        {
            return __instance == null || !RemoteTracks.IsRemote(__instance);
        }
    }

    [HarmonyPatch(typeof(MusicService), nameof(MusicService.Load))]
    internal static class MusicServiceLoadPatch
    {
        [HarmonyPostfix]
        private static void Postfix(MusicService __instance)
        {
            MusicServiceBridge.InjectRemoteIntoLoadedList(__instance);
        }
    }

    [HarmonyPatch(typeof(MusicService), nameof(MusicService.RemoveLocalMusicItem))]
    internal static class MusicServiceRemoveLocalMusicItemPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(MusicService __instance, GameAudioInfo music)
        {
            if (music == null)
            {
                return true;
            }

            long songId;
            if (!RemoteTracks.TryGetSongId(music, out songId))
            {
                return true;
            }

            MusicServiceBridge.RemoveRemoteMusic(__instance, music);
            return false;
        }
    }

    [HarmonyPatch(typeof(MusicService), nameof(MusicService.PlayArugumentMusic))]
    internal static class MusicServicePlayArgumentMusicPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(MusicService __instance, GameAudioInfo audioInfo, MusicChangeKind changeKind)
        {
            if (audioInfo == null || !RemoteTracks.IsRemote(audioInfo))
            {
                return true;
            }

            if (RemoteAudioService.IsUsableClip(audioInfo.AudioClip))
            {
                return true;
            }

            MusicServiceBridge.PlayRemoteArgumentAsync(__instance, audioInfo, changeKind);
            return false;
        }
    }

    [HarmonyPatch(typeof(MusicService), nameof(MusicService.PlayMusicInPlaylist))]
    internal static class MusicServicePlayMusicInPlaylistPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(MusicService __instance, int index, ref bool __result)
        {
            GameAudioInfo target;
            if (!MusicServiceBridge.TryPlayRemoteInPlaylist(__instance, index, out target))
            {
                return true;
            }

            __result = true;
            MusicServiceBridge.PlayRemoteInPlaylistAsync(__instance, index, target);
            return false;
        }
    }

    [HarmonyPatch(typeof(MusicService), nameof(MusicService.UnPause))]
    internal static class MusicServiceUnPausePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(MusicService __instance)
        {
            GameAudioInfo playing = __instance != null ? __instance.PlayingMusic : null;
            if (playing == null || !RemoteTracks.IsRemote(playing) || RemoteAudioService.IsUsableClip(playing.AudioClip))
            {
                return true;
            }

            MusicServiceBridge.ResumeRemoteAsync(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.Setup))]
    internal static class FacilityMusicSetupPatch
    {
        [HarmonyPostfix]
        private static void Postfix(FacilityMusic __instance)
        {
            try
            {
                MusicServiceBridge.Attach(__instance);
            }
            catch (Exception ex)
            {
                if (NetEasePlaylistPlugin.Log != null)
                {
                    NetEasePlaylistPlugin.Log.LogWarning(
                        "Failed to attach music service bridge: " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            NetEaseImportButtonInjector.EnsureInjected(logFailure: true);
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.Activate))]
    internal static class FacilityMusicActivatePatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            NetEaseImportButtonInjector.EnsureInjected(logFailure: true);
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.UpdateFacility))]
    internal static class FacilityMusicUpdatePatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            NetEaseImportButtonInjector.EnsureInjected(logFailure: true);
        }
    }

    [HarmonyPatch(typeof(MusicPlayListTabUI), nameof(MusicPlayListTabUI.Setup))]
    internal static class MusicPlayListTabSetupPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            NetEaseImportButtonInjector.EnsureInjected(logFailure: true);
        }
    }

    [HarmonyPatch(typeof(MusicPlayListTabUI), nameof(MusicPlayListTabUI.UpdateProgressBar))]
    internal static class MusicPlayListTabUpdateProgressPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            NetEaseImportButtonInjector.EnsureInjected(logFailure: true);
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.Release))]
    internal static class FacilityMusicReleasePatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            NetEaseImportModal.Cleanup();
            NetEaseImportButtonInjector.Cleanup();
            MusicServiceBridge.Detach();
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.UnPauseMusic))]
    internal static class FacilityMusicUnPauseMusicPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            MusicServiceBridge.NotifyUserPlayIntent();
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.OnClickButtonPlayOrPauseMusic))]
    internal static class FacilityMusicPlayOrPausePatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            MusicServiceBridge.NotifyUserPlayIntent();
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.OnClickButtonPlayListPlayMusicButton))]
    internal static class FacilityMusicPlaylistCellClickPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            MusicServiceBridge.NotifyUserPlayIntent();
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.PlayMusic))]
    internal static class FacilityMusicPlayMusicPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            MusicServiceBridge.NotifyUserPlayIntent();
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.PlayShuffle))]
    internal static class FacilityMusicPlayShufflePatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            MusicServiceBridge.NotifyUserPlayIntent();
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.OnClickButtonSkip))]
    internal static class FacilityMusicSkipPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            MusicServiceBridge.NotifyUserPlayIntent();
        }
    }

    [HarmonyPatch(typeof(FacilityMusic), nameof(FacilityMusic.OnClickButtonBack))]
    internal static class FacilityMusicBackPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            MusicServiceBridge.NotifyUserPlayIntent();
        }
    }
}
