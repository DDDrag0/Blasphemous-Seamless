using Blasphemous.ModdingAPI;

namespace Blasphemous.Multiplayer.Client.Network
{
    /// <summary>
    /// Shutdown gate: once raised, no native Steam call that touches a session may run -
    /// <c>CloseP2PSessionWithUser</c> (the crash fixed in 6b12e92) and
    /// <c>SteamMatchmaking.LeaveLobby</c> (same family: an Access Violation inside steam_api64
    /// during teardown, stack measured in scratch\ANALISI-LOG-SESSIONE.md §CRASH). Steam tears
    /// both down when the process dies. Game-path calls (Drop, LinkLost, HandshakeExpired,
    /// Disconnect button, Stop host, host-left, pending drop) are unaffected: the gate is raised
    /// only in <c>Multiplayer.OnDispose</c>, i.e. never while the game is running.
    /// </summary>
    internal static class P2PShutdownGate
    {
        /// <summary>Log marker. Presence in the log proves shutdown passed through the gate.</summary>
        internal const string MarkerEnter =
            "[Net] chiusura in corso: da qui in poi nessuna CloseP2PSessionWithUser";

        private static volatile bool _shuttingDown;

        /// <summary>
        /// Raises the gate. Idempotent, never throws. Must be called before
        /// <c>HostSession.Stop()</c>.
        /// </summary>
        internal static void Enter()
        {
            _shuttingDown = true;

            try
            {
                ModLog.Info(MarkerEnter +
                            " (the P2P session is closed by process death: that is the declared limit)");
            }
            catch (System.Exception)
            {
                // The gate is raised anyway: a log that does not write must not reopen it.
            }
        }

        /// <summary>
        /// True while shutting down; read by the native calls that must not run at exit
        /// (<c>SteamP2PTransportImpl.End</c>, <c>SteamLobbyImpl.LeaveLobby</c>).
        /// </summary>
        internal static bool Active
        {
            get { return _shuttingDown; }
        }
    }
}