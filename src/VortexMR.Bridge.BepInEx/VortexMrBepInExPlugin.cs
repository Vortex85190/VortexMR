using BepInEx;
using UnityEngine;

namespace VortexMR.Bridge
{
    /// <summary>
    /// Universal BepInEx 5 plugin entry point for ANY Unity VR game
    /// (Gorilla Tag, Blade &amp; Sorcery, H3VR, VTOL VR, Phasmophobia, Pistol Whip, Synth Riders, etc.).
    /// </summary>
    [BepInPlugin("com.vortex85190.vortexmr", "VortexMR Universal Bridge", "1.0.0")]
    public sealed class VortexMrBepInExPlugin : BaseUnityPlugin
    {
        private GameObject _host;

        private void Awake()
        {
            if (_host != null) return;
            _host = new GameObject("[VortexMR] BridgeHost");
            DontDestroyOnLoad(_host);
            _host.AddComponent<VortexMrBridgeBehaviour>();
        }

        private void OnDestroy()
        {
            if (_host != null)
            {
                Destroy(_host);
                _host = null;
            }
        }
    }
}
