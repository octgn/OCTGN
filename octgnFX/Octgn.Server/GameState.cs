using Octgn.Data;
using Octgn.Library.Verification;
using Octgn.Online.Hosting;
using System;
using System.Collections.Generic;

namespace Octgn.Server
{
    public class GameState
    {
        public HostedGame Game { get; set; }

        public int TurnNumber { get; set; }

        public byte PhaseNumber { get; set; }

        public int IsMuted { get; set; }

        public byte LastPlayerId { get; set; }

        /// <summary>
        /// How the players' game files are verified at this table. It is fixed when the host joins.
        /// </summary>
        public TableVerification Verification { get; set; } = TableVerification.Unknown;

        /// <summary>
        /// The fingerprint every player is compared with. See <see cref="ClientFingerprint.Value"/>.
        /// </summary>
        public string TableFingerprint { get; set; } = string.Empty;

        public GameSettings Settings { get; set; } = new GameSettings();

        public PlayerCollection Players { get; set; }

        public HashSet<byte> TurnStopPlayers { get; set; } = new HashSet<byte>();

        public HashSet<Tuple<byte, byte>> PhaseStops { get; set; } = new HashSet<Tuple<byte, byte>>();

        public GameState(HostedGame game, GameContext context) {
            Players = new PlayerCollection(context);
            Game = game;
            Settings.AllowSpectators = game.Spectators;
        }

        public byte NextPlayerId() => ++LastPlayerId;
    }
}
