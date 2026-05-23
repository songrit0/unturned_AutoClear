using System.Collections.Generic;
using Rocket.API;
using Rocket.Unturned.Chat;
using Rocket.Unturned.Player;
using UnityEngine;

namespace AutoCleanup
{
    /// <summary>
    /// /autocleanup - admin command that runs a cleanup pass immediately
    /// (removes drops that have already expired) instead of waiting for the
    /// next timer tick, and reports how many were removed.
    /// </summary>
    public sealed class CommandAutoCleanup : IRocketCommand
    {
        public AllowedCaller AllowedCaller { get { return AllowedCaller.Both; } }
        public string Name { get { return "autocleanup"; } }
        public string Help { get { return "Run an item cleanup pass now and report the count."; } }
        public string Syntax { get { return ""; } }
        public List<string> Aliases { get { return new List<string> { "acleanup" }; } }
        public List<string> Permissions { get { return new List<string> { "autocleanup.run" }; } }

        public void Execute(IRocketPlayer caller, string[] command)
        {
            AutoCleanup plugin = AutoCleanup.Instance;
            if (plugin == null)
            {
                Reply(caller, "AutoCleanup is not loaded.", Color.red);
                return;
            }

            int deleted = plugin.RunCleanup();
            Reply(caller, string.Format(
                "AutoCleanup: removed {0} expired drop(s). Now tracking {1}.",
                deleted, plugin.TrackedCount), Color.green);
        }

        private static void Reply(IRocketPlayer caller, string message, Color color)
        {
            if (caller is UnturnedPlayer)
                UnturnedChat.Say(caller, message, color);
            else
                Rocket.Core.Logging.Logger.Log("[AutoCleanup] " + message);
        }
    }
}
