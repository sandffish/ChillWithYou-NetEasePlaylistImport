using System;
using System.IO;
using UnityEngine;

namespace NetEasePlaylistImport
{
    internal static class RuntimeHost
    {
        private static float _nextCheck;
        private static bool _started;
        private static bool _found;

        public static void Start()
        {
            Canvas.preWillRenderCanvases += Check;
        }

        public static void Stop()
        {
            Canvas.preWillRenderCanvases -= Check;
        }

        internal static void Trace(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(BepInEx.Paths.BepInExRootPath, "NetEaseUI.log"),
                    DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void Check()
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextCheck) return;
            _nextCheck = now + 0.5f;
            if (!_started)
            {
                _started = true;
                Trace("Canvas rendering");
            }
            bool found = NetEaseImportButtonInjector.EnsureInjected(true);
            if (found != _found) Trace("Button present: " + found);
            _found = found;
        }
    }
}
