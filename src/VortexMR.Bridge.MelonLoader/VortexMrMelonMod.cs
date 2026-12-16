using MelonLoader;
using UnityEngine;
using VortexMR.Bridge;

[assembly: MelonInfo(typeof(VortexMrMelonMod), "VortexMR Universal Bridge", "1.0.0", "Vortex85190")]
[assembly: MelonGame(null, null)]

namespace VortexMR.Bridge
{
    /// <summary>
    /// Universal MelonLoader entry point for ANY MelonLoader Unity VR game
    /// (BONELAB, BONEWORKS, Synth Riders, Pistol Whip, Audio Trip, RUMBLE, etc.).
    /// </summary>
    public sealed class VortexMrMelonMod : MelonMod
    {
        private GameObject _host;

        public override void OnInitializeMelon() => EnsureHost();

        public override void OnApplicationStart() => EnsureHost();

        private void EnsureHost()
        {
            if (_host != null) return;
            _host = new GameObject("[VortexMR] BridgeHost");
            Object.DontDestroyOnLoad(_host);
            _host.AddComponent<VortexMrBridgeBehaviour>();
        }

        public override void OnApplicationQuit()
        {
            if (_host != null)
            {
                Object.Destroy(_host);
                _host = null;
            }
        }
    }
}
