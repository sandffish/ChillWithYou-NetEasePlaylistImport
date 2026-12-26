using System;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NetEasePlaylistImport
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class NetEasePlaylistPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "chill.neteaseplaylist";
        public const string PluginName = "NetEase Playlist Import";
        public const string PluginVersion = "1.1.0";

        private const string DefaultCookie = "os=pc; appver=2.9.7";


        public static ManualLogSource Log { get; private set; }
        public static string ConfiguredCookie { get; private set; }
        public static bool IncludeTrial { get; private set; }
        public static int RequestTimeoutSeconds { get; private set; }
        public static int MaxCachedClips { get; private set; }

        public static bool HasCookie => !string.IsNullOrWhiteSpace(ConfiguredCookie);

        private ConfigEntry<string> _cookieEntry;
        private ConfigEntry<bool> _includeTrialEntry;
        private ConfigEntry<int> _timeoutEntry;
        private ConfigEntry<int> _maxCachedClipsEntry;
        private Harmony _harmony;
        private void Awake()
        {
            Log = Logger;
            try
            {
                _cookieEntry = Config.Bind(
                    "Network",
                    "Cookie",
                    "",
                    "Optional NetEase Cloud Music cookie (for example MUSIC_U=...). Leave empty for anonymous access. Restart the game after changing this value.");
                _includeTrialEntry = Config.Bind(
                    "Import",
                    "IncludeTrial",
                    true,
                    "Import 30-second trial tracks when a full playback URL is not available.");
                _timeoutEntry = Config.Bind(
                    "Network",
                    "RequestTimeoutSeconds",
                    15,
                    "HTTP timeout in seconds for NetEase API and audio requests (5-60).");
                _maxCachedClipsEntry = Config.Bind(
                    "Playback",
                    "MaxCachedClips",
                    3,
                    "Maximum number of remote AudioClip objects kept in memory (1-8).");

                ConfiguredCookie = SanitizeCookie(_cookieEntry.Value);
                IncludeTrial = _includeTrialEntry.Value;
                RequestTimeoutSeconds = Clamp(_timeoutEntry.Value, 5, 60);
                MaxCachedClips = Clamp(_maxCachedClipsEntry.Value, 1, 8);

                RemoteTrackStore.Initialize();
                RemoteAudioService.Initialize(MaxCachedClips);

                _harmony = new Harmony(PluginGuid);
                _harmony.PatchAll(typeof(NetEasePlaylistPlugin).Assembly);

                RuntimeHost.Start();
                Application.quitting += Shutdown;

                Log.LogInfo("NetEase Playlist Import " + PluginVersion + " loaded. Cookie configured: " + HasCookie + ", include trial: " + IncludeTrial);
                int patchedMethodCount = 0;
                foreach (MethodBase patchedMethod in Harmony.GetAllPatchedMethods())
                {
                    patchedMethodCount++;
                }

                Log.LogInfo("[UI] Harmony active. Patched methods: " + patchedMethodCount);
                RuntimeHost.Trace("Canvas callback registered");
                NetEaseImportButtonInjector.EnsureInjected(logFailure: true);
            }
            catch (Exception ex)
            {
                if (Log != null)
                {
                    Log.LogError("Plugin startup failed: " + ex);
                }
            }
        }

        private void Shutdown()
        {
            Application.quitting -= Shutdown;
            RuntimeHost.Stop();
            RunCleanupStep(MusicServiceBridge.Detach);
            RunCleanupStep(NetEaseImportModal.Cleanup);
            RunCleanupStep(NetEaseImportButtonInjector.Cleanup);
            RunCleanupStep(RemoteAudioService.Shutdown);

            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
            }
        }

        private static void RunCleanupStep(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (Log != null)
                {
                    Log.LogWarning("Plugin shutdown cleanup failed: " + ex.GetType().Name);
                }
            }
        }

        public static string BuildCookieHeader()
        {
            string extra = SanitizeCookie(ConfiguredCookie);
            return string.IsNullOrEmpty(extra) ? DefaultCookie : DefaultCookie + "; " + extra;
        }

        private static string SanitizeCookie(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "";
            }

            string value = raw.Trim();
            if (value.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
            {
                value = value.Substring(7).Trim();
            }

            StringBuilder builder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (c == '\r' || c == '\n')
                {
                    if (builder.Length > 0 && builder[builder.Length - 1] != ';')
                    {
                        builder.Append(';');
                    }
                    continue;
                }

                if (c < 0x20 || c == 0x7F)
                {
                    continue;
                }

                builder.Append(c);
            }

            return builder.ToString().Trim();
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}


