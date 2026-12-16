using IPA;
using UnityEngine;
using IPALogger = IPA.Logging.Logger;

namespace VortexMR.Bridge
{
    [Plugin(RuntimeOptions.SingleStartInit)]
    public class Plugin
    {
        internal static IPALogger Log { get; private set; }
        private GameObject _host;

        [Init]
        public void Init(IPALogger logger)
        {
            Log = logger;
            Log?.Info("VortexMR Bridge initialisé (compatibilité universelle Beat Saber Unity 2018 -> Unity 6).");
        }

        [OnStart]
        public void OnApplicationStart()
        {
            if (_host != null) return;
            _host = new GameObject("[VortexMR] BridgeHost");
            Object.DontDestroyOnLoad(_host);
            _host.AddComponent<VortexMrBridgeBehaviour>();
        }

        [OnExit]
        public void OnApplicationQuit()
        {
            if (_host != null)
            {
                Object.Destroy(_host);
                _host = null;
            }
        }
    }
}
