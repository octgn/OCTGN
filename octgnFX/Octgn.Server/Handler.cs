/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using log4net;
using Octgn.Library.Localization;
using Octgn.Library.Verification;
using Octgn.Site.Api;
using Octgn.Site.Api.Models;

namespace Octgn.Server
{
    public sealed class Handler
    {
        internal static ILog Log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public bool GameStarted {
            get => _context.Game.Status == Online.Hosting.HostedGameStatus.GameInProgress;
            private set {
                if (_context.Game.Status == Online.Hosting.HostedGameStatus.GameInProgress) throw new InvalidOperationException("Can only start game once.");

                _context.Game.DateStarted = DateTimeOffset.Now;
                _context.Game.Status = Online.Hosting.HostedGameStatus.GameInProgress;
                Log.Info($"{_context.Game.GameName}: Game marked started.");
            }
        }

        public bool AcceptingNewPlayers => !GameStarted;

        private readonly GameContext _context;

        public Handler(GameContext context) {
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        private Player _player;

        public void SetPlayer(Player player) {
            _player = player ?? throw new ArgumentNullException(nameof(player));
        }

        public void Binary() {
            /* This never gets called. This message gets special treatment in the server. */
        }

        public void Error(string msg) {
            Debug.WriteLine(msg);
        }

        public void Start() {
            GameStarted = true;
            _context.Broadcaster.Start();
            // Just a precaution, shouldn't happen though.
            if (_context.State.Settings.AllowSpectators == false) {
                foreach (var p in _context.State.Players.Players) {
                    if (p.Settings.IsSpectator)
                        p.Rpc.Kick(L.D.ServerMessage__SpectatorsNotAllowed);
                }
            }
            if (_context.Config.IsLocal == false) {
                try {
                    var c = new ApiClient();
                    var req = new PutGameHistoryReq(_context.Config.ApiKey,
                        _context.Game.Id.ToString());
                    foreach (var p in _context.State.Players.Players.ToArray()) {
                        req.Usernames.Add(p.Nick);
                    }
                    c.CreateGameHistory(req);
                } catch (Exception e) {
                    Log.Error("Start Error creating Game History", e);
                }
            }
        }

        public void Settings(bool twoSidedTable, bool allowSpectators, bool muteSpectators, bool allowCardList) {
            var player = _player;

            if (player.Id != Player.HOSTPLAYERID) return;

            _context.State.Settings.AllowSpectators = allowSpectators;
            _context.State.Settings.MuteSpectators = muteSpectators;
            _context.State.Settings.AllowCardList = allowCardList;
            _context.Game.Spectators = allowSpectators;

            // We can't change this after the game is started, so don't change it
            if (!GameStarted)
                _context.State.Settings.UseTwoSidedTable = twoSidedTable;

            _context.Broadcaster.Settings(_context.State.Settings.UseTwoSidedTable, allowSpectators, muteSpectators, allowCardList);
        }

        public void PlayerSettings(byte player, bool invertedTable, bool spectator) {
            if (this.GameStarted) return;
            Player p;
            // The player may have left the game concurrently
            p = _context.State.Players.GetPlayer(player);
            if (p == null) return;
            p.Settings = new PlayerSettings(invertedTable, spectator);
        }

        public void ResetReq(bool isSoft) {
            _context.Reset(_player.Id, isSoft);
        }

        public void ChatReq(string text) {
            if (_player.Settings.IsSpectator && _context.State.Settings.MuteSpectators) {
                _player.Rpc.Error(L.D.ServerMessage__SpectatorsMuted);
                return;
            }
            _context.Broadcaster.Chat(_player.Id, text);
        }

        public void PrintReq(string text) {
            if (_player.Settings.IsSpectator && _context.State.Settings.MuteSpectators) {
                _player.Rpc.Error(L.D.ServerMessage__SpectatorsMuted);
                return;
            }
            _context.Broadcaster.Print(_player.Id, text);
        }

        private Random rnd = new Random();
        public void RandomReq(int min, int max) {
            var pi = _player;
            var result = rnd.Next(min, max + 1);
            pi.Rpc.Random(result);
        }


        public void CounterReq(int counter, int value, bool isScriptChange) {
            _context.Broadcaster.Counter(_player.Id, counter, value, isScriptChange);
        }

        private bool ValidateHello(string nick, ulong pkey, string client, Version clientVer, Version octgnVer, Guid lGameId,
                          Version gameVer, string password, bool spectator) {
            if (_context.State.Players.KickedPlayers.Contains(pkey)) {
                ErrorAndCloseConnection(L.D.ServerMessage__SpectatorsMuted);
                return false;
            }
            // One should say Hello only once
            if (_player.SaidHello) {
                ErrorAndCloseConnection(L.D.ServerMessage__SayHelloOnlyOnce);
                return false;
            }

            // Verify password
            if (_context.Game.HasPassword) {
                if (!password.Equals(_context.Game.Password)) {
                    ErrorAndCloseConnection(L.D.ServerMessage__IncorrectPassword);
                    return false;
                }
            }
            // Check if the versions are compatible
            if(clientVer.CompareTo(_context.Config.ServerVersion) < 0)
            {
                ErrorAndCloseConnection(string.Format(L.D.ServerMessage__IncompatibleOctgnClient_Format,
                                        _context.Config.ServerVersion, clientVer));
                return false;
            }

            // Check if the client wants to play the correct game
            if (lGameId != _context.Game.GameId) {
                Log.Warn($"User {nick} tried to say hello for the game id {lGameId}, but the game id {_context.Game.GameId} was expected.");
                ErrorAndCloseConnection(L.D.ServerMessage__InvalidGame_Format, _context.Game.GameName);
                return false;
            }
            // Check if the client's major game version matches ours
            var hostedGameVersion = Version.Parse(_context.Game.GameVersion);

            if (gameVer.Major != hostedGameVersion.Major) {
                ErrorAndCloseConnection(
                    L.D.ServerMessage__IncompatibleGameVersion_Format,
                    hostedGameVersion);
                return false;
            }

            // The client must have said which game files it runs before it says hello
            var fingerprint = _player.Fingerprint;
            if (fingerprint == null) {
                Log.Warn($"User {nick} said hello without a game fingerprint.");
                ErrorAndCloseConnection(L.D.ServerMessage__NoGameFingerprint);
                return false;
            }

            // A client that could not work out which files it runs has nothing to be compared
            // by, and as the host it would leave nothing to compare the others with. Developer
            // mode is the exception: nothing is compared at a developer table.
            if (!fingerprint.DevMode && fingerprint.Value.Length == 0) {
                Log.Warn($"User {nick} said hello with an empty game fingerprint.");
                ErrorAndCloseConnection(L.D.ServerMessage__NoGameFingerprint);
                return false;
            }

            // A client in developer mode runs whatever is on its disk. It may only sit at a table
            // whose host opened it in developer mode, where everybody is told so. Unknown means
            // that this client is about to become the host.
            var verification = _context.State.Verification;
            if (fingerprint.DevMode && verification != TableVerification.Unknown && verification != TableVerification.Developer) {
                Log.Warn($"User {nick} tried to join in developer mode, but the table is verified by {verification}.");
                ErrorAndCloseConnection(L.D.ServerMessage__DeveloperModeNotAllowed);
                return false;
            }

            // When the hosting service knows the published game, every player must run exactly
            // the published files of the version of the game they have, the host included.
            // Players with different versions of a game could always share a table as long as
            // the first number is the same, and they still can: each is checked against the
            // published copy of their own version. The one way around the check is a developer
            // mode table, which says what it is to everybody at it and in the game list.
            var developerTable = verification == TableVerification.Developer
                || (verification == TableVerification.Unknown && fingerprint.DevMode);
            var published = _context.Config.Published;

            if (!developerTable && published.Status == PublishedGameStatus.UnknownVersion) {
                Log.Warn($"User {nick} was refused: version {hostedGameVersion} of {_context.Game.GameName} is not a published version.");
                ErrorAndCloseConnection(L.D.ServerMessage__NotAPublishedVersion_Format, _context.Game.GameName, hostedGameVersion);
                return false;
            }

            if (!developerTable && published.Status == PublishedGameStatus.Known) {
                var playerVersion = PublishedGameCatalog.Normalize(gameVer);

                string expected;
                if (playerVersion == PublishedGameCatalog.Normalize(hostedGameVersion)) {
                    expected = published.Fingerprint;
                } else if (!_context.Config.PublishedVersions.TryGet(playerVersion, out expected)) {
                    // Not a published version, or one that came out after this table opened.
                    Log.Warn($"User {nick} was refused: there is no published copy of their version {playerVersion} of {_context.Game.GameName} to check them against.");
                    ErrorAndCloseConnection(L.D.ServerMessage__NoPublishedCopyOfYourVersion_Format, _context.Game.GameName, gameVer, hostedGameVersion);
                    return false;
                }

                if (!ClientFingerprint.Matches(expected, fingerprint.Value)) {
                    Log.Warn($"User {nick} was refused: their game files ({fingerprint}) are not the published ones of version {playerVersion} ({expected}).");
                    ErrorAndCloseConnection(L.D.ServerMessage__NotThePublishedFiles_Format, _context.Game.GameName, gameVer);
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// The client says which game files it runs. This comes before Hello or HelloAgain, and
        /// it can't be changed afterwards on the same connection.
        /// </summary>
        public void GameFingerprint(string format, string hash, bool devMode) {
            if (_player.SaidHello) return;

            if (!ClientFingerprint.TryCreate(format, hash, devMode, out var fingerprint)) {
                Log.Warn($"{_player}: Sent a game fingerprint that can't be read. It is ignored.");
                _player.Fingerprint = null;
                return;
            }

            _player.Fingerprint = fingerprint;
        }

        /// <summary>
        /// The first player at a table is its host. How the table is verified is decided when
        /// they arrive, and stays that way for as long as the table exists: a developer mode
        /// table if the host runs in developer mode, a check against the published game if the
        /// hosting service knows it, and otherwise a comparison with the host's copy.
        /// </summary>
        private void SetupVerification(ClientFingerprint hostFingerprint) {
            var state = _context.State;
            if (state.Verification != TableVerification.Unknown) return;

            var published = _context.Config.Published;

            if (hostFingerprint.DevMode) {
                state.Verification = TableVerification.Developer;
                state.TableFingerprint = hostFingerprint.Value;
            } else if (published.Status == PublishedGameStatus.Known) {
                state.Verification = TableVerification.Published;
                state.TableFingerprint = published.Fingerprint;
            } else {
                state.Verification = TableVerification.Host;
                state.TableFingerprint = hostFingerprint.Value;
            }

            // The table is broadcast from this object, so this is what puts developer mode in the game list.
            if (state.Verification == TableVerification.Developer) {
                _context.Game.MarkDeveloperMode();
            }

            Log.Info($"{_context.Game.GameName}: Table verification is {state.Verification}, table fingerprint is '{state.TableFingerprint}'.");
        }

        /// <summary>
        /// Tells one player how the table is verified, and what everybody is compared with.
        /// </summary>
        private void SendVerification(Player to) {
            to.Rpc.VerificationMode((byte)_context.State.Verification, _context.State.TableFingerprint);
        }

        private static void SendFingerprint(IClientCalls to, Player of) {
            var fingerprint = of.Fingerprint;
            if (fingerprint == null) return;

            to.PlayerFingerprint(of.Id, fingerprint.Value, fingerprint.DevMode);
        }

        private void ErrorAndCloseConnection(string message, params object[] args) {
            var str = string.Format(message, args);
            Log.Warn($"{nameof(ErrorAndCloseConnection)}: {str}");
            _player.Rpc.Kick(str);
        }

        public void Hello(string nick, string userId, ulong pkey, string client, Version clientVer, Version octgnVer, Guid lGameId,
                          Version gameVer, string password, bool playerIsSpectator) {
            if (!ValidateHello(nick, pkey, client, clientVer, octgnVer, lGameId, gameVer, password, playerIsSpectator)) return;
            if (playerIsSpectator && _context.Game.Spectators == false) {
                ErrorAndCloseConnection(L.D.ServerMessage__SpectatorsNotAllowed);
                return;
            }
            // Check if we accept new players
            if (!AcceptingNewPlayers && playerIsSpectator == false) {
                ErrorAndCloseConnection(L.D.ServerMessage__GameStartedNotAcceptingNewPlayers);
                return;
            }
            var software = client + " (" + clientVer + ')';

            var aPlayers = (short)_context.State.Players.Players.Count(x => !x.Settings.InvertedTable);
            var bPlayers = (short)_context.State.Players.Players.Count(x => x.Settings.InvertedTable);

            var invertedTable = (aPlayers > bPlayers) && !playerIsSpectator;

            _player.Setup(_context.State.NextPlayerId(), nick, userId, pkey, software, invertedTable, playerIsSpectator, _context.State.Players);

            _player.SaidHello = true;

            SetupVerification(_player.Fingerprint);

            // Welcome newcomer and asign them their side
            _player.Rpc.Welcome(_player.Id, _context.Game.Id, _context.Game.Name, GameStarted);
            SendVerification(_player);
            _player.Rpc.PlayerSettings(_player.Id, _player.Settings.InvertedTable, _player.Settings.IsSpectator);

            // Notify everybody of the newcomer
            _context.Broadcaster.NewPlayer(_player.Id, nick, userId, pkey, _player.Settings.InvertedTable, _player.Settings.IsSpectator);
            SendFingerprint(_context.Broadcaster, _player);

            // Add everybody to the newcomer
            foreach (var player in _context.State.Players.Players.Where(x => x.Id != _player.Id)) {
                _player.Rpc.NewPlayer(player.Id, player.Nick, player.UserId, player.Pkey, player.Settings.InvertedTable, player.Settings.IsSpectator);
                SendFingerprint(_player.Rpc, player);
            }

            // Notify the newcomer of table sides
            _player.Rpc.Settings(_context.State.Settings.UseTwoSidedTable, _context.State.Settings.AllowSpectators, _context.State.Settings.MuteSpectators, _context.State.Settings.AllowCardList);

            // Add it to our lists
            if (GameStarted) {
                Log.Info("Game already started, sending 'Start' message.");
                _player.Rpc.Start();
            } else {
                if (_context.Config.IsLocal != false) return;
                var mess = new GameMessage();
                // don't send if we join our own room...that'd be annoying
                if (userId.Equals(_context.Game.HostUser.Id, StringComparison.InvariantCultureIgnoreCase)) return;
                mess.Message = string.Format("{0} has joined your game", nick);
                mess.Sent = DateTime.Now;
                mess.SessionId = _context.Game.Id;
                mess.Type = GameMessageType.Event;
                new Octgn.Site.Api.ApiClient().GameMessage(_context.Config.ApiKey, mess);
            }
        }

        public void HelloAgain(byte pid, string nick, string userId, ulong pkey, string client, Version clientVer, Version octgnVer, Guid lGameId, Version gameVer, string password) {
            if (!ValidateHello(nick, pkey, client, clientVer, octgnVer, lGameId, gameVer, password, false)) return;
            // Make sure the pid is one that exists
            var oldPlayerInfo = _context.State.Players.GetPlayer(pid);
            if (oldPlayerInfo == null) {
                ErrorAndCloseConnection(L.D.ServerMessage__CanNotReconnectFirstTimeConnecting);
                return;
            }

            // Make sure the pkey matches the pkey for the pid
            if (oldPlayerInfo.Pkey != pkey) {
                ErrorAndCloseConnection(L.D.ServerMessage__PublicKeyDoesNotMatch);
                return;
            }
            var software = client + " (" + clientVer + ')';

            // The fingerprint came in on the new connection. The files may have changed since the player was last here.
            var fingerprint = _player.Fingerprint;

            // Setupthe old PlayerInfo to use our socket, this will reactivate it.
            oldPlayerInfo.ResetSocket(_player);

            oldPlayerInfo.Fingerprint = fingerprint;
            oldPlayerInfo.SaidHello = true;
            // welcome the player and assign them their side
            oldPlayerInfo.Rpc.Welcome(oldPlayerInfo.Id, _context.Game.Id, _context.Game.Name, true);
            SendVerification(oldPlayerInfo);
            // Notify everybody of the newcomer
            _context.Broadcaster.NewPlayer(oldPlayerInfo.Id, nick, userId, pkey, oldPlayerInfo.Settings.InvertedTable, oldPlayerInfo.Settings.IsSpectator);
            SendFingerprint(_context.Broadcaster, oldPlayerInfo);

            // Add everybody to the newcomer
            foreach (var player in _context.State.Players.Players.Where(x => x.Id != oldPlayerInfo.Id)) {
                oldPlayerInfo.Rpc.NewPlayer(player.Id, player.Nick, player.UserId, player.Pkey, player.Settings.InvertedTable, player.Settings.IsSpectator);
                SendFingerprint(oldPlayerInfo.Rpc, player);
            }

            // Notify the newcomer of some shared settings
            oldPlayerInfo.Rpc.Settings(_context.State.Settings.UseTwoSidedTable, _context.State.Settings.AllowSpectators, _context.State.Settings.MuteSpectators, _context.State.Settings.AllowCardList);
            foreach (var player in _context.State.Players.Players)
                oldPlayerInfo.Rpc.PlayerSettings(player.Id, player.Settings.InvertedTable, player.Settings.IsSpectator);

            Log.Info("HelloAgain, so sending 'Start'");
            oldPlayerInfo.Rpc.Start();
        }

        public void LoadDeck(int[] id, Guid[] type, int[] @group, string[] size, string sleeveString, bool limited) {
            short s = _player.Id;
            for (var i = 0; i < id.Length; i++)
                id[i] = s << 16 | (id[i] & 0xffff);

            if (!_context.Config.IsLocal) {
                // Check if the user can even do this
                var p = _player;
                if (!p.IsSubbed) {
                    sleeveString = null;
                } if(!string.IsNullOrWhiteSpace(sleeveString)) {
                    if (sleeveString.StartsWith("custom")){
                        // Disable custom sleeves for now.
                        sleeveString = null;
                    }
                }
            }

            _context.Broadcaster.LoadDeck(id, type, group, size, sleeveString ?? string.Empty, limited);
        }

        public void CreateCard(int[] id, Guid[] type, string[] size, int @group) {
            short s = _player.Id;
            for (var i = 0; i < id.Length; i++)
                id[i] = s << 16 | (id[i] & 0xffff);
            _context.Broadcaster.CreateCard(id, type, size, group);
        }

        public void CreateCardAt(int[] id, Guid[] modelId, int[] x, int[] y, bool faceUp, bool persist) {
            short s = _player.Id;
            for (var i = 0; i < id.Length; i++)
                id[i] = s << 16 | (id[i] & 0xffff);
            _context.Broadcaster.CreateCardAt(id, modelId, x, y, faceUp, persist);
        }

        public void NextTurn(byte nextPlayer, bool setActive, bool force) {
            if (!force) {
                // find the first phase that a player has stopped
                var firstStop = _context.State.PhaseStops.Where(x => x.Item1 > _context.State.PhaseNumber).OrderBy(x => x.Item1).FirstOrDefault();
                if (firstStop != null) //if there's a phase stop set
                {
                    var stopPlayers = _context.State.PhaseStops.Where(x => x.Item1 == firstStop.Item1).Select(x => x.Item2);
                    _context.State.PhaseNumber = firstStop.Item1;
                    _context.Broadcaster.SetPhase(_context.State.PhaseNumber, stopPlayers.ToArray(), force);
                    return;
                }
                // check if a player has the end of turn stopped
                if (_context.State.TurnStopPlayers.Count > 0) {
                    var stopPlayerId = _context.State.TurnStopPlayers.First();
                    _context.State.TurnStopPlayers.Remove(stopPlayerId);
                    _context.Broadcaster.StopTurn(stopPlayerId);
                    return;
                }
            }
            _context.State.TurnNumber++;
            _context.State.PhaseNumber = 0;
            _context.Broadcaster.NextTurn(nextPlayer, setActive, force);
        }

        public void StopTurnReq(int lTurnNumber, bool stop) {
            if (lTurnNumber != _context.State.TurnNumber) return; // Message StopTurn crossed a NextTurn message
            var id = _player.Id;
            if (stop)
                _context.State.TurnStopPlayers.Add(id);
            else
                _context.State.TurnStopPlayers.Remove(id);
        }

        public void StopPhaseReq(byte phase, bool stop) {
            var tuple = new Tuple<byte, byte>(phase, _player.Id);
            if (stop) {
                if (!_context.State.PhaseStops.Contains(tuple))
                    _context.State.PhaseStops.Add(tuple);
            } else {
                if (_context.State.PhaseStops.Contains(tuple))
                    _context.State.PhaseStops.Remove(tuple);
            }
        }

        public void SetPhaseReq(byte phase, bool force) {
            if (force == false && phase > _context.State.PhaseNumber) {
                // find the first phase that a player has stopped
                var firstStop = _context.State.PhaseStops.Where(x => x.Item1 > _context.State.PhaseNumber).OrderBy(x => x.Item1).FirstOrDefault();
                if (firstStop != null && phase > firstStop.Item1) //if there's a phase stop set earlier than the desired phase
                {
                    var stopPlayers = _context.State.PhaseStops.Where(x => x.Item1 == firstStop.Item1).Select(x => x.Item2);
                    _context.State.PhaseNumber = firstStop.Item1;
                    _context.Broadcaster.SetPhase(_context.State.PhaseNumber, stopPlayers.ToArray(), force);
                    return;
                }
            }
            _context.State.PhaseNumber = phase;
            _context.Broadcaster.SetPhase(phase, new byte[0], force);
        }


        public void SetActivePlayer(byte player) {
            _context.State.TurnStopPlayers.Clear();
            _context.Broadcaster.SetActivePlayer(player);
        }

        public void ClearActivePlayer() {
            _context.State.TurnStopPlayers.Clear();
            _context.Broadcaster.ClearActivePlayer();
        }

        public void PlayerSetGlobalVariable(byte p, string name, string oldvalue, string value) {
            _context.Broadcaster.PlayerSetGlobalVariable(p, name, oldvalue, value);
        }

        public void SetGlobalVariable(string name, string oldvalue, string value) {
            _context.Broadcaster.SetGlobalVariable(name, oldvalue, value);
        }

        public void CardSwitchTo(byte uid, int c, string alternate) {
            _context.Broadcaster.CardSwitchTo(uid, c, alternate);
        }

        public void MoveCardReq(int[] id, int to, int[] idx, bool[] faceUp, bool isScriptMove) {
            _context.Broadcaster.MoveCard(_player.Id, id, to, idx, faceUp, isScriptMove);
        }

        public void MoveCardAtReq(int[] card, int[] x, int[] y, int[] idx, bool isScriptMove, bool[] faceUp) {
            _context.Broadcaster.MoveCardAt(_player.Id, card, x, y, idx, faceUp, isScriptMove);
        }

        public void AddMarkerReq(int card, string id, string name, ushort count, ushort oldCount, bool isScriptChange) {
            _context.Broadcaster.AddMarker(_player.Id, card, id, name, count, oldCount, isScriptChange);
        }

        public void RemoveMarkerReq(int card, string id, string name, ushort count, ushort oldCount, bool isScriptChange) {
            _context.Broadcaster.RemoveMarker(_player.Id, card, id, name, count, oldCount, isScriptChange);
        }

        public void TransferMarkerReq(int from, int to, string id, string name, ushort count, ushort oldCount, bool isScriptChange) {
            _context.Broadcaster.TransferMarker(_player.Id, from, to, id, name, count, oldCount, isScriptChange);
        }

        public void PeekReq(int card) {
            _context.Broadcaster.Peek(_player.Id, card);
        }

        public void UntargetReq(int card, bool isScriptChange) {
            _context.Broadcaster.Untarget(_player.Id, card, isScriptChange);
        }

        public void TargetReq(int card, bool isScriptChange) {
            _context.Broadcaster.Target(_player.Id, card, isScriptChange);
        }

        public void TargetArrowReq(int card, int otherCard, bool isScriptChange) {
            _context.Broadcaster.TargetArrow(_player.Id, card, otherCard, isScriptChange);
        }

        public void Highlight(int card, string color) {
            _context.Broadcaster.Highlight(card, color);
        }

        public void Filter(int card, string color) {
            _context.Broadcaster.Filter(card, color);
        }

        public void TurnReq(int card, bool up) {
            _context.Broadcaster.Turn(_player.Id, card, up);
        }

        public void RotateReq(int card, CardOrientation rot) {
            _context.Broadcaster.Rotate(_player.Id, card, rot);
        }

        public void Shuffled(byte player, int group, int[] card, short[] pos) {
            _context.Broadcaster.Shuffled(player, group, card, pos);
        }

        public void PassToReq(int id, byte player, bool requested) {
            _context.Broadcaster.PassTo(_player.Id, id, player, requested);
        }

        public void TakeFromReq(int id, byte fromPlayer) {
            _context.State.Players.GetPlayer(fromPlayer).Rpc.TakeFrom(id, _player.Id);
        }

        public void DontTakeReq(int id, byte toPlayer) {
            _context.State.Players.GetPlayer(toPlayer).Rpc.DontTake(id);
        }

        public void FreezeCardsVisibility(int group) {
            _context.Broadcaster.FreezeCardsVisibility(group);
        }

        public void GroupVisReq(int id, bool defined, bool visible) {
            _context.Broadcaster.GroupVis(_player.Id, id, defined, visible);
        }

        public void GroupVisAddReq(int gId, byte pId) {
            _context.Broadcaster.GroupVisAdd(_player.Id, gId, pId);
        }

        public void GroupVisRemoveReq(int gId, byte pId) {
            _context.Broadcaster.GroupVisRemove(_player.Id, gId, pId);
        }

        public void GroupProtectionReq(int gId, string state) {
            _context.Broadcaster.GroupProtection(_player.Id, gId, state);
        }

        public void LookAtReq(int uid, int gId, bool look) {
            _context.Broadcaster.LookAt(_player.Id, uid, gId, look);
        }

        public void LookAtTopReq(int uid, int gId, int count, bool look) {
            _context.Broadcaster.LookAtTop(_player.Id, uid, gId, count, look);
        }

        public void LookAtBottomReq(int uid, int gId, int count, bool look) {
            _context.Broadcaster.LookAtBottom(_player.Id, uid, gId, count, look);
        }

        public void StartLimitedReq(Guid[] packs) {
            _context.Broadcaster.StartLimited(_player.Id, packs);
        }

        public void CancelLimitedReq() {
            _context.Broadcaster.CancelLimited(_player.Id);
        }

        public void AddPacksReq(Guid[] packs, bool selfOnly) {
            _context.Broadcaster.AddPacks(_player.Id, packs, selfOnly);
        }
        public void IsTableBackgroundFlipped(bool isFlipped) {
            _context.Broadcaster.IsTableBackgroundFlipped(isFlipped);
        }

        internal void Ping() {
        }

        public void PlaySound(byte player, string soundName) {
            _context.Broadcaster.PlaySound(player, soundName);
        }

        public void Ready(byte player) {
            _context.Broadcaster.Ready(player);
        }

        public void RemoteCall(byte player, string func, string args) {
            _context.State.Players.GetPlayer(player).Rpc.RemoteCall(_player.Id, func, args);
        }

        public void ShuffleDeprecated(int arg0, int[] ints) {
            _context.Broadcaster.Error(String.Format(L.D.ServerMessage__CallDepreciated, MethodInfo.GetCurrentMethod().Name));
        }

        public void UnaliasGrpDeprecated(int arg0) {
            _context.Broadcaster.Error(String.Format(L.D.ServerMessage__CallDepreciated, MethodInfo.GetCurrentMethod().Name));
        }

        public void UnaliasDeprecated(int[] arg0, ulong[] ulongs) {
            _context.Broadcaster.Error(String.Format(L.D.ServerMessage__CallDepreciated, MethodInfo.GetCurrentMethod().Name));
        }

        public void CreateAliasDeprecated(int[] arg0, ulong[] ulongs) {
            _context.Broadcaster.Error(String.Format(L.D.ServerMessage__CallDepreciated, MethodInfo.GetCurrentMethod().Name));
        }

        public void GameState(byte player, string state) {
            _context.State.Players.GetPlayer(player).Rpc.GameState(_player.Id, state);
        }

        public void GameStateReq(byte toPlayer) {
            _context.State.Players.GetPlayer(toPlayer).Rpc.GameStateReq(_player.Id);
        }

        public void DeleteCard(int cardId, byte playerId) {
            _context.Broadcaster.DeleteCard(cardId, playerId);
        }

        public void Leave(byte player) {
            var info = _player;
            // If the client is not registered, do nothing
            if (info == null) return;

            info.Leave();
        }

        public void Boot(byte player, string reason) {
            var p = _player;
            var bplayer = _context.State.Players.GetPlayer(player);
            if (bplayer == null) {
                _context.Broadcaster.Error(string.Format(L.D.ServerMessage__CanNotBootPlayerDoesNotExist, p.Nick));
                return;
            }
            if (p.Id != 1) {
                _context.Broadcaster.Error(string.Format(L.D.ServerMessage__CanNotBootNotHost, p.Nick, bplayer.Nick));
                return;
            }
            bplayer.Kick(reason);
            _context.Broadcaster.Leave(bplayer.Id);
        }

        internal void AnchorCard(int card, byte player, bool anchor) {
            _context.Broadcaster.AnchorCard(card, player, anchor);
        }

        internal void SetCardProperty(int card, byte player, string name, string val, string valtype) {
            _context.Broadcaster.SetCardProperty(card, player, name, val, valtype);
        }

        public void ResetCardProperties(int card, byte player) {
            _context.Broadcaster.ResetCardProperties(card, player);
        }

        public void SetBoard(byte player, string name) {
            _context.Broadcaster.SetBoard(player, name);
        }
        public void RemoveBoard(byte player) {
            _context.Broadcaster.RemoveBoard(player);
        }        
        public void SetPlayerColor(byte player, string colorHex) {
            _context.Broadcaster.SetPlayerColor(player, colorHex);
        }

        public void RequestPileViewPermission(byte requester, int gId, byte targetPlayer, string viewType, int cardCount) {
            _context.Broadcaster.RequestPileViewPermission(requester, gId, targetPlayer, viewType, cardCount);
        }

        public void GrantPileViewPermission(byte owner, int gId, byte requester, bool granted, bool permanent, string viewType, int cardCount) {
            _context.Broadcaster.GrantPileViewPermission(owner, gId, requester, granted, permanent, viewType, cardCount);
        }

        public void Shake(byte player, int card) {
            _context.Broadcaster.Shake(player, card);
        }
    }
}