using UnityEngine;

namespace DeathWish.Client
{
    [CreateAssetMenu(menuName = "DeathWish/Settings/Server Connection")]
    public sealed class ServerConnectionSettings : ScriptableObject
    {
        [SerializeField] private string _host = "127.0.0.1";
        [SerializeField, Range(1, 65535)] private int _port = 17779;
        [SerializeField, Range(1, 65535)] private int _practicePort = 17781;

        private static ServerConnectionSettings _settings;
        private static string _hostOverride;
        private static int _portOverride;

        private static ServerConnectionSettings Settings
        {
            get
            {
                if (_settings == null)
                {
                    _settings = Resources.Load<ServerConnectionSettings>("ServerConnectionSettings");
                }
                return _settings;
            }
        }

        public static string Host => _hostOverride ?? (Settings != null ? Settings._host.Trim() : "127.0.0.1");
        public static int Port => _portOverride > 0 ? _portOverride : (Settings != null ? Settings._port : 17779);
        public static int PracticePort => Settings != null ? Settings._practicePort : 17781;

        /// <summary>Applies menu overrides for this application session on the Unity main thread.</summary>
        public static void SetSessionEndpoint(string host, int port)
        {
            _hostOverride = host;
            _portOverride = port;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSession()
        {
            _settings = null;
            _hostOverride = null;
            _portOverride = 0;
        }
    }
}
