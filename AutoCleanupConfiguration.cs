using System.Xml.Serialization;
using Rocket.API;

namespace AutoCleanup
{
    /// <summary>
    /// RocketMod serializes this to Plugins/AutoCleanup/AutoCleanup.configuration.xml.
    /// The [XmlRoot] makes the root element &lt;AutoCleanup&gt; exactly as specified.
    /// </summary>
    [XmlRoot("AutoCleanup")]
    public sealed class AutoCleanupConfiguration : IRocketPluginConfiguration
    {
        public bool Enabled;
        public int CheckIntervalSeconds;
        public int PlayerDropSeconds;
        public int ZombieDropSeconds;
        public bool IgnoreMapItems;
        public bool DebugLogs;

        public void LoadDefaults()
        {
            Enabled = true;
            CheckIntervalSeconds = 30;
            PlayerDropSeconds = 300; // 5 minutes
            ZombieDropSeconds = 120; // 2 minutes
            IgnoreMapItems = true;
            DebugLogs = true;
        }
    }
}
