using System;
using Octgn.Library.Verification;

namespace Octgn.Server
{
    public class Config
    {
        public bool IsLocal { get; set; }
        public bool IsDebug { get; set; }
        public string ApiKey { get; set; }
        public int PlayerTimeoutSeconds { get; set; }
        public string ServerName { get; } = "OCTGN.NET";
        public Version ServerVersion { get; }

        /// <summary>
        /// What the hosting service knows about the published copy of the game this table plays.
        /// A server that no hosting service started, such as a LAN game, knows nothing.
        /// </summary>
        public PublishedGame Published { get; set; } = PublishedGame.None;

        /// <summary>
        /// The published copies of the other versions of the game that the hosting service
        /// knows. A player who has one of those versions is checked against it.
        /// </summary>
        public PublishedVersions PublishedVersions { get; set; } = PublishedVersions.None;

        public Config() {
            ServerVersion = this.GetType().Assembly.GetName().Version;
        }
    }
}