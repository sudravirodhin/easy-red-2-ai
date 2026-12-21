namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Pure, engine-free policies for Lights-Out Death Effect release safety,
    /// standalone death-panel dismissal, conflict-safe debug hotkeys, and Welcome Guide revisions.
    /// </summary>
    public static class DeathScreenAndHotkeyPolicy
    {
        public const float LightsOutStuckFailsafeSeconds = 15.0f;

        /// <summary>
        /// Emergency failsafe only: never release Lights-Out just because RespawnPanel or SquadSelection opened;
        /// only force-hide if a living soldier has taken over or the blackout stayed stuck past 15s.
        /// </summary>
        public static bool ShouldForceReleaseLightsOut(
            bool lightsOutActive,
            bool hasNewLivingPlayer,
            float elapsedSec)
        {
            return lightsOutActive && (hasNewLivingPlayer || elapsedSec > LightsOutStuckFailsafeSeconds);
        }

        /// <summary>
        /// Determines when Battle Hardened's instant-alpha DeathPanel hold should release:
        /// while Lights-Out is active, never zero DeathPanel alpha (which hides its child overlay)
        /// until a living soldier has taken over; standalone waits on squad selection until RespawnAfter completes.
        /// </summary>
        public static bool ShouldDismissInstantDeathPanel(
            bool lightsOutActive,
            bool respawnOpen,
            bool selectingSquad,
            bool respawnAfterFinished,
            bool hasNewLivingPlayer)
        {
            if (lightsOutActive)
                return hasNewLivingPlayer;

            return hasNewLivingPlayer || respawnOpen || (selectingSquad && respawnAfterFinished);
        }

        /// <summary>
        /// Never clamp vanilla RespawnAfter duration when Lights-Out is installed and enabled,
        /// avoiding the synchronous state==0 race before ShowDeath sets _active.
        /// </summary>
        public static bool ShouldClampDeathScreenDuration(
            float maxSeconds,
            bool lightsOutInstalledAndEnabled,
            bool lightsOutActive)
        {
            return maxSeconds > 0.05f && !lightsOutInstalledAndEnabled && !lightsOutActive;
        }

        /// <summary>
        /// Gates F8/F9/F10 debug hotkeys, automatically requiring Ctrl when a companion mod claims that key.
        /// </summary>
        public static bool ShouldExecuteDebugHotkey(
            bool isDebugKey,
            bool enableDebugHotkeys,
            bool requiresCtrlModifier,
            bool ctrlHeld)
        {
            if (!isDebugKey)
                return true;

            if (!enableDebugHotkeys)
                return false;

            return !requiresCtrlModifier || ctrlHeld;
        }

        /// <summary>
        /// Triggers a one-time Welcome Field Guide reopen whenever the saved revision lags the current release revision.
        /// </summary>
        public static bool ShouldAutoReopenFieldGuide(int savedRevision, int currentRevision)
        {
            return savedRevision < currentRevision;
        }

        /// <summary>
        /// Suppresses Lights-Out Death Effect Hide() during transient null SetPlayer calls while still dead/bleeding.
        /// </summary>
        public static bool ShouldSuppressLightsOutHideOnSetPlayer(
            bool hasLivingTargetUnit,
            bool respawnPanelEnabled,
            bool isSelectingSquad)
            => !hasLivingTargetUnit && !respawnPanelEnabled && !isSelectingSquad;

        public const int ModOverlayRenderGraceFrames = 12;

        /// <summary>
        /// Yields the ResourcesManager.UsingGUI lock back to vanilla if an overlay flag stayed set
        /// without rendering within the grace window (preventing invisible mouse-look locks).
        /// </summary>
        public static bool ShouldKeepModOverlayLockActive(
            bool anyFlagOpen,
            int currentFrame,
            int openedFrame,
            int lastDrawnFrame,
            int graceFrames = ModOverlayRenderGraceFrames)
        {
            if (!anyFlagOpen)
                return false;
            if (currentFrame < openedFrame)
                return true;
            if ((currentFrame - openedFrame) <= graceFrames)
                return true;
            return lastDrawnFrame >= openedFrame && (currentFrame - lastDrawnFrame) <= graceFrames;
        }

        /// <summary>
        /// Releases instant-alpha DeathPanel hold once Lights-Out finishes or a respawn/squad transition is active.
        /// </summary>
        public static bool ShouldDismissDeathPanelForLightsOutEnd(
            bool sawLightsOut,
            bool lightsOutActive,
            float elapsed,
            bool respawnPanelEnabled,
            bool isSelectingSquad,
            bool hasNewLivingPlayer)
        {
            return sawLightsOut && !lightsOutActive &&
                   (respawnPanelEnabled || isSelectingSquad || hasNewLivingPlayer || elapsed >= 2.8f);
        }

        /// <summary>
        /// Pure two-click confirmation state transition (e.g., Reset All Defaults):
        /// returns true when clicked again while armed (<c>now &lt; armedUntil</c>), otherwise arms a new window.
        /// </summary>
        public static bool EvaluateTwoClickConfirm(float armedUntil, float now, float windowSec, out float nextArmedUntil)
        {
            if (armedUntil > 0f && now < armedUntil)
            {
                nextArmedUntil = 0f;
                return true;
            }

            nextArmedUntil = now + (windowSec > 0.5f ? windowSec : 5.0f);
            return false;
        }
    }
}
