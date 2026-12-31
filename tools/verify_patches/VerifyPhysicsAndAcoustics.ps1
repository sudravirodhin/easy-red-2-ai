$ErrorActionPreference = "Stop"
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$aiCoreFile = Join-Path $workspace "src\EasyRed2AI\Core\AiCore.cs"
$visFile  = Join-Path $workspace "src\EasyRed2AI\Modules\Vision\VisionRangeAndCamo.cs"
$wqFile   = Join-Path $workspace "src\EasyRed2AI\Core\AiCore.WorldQuery.cs"
$goapFile = Join-Path $workspace "src\EasyRed2AI\Modules\Goap\GoapDefinitionsAndPlanner.cs"
$balFile  = Join-Path $workspace "src\EasyRed2AI\Modules\ImmersionAndQoL\BallisticsAndArmorRealism.cs"
$turFile  = Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\TurretAmmoAndBailout.cs"
$locFile  = Join-Path $workspace "src\EasyRed2AI\Modules\Infantry\LocomotionAndVaulting.cs"
$ccFile   = Join-Path $workspace "src\EasyRed2AI\Modules\Infantry\CloseCombatAndSupport.cs"
$ffFile   = Join-Path $workspace "src\EasyRed2AI\Modules\Infantry\FriendlyFireAndYield.cs"
$stFile   = Join-Path $workspace "src\EasyRed2AI\Modules\Infantry\StanceAndCoverTactics.cs"
$thmFile  = Join-Path $workspace "src\EasyRed2AI\Modules\Vision\ThreatMemoryAndWatchSectors.cs"
$goapExecFile = Join-Path $workspace "src\EasyRed2AI\Modules\Goap\SoldierGoapExecution.cs"
$scavFile     = Join-Path $workspace "src\EasyRed2AI\Modules\Goap\BattlefieldScavengingAndWeight.cs"
$vetFile  = Join-Path $workspace "src\EasyRed2AI\Modules\ImmersionAndQoL\VeterancyAndPersonalities.cs"
$gvFile   = Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\GroundVehicleTactics.cs"
$caFile   = Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\CombinedArmsAndTurrets.cs"
$airFile  = Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\AircraftTactics.cs"
$tbFile   = Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\TurretAmmoAndBailout.cs"
$cfgHudFile = Join-Path $workspace "src\EasyRed2AI\UI\ConfigMenuAndHud.cs"
$tnFile   = Join-Path $workspace "src\EasyRed2AI\Modules\Goap\TeamNetAndSquadCommand.cs"
$emFile   = Join-Path $workspace "src\EasyRed2AI\Modules\Emergent\EmergentRuntimeBridge.cs"
$sqMapFile = Join-Path $workspace "src\EasyRed2AI\UI\SquadMapAndWorldMarkers.cs"
$empFile   = Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\EmplacementAndCrewBoarding.cs"
$reloadFile = Join-Path $workspace "src\EasyRed2AI\Modules\ImmersionAndQoL\PlayerVisualsAndReloadQoL.cs"
$dsFile     = Join-Path $workspace "src\EasyRed2AI\Modules\ImmersionAndQoL\DeathScreenAndAttribution.cs"
$mpFile     = Join-Path $workspace "src\EasyRed2AI\UI\MapPickerMenu.cs"
$pluginFile = Join-Path $workspace "src\EasyRed2AI\Plugin.cs"
$logicFiles = Get-ChildItem -Path (Join-Path $workspace "src\EasyRed2AI\Logic") -Filter "*.cs" -Recurse | Select-Object -ExpandProperty FullName
$buildDir = Join-Path $workspace "build"
New-Item -ItemType Directory -Force -Path $buildDir | Out-Null

. (Join-Path $PSScriptRoot 'TestHelpers.ps1')

$visLines = Get-Content $visFile
$visPartB = Slice-LinesBetween $visLines '^\s*private static readonly RecentGunfireEntry\[\] _gunfireRing' 'public static bool HasFiredRecently' -2
$visThinWallPart = Slice-LinesBetween $visLines '^\s*internal static bool IsObserverBlockedByCloseThinWall\(' '^\s*\[HarmonyPatch\(typeof\(Creature\), nameof\(Creature\.CanSee\)\)\]' -2

$wqLines  = Get-Content $wqFile
$wqEnvPart = Slice-LinesBetween $wqLines '^\s*public static bool RaycastEnvironment\(' '^\s*public static bool HasLowCeilingOverhead\(' -2
$wqIgnoreColPart = Slice-LinesBetween $wqLines '^\s*private static ColliderEnvMeta GetColliderEnvMetaFromHit\(' '^\s*public static Il2CppSystem\.Collections\.Generic\.List' -4
$wqSnapProbe  = Slice-LinesBetween $wqLines '^\s*public static bool TrySnapWalkableGroundProbe\(' 'snappedGroundPos = gPt;\s*$' 2

$goapLines = Get-Content $goapFile
$goapPartA = Slice-LinesBetween $goapLines '^\s*internal enum SquadNetDirective' 'public Vector3 MoveOverrideDest;' 1
$goapPartB = Slice-LinesBetween $goapLines '^\s*internal struct BotMicroVariance' '_factionProfileCache\[faction\] = p;' 2

$caLines = Get-Content $caFile
$caTurretWallPart = Slice-LinesBetween $caLines '^\s*internal static bool IsTurretDirectFireBlockedByWall\(' '^\s*internal static bool ShouldBlockTurretFriendlyFire\(' -2
$caTurretFfPart = Slice-LinesBetween $caLines '^\s*private static bool IsFriendlySoldierInTurretFireDanger\(' '^\s*\[HarmonyPatch\(typeof\(Squad\),' -2

$locLines = Get-Content $locFile
$locVaultArcPart = Slice-LinesBetween $locLines '^\s*private static bool HasClearVaultArcAndLanding\(' '^\s*private static bool GuardDirectMoveSegment\(' -2

$ccLines = Get-Content $ccFile
$ccBallisticPart = Slice-LinesBetween $ccLines '^\s*private static Transform _activeBallisticIgnoreRoot;' '^\s*internal static float ComputeThrowableFriendlySafeRadius\(' -2

$ffLines = Get-Content $ffFile
$ffWallPart = Slice-LinesBetween $ffLines '^\s*internal static bool IsBotGunClippedThroughWall\(' '^\s*private static bool IsFriendlyInLineOfFire\(' -2
$ffConePart = Slice-LinesBetween $ffLines '^\s*private static bool IsPointBlockingFireLine\(' '^\s*private static void TryNudgeFriendlyOutOfFireCone\(' -2

$stLines = Get-Content $stFile
$stLofPart = Slice-LinesBetween $stLines '^\s*private static bool HasClearLineOfFireAtHeight\(' '^\s*private static bool TrySidestepWallObstruction\(' -2

$cfgHudLines = Get-Content $cfgHudFile
$cfgHotkeyGatePart = Slice-LinesBetween $cfgHudLines '^\s*internal static bool ShouldAllowDebugHotkey\(' '^\s*internal static bool ShouldAcceptHotkeyDispatch\(' 3

$macroDirFile = Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\MacroObjectiveDirector.cs"
$mcFile = Join-Path $workspace "src\EasyRed2AI\Core\ModCompat.cs"
$mcLines = Get-Content $mcFile
$mcRulesPart = Slice-LinesBetween $mcLines '^\s*private const string AiRescueGuid\b' '^\s*private static readonly string\[\] _bitOwners' -2

# Static anti-regression source guards for over-wall shooting, auto-peek, turret/plane/crew raycast invariants & stealth-crouch
$ffRaw       = Get-Content $ffFile -Raw
$stRaw       = ((Get-ChildItem -Path (Join-Path $workspace "src\EasyRed2AI\Modules\Infantry") -Filter "StanceAndCoverTactics*.cs" | Sort-Object Name | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n")
$thmRaw      = ((Get-ChildItem -Path (Join-Path $workspace "src\EasyRed2AI\Modules\Vision") -Filter "ThreatMemoryAndWatchSectors*.cs" | Sort-Object Name | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n")
$goapExecRaw = ((Get-ChildItem -Path (Join-Path $workspace "src\EasyRed2AI\Modules\Goap") -Filter "SoldierGoapExecution*.cs" | Sort-Object Name | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n")
$wqRaw       = Get-Content $wqFile -Raw
$vetRaw      = Get-Content $vetFile -Raw
$tbRaw  = Get-Content $tbFile -Raw
$airRaw = Get-Content $airFile -Raw
$visRaw = Get-Content $visFile -Raw
$aiCoreRaw = ((Get-ChildItem -Path (Join-Path $workspace "src\EasyRed2AI\Core") -Filter "AiCore*.cs" | Where-Object { $_.Name -ne "AiCore.WorldQuery.cs" } | Sort-Object Name | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n")
$locRaw    = Get-Content $locFile -Raw
$cfgHudRaw = ((Get-ChildItem -Path (Join-Path $workspace "src\EasyRed2AI\UI") -Filter "ConfigMenuAndHud*.cs" | Sort-Object Name | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n")
$mpRaw     = Get-Content $mpFile -Raw
if ($tbRaw -notmatch 'TurretGun_SetGunTriggerPressed_Patch[\s\S]*?IsAirVehicle\(\)') {
    throw "Regression: TurretGun_SetGunTriggerPressed_Patch in TurretAmmoAndBailout.cs must early-skip IsAirVehicle()!"
}
if ($airRaw -match 'Physics\.Raycast\(\s*pos,\s*velDir') {
    throw "Regression: AircraftTactics.cs dive pull-up must use AiCore.IsDirectionBlockedByEnvironment (never raw Physics.Raycast(pos, velDir))!"
}
if ($airRaw -notmatch 'bool rayHitObstacle = AiCore\.IsDirectionBlockedByEnvironment') {
    throw "Regression: AircraftTactics.cs dive pull-up must call AiCore.IsDirectionBlockedByEnvironment!"
}
if ($visRaw -notmatch 'Creature_CanSee_Patch[\s\S]*?IsObserverBlockedByCloseThinWall\(') {
    throw "Regression: Creature_CanSee_Patch in VisionRangeAndCamo.cs must call IsObserverBlockedByCloseThinWall!"
}
if ($stRaw -match 'soldier\.isTowardWallTps\s*&&\s*!soldier\.IsTowardWall\(\)') {
    throw "Regression: StanceAndCoverTactics.cs contains self-cancelling 'soldier.isTowardWallTps && !soldier.IsTowardWall()' check!"
}
if ($stRaw -match 'soldier\.m_pose\s*==\s*SoldierPose\.Crouch\s*&&\s*!crouchClear') {
    throw "Regression: StanceAndCoverTactics.cs contains 'Crouch && !crouchClear' Auto-Peek dead-zone!"
}
$muzzleBlockMatch = [regex]::Match($ffRaw, 'IsMuzzleBlockedByWall\([\s\S]*?^\s{8}\}', [System.Text.RegularExpressions.RegexOptions]::Multiline)
if (-not $muzzleBlockMatch.Success) { throw "Could not locate IsMuzzleBlockedByWall in FriendlyFireAndYield.cs!" }
if ($muzzleBlockMatch.Value -match 'shooter\.IsTowardWall\(\)') {
    throw "Regression: IsMuzzleBlockedByWall must not gate fire on noisy vanilla shooter.IsTowardWall()!"
}
if ($stRaw -notmatch 'angleToTarget\s*<=\s*35f') {
    throw "Regression: Auto-Peek in StanceAndCoverTactics.cs must match 35 deg wall-check cone (angleToTarget <= 35f)!"
}
$peekParamMatch = [regex]::Match($vetRaw, 'GetEffectivePeekParameters\([\s\S]*?^\s{8}\}', [System.Text.RegularExpressions.RegexOptions]::Multiline)
if (-not $peekParamMatch.Success) { throw "Could not locate GetEffectivePeekParameters in VeterancyAndPersonalities.cs!" }
$defSuppMatch = [regex]::Match($peekParamMatch.Value, 'maxPeekSuppression\s*=\s*([0-9]+(?:\.[0-9]+)?)f')
if (-not $defSuppMatch.Success -or [float]$defSuppMatch.Groups[1].Value -lt 40) {
    throw "Regression: GetEffectivePeekParameters default maxPeekSuppression must be >= 40f!"
}
if ($stRaw -notmatch 'internal static bool ShouldBotStealthCrouch\(' -or $stRaw -notmatch 'CoverAndStancePolicy\.EvaluateTacticalStealthCrouch\(') {
    throw "Regression: StanceAndCoverTactics.cs must define ShouldBotStealthCrouch and call CoverAndStancePolicy.EvaluateTacticalStealthCrouch!"
}
if ($thmRaw -notmatch 'ShouldBotStealthCrouch\(' -or $thmRaw -notmatch 'activeStealthCrouch[\s\S]*?MoveOptimized\(false,\s*__0\)') {
    throw "Regression: ThreatMemoryAndWatchSectors.cs must call ShouldBotStealthCrouch and use MoveOptimized(false, __0) for quiet stealth movement!"
}
if ($goapExecRaw -notmatch 'TryExecuteCloseAcousticInvestigate[\s\S]*?StealthCrouchUntil' -or $goapExecRaw -notmatch 'ExecuteGoapMoveToFlankCover[\s\S]*?StealthCrouchUntil') {
    throw "Regression: SoldierGoapExecution.cs must stamp StealthCrouchUntil in both TryExecuteCloseAcousticInvestigate and ExecuteGoapMoveToFlankCover!"
}
if ($wqRaw -notmatch 'IsEnemyAircraftOverhead\([\s\S]*?WorldAirSquadCount\s*<=\s*0') {
    throw "Regression: AiCore.WorldQuery.cs must define IsEnemyAircraftOverhead with WorldAirSquadCount <= 0 fast-exit!"
}
if ($stRaw -notmatch 'CoverAndStancePolicy\.EvaluateProneSafetyVsWin\(' -or $stRaw -notmatch 'internal static bool ShouldBotChooseOrStayProneForSafety\(') {
    throw "Regression: StanceAndCoverTactics.cs must define ShouldBotChooseOrStayProneForSafety and call CoverAndStancePolicy.EvaluateProneSafetyVsWin!"
}
if ($goapExecRaw -notmatch 'ExecuteGoapSeekEmergencyCover[\s\S]*?ShouldBotChooseOrStayProneForSafety\(') {
    throw "Regression: ExecuteGoapSeekEmergencyCover in SoldierGoapExecution.cs must call ShouldBotChooseOrStayProneForSafety!"
}
if ($aiCoreRaw -notmatch 'GetCachedSoldierSyncher\(' -or $aiCoreRaw -notmatch 'IsAnyHumanPlayerSoldier\([\s\S]*?GetCachedSoldierSyncher') {
    throw "Regression: AiCore.cs must define GetCachedSoldierSyncher and use it in IsAnyHumanPlayerSoldier!"
}
if ($locRaw -notmatch 'SoldierAI_UpdateMoveDirection_Patch[\s\S]*?LastUpdateMoveDirRenderFrame') {
    throw "Regression: LocomotionAndVaulting.cs SoldierAI_UpdateMoveDirection_Patch must guard on LastUpdateMoveDirRenderFrame!"
}
if ($cfgHudRaw -notmatch 'Squad_Join_Patch[\s\S]*?CachedSquad[\s\S]*?SyncBotOrdersOnSquadJoin\(') {
    throw "Regression: ConfigMenuAndHud.cs Squad_Join_Patch must refresh CachedSquad and call SyncBotOrdersOnSquadJoin!"
}
if ($goapExecRaw -notmatch 'SyncBotOrdersOnSquadJoin\([\s\S]*?Order\.follow[\s\S]*?GetDestinationInPosition\([\s\S]*?AssignBotCoverOrDestination\(') {
    throw "Regression: SoldierGoapExecution.cs SyncBotOrdersOnSquadJoin must handle Order.follow, GetDestinationInPosition, and AssignBotCoverOrDestination!"
}
if ($mpRaw -match 'catch\s*\{\s*isOwned\s*=\s*true') {
    throw "Regression: MapPickerMenu.cs must NEVER fail open on DLC ownership exceptions (catch { isOwned = true })!"
}
if ($mpRaw -notmatch 'hidden_if_not_owned' -or $mpRaw -notmatch 'IsDLCAvailableInCurrentBranch') {
    throw "Regression: MapPickerMenu.cs must enforce CampaignTreeData.hidden_if_not_owned and ResourcesManager.IsDLCAvailableInCurrentBranch!"
}
if ($mpRaw -notmatch 'OwnDLCs\(' -or $mpRaw -notmatch 'CampaignDlcOf\(' -or $mpRaw -notmatch 'VanillaMapData\.Find\(') {
    throw "Regression: MapPickerMenu.cs must verify BattleData.OwnDLCs, VanillaCampaignsList.CampaignDlcOf, and VanillaMapData.Find DLC requirements!"
}
if ($mpRaw -notmatch 'ExecuteMapPickerLaunchOrQueue[\s\S]*?VerifyBattleDlcEntitlement\([\s\S]*?StartBattleLoading\(') {
    throw "Regression: ExecuteMapPickerLaunchOrQueue in MapPickerMenu.cs must verify VerifyBattleDlcEntitlement before calling StartBattleLoading!"
}

$cqbPath = Join-Path $workspace "src\EasyRed2AI\Modules\Infantry\CloseCombatAndSupport.cs"
$cqbText = Get-Content $cqbPath -Raw
$tnRaw = Get-Content $tnFile -Raw
$pluginRaw = Get-Content $pluginFile -Raw
$escapeIntentMatch = [regex]::Match($stRaw, 'internal static bool HasActiveEscapeOrMoveIntent\([\s\S]*?\r?\n        \}')
if (-not $escapeIntentMatch.Success -or $escapeIntentMatch.Value -match '\bai\.IsMoveTime\b') {
    throw "Regression: HasActiveEscapeOrMoveIntent in StanceAndCoverTactics.cs must not reintroduce redundant uncached ai.IsMoveTime calls!"
}
$mcRaw = Get-Content $mcFile -Raw
if ($mcRaw -notmatch 'NativeDetourPolicy\.ShouldAutoYieldNativeDetoursForTier\(' -or
    $mcRaw -notmatch 'LegacyBepInExBlockedNativeDetours' -or
    $mcRaw -notmatch 'if \(LegacyBepInExBlockedNativeDetours\)\s*\r?\n\s*_activeYieldMask \|= CompatYieldFlags\.NativeDetours;') {
    throw "Regression: ModCompat.cs must auto-yield NativeDetours via NativeDetourPolicy and force NativeDetours yield on LegacyBepInExBlockedNativeDetours!"
}
if ($pluginRaw -notmatch 'ModCompat\.Initialize\(Log,\s*_legacyBepInEx6\)' -or
    $pluginRaw -notmatch 'BepInEx:\s*\{bepVer\}') {
    throw "Regression: Plugin.cs must pass _legacyBepInEx6 to ModCompat.Initialize and log BepInEx: {bepVer} on the startup summary line!"
}
if ($tnRaw -notmatch 'EvaluateMedicConfidentlySafeForEnemyHeal\(' -or
    $tnRaw -notmatch 'IsMedicConfidentlySafeToHealEnemy\(' -or
    $tnRaw -notmatch 'IsActivelyHealingTeammate[\s\S]*?IsMedicConfidentlySafeToHealEnemy\(' -or
    $tnRaw -notmatch 'DriveMedicHealingApproach[\s\S]*?IsMedicConfidentlySafeToHealEnemy\(') {
    throw "Regression: TeamNetAndSquadCommand.cs must define EvaluateMedicConfidentlySafeForEnemyHeal/IsMedicConfidentlySafeToHealEnemy and call IsMedicConfidentlySafeToHealEnemy in both IsActivelyHealingTeammate and DriveMedicHealingApproach!"
}
if ($cqbText -notmatch 'Squad_MedicRoutine_Patch[\s\S]*?IsMedicConfidentlySafeToHealEnemy\(' -or
    $cqbText -notmatch 'MedicHealingDestination_OnCoverReached_Patch[\s\S]*?IsMedicConfidentlySafeToHealEnemy\(') {
    throw "Regression: CloseCombatAndSupport.cs must enforce IsMedicConfidentlySafeToHealEnemy in both Squad_MedicRoutine_Patch and MedicHealingDestination_OnCoverReached_Patch!"
}
if ($pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.MedicHealingDestination_OnCoverReached_Patch\)\)') {
    throw "Regression: Plugin.cs must register SafePatch(typeof(VeteranAndTacticsPatches.MedicHealingDestination_OnCoverReached_Patch))!"
}
$emRaw = Get-Content $emFile -Raw
if ($wqRaw -notmatch 'IsSegmentCrossingSmoke\(' -or
    $wqRaw -notmatch 'HasFriendlyEyesBeyondSmoke\(' -or
    $wqRaw -notmatch 'EvaluateBlindSmokeTraversalRisk\(' -or
    $wqRaw -notmatch 'IsBlindSmokePathHighRisk\(') {
    throw "Regression: AiCore.WorldQuery.cs must define IsSegmentCrossingSmoke, HasFriendlyEyesBeyondSmoke, EvaluateBlindSmokeTraversalRisk, and IsBlindSmokePathHighRisk!"
}
if ($emRaw -notmatch 'IsBlindSmokePathHighRisk\(' -or
    $goapExecRaw -notmatch 'IsBlindSmokePathHighRisk\(' -or
    $tnRaw -notmatch 'IsBlindSmokePathHighRisk\(' -or
    $stRaw -notmatch 'IsBlindSmokePathHighRisk\(') {
    throw "Regression: EmergentRuntimeBridge.cs, SoldierGoapExecution.cs, TeamNetAndSquadCommand.cs, and StanceAndCoverTactics.cs must all enforce IsBlindSmokePathHighRisk!"
}
if ($tnRaw -match 'hasSmokeCover\s*=[\s\S]{0,260}Physics\.Linecast\([\s\S]{0,140}GetSmokeOcclusionMask\(') {
    throw "Regression: TeamNetAndSquadCommand.cs must not grant hasSmokeCover for charges from arbitrary Physics.Linecast smoke checks!"
}
$grenadeFnText = ([regex]::Match($thmRaw, 'internal static bool IsSafeToThrowGrenadeAt[\s\S]*?\r?\n        \}')).Value
if ($thmRaw -notmatch 'EvaluateGrenadeFriendlyClearance\(' -or
    [string]::IsNullOrEmpty($grenadeFnText) -or
    $grenadeFnText -notmatch 'AiCore\.WorldSoldiers' -or
    $grenadeFnText -notmatch 'AiCore\.WorldInjuredSoldiers' -or
    $grenadeFnText -notmatch 'AiCore\.AreSameSideFactions\(myFaction,\s*fSnap\.Faction\)' -or
    $grenadeFnText -match 'sqSnap\.Faction\s*!=\s*myFaction') {
    throw "Regression: ThreatMemoryAndWatchSectors.cs grenade FF must scan WorldSoldiers + WorldInjuredSoldiers via AreSameSideFactions and EvaluateGrenadeFriendlyClearance!"
}
if ($vetRaw -notmatch 'Soldier_Throw_Patch[\s\S]*?AiCore\.TryGetThrowablePrefabInfo\(') {
    throw "Regression: VeterancyAndPersonalities.cs Soldier_Throw_Patch must scale safety radius via AiCore.TryGetThrowablePrefabInfo!"
}
$dsPath = Join-Path $workspace "src\EasyRed2AI\Modules\ImmersionAndQoL\DeathScreenAndAttribution.cs"
$dsRaw = Get-Content $dsPath -Raw
if ($dsRaw -notmatch 'DeathPanel_IsSkipping_Patch' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.DeathPanel_IsSkipping_Patch\)\)') {
    throw "Regression: DeathPanel_IsSkipping_Patch must be defined in DeathScreenAndAttribution.cs and registered via SafePatch in Plugin.cs!"
}
if ($cqbText -notmatch 'ItemGrenade_ActivateGrenade_Patch[\s\S]{0,1200}!AiCore\.IsAnyHumanPlayerSoldier\(__0\)') {
    throw "Regression: CloseCombatAndSupport.cs ItemGrenade_ActivateGrenade_Patch must skip wall-pullback for human players!"
}
$onCollisionFnText = ([regex]::Match($cqbText, 'class ItemGrenade_OnCollisionEnter_Patch[\s\S]*?\r?\n        \}')).Value
if ($cqbText -notmatch 'class ItemGrenade_OnCollisionEnter_Patch' -or
    $cqbText -notmatch 'class ItemGrenade_Kick_Patch' -or
    $cqbText -notmatch 'ShouldIgnoreHeldGrenade\(' -or
    $cqbText -notmatch 'ShouldInferGrenadeImpactFallback\(' -or
    $cqbText -notmatch 'IsEligibleToKickGrenade[\s\S]{0,600}g\.IsHeldInHand' -or
    $cqbText -match 'PeakSpeedSq' -or
    [string]::IsNullOrEmpty($onCollisionFnText) -or
    $onCollisionFnText -match '__instance\.activated' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.ItemGrenade_OnCollisionEnter_Patch\)\)' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.ItemGrenade_Kick_Patch\)\)') {
    throw "Regression: Held-grenade / OnCollisionEnter / Kick patches in CloseCombatAndSupport.cs and Plugin.cs failed invariant check!"
}
if ($stRaw -notmatch '_microCoverFanAngles' -or
    $stRaw -notmatch 'TryFindProceduralMicroCoverSpot[\s\S]{0,800}IsFrameSpike\(0\.032f\)' -or
    $stRaw -notmatch 'TryFindProceduralMicroCoverSpot[\s\S]{0,1000}_microCoverCallsThisFrame\s*>=\s*2') {
    throw "Regression: StanceAndCoverTactics.cs TryFindProceduralMicroCoverSpot must use cached _microCoverFanAngles, rolling IsFrameSpike(0.032f) guard, and per-frame cap!"
}
$sqMapRaw = Get-Content $sqMapFile -Raw
if ($sqMapRaw -match 'DrawMapAtlasStrip' -or
    $sqMapRaw -notmatch 'DrawMapRouteGraphic[\s\S]{0,400}ClipSegmentToRect' -or
    $sqMapRaw -notmatch 'CleanHqCallsign\(' -or
    $sqMapRaw -notmatch 'TryProjectWorldPosToImmersiveHudMap\(' -or
    $sqMapRaw -notmatch 'TexIdxDangerHatched' -or
    $sqMapRaw -notmatch 'TexIdxDashedCircle' -or
    $sqMapRaw -notmatch 'TryComputeFrontLineSeam\(') {
    throw "Regression: SquadMapAndWorldMarkers.cs must use modular clipped DrawMapRouteGraphic (without DrawMapAtlasStrip), CleanHqCallsign, TryProjectWorldPosToImmersiveHudMap, hatched/dashed zones, and TryComputeFrontLineSeam!"
}
$gvRaw = Get-Content $gvFile -Raw
if ($gvRaw -notmatch 'MovableVehicle_CanBeRepaired_Patch[\s\S]{0,900}IsActive\(\)' -or
    $gvRaw -notmatch 'CachedWheelParts' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.MovableVehicle_CanBeRepaired_Patch\)\)') {
    throw "Regression: MovableVehicle_CanBeRepaired_Patch must guard IsActive(), use cached CachedWheelParts, and be registered via SafePatch in Plugin.cs!"
}
$modCompatRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Core\ModCompat.cs") -Raw
foreach ($cochGuid in @(
    'cochonnes.er2.immersivehud', 'cochonnes.er2.dynamicweather', 'cochonnes.er2.immersiveeffects',
    'cochonnes.er2.advancedmedic', 'cochonnes.er2.enhancedactions', 'cochonnes.er2.enhancedtps',
    'cochonnes.er2.rebuild', 'cochonnes.er2.scoretracker',
    'cochonnes.er2.enhancedai', 'cochonnes.er2.vehiclerealism')) {
    if ($modCompatRaw -notmatch [regex]::Escape($cochGuid)) {
        throw "Regression: ModCompat.cs must declare rule for Cochonnes plugin '$cochGuid'!"
    }
}
foreach ($questishGuid in @(
    'local.er2.magfix', 'ER2_FreeAim', 'ER2_Aim_Zoom', 'er2.leave-redeploy',
    'easyred2.biggeratexplosions', 'com.wenyi.er2.customkillsoundframework',
    'ER2_RealisticSnowfall', 'ER2_RealisticRainfall', 'ER2_TemporalAA',
    'rungrit.er2.fsr3', 'ER2_stalingradloudspeakers')) {
    if ($modCompatRaw -notmatch [regex]::Escape($questishGuid) -or
        $pluginRaw -notmatch [regex]::Escape($questishGuid)) {
        throw "Regression: Both ModCompat.cs and Plugin.cs SoftDependency must declare rule/dependency for '$questishGuid'!"
    }
}
if ($modCompatRaw -notmatch '"Treating"' -or
    $modCompatRaw -notmatch '"Defending"' -or
    $modCompatRaw -notmatch '_aiRescueTreatingContains' -or
    $modCompatRaw -notmatch '_aiRescueDefendingContains') {
    throw "Regression: ModCompat.cs TryBindAiRescueBridge/IsExternalRescueBot must bind optional AIRescueSystem v2.0 Treating and Defending dictionaries!"
}
foreach ($ecoGuid in @(
    'er2.advancedweaponhandling', 'er2.squadcommand', 'er2.universalgeneration',
    'ER2_Survivability', 'ER2_CheatMenu', 'er2.gore', 'er2.limbtweaks',
    'er2.combattweaks', 'er2.deaththroes', 'er2.ragdolldown', 'com.er2.modernuioverhaul',
    'alkern.reinforcement', 'easyred2.aitankignore', 'er2.streaming.overhaul',
    'com.easyred2.hdri', 'ER2_Spawner', 'local.ssm.asyncoptimizer', 'er2.grenade_avoidance',
    'er2.historicalir', 'er2.personalmodpack.qol', 'er2.reduxcombatfeed',
    'er2.reduxminimap', 'er2.reduxconfigurator', 'com.animalxavier.er2.formations', 'com.er2mods.SurrenderAmbush',
    'er2.mission.checkpoints', 'qhy.er2.artilleryrange', 'dwm.er2.overlay', 'ER2MapRuler',
    'qhy.er2.minimap', 'qhy.er2.shellchase', 'er2.bayonet.charge', 'com.mainquestish.er2commandview', 'er2.blastfx')) {
    if ($modCompatRaw -notmatch [regex]::Escape($ecoGuid) -or
        $pluginRaw -notmatch [regex]::Escape($ecoGuid)) {
        throw "Regression: Both ModCompat.cs and Plugin.cs SoftDependency must declare rule/dependency for ecosystem plugin '$ecoGuid'!"
    }
}
if ($modCompatRaw -notmatch 'TryReadExternalConfigKeyCode\(\s*"er2\.reduxconfigurator\.cfg"\s*,\s*"Window"\s*,\s*"Hotkey"') {
    throw "Regression: ModCompat.cs must read er2.reduxconfigurator.cfg [Window] Hotkey dynamically!"
}
if ($modCompatRaw -notmatch 'IsImmersiveHudMapOpen\(' -or $modCompatRaw -notmatch 'TryGetImmersiveHudFullMap\(') {
    throw "Regression: ModCompat.cs must expose IsImmersiveHudMapOpen and TryGetImmersiveHudFullMap bridges!"
}
if ($pluginRaw -notmatch 'chainloader\.Finished\s*\+=\s*OnChainloaderFinished' -or
    $pluginRaw -notmatch 'FinalizePostChainloaderSetup\(\)' -or
    $pluginRaw -notmatch 'internal void FinalizePostChainloaderSetup\(\)[\s\S]*?ModCompat\.Initialize\(Log,\s*_legacyBepInEx6\)[\s\S]*?ShouldUseSmartNativeDetour' -or
    $cfgHudRaw -notmatch 'PostChainloaderDone' -or
    $modCompatRaw -notmatch 'internal static int MatchKnownModRuleIndex\(' -or
    $modCompatRaw -notmatch 'LiveGrenadeReflexes[\s\S]{0,60}ER2 Grenade Avoidance') {
    throw "Regression: Post-chainloader ModCompat/SmartNativeDetour deferral (Chainloader.Finished + FinalizePostChainloaderSetup + MatchKnownModRuleIndex) is missing or broken!"
}
if ($aiCoreRaw -notmatch '_consecutivePingSkips\s*<\s*3' -or $aiCoreRaw -notmatch 'internal static bool IsFrameSpike\(') {
    throw "Regression: AiCore.cs must enforce rolling-baseline IsFrameSpike and _consecutivePingSkips < 3 anti-starvation guard!"
}
if ($cfgHudRaw -notmatch 'DrawSpectatorBotInspectorGui[\s\S]{0,600}MiniMapGUI\.MiniMapOpened') {
    throw "Regression: ConfigMenuAndHud.cs DrawSpectatorBotInspectorGui must hide while MiniMapGUI.MiniMapOpened is active!"
}
if ($cfgHudRaw -notmatch 'RefreshSquadHeaderLabel[\s\S]*?ComputeSquadHeaderAnchoredY\(' -or
    $cfgHudRaw -notmatch 'AreSquadRowsDrifted[\s\S]*?totalLabelCount\s*!=\s*activeCount' -or
    $cfgHudRaw -notmatch 'UpdateSquadRosterHeaderAndFastSync[\s\S]*?AreSquadRowsDrifted\([\s\S]*?_suppressSquadLayoutSnapUntil\s*=' -or
    $cfgHudRaw -notmatch 'PlayerGUI_ShowSquadList_Patch[\s\S]*?AreSquadRowsDrifted\(') {
    throw "Regression: ConfigMenuAndHud.cs must keep ComputeSquadHeaderAnchoredY in RefreshSquadHeaderLabel and AreSquadRowsDrifted (with totalLabelCount != activeCount guard + _suppressSquadLayoutSnapUntil cooldown) in UpdateSquadRosterHeaderAndFastSync + PlayerGUI_ShowSquadList_Patch!"
}
if ($wqRaw -match 'EnsureWorldSnapshot[\s\S]*?(?:IsPlayer\s*=\s*u\.IsPlayer\(\)|bool\s+isHuman\s*=\s*u\.IsPlayer\(\))') {
    throw "Regression: AiCore.WorldQuery.cs EnsureWorldSnapshot must use IsAnyHumanPlayerSoldier(...) instead of raw u.IsPlayer()!"
}
if ($visRaw -notmatch 'ComputeGunfireRainMaskMultiplier\(' -or
    $visRaw -notmatch 'ComputeAmbientAcousticDeafening01\(' -or
    $visRaw -notmatch 'ComputeFootstepMaskMultiplier\(' -or
    $visRaw -notmatch 'ComputeGunfireMaskMultiplier\(' -or
    $visRaw -notmatch 'ComputeVehicleEngineAudibleRadius\(' -or
    $visRaw -notmatch 'TryGetNearestCloseAcousticThreat[\s\S]*?ComputeAmbientAcousticDeafening01\(' -or
    $visRaw -notmatch 'Creature_CanSee_Patch[\s\S]*?ComputeAmbientAcousticDeafening01\(' -or
    $visRaw -notmatch 'RecordSoldierFired[\s\S]*?200\.0f' -or
    $visRaw -notmatch 'RecordTurretFired[\s\S]*?gun\.audioSource') {
    throw "Regression: VisionRangeAndCamo.cs must define tiered acoustic deafening helpers, wire them into TryGetNearestCloseAcousticThreat and Creature_CanSee_Patch, keep 200m soldier gunfire cap, and keep TurretGun.audioSource lookup!"
}
if ($wqRaw -notmatch 'ActiveAudibleGroundVehicles' -or
    $wqRaw -notmatch 'ClearSpatialCaches[\s\S]*?ActiveAudibleGroundVehicles' -or
    $wqRaw -notmatch 'TryGetNearestAudibleEnemyVehicle\(' -or
    $wqRaw -notmatch 'TryGetNearestAudibleEnemyVehicle[\s\S]*?ComputeAmbientAcousticDeafening01\(') {
    throw "Regression: AiCore.WorldQuery.cs must track/reset ActiveAudibleGroundVehicles and wire ComputeAmbientAcousticDeafening01 into TryGetNearestAudibleEnemyVehicle!"
}
if ($thmRaw -notmatch 'TryGetNearestAudibleEnemyVehicle\(' -or
    $thmRaw -notmatch 'TryGetAudibleBattleDirection\(' -or
    $thmRaw -notmatch 'TryGetNearestCloseAcousticThreat\(' -or
    $thmRaw -notmatch 'NotifyProjectileImpactReaction[\s\S]*?ComputeGunfireRainMaskMultiplier\(') {
    throw "Regression: ThreatMemoryAndWatchSectors.cs must wire vehicle/gunfire hearing into watch orientation and apply rain masking to near-miss cracks!"
}
if ($stRaw -notmatch 'Soldier_SetAlertedFor_Patch' -or
    $pluginRaw -notmatch 'InstallSmartDetourOrPatch\(allowNativeDetours, typeof\(VeteranAndTacticsPatches\.Soldier_SetAlertedFor_Patch\)') {
    throw "Regression: StanceAndCoverTactics.cs must define Soldier_SetAlertedFor_Patch and Plugin.cs must register it via InstallSmartDetourOrPatch!"
}
if ($stRaw -notmatch 'TryRefreshLiveAimingEnemy[\s\S]*?aimingEnemy\s*=\s*true' -or
    $stRaw -notmatch 'SoldierAI_RotateAndFireToward_Patch[\s\S]*?EvaluateInfantrySightReactionDelay\(') {
    throw "Regression: SoldierAI_RotateAndFireToward_Patch must refresh aimingEnemy live and evaluate delays via EvaluateInfantrySightReactionDelay!"
}
if ($wqRaw -notmatch 'ShouldTriggerCloseProximityWake\(' -or
    $wqRaw -notmatch 'EnsureWorldSnapshot[\s\S]*?EnqueueCloseProximityUrgentWakes\(') {
    throw "Regression: AiCore.WorldQuery.cs must define ShouldTriggerCloseProximityWake and invoke EnqueueCloseProximityUrgentWakes inside EnsureWorldSnapshot!"
}
if ($thmRaw -notmatch 'TryEnqueueAcousticUrgentWake\(' -or
    $thmRaw -notmatch 'case 5:[\s\S]*?MoveFPSOptimized\(h\.Combat\.MovingFireSpeedMult' -or
    $thmRaw -notmatch 'CoverAndStancePolicy\.ShouldUseCqbMovingFireStrafe\(') {
    throw "Regression: ThreatMemoryAndWatchSectors.cs must invoke TryEnqueueAcousticUrgentWake, handle catch-up mode 5, and gate forward moving CQB fire via CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe!"
}
if ($aiCoreRaw -notmatch 'ShouldProcessUrgentWakeFrame\(' -or
    $aiCoreRaw -notmatch 'ComputeMaxUrgentWakesThisFrame\(') {
    throw "Regression: AiCore.cs must invoke ShouldProcessUrgentWakeFrame and ComputeMaxUrgentWakesThisFrame inside Creature_ProcessSequentialUpdates_Patch!"
}
if ($locRaw -notmatch 'ShouldHaltMovingBotForCloseFlank\(' -or
    $locRaw -notmatch 'targetDist <= 18\.0f[\s\S]*?HasClearLineOfFireFromStanding\(') {
    throw "Regression: LocomotionAndVaulting.cs must enforce ShouldHaltMovingBotForCloseFlank and standing LOF fallback inside 18m!"
}
if ($stRaw -notmatch 'Soldier_CoverPosition_Patch' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.Soldier_CoverPosition_Patch\)\)') {
    throw "Regression: StanceAndCoverTactics.cs must define Soldier_CoverPosition_Patch and Plugin.cs must register it via SafePatch!"
}
if ($wqRaw -notmatch 'ClearSpatialCaches[\s\S]*?CoverReservations\.Clear\(\);' -or
    $wqRaw -notmatch 'EnsureWorldSnapshot[\s\S]*?PruneAndRefreshCoverReservations\(' -or
    $wqRaw -notmatch 'AssignBotCoverOrDestination[\s\S]*?GetRawTargetDestinationPtr\(soldier\)\s*==\s*IntPtr\.Zero') {
    throw "Regression: AiCore.WorldQuery.cs must clear cover reservations on scene change, prune/refresh in EnsureWorldSnapshot, and abort pathing on rejected CoverPosition in AssignBotCoverOrDestination!"
}
$reloadRaw = Get-Content $reloadFile -Raw
if ($wqRaw -notmatch 'EvaluateParabolicArcPoint\(' -or
    $wqRaw -notmatch 'IsThrowableArcClearOfObstacles\(' -or
    $wqRaw -notmatch 'FindNonLethalSmokeInInventory\(' -or
    $wqRaw -notmatch 'phosporusGrenade') {
    throw "Regression: AiCore.WorldQuery.cs must define EvaluateParabolicArcPoint, IsThrowableArcClearOfObstacles, and WP-excluding FindNonLethalSmokeInInventory!"
}
$combatPolicyRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Logic\CombatAndSupportPolicy.cs") -Raw
if ($vetRaw -notmatch 'Soldier_Throw_Patch[\s\S]*?IsNonLethalSmokeItem\(' -or
    $vetRaw -notmatch 'Soldier_Throw_Patch[\s\S]*?phosporusGrenade[\s\S]*?ResolveLethalThrowSafetyThresholds\(' -or
    $combatPolicyRaw -notmatch 'ResolveLethalThrowSafetyThresholds[\s\S]*?isPhosphorus[\s\S]*?14\.0f' -or
    $vetRaw -notmatch 'Soldier_Throw_Patch[\s\S]*?IsSafeToThrowGrenadeAt\(' -or
    $thmRaw -notmatch 'IsSafeToThrowGrenadeAt[\s\S]*?IsThrowableArcClearOfObstacles\(' -or
    $thmRaw -notmatch 'IsSafeToThrowGrenadeAt[\s\S]*?15\.0f') {
    throw "Regression: VeterancyAndPersonalities.cs and ThreatMemoryAndWatchSectors.cs must enforce non-lethal smoke filtering, WP >=14m/15m burn clearance, and IsThrowableArcClearOfObstacles!"
}
if ($reloadRaw -notmatch 'GenericGun_ChangeBarrell_Patch' -or
    $reloadRaw -notmatch 'IsSoldierChangingBarrel\(' -or
    $reloadRaw -notmatch 'GenericGun_PlayMechanicalSound_Patch' -or
    $reloadRaw -notmatch 'SoundManager_SpawnAndPlay_ReloadAudio_Patch' -or
    $reloadRaw -notmatch 'StopTrackedLocalReloadAudio\(' -or
    $reloadRaw -notmatch '_reloadSawSprintReleased' -or
    $reloadRaw -notmatch 'isManualBoltOperated') {
    throw "Regression: PlayerVisualsAndReloadQoL.cs must guard ChangeBarrell, track/stop SpawnAndPlay reload audio, and require fresh Sprint + non-bolt-action for sprint cancel!"
}
if ($emRaw -notmatch 'IsOutOfAmmosFor\(' -or $emRaw -notmatch 'NextAmmoDropTime') {
    throw "Regression: EmergentRuntimeBridge.cs PushAmmoDrop must require IsOutOfAmmosFor and enforce NextAmmoDropTime cooldown!"
}
if ($aiCoreRaw -notmatch 'CanInstallSmartNativeDetour\(' -or
    $aiCoreRaw -notmatch 'IsMethodPatchedByOtherMod\(' -or
    $pluginRaw -notmatch 'ShouldUseSmartNativeDetour\(' -or
    $pluginRaw -notmatch 'RecordSkippedHotHook\(' -or
    $pluginRaw -notmatch 'RecordSmartDetourStats\(' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.GenericGun_ChangeBarrell_Patch\)\)' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.SoundManager_SpawnAndPlay_ReloadAudio_Patch\)\)') {
    throw "Regression: AiCore.cs and Plugin.cs must implement per-method Smart NativeDetours, A* Harmony skip, and Track 5 patch registrations!"
}
if ($pluginRaw -notmatch 'SafePatch\(typeof\(VisionPatches\.MainMenu_Update_Patch\)\)' -or
    $cfgHudRaw -notmatch 'EnsureModUiHostAlive[\s\S]*?HideFlags\.HideAndDontSave' -or
    $cfgHudRaw -notmatch 'TryPollOnGuiKeyDownEvent[\s\S]*?EventType\.KeyDown') {
    throw "Regression: Plugin.cs and ConfigMenuAndHud.cs must register MainMenu_Update_Patch, HideAndDontSave UI host, and OnGUI KeyDown fallback!"
}
$macroDirRaw = Get-Content $macroDirFile -Raw
$gvRaw = Get-Content $gvFile -Raw
$tnRaw = Get-Content $tnFile -Raw
if ($gvRaw -notmatch 'IsIndirectArtilleryVehicle\(' -or $gvRaw -notmatch 'faceDirWhenStopped' -or $gvRaw -notmatch 'faceDirMaxYAngle') {
    throw "Regression: GroundVehicleTactics.cs must classify indirect artillery and manage tracked tank faceDirWhenStopped/faceDirMaxYAngle!"
}
if ($wqRaw -notmatch 'SideHasLiveRadioAsset' -or $wqRaw -notmatch 'SideEverObservedRadioAsset' -or $tnRaw -notmatch 'IsNoRadiomanMissionFallbackActiveForFaction\(') {
    throw "Regression: AiCore.WorldQuery.cs and TeamNetAndSquadCommand.cs must implement no-radioman HQ Runner Net fallback!"
}
$intelMatch = [regex]::Match($macroDirRaw, 'IsObjectiveKnownDefendedByIntel\([\s\S]*?^\s{8}\}', [System.Text.RegularExpressions.RegexOptions]::Multiline)
if (-not $intelMatch.Success -or $intelMatch.Value -match 'WorldSoldiers' -or $intelMatch.Value -notmatch 'IsSpottedOrAware' -or $intelMatch.Value -notmatch '_knownEnemyClusters') {
    throw "Regression: IsObjectiveKnownDefendedByIntel must use Fog-of-War team intel (_knownEnemyClusters / IsSpottedOrAware) without raw WorldSoldiers!"
}
if ($pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.MovableVehicle_RepairPart_Patch\)\)' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.InvokeOrder_OrderRepairVehicle_Patch\)\)' -or
    $pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.KneeMortar_Fire_Patch\)\)') {
    throw "Regression: Plugin.cs must register v1.1.8 patches (MovableVehicle_RepairPart_Patch, InvokeOrder_OrderRepairVehicle_Patch, KneeMortar_Fire_Patch) via SafePatch!"
}
$throwPrefixMatch = [regex]::Match($vetRaw, 'Soldier_Throw_Patch[\s\S]*?public static bool Prefix[\s\S]*?public static void Postfix')
if (-not $throwPrefixMatch.Success -or $throwPrefixMatch.Value -match '__instance\.throw_end_time\s*=') {
    throw "Regression: VeterancyAndPersonalities.cs Soldier_Throw_Patch.Prefix must not overwrite __instance.throw_end_time on aborted throws!"
}
if ($pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.Soldier_UseSyrynge_Patch\)\)' -or
    $pluginRaw -match 'Soldier_UseSyryngeCR_Patch') {
    throw "Regression: Plugin.cs must register Soldier_UseSyrynge_Patch (and must NOT use inlined Soldier_UseSyryngeCR_Patch)!"
}
if ($modCompatRaw -notmatch 'Soldier_Kill_BodySettlePool' -or
    $modCompatRaw -notmatch '"SetTemplate"' -or
    $modCompatRaw -notmatch 'WoundClipBundle') {
    throw "Regression: ModCompat.cs must hook BloodWorks Soldier_Kill_BodySettlePool, SprayPatches.SetTemplate, and WoundClipBundle!"
}
if ($pluginRaw -notmatch 'SafePatch\(typeof\(VeteranAndTacticsPatches\.PlayerController_SetPlayer_LightsOutGuard_Patch\)\)' -or
    $pluginRaw -match 'RespawnPanel_EnableRespawnPanel_Patch' -or
    $pluginRaw -match 'PlayerGUI_StartSquadSelection_Patch' -or
    $pluginRaw -notmatch 'EnsureDeathScreenEffectBridgeArmed\(_harmony, Log\)' -or
    $modCompatRaw -notmatch 'DeathScreenSetPlayerGuardPrefix' -or
    $modCompatRaw -notmatch 'HasEnabledLightsOutMod') {
    throw "Regression: v1.1.13 Lights-Out Death SetPlayer(null) guard & HasEnabledLightsOutMod must be wired in Plugin.cs/ModCompat.cs (with premature StartSquadSelection/EnableRespawnPanel Hide hooks removed)!"
}
$caRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Modules\MacroAndVehicles\CombinedArmsAndTurrets.cs") -Raw
if ($caRaw -notmatch 'Squad_UnitCanChangeCover_Patch[\s\S]*?GrenadeReflex[\s\S]*?__result\s*=\s*false;' -or
    $stRaw -notmatch 'HasActiveLiveGrenadesFast\(\)' -or
    $stRaw -notmatch 'SkippedForGrenadeEvade') {
    throw "Regression: v1.1.13 exclusive grenade escape lockout (__result = false in Squad_UnitCanChangeCover_Patch and SequentialUpdate_Patch.Prefix lockout) is missing!"
}
if ($cfgHudRaw -notmatch '\[MethodImpl\(MethodImplOptions\.NoInlining\)\][\s\S]{0,120}UnityInput\.Current' -or
    $tnRaw -notmatch 'Squad_GiveRadioRequest_Patch[\s\S]*?Postfix\([^\)]*bool\s+__runOriginal[\s\S]*?!__runOriginal' -or
    $pluginRaw -notmatch 'IsLegacyBepInEx6Runtime\(\)[\s\S]*?legacyBepInEx6') {
    throw "Regression: ConfigMenuAndHud NoInlining UnityInput guard, Squad_GiveRadioRequest_Patch __runOriginal check, or Plugin.IsLegacyBepInEx6Runtime guard is missing!"
}
$balRaw = Get-Content $balFile -Raw
if ($modCompatRaw -notmatch 'private\s+const\s+int\s+BitCount\s*=\s*28;' -or
    $tnRaw -notmatch 'Squad_GiveRadioRequest_Patch[\s\S]{0,140}\[HarmonyPriority\(Priority\.High\)\][\s\S]{0,140}Prefix' -or
    $tnRaw -notmatch 'Squad_GiveRadioRequest_Patch[\s\S]*?CompatYieldFlags\.AiArtilleryFactionCooldown' -or
    $balRaw -notmatch 'VehiclePlane_UpdateMotorSound_Patch[\s\S]*?ModCompat\.IsEnabled\(VisionConfig\.EnablePlaneAudioSmoothing,\s*CompatYieldFlags\.PlaneAudioSmoothing\)' -or
    $balRaw -notmatch 'RecordSoldierVoiceCue\(' -or
    $visRaw -notmatch 'RecordSoldierVoiceCue\(' -or
    $visRaw -notmatch 'Array\.Clear\(_voiceCueRing') {
    throw "Regression: BitCount=28, Squad_GiveRadioRequest_Patch Priority.High/AiArtilleryFactionCooldown yield, PlaneAudioSmoothing yield guard, or enemy voice cue ring wiring is missing!"
}
if ($tnRaw -notmatch '\[CompatDomain\(CompatYieldFlags\.CombinedArmsPrioritySupport\)\][\s\S]{0,120}Squad_GiveRadioRequest_Patch' -or
    $tnRaw -notmatch 'Squad_GiveRadioRequest_Patch[\s\S]{0,220}Prefix\([^)]*ref\s+Vector3\s+__0' -or
    $tnRaw -notmatch 'Squad_GiveRadioRequest_Patch[\s\S]*?RadioRequest\.tankSupport[\s\S]*?VisionConfig\.EnableArmorObjectiveStandoff[\s\S]*?CompatYieldFlags\.CombinedArmsPrioritySupport[\s\S]*?CommandAndHqPolicy\.EvaluateDefenderTankSupportPlacement\(') {
    throw "Regression: Squad_GiveRadioRequest_Patch must declare CombinedArmsPrioritySupport CompatDomain, accept ref Vector3 __0, and gate RadioRequest.tankSupport via EvaluateDefenderTankSupportPlacement!"
}
$coverSentryRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Modules\Infantry\StanceAndCoverTactics.SequentialUpdate.CoverAndSentry.cs") -Raw
if ($emRaw -notmatch 'case EmergentEngine\.EmergentActionId\.HoldAndFight:[\s\S]{0,420}plan\.LockUnitCoverChange\s*=\s*true;' -or
    $caRaw -notmatch 'ShouldReleaseDefenderCoverLockToContest\([\s\S]{0,1200}NoLocalCoverUntil' -or
    $muzzleBlockMatch.Value -notmatch 'CoverAndStancePolicy\.ComputeMuzzleSpineObstructionCheckDist\(' -or
    $goapExecRaw -notmatch 'PinnedProneUntil' -or
    $coverSentryRaw -notmatch 'PinnedProneUntil') {
    throw "Regression: v1.3.2 HoldAndFight cover lock, UnitCanChangeCover NoLocalCoverUntil cooldown, ComputeMuzzleSpineObstructionCheckDist wiring, or PinnedProneUntil guard is missing!"
}
$scavCrewRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Modules\Goap\SoldierGoapExecution.ScavengeAndCrew.cs") -Raw
$closeSupRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Modules\Infantry\CloseCombatAndSupport.cs") -Raw
$pluginRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Plugin.cs") -Raw
$featRaw = Get-Content (Join-Path $workspace "src\EasyRed2AI\Core\FeatureDescriptor.cs") -Raw
if ($visRaw -notmatch 'class Soldier_CamoDistance_Patch' -or
    $pluginRaw -notmatch 'Soldier_CamoDistance_Patch\.InstallNativeDetour' -or
    $scavCrewRaw -notmatch 'VehicleCrewSeatPolicy\.ShouldRevivedCrewReturnToVehicle\(' -or
    $closeSupRaw -notmatch 'TryDirectRevivedCrewBackToVehicle\(' -or
    $featRaw -notmatch '"BailedCrewScavengeAndFight",\s*false,' -or
    $scavCrewRaw -notmatch 'VehicleCrewSeatPolicy\.ShouldGroundedTankCrewStayAndFight\(') {
    throw "Regression: v1.3.2 Soldier_CamoDistance_Patch, revived crew vehicle return, or optional BailedCrewScavengeAndFight guard is missing!"
}
$activeHealFnMatch = [regex]::Match($tnRaw, 'internal static bool IsActivelyHealingTeammate[\s\S]*?\r?\n        \}')
if (-not $activeHealFnMatch.Success -or
    $activeHealFnMatch.Value -match 'patient\.isBleeding' -or
    $activeHealFnMatch.Value -notmatch 'ShouldAbortStalledMedicApproach\(') {
    throw "Regression: TeamNetAndSquadCommand.cs IsActivelyHealingTeammate must require patient.IsInjured (not isBleeding) and enforce ShouldAbortStalledMedicApproach!"
}
function Extract-CqbFloat {
    param([string]$Text, [string]$Pattern, [string]$Label)
    $m = [regex]::Match($Text, $Pattern)
    if (-not $m.Success) { throw "Could not extract CQB invariant '$Label' using pattern: $Pattern" }
    return $m.Groups[1].Value
}
$cqbBayonetStandoff   = Extract-CqbFloat $cqbText 'HasBayonetReady\)\s*\{\s*standoffDist\s*=\s*([0-9]+\.[0-9]+)f;' 'bayonetStandoff'
$cqbKnifeStandoff     = Extract-CqbFloat $cqbText 'HoldsMeleeWeapon\)\s*\{\s*standoffDist\s*=\s*([0-9]+\.[0-9]+)f;' 'knifeStandoff'
$cqbUnbayStandoff     = Extract-CqbFloat $cqbText 'standoffDist\s*=\s*([0-9]+\.[0-9]+)f;\s*minPersonalSpace\s*=\s*0\.58f;' 'unbayonetedStandoff'
$cqbUnbayStrike       = Extract-CqbFloat $cqbText 'const float unbayonetedStrikeRange\s*=\s*([0-9]+\.[0-9]+)f;' 'unbayonetedStrikeRange'
$cqbKnifeStrike       = Extract-CqbFloat $cqbText 'const float meleeWeaponStrikeRange\s*=\s*([0-9]+\.[0-9]+)f;' 'meleeWeaponStrikeRange'
$cqbPistolCeaseFire   = Extract-CqbFloat $cqbText 'isPistol && !gunEmptyOrReloading && !hasBayonet\)\s*\{[^}]*?ceaseFireRange\s*=\s*([0-9]+\.[0-9]+)f;' 'pistolCeaseFireRange'
$cqbPatchedCapsule    = Extract-CqbFloat $cqbText 'mountedBlade\s*==\s*null[\s\S]*?isEmpGunner\s*\?\s*[0-9]+\.[0-9]+f\s*:\s*([0-9]+\.[0-9]+)f' 'patchedAiCapsuleDist'
$cqbBayonetStrike     = Extract-CqbFloat $cqbText 'const float bayonetStrikeRange\s*=\s*([0-9]+\.[0-9]+)f;' 'bayonetStrikeRange'

$harnessCs = @"
#pragma warning disable 0649, 0414
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    public class Il2CppStructArray<T> where T : struct
    {
        private readonly T[] _arr;
        public Il2CppStructArray(int size) { _arr = new T[size]; }
        public int Length => _arr.Length;
        public T this[int i] { get => _arr[i]; set => _arr[i] = value; }
    }
}

namespace UnityEngine
{
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public float magnitude => MathF.Sqrt(x * x + y * y);
    }

    public struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float width, float height) { this.x = x; this.y = y; this.width = width; this.height = height; }
        public float xMin => x;
        public float xMax => x + width;
        public float yMin => y;
        public float yMax => y + height;
        public bool Contains(Vector2 point) => point.x >= xMin && point.x < xMax && point.y >= yMin && point.y < yMax;
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0f, 0f, 0f);
        public static Vector3 up => new Vector3(0f, 1f, 0f);
        public static Vector3 down => new Vector3(0f, -1f, 0f);
        public float sqrMagnitude => x * x + y * y + z * z;
        public float magnitude => MathF.Sqrt(sqrMagnitude);
        public Vector3 normalized
        {
            get
            {
                float m = MathF.Sqrt(sqrMagnitude);
                return m > 1e-6f ? new Vector3(x / m, y / m, z / m) : zero;
            }
        }
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public static float Angle(Vector3 from, Vector3 to)
        {
            float denom = MathF.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            if (denom < 1e-8f) return 0f;
            float d = Dot(from, to) / denom;
            if (d < -1f) d = -1f; else if (d > 1f) d = 1f;
            return MathF.Acos(d) * (180f / MathF.PI);
        }
        public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b - a) * Mathf.Clamp01(t);
        public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator *(Vector3 a, float s) => new Vector3(a.x * s, a.y * s, a.z * s);
        public static Vector3 operator /(Vector3 a, float s) => new Vector3(a.x / s, a.y / s, a.z / s);
        public static bool operator ==(Vector3 a, Vector3 b) => MathF.Abs(a.x - b.x) < 1e-6f && MathF.Abs(a.y - b.y) < 1e-6f && MathF.Abs(a.z - b.z) < 1e-6f;
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
        public override bool Equals(object obj) => obj is Vector3 v && this == v;
        public override int GetHashCode() => HashCode.Combine(x, y, z);
    }

    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a = 1f) { this.r = r; this.g = g; this.b = b; this.a = a; }
    }

    public static class Mathf
    {
        public static float Abs(float v) => v < 0f ? -v : v;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;
        public static float Min(float a, float b) => a < b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static float Sqrt(float v) => MathF.Sqrt(v);
        public static float Clamp(float v, float mn, float mx) => v < mn ? mn : (v > mx ? mx : v);
        public static float Clamp01(float v) => Clamp(v, 0f, 1f);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static int RoundToInt(float v) => (int)MathF.Round(v);
    }

    public enum KeyCode { None = 0, F = 102, M = 109, F5 = 286, F6 = 287, F7 = 288, F8 = 289, F9 = 290, F10 = 291, Escape = 27 }
    public enum QueryTriggerInteraction { UseGlobal = 0, Ignore = 1, Collide = 2 }

    public class Collider
    {
        public bool IsTerrain;
        public bool IsVehicle;
        public Transform RootTransform;
    }

    public struct RaycastHit
    {
        public Vector3 point;
        public Vector3 normal;
        internal Collider _collider;
        public static int ColliderAccessCount;
        public int colliderInstanceID => _collider != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_collider) : 0;
        public Collider collider
        {
            get { ColliderAccessCount++; return _collider; }
        }
        public Vector3 m_Point => point;
        public Vector3 m_Normal => normal;
        public int m_Collider => colliderInstanceID;
        public float m_Distance => 0f;
    }

    public static class Physics
    {
        public static bool MockRayHitValid;
        public static Vector3 MockRayPoint;
        public static Vector3 MockRayNormal;
        public static Collider MockRayCollider;
        public static bool MockSubFloorValid;
        public static Vector3 MockSubFloorPoint;
        public static Vector3 MockSubFloorNormal;
        public static Collider MockSubFloorCollider;
        public static bool MockLinecastBlocked;
        public static Collider MockLinecastCollider;
        public static Vector3 MockLinecastNormal;
        public static bool MockForceCapsuleBlocked;
        public static int MockObstacleLayerBit;
        public static int LastRayMask;
        public static int LastCapsuleMask;
        public static Vector3 LastRayOrigin;
        public static float LastRayMaxDist;
        public static Vector3 LastActiveGroundPoint;
        public static Vector3 LastActiveGroundNormal;

        public struct WallBox
        {
            public float MinX, MaxX, MinY, MaxY, MinZ, MaxZ;
            public bool IsVehicle;
            public Transform RootTransform;
        }
        public static readonly List<WallBox> SceneWalls = new List<WallBox>();
        public static bool UseSceneWalls;

        private static bool RaycastWallBox(
            WallBox b,
            Vector3 origin,
            Vector3 dir,
            float maxDist,
            float inflateRadius,
            bool allowZeroOverlap,
            out float hitT,
            out Vector3 hitNormal)
        {
            hitT = float.MaxValue;
            hitNormal = Vector3.zero;
            float tmin = 0f;
            float tmax = maxDist;
            Vector3 n = Vector3.zero;

            if (!ClipSlab(origin.x, dir.x, b.MinX - inflateRadius, b.MaxX + inflateRadius, new Vector3(-1f, 0f, 0f), new Vector3(1f, 0f, 0f), ref tmin, ref tmax, ref n))
                return false;
            if (!ClipSlab(origin.y, dir.y, b.MinY - inflateRadius, b.MaxY + inflateRadius, new Vector3(0f, -1f, 0f), new Vector3(0f, 1f, 0f), ref tmin, ref tmax, ref n))
                return false;
            if (!ClipSlab(origin.z, dir.z, b.MinZ - inflateRadius, b.MaxZ + inflateRadius, new Vector3(0f, 0f, -1f), new Vector3(0f, 0f, 1f), ref tmin, ref tmax, ref n))
                return false;

            float minT = allowZeroOverlap ? 0f : 1e-5f;
            if (tmin >= minT && tmin <= tmax && tmin <= maxDist)
            {
                hitT = tmin;
                hitNormal = n;
                return true;
            }
            return false;
        }

        public static bool RaycastSceneWalls(
            Vector3 origin,
            Vector3 dir,
            float maxDist,
            out RaycastHit hit,
            float inflateRadius = 0f,
            bool allowZeroOverlap = false)
        {
            hit = default;
            float bestT = float.MaxValue;
            Vector3 bestNormal = Vector3.zero;
            WallBox bestBox = default;
            bool any = false;

            for (int i = 0; i < SceneWalls.Count; i++)
            {
                WallBox b = SceneWalls[i];
                if (RaycastWallBox(b, origin, dir, maxDist, inflateRadius, allowZeroOverlap, out float t, out Vector3 n) && t < bestT)
                {
                    bestT = t;
                    bestNormal = n;
                    bestBox = b;
                    any = true;
                }
            }

            if (any)
            {
                hit.point = origin + dir * bestT;
                hit.normal = bestNormal;
                hit._collider = new Collider { IsTerrain = false, IsVehicle = bestBox.IsVehicle, RootTransform = bestBox.RootTransform };
                return true;
            }
            return false;
        }

        public static int RaycastNonAlloc(
            Vector3 origin,
            Vector3 dir,
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> results,
            float maxDist,
            int mask,
            QueryTriggerInteraction qti)
        {
            if (!UseSceneWalls || results == null)
                return 0;

            int count = 0;
            // Iterate in reverse so PhysX-style unsorted order is genuinely exercised by callers
            for (int i = SceneWalls.Count - 1; i >= 0 && count < results.Length; i--)
            {
                WallBox b = SceneWalls[i];
                if (RaycastWallBox(b, origin, dir, maxDist, 0f, false, out float t, out Vector3 n))
                {
                    results[count++] = new RaycastHit
                    {
                        point = origin + dir * t,
                        normal = n,
                        _collider = new Collider { IsTerrain = false, IsVehicle = b.IsVehicle, RootTransform = b.RootTransform }
                    };
                }
            }
            return count;
        }

        private static bool ClipSlab(
            float orig,
            float d,
            float minB,
            float maxB,
            Vector3 nMin,
            Vector3 nMax,
            ref float tmin,
            ref float tmax,
            ref Vector3 hitN)
        {
            if (MathF.Abs(d) < 1e-6f)
                return orig >= minB && orig <= maxB;

            float invD = 1f / d;
            float t1 = (minB - orig) * invD;
            float t2 = (maxB - orig) * invD;
            Vector3 n1 = nMin;
            if (t1 > t2)
            {
                float tmp = t1;
                t1 = t2;
                t2 = tmp;
                n1 = nMax;
            }
            if (t1 > tmin)
            {
                tmin = t1;
                hitN = n1;
            }
            if (t2 < tmax)
                tmax = t2;
            return tmin <= tmax;
        }

        public static bool Raycast(Vector3 origin, Vector3 dir, out RaycastHit hit, float maxDist, int mask, QueryTriggerInteraction qti)
        {
            LastRayOrigin = origin;
            LastRayMaxDist = maxDist;
            LastRayMask = mask;
            hit = default;
            if (UseSceneWalls)
                return RaycastSceneWalls(origin, dir, maxDist, out hit);
            if (MockRayHitValid)
            {
                float distDown = origin.y - MockRayPoint.y;
                if (distDown >= 0f && distDown <= maxDist)
                {
                    hit.point = MockRayPoint;
                    hit.normal = MockRayNormal;
                    hit._collider = MockRayCollider;
                    LastActiveGroundPoint = MockRayPoint;
                    LastActiveGroundNormal = MockRayNormal;
                    return true;
                }
            }
            if (MockSubFloorValid)
            {
                float subDistDown = origin.y - MockSubFloorPoint.y;
                if (subDistDown >= 0f && subDistDown <= maxDist)
                {
                    hit.point = MockSubFloorPoint;
                    hit.normal = MockSubFloorNormal;
                    hit._collider = MockSubFloorCollider;
                    LastActiveGroundPoint = MockSubFloorPoint;
                    LastActiveGroundNormal = MockSubFloorNormal;
                    return true;
                }
            }
            return false;
        }

        public static bool Linecast(Vector3 start, Vector3 end, out RaycastHit hit, int mask, QueryTriggerInteraction qti)
        {
            hit = default;
            if (UseSceneWalls)
            {
                Vector3 d = end - start;
                float len = d.magnitude;
                if (len > 1e-5f)
                    return RaycastSceneWalls(start, d / len, len, out hit);
                return false;
            }
            if (!MockLinecastBlocked)
                return false;
            hit.point = (start + end) * 0.5f;
            hit.normal = MockLinecastNormal;
            hit._collider = MockLinecastCollider;
            return true;
        }

        public static bool Linecast(Vector3 start, Vector3 end, int mask, QueryTriggerInteraction qti)
        {
            return Linecast(start, end, out _, mask, qti);
        }

        public static bool SphereCast(Vector3 origin, float radius, Vector3 dir, out RaycastHit hit, float maxDist, int mask, QueryTriggerInteraction qti)
        {
            hit = default;
            if (UseSceneWalls)
                return RaycastSceneWalls(origin, dir, maxDist, out hit, radius, allowZeroOverlap: true);
            return false;
        }

        public static bool CheckCapsule(Vector3 start, Vector3 end, float radius, int mask, QueryTriggerInteraction qti)
        {
            LastCapsuleMask = mask;
            if (UseSceneWalls)
            {
                Vector3 d = end - start;
                float len = d.magnitude;
                if (len < 1e-5f)
                    return RaycastSceneWalls(start, Vector3.up, 0f, out _, radius, allowZeroOverlap: true);
                return RaycastSceneWalls(start, d / len, len, out _, radius, allowZeroOverlap: true);
            }
            if (MockForceCapsuleBlocked && (mask & MockObstacleLayerBit) != 0)
                return true;
            // Exact geometric check against the active ground plane to catch slope self-intersections!
            if ((MockRayHitValid || MockSubFloorValid) && (mask & 1) != 0)
            {
                Vector3 n = LastActiveGroundNormal.normalized;
                float d0 = Vector3.Dot(start - LastActiveGroundPoint, n);
                float d1 = Vector3.Dot(end - LastActiveGroundPoint, n);
                if (d0 <= radius || d1 <= radius)
                    return true;
            }
            return false;
        }
    }

    public class Transform
    {
        private static long _nextPtr = 1000;
        public IntPtr Pointer { get; } = new IntPtr(System.Threading.Interlocked.Increment(ref _nextPtr));
        public Vector3 position;
        private Transform _root;
        public Transform root { get => _root ?? this; set => _root = value; }
        public Vector3 right = new Vector3(1f, 0f, 0f);
        public Vector3 forward = new Vector3(0f, 0f, 1f);
    }

    public static class Time
    {
        public static float time = 100f;
    }
}

public enum Gamemap
{
    Unknown = 0,
    Stalingrad = 1,
    Normandy = 2,
    Anzio = 3,
    Kos = 4,
    Kwajalein = 5,
    Tunisia = 6,
    Cassino = 7,
    Ardennes = 8,
    Shanghai = 9,
    Nanking = 10,
    Makin = 11,
    RoiNamur = 12,
    KhalkhinGol = 13,
    Budapest = 14,
    Balaton = 15
}

public enum ShellType { AP = 0, HE = 1, Rocket = 2, APHE = 3, Smoke = 4, HEAT = 5, Shotgun = 6 }
public class Vehicle
{
    public IntPtr Pointer;
    public bool IsAir;
    public bool IsAirVehicle() => IsAir;
}
public class GenericGun
{
    public Transform transform = new Transform();
    public Vector3 BulletGenPos;
    public Vector3 GetBulletGenerationPosition() => BulletGenPos;
}
public class Spottable
{
    private static long _nextPtr = 5000;
    public IntPtr Pointer { get; } = new IntPtr(System.Threading.Interlocked.Increment(ref _nextPtr));
    public bool IsAir;
    public bool IsVeh;
    public Vector3 SpotPos;
    public bool IsAirVehicle() => IsAir;
    public bool IsWheeledVehicleOrTank() => IsVeh;
    public Vector3 SpotPosition() => SpotPos;
}
public class CombatCover { }
public class Squad { public bool isChargeSquad; }
public class Soldier
{
    public const float aiThrowAngleDeg = 40f;
    private static long _nextSolPtr = 50000;
    public IntPtr Pointer { get; set; } = new IntPtr(System.Threading.Interlocked.Increment(ref _nextSolPtr));
    public bool IsAlive = true;
    public bool IsHumanPlayer;
    public Transform transform = new Transform();
    public Transform headGearPos;
    public SoldierPose m_pose = SoldierPose.Idle;
    public float LeanAngle;
    public bool isInBodyAnimation;
    public bool IsReloading;
    public bool pointingGun;
    public GenericGun HeldGun;
    public Vector3 GunPos;
    public Vector3 FacePos;
    public Vector3 CenterPos;
    public Vector3 FireDir = new Vector3(0f, 0f, 1f);
    public bool OnVehicle;
    public Vehicle CurrentVeh;
    public bool TowardWall;
    public bool IsTowardWall() => TowardWall;
    public GenericGun GetHeldGun() => HeldGun;
    public Vector3 GunPosition() => GunPos;
    public Vector3 FacePosition() => FacePos;
    public Vector3 GetCenterOfUnit() => CenterPos;
    public Vector3 GetFireDir() => FireDir;
    public bool IsOnVehicle() => OnVehicle;
    public Vehicle GetCurrentVehicle() => CurrentVeh;
}
public enum SoldierPose : byte { Idle = 0, Crouch = 1, Prone = 2 }

namespace EasyRed2HumanAI
{
    using EasyRed2HumanAI.Logic;
    using UnityEngine;

    public class ConfigBool { public bool Value = true; }
    public class ConfigFloat { public float Value; }
    public static class VisionConfig
    {
        public static ConfigBool EnableFactionNetDoctrines = new ConfigBool { Value = true };
        public static ConfigBool EnableBattleAtmosphereDirectives = new ConfigBool { Value = true };
        public static ConfigFloat MuzzleObstructionCheckDist = new ConfigFloat { Value = 1.65f };
    }

    public static class AiCore
    {
        public static MissionAiOverrides ActiveMissionOverrides => default;

        internal static InfantryPose ToInfantryPose(SoldierPose pose)
        {
            if (pose == SoldierPose.Prone)
                return InfantryPose.Prone;
            if (pose == SoldierPose.Crouch)
                return InfantryPose.Crouch;
            return InfantryPose.Standing;
        }

        public struct ScavengeStub { public bool IsAtWeaponPickup; public bool IsUrgentPrimaryPickup; }
        public struct GoapStub { public ScavengeStub Scavenge; }
        public class VehicleFastHandles
        {
            public IntPtr Ptr;
            public Vehicle Ref;
        }
        public class SoldierFastHandles
        {
            public IntPtr Ptr;
            public Soldier Ref;
            public Transform Tr;
            public Transform RootTr;
            public GoapStub Goap;
        }

        public struct BattleTheaterSnapshot
        {
            public IntPtr BattleDataPtr;
            public Gamemap Map;
            public int Year;
            public string InvadersFactionId;
            public string DefendersFactionId;
            public string InvadersBattalionLower;
            public string DefendersBattalionLower;
            public string LocationLower;
            public bool IsNightStart;
            public BattleAtmosphereArchetype Atmosphere;
            public bool IsAmphibiousBeachMap;
            public bool IsOpenDesertOrSteppeMap;
            public bool IsDenseUrbanMap;
            public bool IsJungleOrAtollMap;

            public string GetBattalionLowerForFaction(string faction)
            {
                if (string.IsNullOrEmpty(faction))
                    return string.Empty;
                if (!string.IsNullOrEmpty(InvadersFactionId) && AreSameSideFactions(faction, InvadersFactionId))
                    return InvadersBattalionLower ?? string.Empty;
                if (!string.IsNullOrEmpty(DefendersFactionId) && AreSameSideFactions(faction, DefendersFactionId))
                    return DefendersBattalionLower ?? string.Empty;
                return string.Empty;
            }
        }

        public static Dictionary<IntPtr, SoldierFastHandles> MockHandles = new Dictionary<IntPtr, SoldierFastHandles>();
        public static float NightDarkness01 = 0f;
        public static float RainIntensity01 = 0f;
        public static int BattleTheaterGeneration = 1;
        public static BattleTheaterSnapshot CurrentTheater;
        public static BattleTheaterSnapshot GetBattleTheaterSnapshot() => CurrentTheater;

        public static bool TryGetSoldierHandles(IntPtr ptr, out SoldierFastHandles h) => MockHandles.TryGetValue(ptr, out h);
        public static bool IsExposedStaticEmplacementGunner(SoldierFastHandles h, float now) => false;
        public static bool ShouldIgnoreVehiclesForTargetLos(SoldierFastHandles h, float now) => h != null && IsExposedStaticEmplacementGunner(h, now);
        public static bool ShouldIgnoreVehiclesForTargetLos(Spottable target, float now) => target != null && target.IsWheeledVehicleOrTank();
        public static SoldierFastHandles GetOrCreateSoldierHandles(Soldier s)
        {
            if (s == null)
                return null;
            if (MockHandles.TryGetValue(s.Pointer, out SoldierFastHandles h))
            {
                if (h.Ptr == IntPtr.Zero) h.Ptr = s.Pointer;
                if (h.Ref == null) h.Ref = s;
                if (h.Tr == null) h.Tr = s.transform;
                if (h.RootTr == null && s.transform != null) h.RootTr = s.transform.root;
                return h;
            }
            var created = new SoldierFastHandles
            {
                Ptr = s.Pointer,
                Ref = s,
                Tr = s.transform,
                RootTr = s.transform != null ? s.transform.root : null
            };
            MockHandles[s.Pointer] = created;
            return created;
        }

        public static int GetDeterministicHash(IntPtr ptr, int salt)
        {
            unchecked
            {
                uint k = (uint)ptr.ToInt64() ^ ((uint)salt * 0x9E3779B9u);
                k ^= k >> 16;
                k *= 0x85EBCA6Bu;
                k ^= k >> 13;
                k *= 0xC2B2AE35u;
                k ^= k >> 16;
                return (int)(k & 0x7FFFFFFFu);
            }
        }

        public static bool AreSameSideFactions(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return false;
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                return true;
            bool aAllies = a.EndsWith("_allies", StringComparison.OrdinalIgnoreCase);
            bool bAllies = b.EndsWith("_allies", StringComparison.OrdinalIgnoreCase);
            if (aAllies && bAllies) return true;
            bool aAxis = a.EndsWith("_axis", StringComparison.OrdinalIgnoreCase);
            bool bAxis = b.EndsWith("_axis", StringComparison.OrdinalIgnoreCase);
            return aAxis && bAxis;
        }

        public static bool AreEnemyFactions(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && !AreSameSideFactions(a, b);

        public static string InternFaction(string s) => s;

        internal struct ColliderEnvMeta
        {
            public bool IsVehicle;
            public IntPtr RootPtr;
        }
        private static readonly Dictionary<int, ColliderEnvMeta> _vehicleColliderCacheById = new Dictionary<int, ColliderEnvMeta>(64);
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> _envRayScratch;
        public static int GetSolidEnvironmentMask() => 1;
        public static int GetMovementObstacleMask() => 3;
        public static bool IsTerrainCollider(Collider col) => col != null && col.IsTerrain;
        public static bool HasLowCeilingOverhead(Vector3 feetPos, float maxHeight = 2.6f) =>
            Physics.Raycast(
                new Vector3(feetPos.x, feetPos.y + 0.65f, feetPos.z),
                new Vector3(0f, 1f, 0f),
                out _,
                maxHeight,
                GetSolidEnvironmentMask(),
                QueryTriggerInteraction.Ignore);
        private static ColliderEnvMeta GetColliderEnvMeta(Collider col) =>
            col == null ? default : new ColliderEnvMeta
            {
                IsVehicle = col.IsVehicle,
                RootPtr = col.RootTransform != null ? col.RootTransform.Pointer : IntPtr.Zero
            };
        public static bool IsVehicleCollider(Collider col) => GetColliderEnvMeta(col).IsVehicle;
        public static bool IsAnyHumanPlayerSoldier(Soldier s) => s != null && s.IsHumanPlayer;
        public static bool IsAnyHumanPlayerSoldier(SoldierFastHandles h) => h != null && IsAnyHumanPlayerSoldier(h.Ref);
        public static bool IsAliveFast(SoldierFastHandles h) => h != null && h.Ref != null && h.Ref.IsAlive;
        public static bool IsOnVehicleFast(Soldier s) => s != null && s.OnVehicle;
        public static VehicleFastHandles GetCachedCurrentVehicleHandles(SoldierFastHandles h, float now) =>
            h != null && h.Ref != null && h.Ref.CurrentVeh != null
                ? new VehicleFastHandles { Ptr = h.Ref.CurrentVeh.Pointer, Ref = h.Ref.CurrentVeh }
                : null;
        public static Vector3 GetCachedPosition(SoldierFastHandles h, int curFrame) =>
            h != null && h.Tr != null ? h.Tr.position : Vector3.zero;
        public static Vector3 GetSafeSoldierFireDir(Soldier s, SoldierFastHandles h = null, bool isLocalPlayer = false) =>
            s != null ? s.GetFireDir() : VecForward;
        public static bool IsSoldierInVehicleOrTransition(Soldier s) => false;
        public static bool MockHasWater;
        public static float MockWaterLevel;
        public static bool TryGetActiveWaterLevel(out float w) { w = MockWaterLevel; return MockHasWater; }

        public const float Rad2Deg = 180f / MathF.PI;
        public const float Deg2Rad = MathF.PI / 180f;
        public static readonly Vector3 VecZero = new Vector3(0f, 0f, 0f);
        public static readonly Vector3 VecUp = new Vector3(0f, 1f, 0f);
        public static readonly Vector3 VecDown = new Vector3(0f, -1f, 0f);
        public static readonly Vector3 VecForward = new Vector3(0f, 0f, 1f);
        public static readonly Vector3 VecRight = new Vector3(1f, 0f, 0f);
        public static Vector3 FastGetPosition(Transform tr) => tr != null ? tr.position : VecZero;
        public static Vector3 FastGetForward(Transform tr) => tr != null ? tr.forward : VecForward;
        public static Vector3 FastGetRight(Transform tr) => tr != null ? tr.right : VecRight;
        public static Vector3 Vec3(float x, float y, float z) => new Vector3(x, y, z);
        public static Vector3 VecAdd(in Vector3 a, in Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 VecSub(in Vector3 a, in Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 VecScale(in Vector3 a, float s) => new Vector3(a.x * s, a.y * s, a.z * s);
        public static Vector3 VecAddScaled(in Vector3 a, in Vector3 dir, float s) => new Vector3(a.x + dir.x * s, a.y + dir.y * s, a.z + dir.z * s);
        public static float VecSqrMag(in Vector3 v) => v.x * v.x + v.y * v.y + v.z * v.z;
        public static float VecMag(in Vector3 v) => MathF.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
        public static float VecDistSq(in Vector3 a, in Vector3 b)
        {
            float dx = a.x - b.x;
            float dy = a.y - b.y;
            float dz = a.z - b.z;
            return dx * dx + dy * dy + dz * dz;
        }
        public static float VecDist(in Vector3 a, in Vector3 b) => MathF.Sqrt(VecDistSq(in a, in b));
        public static float VecHorizDistSq(in Vector3 a, in Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }
        public static float VecDot(in Vector3 a, in Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 VecNorm(in Vector3 v)
        {
            float m = MathF.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
            return m > 1e-6f ? new Vector3(v.x / m, v.y / m, v.z / m) : VecZero;
        }
        public static Vector3 VecLerp(in Vector3 a, in Vector3 b, float t) { t = Clamp01(t); return new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t); }
        public static float VecAngle(in Vector3 a, in Vector3 b) => Vector3.Angle(a, b);
        public static float VecHorizAngle(in Vector3 a, in Vector3 b) => Vector3.Angle(new Vector3(a.x, 0f, a.z), new Vector3(b.x, 0f, b.z));
        public static float Clamp(float v, float mn, float mx) => v < mn ? mn : (v > mx ? mx : v);
        public static int ClampInt(int v, int mn, int mx) => v < mn ? mn : (v > mx ? mx : v);
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float InverseLerp(float a, float b, float v) => MathF.Abs(b - a) < 1e-6f ? 0f : Clamp01((v - a) / (b - a));
        public static int RoundToInt(float v) => (int)MathF.Round(v);
        public static float Abs(float v) => v < 0f ? -v : v;
        public static float Min(float a, float b) => a < b ? a : b;
        public static int MinInt(int a, int b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int MaxInt(int a, int b) => a > b ? a : b;
        public static float Sqrt(float v) => MathF.Sqrt(v);
        public static bool IsUnityAlive(object o) => o != null;
        public static bool IsUnityNativePtrAlive(IntPtr ptr) => ptr != IntPtr.Zero;
        public static float FastTime => Time.time;

        public static float HorizontalAngleToDirection(Soldier s, Vector3 toDir)
        {
            if (s == null || s.transform == null)
                return 0f;
            Vector3 f = new Vector3(s.transform.forward.x, 0f, s.transform.forward.z).normalized;
            Vector3 d = new Vector3(toDir.x, 0f, toDir.z).normalized;
            if (f.sqrMagnitude < 1e-6f || d.sqrMagnitude < 1e-6f)
                return 0f;
            return MathF.Acos(Mathf.Clamp(Vector3.Dot(f, d), -1f, 1f)) * (180f / MathF.PI);
        }

        public static bool IsPointInsideSmoke(Vector3 pos) => false;
        public static bool IsSegmentCrossingSmoke(Vector3 a, Vector3 b) => false;

        public static bool HasActiveOrPendingSmokeNear(Vector3 myPos, Vector3 landingPos, int sideIdx, float now, float radius = 17.5f) =>
            CoverAndStancePolicy.SmokeThrows.HasPendingSmokeNear(landingPos.x, landingPos.y, landingPos.z, sideIdx, now, radius);

$wqEnvPart
$wqIgnoreColPart

$wqSnapProbe
    }

    internal static class EmergentEngine
    {
        public enum Tier3NetLever : byte
        {
            None = 0,
            SmokeBarrage = 1,
            ArtilleryHE = 2,
            TankDispatch = 3,
            ArmorInfantryPair = 4,
            CasVector = 5,
            AtCounterRoute = 6,
            MassAssault = 7,
            HoldAndFormUp = 8,
            ShiftAxisFlank = 9,
            AnvilAssign = 10
        }
    }

    public static partial class VisionPatches
    {
$visPartB
$visThinWallPart

        public static void ClearRing()
        {
            Array.Clear(_gunfireRing, 0, _gunfireRing.Length);
            _gunfireRingHead = 0;
            _lastExplosionRecordedTime = -999f;
        }
        public static void InjectGunfire(IntPtr ptr, Vector3 pos, string fac, float t, float rad) =>
            RecordAcousticEventInternal(ptr, pos, fac, t, rad, false);
        public static void InjectExplosion(IntPtr ptr, Vector3 pos, string fac, float t, float rad) =>
            RecordAcousticEventInternal(ptr, pos, fac, t, rad, true);
        public static bool TestIsObserverBlockedByCloseThinWall(bool observerOnVehicle, Vector3 observerPos, Vector3 toTarget, float dist, Transform observerRoot, bool targetIsVehicle) =>
            IsObserverBlockedByCloseThinWall(observerOnVehicle, observerPos, toTarget, dist, observerRoot, targetIsVehicle);
$cfgHotkeyGatePart
    }

    public static partial class VeteranAndTacticsPatches
    {
$goapPartA
$goapPartB
$caTurretWallPart
$caTurretFfPart
$ffWallPart
$ffConePart
$stLofPart
$locVaultArcPart
$ccBallisticPart

        public static bool TestIsMuzzleBlockedByWall(Soldier shooter, Vector3 targetPos, float dist, bool targetIsVehicle = false) =>
            IsMuzzleBlockedByWall(shooter, targetPos, dist, targetIsVehicle);
        public static bool TestIsTargetFullyOccludedBySolidWall(Soldier shooter, Spottable target, Vector3 targetCenterPos, float dist) =>
            IsTargetFullyOccludedBySolidWall(shooter, target, targetCenterPos, dist);
        public static bool TestHasClearFromCrouch(Soldier soldier, Vector3 targetPos, float dist, bool targetIsVehicle = false) =>
            HasClearLineOfFireFromCrouch(soldier, targetPos, dist, targetIsVehicle);
        public static bool TestHasClearFromStanding(Soldier soldier, Vector3 targetPos, float dist, bool targetIsVehicle = false) =>
            HasClearLineOfFireFromStanding(soldier, targetPos, dist, targetIsVehicle);
        public static Vector3 TestGetOverWallPeekTarget(Spottable target, Vector3 torsoPos) =>
            GetOverWallPeekTarget(target, torsoPos);
        public static bool TestCheckSingleFriendlyInCone(Vector3 gunPos, Vector3 fireDir, float maxCheckDist, float allowedConeDeg, float corridorWidth, Soldier shooter, Soldier friend, out Vector3 sidestepDir) =>
            CheckSingleFriendlyInCone(gunPos, fireDir, maxCheckDist, allowedConeDeg, corridorWidth, shooter, friend, out sidestepDir);
        public static bool TestHasClearVaultArcAndLanding(Vector3 myPos, Vector3 vaultPos, int vaultMask, float crestHeight, out string rejectReason, float maxDropDeltaY = 1.68f) =>
            HasClearVaultArcAndLanding(myPos, vaultPos, vaultMask, crestHeight, out rejectReason, maxDropDeltaY);
        public static bool TestIsTurretDirectFireBlockedByWall(Vector3 pivotPos, Vector3 firePos, Vector3 fireDir, bool isAirVehicle, bool isIndirect, bool isExplosive, bool hasTargetPos, float targetDist, Transform ignoreRoot) =>
            IsTurretDirectFireBlockedByWall(pivotPos, firePos, fireDir, isAirVehicle, isIndirect, isExplosive, hasTargetPos, targetDist, ignoreRoot);
        public static bool TestIsFriendlySoldierInTurretFireDanger(Soldier friend, IntPtr gunnerPtr, IntPtr rootVehPtr, Vector3 firePos, Vector3 fireDir, float maxCheckDist, float baseConeDeg, bool isIndirect, bool isExplosive, bool hasTargetPos, Vector3 targetPos, float dangerCloseBlastRadius) =>
            IsFriendlySoldierInTurretFireDanger(friend, null, gunnerPtr, rootVehPtr, 0, firePos, fireDir, maxCheckDist, baseConeDeg, isIndirect, isExplosive, hasTargetPos, targetPos, dangerCloseBlastRadius);
    }
    public static class ModCompatHarness
    {
$mcRulesPart
        public static CompatModTier GetRuleTier(int idx) => KnownModRules[idx].Tier;
        public static CompatYieldFlags GetRuleYieldFlags(int idx) => KnownModRules[idx].YieldFlags;
        public static string GetRuleShortName(int idx) => KnownModRules[idx].ShortName;
        public static int GetRuleCount() => KnownModRules.Length;
        public static string GetRuleGuid(int idx) => KnownModRules[idx].Guid;
        public static KeyCode[] GetRuleSharedHotkeys(int idx) => KnownModRules[idx].SharedHotkeys;
    }
    public static class Program
    {
        private static int _passed;
        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("ASSERTION FAILED: " + msg);
            _passed++;
        }

        public static int Main()
        {
            // 8. Acoustic Ring Buffer Regression Checks:
            VisionPatches.ClearRing();
            Time.time = 100f;
            VisionPatches.InjectExplosion(new IntPtr(-1001), new Vector3(0f, 0f, -20f), "Hungary_axis", 99.8f, 260f);
            Assert(!VisionPatches.TryGetNearestEnemyGunfire(Vector3.zero, "Ussr_allies", 50f, 5f, out _),
                "Explosion impact falsely triggered TryGetNearestEnemyGunfire!");
            Assert(!VisionPatches.TryGetDominantEnemyGunfireDirection(Vector3.zero, "Ussr_allies", 150f, 5f, out _, out _),
                "Overshot explosion behind wall falsely triggered TryGetDominantEnemyGunfireDirection (would invert leeward wall cover)!");
            Assert(!VisionPatches.TryGetAudibleBattleDirection(Vector3.zero, "Ussr_allies", 9f, 11f, out _, out _),
                "Close 20m overshot crater behind trench should not spin sentry 180 deg backward!");

            VisionPatches.InjectExplosion(new IntPtr(-1002), new Vector3(0f, 0f, 140f), "Hungary_axis", 99.5f, 260f);
            Assert(VisionPatches.TryGetAudibleBattleDirection(Vector3.zero, "Ussr_allies", 9f, 11f, out Vector3 audVec, out _) && audVec.z > 100f,
                "Distant 140m explosion failed to orient TryGetAudibleBattleDirection!");

            VisionPatches.ClearRing();
            VisionPatches.InjectExplosion(new IntPtr(-1003), new Vector3(0f, 0f, 95f), "Hungary_axis", 99.8f, 260f);
            VisionPatches.InjectGunfire(new IntPtr(9001), new Vector3(95f, 0f, 0f), "Hungary_axis", 99.8f, 210f);
            Assert(VisionPatches.TryGetAudibleBattleDirection(Vector3.zero, "Ussr_allies", 9f, 11f, out Vector3 winVec, out _) && winVec.x > 90f,
                "95m shell crater wrongly outranked 95m live enemy turret/shooter!");

            // 9. TrySnapWalkableGroundProbe Rooftop, Steep TerrainCollider & Capsule Clearance Checks:
            {
                var nonTerrainCol = new Collider { IsTerrain = false };
                var terrainCol    = new Collider { IsTerrain = true };
                Vector3 myFeet = new Vector3(10f, 5.0f, 10f);

                // 9a. Urban shed/bunker/building rooftops (+2.02m and +3.6m on non-terrain) MUST be rejected
                Physics.MockRayHitValid = true;
                Physics.MockForceCapsuleBlocked = false;
                Physics.MockRayCollider = nonTerrainCol;
                Physics.MockRayNormal = Vector3.up;
                Physics.MockRayPoint = new Vector3(14.5f, 7.02f, 10f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 4.2f, 9.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Non-terrain +2.02m shed rooftop should be rejected in Pass 2 unstick!");

                Physics.MockRayPoint = new Vector3(20.0f, 8.60f, 10f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(20.0f, 5.0f, 10f), 6.5f, 13.5f, 0.55f, 2.0f, false, 0f, out _),
                    "Non-terrain +3.60m building rooftop should be rejected in open-field bound!");

                // 9b. Urban deep cellar / canal drop (-2.05m on non-terrain) MUST be rejected
                Physics.MockRayPoint = new Vector3(14.5f, 2.95f, 10f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 4.2f, 9.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Non-terrain -2.05m cellar/canal drop should be rejected!");

                // 9c. Gentle non-terrain street slope (+1.85m <= 2.0m) MUST pass with single cached Collider wrapper access
                RaycastHit.ColliderAccessCount = 0;
                Physics.MockRayPoint = new Vector3(20.0f, 6.85f, 10f);
                Physics.MockRayNormal = new Vector3(-0.17f, 0.985f, 0f).normalized;
                Assert(AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(20.0f, 5.0f, 10f), 6.5f, 13.5f, 0.55f, 2.0f, false, 0f, out Vector3 streetSnap) &&
                       Mathf.Abs(streetSnap.y - 6.85f) < 1e-4f,
                    "Gentle +1.85m urban street slope was wrongly rejected!");
                Assert(RaycastHit.ColliderAccessCount == 1,
                    $"Expected 1 cached RaycastHit.collider access on gentle street slope, got {RaycastHit.ColliderAccessCount}!");

                // 9d. Steep TerrainCollider hillside climbs & descents across FULL call-site envelopes:
                //     - Pass 2 (4.5m @ 60 deg => +7.79m / -7.79m, liftY=8.0f, maxRayDist=16.0f, minNormalY=0.50f)
                //     - BoundForward (12.44m @ 56.6 deg => +18.88m / -18.88m, liftY=19.0f, maxRayDist=38.0f, minNormalY=0.55f)
                //     AND verify single Collider wrapper access (ColliderAccessCount == 1) on steep uphill TerrainCollider!
                Physics.MockRayCollider = terrainCol;
                RaycastHit.ColliderAccessCount = 0;
                Physics.MockRayPoint = new Vector3(14.5f, 12.75f, 10f); // +7.75m climb at 60.0 deg!
                Physics.MockRayNormal = new Vector3(-0.8660254f, 0.50f, 0f);
                Assert(AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out Vector3 hillPass2) &&
                       Mathf.Abs(hillPass2.y - 12.75f) < 1e-4f,
                    "Steep 60 deg (+7.75m) TerrainCollider climb failed or capsule self-intersected slope in Pass 2!");
                Assert(RaycastHit.ColliderAccessCount == 1,
                    $"Expected exactly 1 RaycastHit.collider access on steep uphill TerrainCollider, got {RaycastHit.ColliderAccessCount}!");

                Physics.MockRayPoint = new Vector3(22.4f, 23.60f, 10f); // +18.60m climb at 56.6 deg over 12.4m bound!
                Physics.MockRayNormal = new Vector3(-0.8351646f, 0.55f, 0f);
                Assert(AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(22.4f, 5.0f, 10f), 19.0f, 38.0f, 0.55f, 2.0f, false, 0f, out Vector3 hillBound) &&
                       Mathf.Abs(hillBound.y - 23.60f) < 1e-4f,
                    "Steep 56.6 deg (+18.60m) TerrainCollider climb failed or capsule self-intersected slope in Bound!");

                Physics.MockRayPoint = new Vector3(14.5f, -2.60f, 10f); // -7.60m downhill at 59.4 deg on TerrainCollider in Pass 2!
                Physics.MockRayNormal = new Vector3(0.860f, 0.51f, 0f).normalized;
                Assert(AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Downhill -7.60m TerrainCollider descent was wrongly rejected in Pass 2!");

                Physics.MockRayPoint = new Vector3(22.4f, -13.20f, 10f); // -18.20m downhill at 55.8 deg on TerrainCollider in Bound!
                Physics.MockRayNormal = new Vector3(0.827f, 0.562f, 0f).normalized;
                Assert(AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(22.4f, 5.0f, 10f), 19.0f, 38.0f, 0.55f, 2.0f, false, 0f, out _),
                    "Downhill -18.20m TerrainCollider descent was wrongly rejected in Bound!");

                // 9e. Unwalkable >60 deg cliff (normal.y = 0.49 < 0.50) and submerged water MUST be rejected
                Physics.MockRayPoint = new Vector3(14.5f, 7.50f, 10f);
                Physics.MockRayNormal = new Vector3(-0.87178f, 0.49f, 0f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Unwalkable normal.y=0.49 cliff should be rejected!");

                Physics.MockRayNormal = Vector3.up;
                Physics.MockRayPoint = new Vector3(14.5f, 5.10f, 10f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, true, 5.0f, out _),
                    "Probe below waterLevel + 0.15f should be rejected!");

                // 9f. Solid BoxCollider interior (bit 1) AND InvisibleTrepassableWall box (bit 2) MUST be rejected even on TerrainCollider at dy=0
                Physics.MockForceCapsuleBlocked = true;
                Physics.MockObstacleLayerBit = 1;
                Physics.MockRayPoint = new Vector3(14.5f, 5.0f, 10f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Solid BoxCollider interior over TerrainCollider was not rejected by CheckCapsule!");

                Physics.MockObstacleLayerBit = 2; // InvisibleTrepassableWall bit inside GetMovementObstacleMask()
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "InvisibleTrepassableWall sandbag/fence interior was not rejected by CheckCapsule!");

                // 9g. Null collider with |dy| > 2.0f and Raycast miss MUST be rejected
                Physics.MockForceCapsuleBlocked = false;
                Physics.MockRayCollider = null;
                Physics.MockRayPoint = new Vector3(14.5f, 7.5f, 10f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Null collider with |dy| > 2.0f should be rejected!");

                Physics.MockRayHitValid = false;
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Raycast miss should be rejected!");

                // 9h. Overhead 2nd-floor / pitched-roof / bridge-deck sub-slab fallback & sealed-building exterior-wall rejection!
                Physics.MockRayHitValid = true;
                Physics.MockRayCollider = nonTerrainCol;
                Physics.MockRayPoint = new Vector3(14.5f, 8.60f, 10f); // +3.60m overhead pitched roof / 2nd floor
                Physics.MockRayNormal = new Vector3(-0.90f, 0.435f, 0f).normalized; // steep 64 deg gable roof above 1st-floor hall!
                Physics.MockSubFloorValid = true;
                Physics.MockSubFloorCollider = nonTerrainCol;
                Physics.MockSubFloorPoint = new Vector3(14.5f, 5.05f, 10f); // walkable 1st floor underneath
                Physics.MockSubFloorNormal = Vector3.up;
                Physics.MockLinecastBlocked = false;
                Assert(AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out Vector3 indoorSnap) &&
                       Mathf.Abs(indoorSnap.y - 5.05f) < 1e-4f,
                    "Indoor 1st-floor / under-bridge ground beneath +3.60m pitched roof failed to snap!");

                // Sealed 3-story hollow building (+11.5m roof, TerrainCollider floor inside at y=5.0m, exterior wall blocking +0.60m chord) MUST be rejected!
                Physics.MockRayPoint = new Vector3(20.5f, 16.50f, 10f); // +11.5m 3-story roof caught by liftY=19.0f!
                Physics.MockRayNormal = Vector3.up;
                Physics.MockSubFloorCollider = terrainCol;
                Physics.MockSubFloorPoint = new Vector3(20.5f, 5.0f, 10f);
                Physics.MockLinecastBlocked = true;
                Physics.MockLinecastCollider = nonTerrainCol;
                Physics.MockLinecastNormal = new Vector3(-1f, 0f, 0f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(20.5f, 5.0f, 10f), 19.0f, 38.0f, 0.55f, 2.0f, false, 0f, out _),
                    "Sealed 3-story hollow building (+11.5m roof, exterior wall at +0.60m) was not rejected!");

                // Low crawlspace (< 1.90m headroom beneath overhead slab) MUST be rejected even with clear Linecast!
                Physics.MockLinecastBlocked = false;
                Physics.MockRayPoint = new Vector3(14.5f, 7.10f, 10f); // +2.10m slab
                Physics.MockSubFloorPoint = new Vector3(14.5f, 5.45f, 10f); // only 1.65m headroom!
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Low 1.65m crawlspace beneath overhead slab should be rejected!");
                Physics.MockSubFloorValid = false;

                // 9i. Vehicle hull/fender colliders (+1.15m within |dy| <= 2.0m) MUST be rejected without sub-floor >= 1.90m!
                var vehicleCol = new Collider { IsTerrain = false, IsVehicle = true };
                Physics.MockRayHitValid = true;
                Physics.MockRayCollider = vehicleCol;
                Physics.MockRayNormal = Vector3.up;
                Physics.MockRayPoint = new Vector3(14.5f, 6.15f, 10f); // +1.15m tank engine deck
                Physics.MockSubFloorValid = false;
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Tank/vehicle hull deck (+1.15m) with no sub-floor should be rejected!");

                // Vehicle deck +1.15m over y=5.0m ground (only 1.15m clearance < 1.90m) MUST be rejected!
                Physics.MockSubFloorValid = true;
                Physics.MockSubFloorCollider = terrainCol;
                Physics.MockSubFloorNormal = Vector3.up;
                Physics.MockSubFloorPoint = new Vector3(14.5f, 5.0f, 10f);
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Vehicle chassis overhang with only 1.15m clearance (< 1.90m) should be rejected!");

                // High vehicle deck >= 1.90m above non-vehicle ground (e.g. tank crossing high trestle) snaps cleanly below!
                Physics.MockRayPoint = new Vector3(14.5f, 7.50f, 10f); // 2.50m above y=5.0m non-vehicle deck
                Physics.MockSubFloorCollider = nonTerrainCol;
                Physics.MockSubFloorPoint = new Vector3(14.5f, 5.05f, 10f);
                Assert(AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out Vector3 underVehSnap) &&
                       Mathf.Abs(underVehSnap.y - 5.05f) < 1e-4f,
                    "Walkable ground with 2.45m clearance beneath high vehicle overhang should snap cleanly!");

                // Sub-floor that is ALSO a vehicle collider MUST still be rejected!
                Physics.MockSubFloorCollider = vehicleCol;
                Assert(!AiCore.TrySnapWalkableGroundProbe(myFeet, new Vector3(14.5f, 5.0f, 10f), 8.0f, 16.0f, 0.50f, 2.0f, false, 0f, out _),
                    "Secondary vehicle collider beneath primary vehicle collider should be rejected!");
                Physics.MockSubFloorValid = false;
            }
            {
                // 3. CQB Weapon-Reach & Standoff Physics Invariants (parsed live from CloseCombatAndSupport.cs)
                const float bayonetStandoff = ${cqbBayonetStandoff}f;
                const float knifeStandoff = ${cqbKnifeStandoff}f;
                const float unbayonetedStandoff = ${cqbUnbayStandoff}f;
                const float unbayonetedStrikeRange = ${cqbUnbayStrike}f;
                const float meleeWeaponStrikeRange = ${cqbKnifeStrike}f;
                const float pistolCeaseFireRange = ${cqbPistolCeaseFire}f;
                const float patchedAiCapsuleDist = ${cqbPatchedCapsule}f;
                const float bayonetStrikeRange = ${cqbBayonetStrike}f;

                Assert(pistolCeaseFireRange < unbayonetedStandoff,
                    $"Loaded pistol ceaseFireRange ({pistolCeaseFireRange}) must stay below unbayonetedStandoff ({unbayonetedStandoff})!");
                Assert(unbayonetedStandoff < unbayonetedStrikeRange && unbayonetedStrikeRange <= patchedAiCapsuleDist + 0.30f,
                    $"Unbayoneted/pistol-whip strike ({unbayonetedStrikeRange}) must sit between standoff ({unbayonetedStandoff}) and swing reach ({patchedAiCapsuleDist + 0.30f})!");
                Assert(knifeStandoff < meleeWeaponStrikeRange && meleeWeaponStrikeRange <= patchedAiCapsuleDist + 0.30f + 0.18f,
                    $"Knife strike ({meleeWeaponStrikeRange}) must sit between knife standoff ({knifeStandoff}) and extended reach ({patchedAiCapsuleDist + 0.48f})!");
                Assert(bayonetStandoff <= 1.65f && bayonetStandoff < bayonetStrikeRange,
                    $"Bayonet standoff ({bayonetStandoff}) must sit inside 1.65m native reach and below strike trigger ({bayonetStrikeRange})!");
            }
            {
                // 4. 9 Battle Atmosphere Archetype Profile Modifiers (GetFactionCommandProfile)
                int gen = 100;
                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Stalingrad, InvadersFactionId = "Germany_axis", DefendersFactionId = "Ussr_allies", Atmosphere = BattleAtmosphereArchetype.None };
                AiCore.BattleTheaterGeneration = ++gen;
                var ussrBase = VeteranAndTacticsPatches.GetFactionCommandProfile("Ussr_allies");
                var gerBase  = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");

                // Order No. 227 boosts USSR SL bravery aura & surrender grit
                AiCore.CurrentTheater.Atmosphere = BattleAtmosphereArchetype.Order227NotOneStepBack;
                AiCore.BattleTheaterGeneration = ++gen;
                var ussr227 = VeteranAndTacticsPatches.GetFactionCommandProfile("Ussr_allies");
                Assert(ussr227.LeaderAuraMult > ussrBase.LeaderAuraMult + 0.25f && ussr227.SurrenderSuppDelta >= 14f,
                    $"Order No. 227 failed to boost USSR LeaderAuraMult ({ussr227.LeaderAuraMult}) / SurrenderSuppDelta ({ussr227.SurrenderSuppDelta})!");

                // Kessel Pocket boosts encircled defender scavenge & garrison hold
                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(++gen), Map = Gamemap.Stalingrad, Year = 1943, InvadersFactionId = "Ussr_allies", DefendersFactionId = "Germany_axis", Atmosphere = BattleAtmosphereArchetype.KesselEncircledPocket };
                AiCore.BattleTheaterGeneration = gen;
                var gerKessel = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
                Assert(gerKessel.ScavengeAndResupplyMult < gerBase.ScavengeAndResupplyMult && gerKessel.GarrisonSquadRatio > gerBase.GarrisonSquadRatio,
                    $"Kessel Pocket failed to boost defender scavenge ({gerKessel.ScavengeAndResupplyMult} vs {gerBase.ScavengeAndResupplyMult}) / garrison ({gerKessel.GarrisonSquadRatio} vs {gerBase.GarrisonSquadRatio})!");

                // Amphibious Beachhead lowers invader smoke cost & boosts defender emplacement staffing
                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Normandy, InvadersFactionId = "UnitedStates_allies", DefendersFactionId = "Germany_axis", IsAmphibiousBeachMap = false, Atmosphere = BattleAtmosphereArchetype.None };
                AiCore.BattleTheaterGeneration = ++gen;
                var usBase = VeteranAndTacticsPatches.GetFactionCommandProfile("UnitedStates_allies");
                AiCore.CurrentTheater.Atmosphere = BattleAtmosphereArchetype.AmphibiousBeachhead;
                AiCore.BattleTheaterGeneration = ++gen;
                var usBeach = VeteranAndTacticsPatches.GetFactionCommandProfile("UnitedStates_allies");
                var gerBeach = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
                Assert(usBeach.SmokeCostMult < usBase.SmokeCostMult && gerBeach.EmplacementSearchMult > gerBase.EmplacementSearchMult,
                    $"Amphibious Beachhead failed: usSmoke={usBeach.SmokeCostMult} vs {usBase.SmokeCostMult}, gerEmp={gerBeach.EmplacementSearchMult}!");

                // Siege of Bastogne boosts defender aid/drag, garrison, and officer aura
                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Ardennes, InvadersFactionId = "Germany_axis", DefendersFactionId = "UnitedStates_allies", Atmosphere = BattleAtmosphereArchetype.SiegeOfBastogne };
                AiCore.BattleTheaterGeneration = ++gen;
                var usBastogne = VeteranAndTacticsPatches.GetFactionCommandProfile("UnitedStates_allies");
                Assert(usBastogne.ComradeAidAndDragMult < usBase.ComradeAidAndDragMult && usBastogne.LeaderAuraMult > 1.15f && usBastogne.GarrisonSquadRatio > usBase.GarrisonSquadRatio,
                    $"Siege of Bastogne failed: aid={usBastogne.ComradeAidAndDragMult}, aura={usBastogne.LeaderAuraMult}, gar={usBastogne.GarrisonSquadRatio}!");

                // Urban Fortress, Pacific Bunker, Mountain Ridge, Blitzkrieg & Night Airborne checks
                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Budapest, InvadersFactionId = "Ussr_allies", DefendersFactionId = "Hungary_axis", Atmosphere = BattleAtmosphereArchetype.UrbanFortress };
                AiCore.BattleTheaterGeneration = ++gen;
                var hunUrban = VeteranAndTacticsPatches.GetFactionCommandProfile("Hungary_axis");
                Assert(hunUrban.FragFlushCostMult < 0.80f && hunUrban.GarrisonSquadRatio >= 0.30f,
                    $"Urban Fortress failed: frag={hunUrban.FragFlushCostMult}, gar={hunUrban.GarrisonSquadRatio}!");

                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Kwajalein, InvadersFactionId = "UnitedStates_allies", DefendersFactionId = "Japan_axis", Atmosphere = BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai };
                AiCore.BattleTheaterGeneration = ++gen;
                var jpnPacific = VeteranAndTacticsPatches.GetFactionCommandProfile("Japan_axis");
                Assert(jpnPacific.AllowGyokusaiDesperation && jpnPacific.EmplacementSearchMult > 1.15f && jpnPacific.SurrenderSuppDelta >= 12f,
                    $"Pacific Bunker failed: emp={jpnPacific.EmplacementSearchMult}, sur={jpnPacific.SurrenderSuppDelta}!");

                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Cassino, InvadersFactionId = "England_allies", DefendersFactionId = "Germany_axis", Atmosphere = BattleAtmosphereArchetype.MountainRidgeGrind };
                AiCore.BattleTheaterGeneration = ++gen;
                var ukBaseCheck = VeteranAndTacticsPatches.GetFactionCommandProfile("England_allies");
                Assert(ukBaseCheck.SmokeCostMult < 0.70f && ukBaseCheck.SuppressCostMult < 0.75f,
                    $"Mountain Ridge failed: smoke={ukBaseCheck.SmokeCostMult}, supp={ukBaseCheck.SuppressCostMult}!");

                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Tunisia, InvadersFactionId = "Germany_axis", DefendersFactionId = "UnitedStates_allies", Atmosphere = BattleAtmosphereArchetype.BlitzkriegSchwerpunkt };
                AiCore.BattleTheaterGeneration = ++gen;
                var gerBlitz = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
                Assert(gerBlitz.AttritionPivotThreshold < gerBase.AttritionPivotThreshold && gerBlitz.FlankMoveCostMult < gerBase.FlankMoveCostMult,
                    $"Blitzkrieg Schwerpunkt failed: pivot={gerBlitz.AttritionPivotThreshold}, flank={gerBlitz.FlankMoveCostMult}!");

                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { BattleDataPtr = new IntPtr(gen), Map = Gamemap.Normandy, InvadersFactionId = "England_allies", DefendersFactionId = "Germany_axis", Atmosphere = BattleAtmosphereArchetype.NightAirborneCoupDeMain };
                AiCore.BattleTheaterGeneration = ++gen;
                var ukAirborne = VeteranAndTacticsPatches.GetFactionCommandProfile("England_allies");
                Assert(ukAirborne.AllowDisconnectedLocalFlank && ukAirborne.PreferAmbushWhenAlone && ukAirborne.FlankMoveCostMult < 0.90f,
                    $"Night Airborne failed: localFlank={ukAirborne.AllowDisconnectedLocalFlank}, ambush={ukAirborne.PreferAmbushWhenAlone}!");
            }
            {
                // 5. Realistic Human Bullet Over-Penetration Physics Checks
                Assert(!CombatAndSupportPolicy.TryComputeHumanOverPenetration(380f, 124, 9.0f, 3, false, false, false, 0.26f, out _, out _),
                    "9mm SMG round (380 m/s) should NOT over-penetrate human torso!");
                Assert(!CombatAndSupportPolicy.TryComputeHumanOverPenetration(380f, 124, 9.0f, 3, false, true, false, 0.14f, out _, out _),
                    "9mm pistol/SMG round (380 m/s) should NOT over-penetrate limb!");

                // .30 Carbine (110 gr, 600 m/s, ~1283 J): stops in torso, passes through slender limb
                Assert(!CombatAndSupportPolicy.TryComputeHumanOverPenetration(600f, 110, 7.62f, 5, false, false, false, 0.26f, out _, out _),
                    ".30 Carbine (~1283 J) should be absorbed inside human torso (< 1800 J)!");
                Assert(CombatAndSupportPolicy.TryComputeHumanOverPenetration(600f, 110, 7.62f, 5, false, true, false, 0.14f, out float carbineLimbOut, out _) &&
                       carbineLimbOut > 410f && carbineLimbOut < 445f,
                    $".30 Carbine limb exit speed unexpected: {carbineLimbOut}");

                // Full-power 7.92x57mm / 7.62x54R (154 gr, 800 m/s, 7.92mm): exits torso ~449.8 m/s with tumbling deflection
                Assert(CombatAndSupportPolicy.TryComputeHumanOverPenetration(800f, 154, 7.92f, 9, false, false, false, 0.26f, out float rifleOut, out float rifleDeflect) &&
                       rifleOut > 440f && rifleOut < 475f && rifleDeflect > 0.04f,
                    $"Full-power rifle torso over-penetration unexpected: out={rifleOut}, defl={rifleDeflect}");
                // ER2 damage drops sharply along continuation path (sqrt(KE / 1500) * 100)
                float keIn = 0.5f * 800f * 800f * (154f * 6.48e-5f);
                float keOut = 0.5f * rifleOut * rifleOut * (154f * 6.48e-5f);
                Assert(keOut < keIn * 0.35f,
                    $"Rifle continuation energy should drop below 35% of entry (in={keIn:F0}J, out={keOut:F0}J)!");

                // Long-range spent rifle bullet (450 m/s) and lengthwise prone spine traversal (0.95m) stop in body
                Assert(!CombatAndSupportPolicy.TryComputeHumanOverPenetration(450f, 154, 7.92f, 9, false, false, false, 0.26f, out _, out _),
                    "Long-range slow rifle bullet (450 m/s) should stop in torso!");
                Assert(!CombatAndSupportPolicy.TryComputeHumanOverPenetration(800f, 154, 7.92f, 9, false, false, false, 0.95f, out _, out _),
                    "Lengthwise prone body traversal (0.95m) should stop standard rifle bullet!");
                // Rifle bullet stopped by steel helmet (normal rifle < heavy cal / 8000 J)
                Assert(!CombatAndSupportPolicy.TryComputeHumanOverPenetration(800f, 154, 7.92f, 9, false, false, true, 0.22f, out _, out _),
                    "Standard rifle bullet on steel helmet must remain vanilla (no over-pen)!");

                // .50 BMG / HMG (660 gr, 890 m/s, 12.7mm): punches cleanly through torso AND helmet with > 620 m/s exit
                Assert(CombatAndSupportPolicy.TryComputeHumanOverPenetration(890f, 660, 12.7f, 20, false, false, false, 0.26f, out float hmgTorsoOut, out _) &&
                       hmgTorsoOut > 700f && hmgTorsoOut < 740f,
                    $".50 BMG torso over-penetration unexpected: {hmgTorsoOut}");
                Assert(CombatAndSupportPolicy.TryComputeHumanOverPenetration(890f, 660, 12.7f, 20, false, false, true, 0.22f, out float hmgHelmetOut, out float hmgDeflect) &&
                       hmgHelmetOut > 630f && hmgHelmetOut < 680f && hmgDeflect < 0.02f,
                    $".50 BMG helmet over-penetration unexpected: out={hmgHelmetOut}, defl={hmgDeflect}");
            }
            {
                // 6. 3D Wall-Firing & Auto-Peek Geometry Matrix
                Physics.UseSceneWalls = true;
                try
                {
                    // 6A. Lowered-gun & mid-raise immunity sweep behind waist-high walls (0.85m..1.18m)
                    float[] shooterWallHeights = new float[] { 0.85f, 0.95f, 1.05f, 1.15f, 1.18f };
                    float[] dists6a = new float[] { 10f, 25f };
                    for (int wi = 0; wi < shooterWallHeights.Length; wi++)
                    {
                        float swH = shooterWallHeights[wi];
                        for (int di = 0; di < dists6a.Length; di++)
                        {
                            float d = dists6a[di];
                            Physics.SceneWalls.Clear();
                            Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = swH, MinZ = 0.60f, MaxZ = 0.85f });

                            Vector3 rawTorso = new Vector3(0f, 0.95f, d);
                            var enemy = new Spottable { SpotPos = new Vector3(0f, 1.56f, d) };

                            for (int tw = 0; tw < 2; tw++)
                            {
                                bool towardWall = tw == 1;
                                for (int stage = 0; stage < 3; stage++)
                                {
                                    bool ptGun = stage > 0;
                                    float gunY = stage == 0 ? 0.92f : (stage == 1 ? 1.02f : 1.32f);
                                    var gun = new GenericGun { BulletGenPos = new Vector3(0f, gunY, 0.35f) };
                                    gun.transform.position = new Vector3(0f, gunY - 0.02f, 0.15f);
                                    var shooter = new Soldier
                                    {
                                        m_pose = SoldierPose.Idle,
                                        pointingGun = ptGun,
                                        TowardWall = towardWall,
                                        GunPos = new Vector3(0f, gunY, 0.25f),
                                        FacePos = new Vector3(0f, 1.56f, 0.02f),
                                        HeldGun = gun
                                    };
                                    bool rawBlocked = VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(shooter, rawTorso, d);
                                    bool canLift = !rawBlocked || VeteranAndTacticsPatches.TryResolveExposedOverWallAim(shooter, enemy, rawTorso, d, out _);
                                    Assert(canLift,
                                        $"6A deadlock: shooterWallH={swH}, dist={d}, towardWall={towardWall}, stage={stage}");
                                }
                            }
                        }
                    }

                    // 6B. Enemy behind own wall (1.15m): torso blocked -> TryResolveExposedOverWallAim lifts cleanly
                    float[] dists6b = new float[] { 6f, 12f, 25f, 50f };
                    for (int di = 0; di < dists6b.Length; di++)
                    {
                        float d = dists6b[di];
                        Physics.SceneWalls.Clear();
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 1.15f, MinZ = d - 0.65f, MaxZ = d - 0.40f });

                        Vector3 rawTorso = new Vector3(0f, 0.95f, d);
                        var enemy = new Spottable { SpotPos = new Vector3(0f, 1.56f, d) };
                        var gun = new GenericGun { BulletGenPos = new Vector3(0f, 1.32f, 0.35f) };
                        gun.transform.position = new Vector3(0f, 1.30f, 0.15f);
                        var shooter = new Soldier
                        {
                            m_pose = SoldierPose.Idle,
                            pointingGun = true,
                            GunPos = new Vector3(0f, 1.32f, 0.25f),
                            FacePos = new Vector3(0f, 1.56f, 0.02f),
                            HeldGun = gun
                        };

                        bool lifted = VeteranAndTacticsPatches.TryResolveExposedOverWallAim(shooter, enemy, rawTorso, d, out Vector3 exposedPos);
                        Assert(lifted && exposedPos.y >= 1.40f && !VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(shooter, enemy, exposedPos, d),
                            $"6B enemy-wall lift failed at dist={d}: lifted={lifted}, exposedY={exposedPos.y}");
                    }

                    // 6C. Full 54-scenario multi-tick crouch -> stand over-wall transition loop
                    float[] crouchWalls = new float[] { 0.85f, 1.00f, 1.15f };
                    float[] enemyWalls = new float[] { 0.0f, 1.05f, 1.18f };
                    float[] dists6c = new float[] { 8f, 18f, 40f };
                    int scenarioCount = 0;
                    for (int si = 0; si < crouchWalls.Length; si++)
                    {
                        for (int ei = 0; ei < enemyWalls.Length; ei++)
                        {
                            for (int di = 0; di < dists6c.Length; di++)
                            {
                                float swH = crouchWalls[si];
                                float ewH = enemyWalls[ei];
                                float d = dists6c[di];

                                Physics.SceneWalls.Clear();
                                Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = swH, MinZ = 0.60f, MaxZ = 0.85f });
                                if (ewH > 0f)
                                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = ewH, MinZ = d - 0.65f, MaxZ = d - 0.40f });

                                Vector3 rawTorso = new Vector3(0f, 0.95f, d);
                                var enemy = new Spottable { SpotPos = new Vector3(0f, 1.56f, d) };
                                Vector3 upperPeek = VeteranAndTacticsPatches.TestGetOverWallPeekTarget(enemy, rawTorso);

                                for (int tw = 0; tw < 2; tw++)
                                {
                                    scenarioCount++;
                                    bool towardWall = tw == 1;

                                    // Tick 0: Crouched behind shooter wall -> must detect block and find standing peek LOF
                                    var crouchGun = new GenericGun { BulletGenPos = new Vector3(0f, 0.65f, 0.30f) };
                                    crouchGun.transform.position = new Vector3(0f, 0.63f, 0.12f);
                                    var crouched = new Soldier
                                    {
                                        m_pose = SoldierPose.Crouch,
                                        pointingGun = true,
                                        TowardWall = towardWall,
                                        GunPos = new Vector3(0f, 0.65f, 0.22f),
                                        FacePos = new Vector3(0f, 1.04f, 0.02f),
                                        HeldGun = crouchGun
                                    };
                                    Assert(VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(crouched, rawTorso, d) &&
                                           !VeteranAndTacticsPatches.TryResolveExposedOverWallAim(crouched, enemy, rawTorso, d, out _),
                                        $"6C Tick0 should be crouched-blocked (swH={swH}, ewH={ewH}, d={d})!");

                                    bool standClear = VeteranAndTacticsPatches.TestHasClearFromStanding(crouched, rawTorso, d) ||
                                                      (upperPeek != rawTorso && VeteranAndTacticsPatches.TestHasClearFromStanding(crouched, upperPeek, d));
                                    Assert(standClear,
                                        $"6C Tick0 failed standing Auto-Peek LOF check (swH={swH}, ewH={ewH}, d={d})!");

                                    // Ticks 1..3: Stood up (hip -> mid-raise -> shouldered) -> must remain shootable
                                    for (int tick = 1; tick <= 3; tick++)
                                    {
                                        bool ptGun = tick >= 2;
                                        float gunY = tick == 1 ? 0.92f : (tick == 2 ? 1.04f : 1.32f);
                                        var standGun = new GenericGun { BulletGenPos = new Vector3(0f, gunY, 0.35f) };
                                        standGun.transform.position = new Vector3(0f, gunY - 0.02f, 0.15f);
                                        var standing = new Soldier
                                        {
                                            m_pose = SoldierPose.Idle,
                                            pointingGun = ptGun,
                                            TowardWall = towardWall,
                                            GunPos = new Vector3(0f, gunY, 0.25f),
                                            FacePos = new Vector3(0f, 1.56f, 0.02f),
                                            HeldGun = standGun
                                        };

                                        bool blockedRaw = VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(standing, rawTorso, d);
                                        Vector3 aimPos = rawTorso;
                                        if (ewH > 0f || blockedRaw)
                                        {
                                            if (VeteranAndTacticsPatches.TryResolveExposedOverWallAim(standing, enemy, rawTorso, d, out Vector3 expPos))
                                            {
                                                aimPos = expPos;
                                                blockedRaw = VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(standing, aimPos, d);
                                            }
                                        }
                                        Assert(!blockedRaw && !VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(standing, enemy, aimPos, d),
                                            $"6C Tick{tick} stayed blocked after standing (swH={swH}, ewH={ewH}, d={d}, tw={towardWall})!");
                                    }
                                }
                            }
                        }
                    }
                    Assert(scenarioCount == 54, $"Expected 54 6C scenarios, ran {scenarioCount}");

                    // 6D. True Wall-Blocking, Low Window/Pillbox Lintel Header, and Clipped Rifle Barrel Guards
                    float dGuard = 15f;
                    Vector3 torsoGuard = new Vector3(0f, 0.95f, dGuard);
                    var enemyGuard = new Spottable { SpotPos = new Vector3(0f, 1.56f, dGuard) };

                    // 6D-1: Tall solid 2.2m wall
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.20f, MinZ = 0.60f, MaxZ = 0.85f });
                    var tallGun = new GenericGun { BulletGenPos = new Vector3(0f, 1.32f, 0.35f) };
                    tallGun.transform.position = new Vector3(0f, 1.30f, 0.15f);
                    var blockedShooter = new Soldier
                    {
                        m_pose = SoldierPose.Idle,
                        pointingGun = true,
                        GunPos = new Vector3(0f, 1.32f, 0.25f),
                        FacePos = new Vector3(0f, 1.56f, 0.02f),
                        HeldGun = tallGun
                    };
                    Assert(VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(blockedShooter, torsoGuard, dGuard) &&
                           !VeteranAndTacticsPatches.TryResolveExposedOverWallAim(blockedShooter, enemyGuard, torsoGuard, dGuard, out _) &&
                           !VeteranAndTacticsPatches.TestHasClearFromCrouch(blockedShooter, torsoGuard, dGuard) &&
                           !VeteranAndTacticsPatches.TestHasClearFromStanding(blockedShooter, torsoGuard, dGuard) &&
                           VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(blockedShooter, enemyGuard, torsoGuard, dGuard),
                        "6D-1 Tall 2.2m solid wall failed to block fire/peek!");

                    // 6D-2: Low window/pillbox lintel (y=[1.45, 2.40] at z=[0.35, 0.55]): blocks standing eye, clears crouched
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 1.45f, MaxY = 2.40f, MinZ = 0.35f, MaxZ = 0.55f });
                    Assert(VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(blockedShooter, torsoGuard, dGuard) &&
                           !VeteranAndTacticsPatches.TestHasClearFromStanding(blockedShooter, torsoGuard, dGuard),
                        "6D-2 Low lintel failed to block standing eye/peek!");

                    var crouchLintelGun = new GenericGun { BulletGenPos = new Vector3(0f, 0.68f, 0.30f) };
                    crouchLintelGun.transform.position = new Vector3(0f, 0.66f, 0.12f);
                    var crouchedUnderLintel = new Soldier
                    {
                        m_pose = SoldierPose.Crouch,
                        pointingGun = true,
                        GunPos = new Vector3(0f, 0.68f, 0.22f),
                        FacePos = new Vector3(0f, 1.04f, 0.02f),
                        HeldGun = crouchLintelGun
                    };
                    Assert(!VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(crouchedUnderLintel, torsoGuard, dGuard) &&
                           VeteranAndTacticsPatches.TestHasClearFromCrouch(crouchedUnderLintel, torsoGuard, dGuard),
                        "6D-2 Crouched shooter beneath 1.45m lintel was falsely blocked!");

                    // 6D-3: Clipped rifle barrel poked through thin wall (wall at z=[0.20, 0.35], muzzle at z=0.55)
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.20f, MinZ = 0.20f, MaxZ = 0.35f });
                    var clippedGun = new GenericGun { BulletGenPos = new Vector3(0f, 1.28f, 0.55f) };
                    clippedGun.transform.position = new Vector3(0f, 1.26f, 0.15f);
                    var clippedShooter = new Soldier
                    {
                        m_pose = SoldierPose.Idle,
                        pointingGun = false,
                        GunPos = new Vector3(0f, 1.28f, 0.55f),
                        FacePos = new Vector3(0f, 1.56f, 0.02f),
                        HeldGun = clippedGun
                    };
                    Assert(VeteranAndTacticsPatches.IsBotGunClippedThroughWall(clippedShooter) &&
                           VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(clippedShooter, torsoGuard, dGuard),
                        "6D-3 Clipped barrel through wall failed to block!");

                    // 6E: Vehicle hull colliders lie on layer Default (solid env mask); targeting an enemy tank
                    // point-blank or at medium range MUST NOT self-block AT rockets on the target vehicle's own hull,
                    // while a solid masonry wall in front of the tank MUST still block.
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1.6f, MaxX = 1.6f, MinY = 0f, MaxY = 2.6f, MinZ = 0.40f, MaxZ = 6.50f, IsVehicle = true });
                    var atGunClose = new GenericGun { BulletGenPos = new Vector3(0f, 1.35f, 0.48f) };
                    atGunClose.transform.position = new Vector3(0f, 1.32f, 0.12f);
                    var atShooterClose = new Soldier
                    {
                        m_pose = SoldierPose.Idle,
                        pointingGun = true,
                        GunPos = new Vector3(0f, 1.35f, 0.30f),
                        FacePos = new Vector3(0f, 1.56f, 0.02f),
                        HeldGun = atGunClose
                    };
                    var tankTargetClose = new Spottable { IsVeh = true, SpotPos = new Vector3(0f, 1.80f, 3.50f) };
                    var tankPosClose = new Vector3(0f, 1.25f, 3.50f);
                    Assert(!VeteranAndTacticsPatches.IsBotGunClippedThroughWall(atShooterClose, targetIsVehicle: true) &&
                           !VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(atShooterClose, tankPosClose, 3.50f, targetIsVehicle: true) &&
                           !VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(atShooterClose, tankTargetClose, tankPosClose, 3.50f),
                        "6E-1 Point-blank 3.5m AT shot vs enemy tank was falsely blocked by target vehicle collider!");

                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1.8f, MaxX = 1.8f, MinY = 0f, MaxY = 2.6f, MinZ = 21.5f, MaxZ = 28.5f, IsVehicle = true });
                    var atGunMid = new GenericGun { BulletGenPos = new Vector3(0f, 1.35f, 0.38f) };
                    atGunMid.transform.position = new Vector3(0f, 1.32f, 0.12f);
                    var atShooterMid = new Soldier
                    {
                        m_pose = SoldierPose.Idle,
                        pointingGun = true,
                        GunPos = new Vector3(0f, 1.35f, 0.28f),
                        FacePos = new Vector3(0f, 1.56f, 0.02f),
                        HeldGun = atGunMid
                    };
                    var tankTargetMid = new Spottable { IsVeh = true, SpotPos = new Vector3(0f, 1.80f, 25.0f) };
                    var tankPosMid = new Vector3(0f, 1.25f, 25.0f);
                    Assert(!VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(atShooterMid, tankPosMid, 25.0f, targetIsVehicle: true) &&
                           !VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(atShooterMid, tankTargetMid, tankPosMid, 25.0f),
                        "6E-2 Medium-range 25m AT shot vs enemy tank was falsely occluded by target vehicle hull!");

                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.4f, MinZ = 0.70f, MaxZ = 0.95f, IsVehicle = false });
                    Assert(VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(atShooterMid, tankPosMid, 25.0f, targetIsVehicle: true) &&
                           VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(atShooterMid, tankTargetMid, tankPosMid, 25.0f),
                        "6E-3 Solid stone wall in front of enemy tank failed to block AT rocket!");

                    // 6E-4: Multi-range AT/Infantry sweep vs enemy tank (1.5m..150m) including crouch/stand LOF + open point-blank infantry
                    float[] atSweepDists = new float[] { 1.5f, 2.5f, 3.5f, 8.0f, 15.0f, 25.0f, 55.0f, 90.0f, 150.0f };
                    for (int di = 0; di < atSweepDists.Length; di++)
                    {
                        float d = atSweepDists[di];
                        Physics.SceneWalls.Clear();
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1.8f, MaxX = 1.8f, MinY = 0f, MaxY = 2.6f, MinZ = MathF.Max(0.42f, d - 3.2f), MaxZ = d + 3.2f, IsVehicle = true });
                        var sweepGun = new GenericGun { BulletGenPos = new Vector3(0f, 1.35f, 0.36f) };
                        sweepGun.transform.position = new Vector3(0f, 1.32f, 0.12f);
                        var sweepShooter = new Soldier
                        {
                            m_pose = SoldierPose.Idle,
                            pointingGun = true,
                            GunPos = new Vector3(0f, 1.35f, 0.28f),
                            FacePos = new Vector3(0f, 1.56f, 0.02f),
                            HeldGun = sweepGun
                        };
                        var sweepTarget = new Spottable { IsVeh = true, SpotPos = new Vector3(0f, 1.80f, d) };
                        Vector3 sweepCenter = new Vector3(0f, 1.25f, d);
                        Assert(!VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(sweepShooter, sweepCenter, d, targetIsVehicle: true) &&
                               !VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(sweepShooter, sweepTarget, sweepCenter, d),
                            $"6E-4 AT vs enemy tank falsely blocked in open at dist={d}m!");
                        if (d > 1.6f)
                        {
                            Assert(VeteranAndTacticsPatches.TestHasClearFromCrouch(sweepShooter, sweepCenter, d, targetIsVehicle: true) &&
                                   VeteranAndTacticsPatches.TestHasClearFromStanding(sweepShooter, sweepCenter, d, targetIsVehicle: true),
                                $"6E-4 Crouch/Standing LOF vs enemy tank falsely blocked by target hull at dist={d}m!");
                        }

                        // With masonry wall inserted ahead of tank (from 3.5m+ so wall fits between muzzle & tank)
                        if (d >= 3.5f)
                        {
                            Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.4f, MinZ = 0.70f, MaxZ = 0.95f, IsVehicle = false });
                            Assert(VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(sweepShooter, sweepCenter, d, targetIsVehicle: true) &&
                                   VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(sweepShooter, sweepTarget, sweepCenter, d) &&
                                   !VeteranAndTacticsPatches.TestHasClearFromStanding(sweepShooter, sweepCenter, d, targetIsVehicle: true),
                                $"6E-4 Masonry wall ahead of tank failed to block at dist={d}m!");
                        }
                    }

                    // 6E-5: Crouched behind 1.0m low wall vs 15m enemy tank -> crouch blocked, standing LOF clear
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 1.0f, MinZ = 0.60f, MaxZ = 0.85f, IsVehicle = false });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1.8f, MaxX = 1.8f, MinY = 0f, MaxY = 2.6f, MinZ = 12.0f, MaxZ = 18.0f, IsVehicle = true });
                    var lowWallShooter = new Soldier { m_pose = SoldierPose.Crouch, pointingGun = true };
                    Vector3 tankCenter15 = new Vector3(0f, 1.25f, 15.0f);
                    Assert(!VeteranAndTacticsPatches.TestHasClearFromCrouch(lowWallShooter, tankCenter15, 15.0f, targetIsVehicle: true) &&
                           VeteranAndTacticsPatches.TestHasClearFromStanding(lowWallShooter, tankCenter15, 15.0f, targetIsVehicle: true),
                        "6E-5 1.0m wall vs 15m tank should block crouch LOF and clear standing LOF!");

                    // 6E-6: Unobstructed point-blank infantry vs infantry at 1.5m & 2.5m must not false-block
                    Physics.SceneWalls.Clear();
                    foreach (float pbDist in new float[] { 1.5f, 2.5f })
                    {
                        var pbGun = new GenericGun { BulletGenPos = new Vector3(0f, 1.32f, 0.35f) };
                        pbGun.transform.position = new Vector3(0f, 1.30f, 0.15f);
                        var pbShooter = new Soldier
                        {
                            m_pose = SoldierPose.Idle,
                            pointingGun = true,
                            GunPos = new Vector3(0f, 1.32f, 0.25f),
                            FacePos = new Vector3(0f, 1.56f, 0.02f),
                            HeldGun = pbGun
                        };
                        var pbEnemy = new Spottable { SpotPos = new Vector3(0f, 1.56f, pbDist) };
                        Vector3 pbTorso = new Vector3(0f, 0.95f, pbDist);
                        Assert(!VeteranAndTacticsPatches.TestIsMuzzleBlockedByWall(pbShooter, pbTorso, pbDist) &&
                               !VeteranAndTacticsPatches.TestIsTargetFullyOccludedBySolidWall(pbShooter, pbEnemy, pbTorso, pbDist),
                            $"6E-6 Open point-blank infantry at {pbDist}m falsely blocked!");
                    }
                }
                finally
                {
                    Physics.UseSceneWalls = false;
                    Physics.SceneWalls.Clear();
                }

                // 6F: AT Weapon Selection & enemyIsInRange State (SoldierAI.UseBestWearedWeaponCheck_Patch)
                {
                    var dCloseArmor = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: true, dist: 6.0f,
                        g0IsAt: true, g0HasAmmo: true, g0DamageRange: 150.0f,
                        stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 1, stowedNonAtDamageRange: 150.0f);
                    Assert(dCloseArmor.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize &&
                           dCloseArmor.ShouldRefillSlot0 &&
                           dCloseArmor.EnemyIsInRange,
                        "6F-1 Holding loaded AT at 6m vs armor must hold Slot 0, refill, and set enemyIsInRange=true!");

                    var dFarArmor = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: true, dist: 80.0f,
                        g0IsAt: true, g0HasAmmo: true, g0DamageRange: 150.0f,
                        stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 1, stowedNonAtDamageRange: 150.0f);
                    Assert(dFarArmor.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize &&
                           dFarArmor.ShouldRefillSlot0 &&
                           dFarArmor.EnemyIsInRange,
                        "6F-2 Holding loaded AT at 80m vs armor must hold Slot 0, refill, and set enemyIsInRange=true!");

                    var dEquipStowedAt = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: true, dist: 40.0f,
                        g0IsAt: false, g0HasAmmo: true, g0DamageRange: 150.0f,
                        stowedAtSlot: 1, stowedAtDamageRange: 150.0f, stowedNonAtSlot: -1, stowedNonAtDamageRange: 0f);
                    Assert(dEquipStowedAt.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize &&
                           dEquipStowedAt.TargetSlot == 1 &&
                           dEquipStowedAt.EnemyIsInRange,
                        "6F-3 Rifle in Slot 0 + stowed AT in Slot 1 vs armor at 40m must switch to Slot 1!");

                    var dSwitchSidearmCqb = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: false, dist: 4.0f,
                        g0IsAt: true, g0HasAmmo: true, g0DamageRange: 150.0f,
                        stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 2, stowedNonAtDamageRange: 50.0f);
                    Assert(dSwitchSidearmCqb.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize &&
                           dSwitchSidearmCqb.TargetSlot == 2 &&
                           dSwitchSidearmCqb.EnemyIsInRange,
                        "6F-4 AT in Slot 0 + loaded sidearm in Slot 2 vs foot enemy at 4m must switch to Slot 2!");

                    var dDryAltCqb = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: false, dist: 4.0f,
                        g0IsAt: true, g0HasAmmo: true, g0DamageRange: 150.0f,
                        stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: -1, stowedNonAtDamageRange: 0f);
                    Assert(dDryAltCqb.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize &&
                           dDryAltCqb.ShouldRefillSlot0 &&
                           dDryAltCqb.EnemyIsInRange,
                        "6F-5 AT in Slot 0 with no usable non-AT alt vs 4m foot enemy must finalize Slot 0 (never fall through to dry Slot 1)!");

                    var dBeyondMaxArmorWindow = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: true, dist: 180.0f,
                        g0IsAt: true, g0HasAmmo: true, g0DamageRange: 150.0f,
                        stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 1, stowedNonAtDamageRange: 150.0f);
                    Assert(dBeyondMaxArmorWindow.Action == AtWeaponSwitchAction.FallthroughToVanilla,
                        "6F-6 Target armor beyond 95m AT engage window must fall through cleanly!");

                    var dShortRangeLauncher = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: true, dist: 90.0f,
                        g0IsAt: true, g0HasAmmo: true, g0DamageRange: 35.0f,
                        stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 1, stowedNonAtDamageRange: 150.0f);
                    Assert(dShortRangeLauncher.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize &&
                           !dShortRangeLauncher.EnemyIsInRange,
                        "6F-7 Short-range 35m weapon vs 90m armor must keep enemyIsInRange=false!");
                }
            }
            {
                // 7. Vision & Camo Curve Matrix
                float[] testDists = new float[] { 1f, 5f, 11.9f, 12f, 15f, 25f, 34f, 50f, 65f, 100f, 150f, 210f, 300f };
                float[] omniRadii = new float[] { 4.5f, 8.0f, 12.0f };
                for (int oi = 0; oi < omniRadii.Length; oi++)
                {
                    float omni = omniRadii[oi];
                    float clampedOmni = Mathf.Clamp(omni, 6.0f, 14.0f);
                    float prevFov = 999f;
                    for (int di = 0; di < testDists.Length; di++)
                    {
                        float d = testDists[di];
                        float fov = VisionAcousticsPolicy.EvaluateHumanSquintHalfFov(d, omni, 65f, 52f, 30f);
                        Assert(fov >= 26f && fov <= 180f, $"Section 7 FOV out of bounds: dist={d}, omni={omni}, fov={fov}");
                        Assert(fov <= prevFov + 1e-4f, $"Section 7 FOV non-monotonic: dist={d}, prev={prevFov}, cur={fov}");
                        if (d <= clampedOmni)
                            Assert(fov >= 179.9f, $"Section 7 inside omni radius should be 180: dist={d}, omni={clampedOmni}, fov={fov}");
                        if (d <= 34.0f)
                            Assert(fov >= 89.9f, $"Section 7 <= 34m peripheral band should keep >= 90 deg: dist={d}, fov={fov}");
                        prevFov = fov;
                    }
                }

                float[] nights = new float[] { 0.0f, 0.5f, 1.0f };
                float[] optics = new float[] { 1.0f, 1.6f };
                for (int ni = 0; ni < nights.Length; ni++)
                {
                    float night = nights[ni];
                    for (int opti = 0; opti < optics.Length; opti++)
                    {
                        float opt = optics[opti];
                        float idleR = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, night, 0.4f, 5.0f, 0f, 1.0f, opt);
                        float crouchR = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Crouch, false, true, 165f, 110f, 55f, 1.0f, night, 0.4f, 5.0f, 0f, 1.0f, opt);
                        float proneR = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Prone, false, true, 165f, 110f, 55f, 1.0f, night, 0.4f, 5.0f, 0f, 1.0f, opt);
                        Assert(proneR < crouchR && crouchR < idleR,
                            $"Section 7 pose hierarchy broken at night={night}, opt={opt}: prone={proneR}, crouch={crouchR}, idle={idleR}");
                    }

                    float baseSilent = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, night, 0.4f, 5.0f, 0f, 1.0f, 1.0f);
                    float optSilent = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, night, 0.4f, 5.0f, 0f, 1.0f, 1.6f);
                    Assert(optSilent > baseSilent * 1.55f, $"Section 7 scope 1.6x failed at night={night}: {optSilent} vs {baseSilent}");
                }

                float dayIdle = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, 0.0f, 1.0f, 5.0f, 0f, 1.0f, 1.0f);
                float halfNightSilent = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, 0.5f, 0.7f, 5.0f, 0f, 1.0f, 1.0f);
                float fullNightSilent = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, 1.0f, 0.4f, 5.0f, 0f, 1.0f, 1.0f);
                float nightFlare0 = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, 1.0f, 0.4f, 0.05f, 0f, 1.0f, 1.0f);
                float nightFlareMid = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, 1.0f, 0.4f, 0.90f, 0f, 1.0f, 1.0f);
                float nightFlareEnd = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, 1.0f, 0.4f, 1.85f, 0f, 1.0f, 1.0f);
                Assert(dayIdle > halfNightSilent && halfNightSilent > fullNightSilent,
                    $"Section 7 silent night shrink non-monotonic: day={dayIdle}, half={halfNightSilent}, full={fullNightSilent}");
                Assert(nightFlare0 > fullNightSilent * 2.0f && nightFlare0 > nightFlareMid && nightFlareMid > nightFlareEnd && MathF.Abs(nightFlareEnd - fullNightSilent) < 1e-3f,
                    $"Section 7 night flare curve failed: flare0={nightFlare0}, mid={nightFlareMid}, end={nightFlareEnd}, silent={fullNightSilent}");
            }
            {
                // 8. Armor, Obliquity, Top-Attack & Smart-Ammo Matrix
                float penThresh = 90f * 0.85f;
                float sAphe = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.APHE, 110f, 75f, false, penThresh);
                float sHeat = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.HEAT, 110f, 75f, false, penThresh);
                float sAp = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.AP, 110f, 75f, false, penThresh);
                float sHe = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.Other, 15f, 75f, true, penThresh);
                float sMg = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.AP, 8f, 7.92f, false, penThresh);
                Assert(sAphe > sHeat && sHeat > sAp && sAp > sHe && sHe > sMg,
                    $"Section 8 heavy tank ammo ranking invalid: APHE={sAphe}, HEAT={sHeat}, AP={sAp}, HE={sHe}, MG={sMg}");

                float sPenHeat = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.HEAT, 115f, 75f, true, penThresh);
                float sBounceAp = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.AP, 65f, 75f, false, penThresh);
                Assert(sPenHeat > sBounceAp * 2f,
                    $"Section 8 penetrating HEAT should beat non-penetrating AP: HEAT={sPenHeat}, AP={sBounceAp}");

                float sHeavyHe = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.Other, 10f, 75f, true, penThresh);
                Assert(sHeavyHe > sMg, $"Section 8 75mm HE ({sHeavyHe}) should outrank MG ({sMg}) vs armor");

                float sHalftrackAphe = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.APHE, 45f, 37f, false, 12f * 0.85f);
                float sHalftrackMg = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.AP, 8f, 7.92f, false, 12f * 0.85f);
                Assert(sHalftrackAphe > sHalftrackMg, "Section 8 37mm APHE must beat MG vs 12mm halftrack");

                // Top-attack 20mm AP diving at 65 deg obliquity onto 40mm tank plate
                CombatAndSupportPolicy.EvaluateArmorImpactModifiers(
                    false, false, false, 20f, 22, 40f, true, false, 65f,
                    out float topArm, out float topOb, out bool modArm, out bool modSpall, out float spallM, out float spallMax, out bool blkAir);
                Assert(modArm && MathF.Abs(topOb - 15f) < 1e-4f && MathF.Abs(topArm - 18f) < 1e-4f && modSpall && MathF.Abs(spallM - 0.40f) < 1e-4f && MathF.Abs(spallMax - 45f) < 1e-4f && !blkAir,
                    $"Section 8 top-attack 20mm AP failed: modArm={modArm}, arm={topArm}, ob={topOb}, spallM={spallM}");

                // 75mm APHE (isHeOrFlak=true) keeps 1.0x lethal burst inside tank
                CombatAndSupportPolicy.EvaluateArmorImpactModifiers(
                    false, false, true, 75f, 110, 40f, false, false, 10f,
                    out _, out _, out _, out bool apheModSpall, out float apheSpallM, out _, out _);
                Assert(!apheModSpall && MathF.Abs(apheSpallM - 1.0f) < 1e-4f, "Section 8 75mm APHE should keep full 1.0x crew lethality");

                // Aircraft fuselage vs 7.92mm MG (blocks pilot sniping) vs .50 cal away/near cockpit vs 20mm HE
                CombatAndSupportPolicy.EvaluateArmorImpactModifiers(true, false, false, 7.92f, 9, 4f, false, true, 0f,
                    out _, out _, out _, out bool rAirMod, out float rAirM, out _, out bool rAirBlk);
                Assert(rAirMod && rAirM == 0f && rAirBlk, "Section 8 7.92mm on intact plane must block pilot sniping");

                CombatAndSupportPolicy.EvaluateArmorImpactModifiers(true, false, false, 12.7f, 20, 4f, false, false, 0f,
                    out _, out _, out _, out bool hmgFarMod, out float hmgFarM, out _, out bool hmgFarBlk);
                Assert(hmgFarMod && hmgFarM == 0f && hmgFarBlk, "Section 8 .50 cal away from cockpit must block crew spall");

                CombatAndSupportPolicy.EvaluateArmorImpactModifiers(true, false, false, 12.7f, 20, 4f, false, true, 0f,
                    out _, out _, out _, out bool hmgNearMod, out float hmgNearM, out float hmgNearMax, out bool hmgNearBlk);
                Assert(hmgNearMod && MathF.Abs(hmgNearM - 0.28f) < 1e-4f && MathF.Abs(hmgNearMax - 34f) < 1e-4f && !hmgNearBlk,
                    "Section 8 .50 cal near cockpit must deal 0.28x capped spall");

                CombatAndSupportPolicy.EvaluateArmorImpactModifiers(true, false, true, 20f, 5, 4f, false, true, 0f,
                    out _, out _, out _, out bool airHeMod, out _, out _, out bool airHeBlk);
                Assert(!airHeMod && !airHeBlk, "Section 8 20mm HE on plane must keep vanilla explosion damage");
            }
            {
                // 9. Friendly-Fire Cone & Corridor Geometry Matrix
                var shooterFf = new Soldier();
                shooterFf.transform.right = new Vector3(1f, 0f, 0f);
                var allyFf = new Soldier();
                Vector3 gunOrig = new Vector3(0f, 1.3f, 0f);
                Vector3 fDir = new Vector3(0f, 0f, 1f);

                float[] ffFwd = new float[] { -2.0f, 0.05f, 1.5f, 4.0f, 7.5f, 12.0f, 25.0f, 50.0f };
                float[] ffLat = new float[] { -4.5f, -2.5f, -0.85f, -0.35f, 0.0f, 0.35f, 0.85f, 2.5f, 4.5f };
                for (int fi = 0; fi < ffFwd.Length; fi++)
                {
                    float fwd = ffFwd[fi];
                    for (int li = 0; li < ffLat.Length; li++)
                    {
                        float lat = ffLat[li];
                        allyFf.CenterPos = new Vector3(lat, 1.3f, fwd);
                        bool blk = VeteranAndTacticsPatches.TestCheckSingleFriendlyInCone(
                            gunOrig, fDir, 40f, 7f, 0.90f, shooterFf, allyFf, out Vector3 sidestep);

                        if (fwd <= 0.1f || fwd >= 40f)
                        {
                            Assert(!blk, $"Section 9 invalid block behind/beyond target: fwd={fwd}, lat={lat}");
                        }
                        else if (fwd >= 1.5f && fwd <= 7.5f && MathF.Abs(lat) <= 0.85f)
                        {
                            Assert(blk, $"Section 9 close corridor failed to block: fwd={fwd}, lat={lat}");
                            if (lat > 0.1f) Assert(sidestep.x < -0.5f, $"Section 9 sidestep should point left when ally is right (lat={lat})");
                            if (lat < -0.1f) Assert(sidestep.x > 0.5f, $"Section 9 sidestep should point right when ally is left (lat={lat})");
                        }
                        else if (MathF.Abs(fwd - 4.0f) < 0.1f && MathF.Abs(MathF.Abs(lat) - 2.5f) < 0.1f)
                        {
                            Assert(!blk, $"Section 9 staggered line 2.5m lateral should NOT false-block: fwd={fwd}, lat={lat}");
                        }
                    }
                }

                // Ground vehicle widened corridor (11m fwd, 1.45m lateral)
                var tankA = new Vehicle { Pointer = new IntPtr(101), IsAir = false };
                var tankB = new Vehicle { Pointer = new IntPtr(202), IsAir = false };
                allyFf.CenterPos = new Vector3(1.45f, 1.3f, 11.0f);
                allyFf.OnVehicle = true;
                allyFf.CurrentVeh = tankA;
                shooterFf.OnVehicle = false;
                Assert(VeteranAndTacticsPatches.TestCheckSingleFriendlyInCone(gunOrig, fDir, 40f, 7f, 0.90f, shooterFf, allyFf, out _),
                    "Section 9 ally inside different ground tank at 11m / 1.45m should block");
                shooterFf.OnVehicle = true;
                shooterFf.CurrentVeh = tankA;
                Assert(!VeteranAndTacticsPatches.TestCheckSingleFriendlyInCone(gunOrig, fDir, 40f, 7f, 0.90f, shooterFf, allyFf, out _),
                    "Section 9 same-vehicle gunner at 1.45m lateral should NOT self-block");
                shooterFf.CurrentVeh = tankB;
                Assert(VeteranAndTacticsPatches.TestCheckSingleFriendlyInCone(gunOrig, fDir, 40f, 7f, 0.90f, shooterFf, allyFf, out _),
                    "Section 9 different-vehicle tank crew at 1.45m lateral should block");
                allyFf.OnVehicle = false;
                shooterFf.OnVehicle = false;
            }
            {
                // 10. 3D Vault & Cliff/Bridge Safety Matrix
                Physics.UseSceneWalls = true;
                AiCore.MockHasWater = false;
                try
                {
                    Vector3 myPos = new Vector3(0f, 0f, 0f);
                    Vector3 vaultPos = new Vector3(0f, 0f, 1.25f);
                    float[] crestHeights = new float[] { 0.60f, 0.90f, 1.25f, 1.50f };
                    for (int ci = 0; ci < crestHeights.Length; ci++)
                    {
                        float ch = crestHeights[ci];
                        Physics.SceneWalls.Clear();
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = -0.25f, MaxY = 0f, MinZ = -2f, MaxZ = 4f });
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = ch, MinZ = 0.50f, MaxZ = 0.75f });
                        bool ok = VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, vaultPos, 3, ch, out string rej);
                        Assert(ok, $"Section 10 valid crestHeight={ch} rejected: {rej}");
                    }

                    // Bridge/cliff drop (-5.0m floor) blocked normally, allowed when room/rooftop-trapped (maxDrop=7.5m)
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = -5.2f, MaxY = -5.0f, MinZ = 0.80f, MaxZ = 4.0f });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 1.0f, MinZ = 0.50f, MaxZ = 0.75f });
                    Assert(!VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, vaultPos, 3, 1.0f, out string cliffRej, 1.68f) &&
                           cliffRej == "no_landing_floor",
                        $"Section 10 bridge/cliff drop (-5m) must reject with no_landing_floor, got '{cliffRej}'");
                    Assert(VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, vaultPos, 3, 1.0f, out string bailRej, 7.5f),
                        $"Section 10 escalated rooftop bailout (7.5m drop) should succeed, got '{bailRej}'");

                    // Deep water landing rejected
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = -0.25f, MaxY = 0.05f, MinZ = -2f, MaxZ = 4f });
                    AiCore.MockHasWater = true;
                    AiCore.MockWaterLevel = 0.0f;
                    Assert(!VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, vaultPos, 3, 0.90f, out string waterRej) &&
                           waterRej == "no_landing_floor",
                        $"Section 10 flooded landing must reject, got '{waterRej}'");
                    AiCore.MockHasWater = false;

                    // Blocked wall behind crest + low ceiling over landing
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = -0.25f, MaxY = 0f, MinZ = -2f, MaxZ = 4f });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 1.0f, MinZ = 0.50f, MaxZ = 0.75f });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.2f, MinZ = 1.10f, MaxZ = 1.40f });
                    Assert(!VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, new Vector3(0f, 0f, 1.65f), 3, 1.0f, out string behindRej) &&
                           behindRej == "blocked_behind_wall",
                        $"Section 10 wall behind crest must reject, got '{behindRej}'");

                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = -0.25f, MaxY = 0f, MinZ = -2f, MaxZ = 4f });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 1.50f, MaxY = 2.2f, MinZ = 0.95f, MaxZ = 2.2f });
                    Assert(!VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, vaultPos, 3, 0.65f, out string ceilRej) &&
                           ceilRej == "landing_occupied",
                        $"Section 10 low ceiling above landing must reject, got '{ceilRej}'");

                    // Vehicle hull floor rejected
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = -0.25f, MaxY = 0.2f, MinZ = 0.80f, MaxZ = 3.0f, IsVehicle = true });
                    Assert(!VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, vaultPos, 3, 0.90f, out string vehRej) &&
                           vehRej == "vehicle_hull",
                        $"Section 10 vehicle hull landing must reject with vehicle_hull, got '{vehRej}'");

                    // Too-high +2.10m ledge rejected
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 1.85f, MaxY = 2.10f, MinZ = 0.80f, MaxZ = 3.0f });
                    Assert(!VeteranAndTacticsPatches.TestHasClearVaultArcAndLanding(myPos, vaultPos, 3, 1.50f, out string highRej) &&
                           highRej == "no_landing_floor",
                        $"Section 10 +2.10m ledge must reject, got '{highRej}'");
                }
                finally
                {
                    Physics.UseSceneWalls = false;
                    Physics.SceneWalls.Clear();
                    AiCore.MockHasWater = false;
                }
            }
            {
                // 11. Tank, Emplacement, Plane Turret Firing, CAS/Dive LOS & Vehicle Crew Sight Matrix
                Physics.UseSceneWalls = true;
                try
                {
                    Transform ownTankRoot = new Transform();
                    Transform enemyTankRoot = new Transform();
                    Transform empRoot = new Transform();
                    Transform planeRoot = new Transform();
                    Vector3 fwd = new Vector3(0f, 0f, 1f);

                    // 11A. AiCore.RaycastEnvironment core: ignoreRoot + ignoreVehicles + unsorted nearest-hit resolution
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -2f, MaxX = 2f, MinY = 0f, MaxY = 3f, MinZ = 0.5f, MaxZ = 1.5f, IsVehicle = true, RootTransform = ownTankRoot });
                    Assert(!AiCore.RaycastEnvironment(Vector3.zero, fwd, 20f, ownTankRoot, out _, ignoreVehicles: false),
                        "11A Own vehicle hull in front of origin must be ignored in open air!");

                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 5f, MinZ = 12f, MaxZ = 14f, IsVehicle = false });
                    Assert(AiCore.RaycastEnvironment(Vector3.zero, fwd, 20f, ownTankRoot, out RaycastHit mtnHit, ignoreVehicles: false) &&
                           mtnHit.point.z >= 11.9f && mtnHit.point.z <= 12.1f,
                        "11A Solid mountain behind own hull must still be detected!");

                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 5f, MinZ = 20f, MaxZ = 22f, IsVehicle = false });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 5f, MinZ = 80f, MaxZ = 82f, IsVehicle = false });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -2f, MaxX = 2f, MinY = 0f, MaxY = 3f, MinZ = 0.5f, MaxZ = 1.5f, IsVehicle = true, RootTransform = ownTankRoot });
                    Assert(AiCore.RaycastEnvironment(Vector3.zero, fwd, 100f, ownTankRoot, out RaycastHit nearWallHit, ignoreVehicles: false) &&
                           nearWallHit.point.z >= 19.9f && nearWallHit.point.z <= 20.1f,
                        $"11A Nearest-hit scan across unsorted walls failed: got z={nearWallHit.point.z}");

                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -2f, MaxX = 2f, MinY = 0f, MaxY = 3f, MinZ = 5f, MaxZ = 9f, IsVehicle = true, RootTransform = enemyTankRoot });
                    Assert(AiCore.RaycastEnvironment(Vector3.zero, fwd, 20f, ownTankRoot, out _, ignoreVehicles: false) &&
                           !AiCore.RaycastEnvironment(Vector3.zero, fwd, 20f, ownTankRoot, out _, ignoreVehicles: true),
                        "11A ignoreVehicles=false vs true failed against enemy vehicle hull!");

                    // 11B. IsTurretDirectFireBlockedByWall: tanks, static emplacements, indirect mortars, and planes
                    float[] tankDualDists = new float[] { 2.5f, 4.0f, 25.0f, 120.0f };
                    for (int di = 0; di < tankDualDists.Length; di++)
                    {
                        float d = tankDualDists[di];
                        Vector3 pivot = new Vector3(0f, 1.8f, 0f);
                        Vector3 muzzle = new Vector3(0f, 1.8f, 1.6f);
                        Physics.SceneWalls.Clear();
                        // Own mantlet/hull collider sitting between turret pivot & muzzle + enemy tank at target d
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1f, MaxX = 1f, MinY = 1.0f, MaxY = 2.4f, MinZ = 0.4f, MaxZ = 0.9f, IsVehicle = true, RootTransform = ownTankRoot });
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1.8f, MaxX = 1.8f, MinY = 0f, MaxY = 2.6f, MinZ = 1.6f + d - 2.0f, MaxZ = 1.6f + d + 2.5f, IsVehicle = true, RootTransform = enemyTankRoot });
                        Assert(!VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(pivot, muzzle, fwd, false, false, true, true, d, ownTankRoot) &&
                               !VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(pivot, muzzle, fwd, false, false, false, true, d, ownTankRoot),
                            $"11B Tank duel (75mm/coax) falsely blocked at dist={d}m!");
                    }

                    // Tank brawling enemy tank at 3.5m with building wall behind target at 5.0m -> must fire
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1.8f, MaxX = 1.8f, MinY = 0f, MaxY = 2.6f, MinZ = 3.5f, MaxZ = 6.5f, IsVehicle = true, RootTransform = enemyTankRoot });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 4.0f, MinZ = 6.6f, MaxZ = 7.2f, IsVehicle = false });
                    Assert(!VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                            new Vector3(0f, 1.8f, 0f), new Vector3(0f, 1.8f, 1.6f), fwd, false, false, true, true, 3.5f, ownTankRoot),
                        "11B Building behind close 3.5m enemy tank should NOT block tank cannon!");

                    // Tank behind 1.8m stone wall targeting enemy at 25m -> MUST block
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.5f, MinZ = 3.2f, MaxZ = 3.6f, IsVehicle = false });
                    Assert(VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                            new Vector3(0f, 1.8f, 0f), new Vector3(0f, 1.8f, 1.6f), fwd, false, false, true, true, 25f, ownTankRoot),
                        "11B Solid stone wall right in front of tank muzzle failed to block!");

                    // Tank barrel poked/clipped through masonry wall -> MUST block even for non-explosive MG
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.5f, MinZ = 0.6f, MaxZ = 0.9f, IsVehicle = false });
                    Assert(VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                            new Vector3(0f, 1.8f, 0f), new Vector3(0f, 1.8f, 1.6f), fwd, false, false, false, true, 25f, ownTankRoot),
                        "11B Barrel clipped through masonry wall failed to block!");

                    // Static AT/MG emplacement with own gun shield between pivot & muzzle
                    foreach (float empD in new float[] { 15f, 80f, 180f })
                    {
                        Physics.SceneWalls.Clear();
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -1f, MaxX = 1f, MinY = 0.4f, MaxY = 1.6f, MinZ = 0.35f, MaxZ = 0.55f, IsVehicle = true, RootTransform = empRoot });
                        Assert(!VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                                new Vector3(0f, 1.0f, 0f), new Vector3(0f, 1.0f, 1.2f), fwd, false, false, true, true, empD, empRoot),
                            $"11B Shielded AT emplacement blocked by own gun shield at dist={empD}m!");
                        Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.5f, MinZ = 3.0f, MaxZ = 3.3f, IsVehicle = false });
                        Assert(VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                                new Vector3(0f, 1.0f, 0f), new Vector3(0f, 1.0f, 1.2f), fwd, false, false, true, true, empD, empRoot),
                            $"11B Solid wall ahead of AT emplacement failed to block at dist={empD}m!");
                    }

                    // Non-explosive tripod MG behind 1.05m sandbag parapet (muzzle clears parapet) vs full 2.5m wall clip
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -2f, MaxX = 2f, MinY = 0f, MaxY = 1.05f, MinZ = 0.25f, MaxZ = 0.65f, IsVehicle = false });
                    Assert(!VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                            new Vector3(0f, 0.1f, 0f), new Vector3(0f, 1.25f, 0.8f), fwd, false, false, false, true, 40f, empRoot),
                        "11B Tripod MG with muzzle clearing sandbag parapet should NOT be wall-blocked!");
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -2f, MaxX = 2f, MinY = 0f, MaxY = 2.5f, MinZ = 0.35f, MaxZ = 0.55f, IsVehicle = false });
                    Assert(VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                            new Vector3(0f, 0.1f, 0f), new Vector3(0f, 1.25f, 0.8f), fwd, false, false, false, true, 40f, empRoot),
                        "11B Tripod MG clipped inside full 2.5m masonry wall MUST be blocked!");

                    // Indirect mortar behind courtyard wall -> must fire
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.5f, MinZ = 2.5f, MaxZ = 3.0f, IsVehicle = false });
                    Assert(!VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                            new Vector3(0f, 0.8f, 0f), new Vector3(0f, 1.2f, 0.3f), fwd, false, isIndirect: true, isExplosive: true, true, 120f, empRoot),
                        "11B Indirect mortar behind courtyard wall should NOT be wall-blocked!");

                    // Plane with 20mm/37mm cannon + nose/wing collider ahead -> must never self-block
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -4f, MaxX = 4f, MinY = -1f, MaxY = 2f, MinZ = 1.0f, MaxZ = 3.0f, IsVehicle = false, RootTransform = planeRoot });
                    Assert(!VeteranAndTacticsPatches.TestIsTurretDirectFireBlockedByWall(
                            Vector3.zero, new Vector3(0f, 0f, 0.5f), fwd, isAirVehicle: true, isIndirect: false, isExplosive: true, true, 150f, planeRoot),
                        "11B Aircraft 20mm/37mm cannon should never be wall-blocked!");

                    // 11C. IsFriendlySoldierInTurretFireDanger: same-crew, close muzzle, corridor, 75mm blast, mortar impact
                    Physics.SceneWalls.Clear();
                    var sameVeh = new Vehicle { Pointer = new IntPtr(7001), IsAir = false };
                    var gunner = new Soldier { Pointer = new IntPtr(8001) };
                    var crewFriend = new Soldier { Pointer = new IntPtr(8002), OnVehicle = true, CurrentVeh = sameVeh, CenterPos = new Vector3(0f, 1.8f, 2.5f) };
                    crewFriend.transform.position = new Vector3(0f, 1.0f, 2.5f);
                    Assert(!VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            crewFriend, gunner.Pointer, sameVeh.Pointer, Vector3.zero, fwd, 120f, 6f, false, true, true, new Vector3(0f, 0f, 80f), 20f),
                        "11C Same-vehicle crew member should never block turret fire!");

                    var allyFront = new Soldier { Pointer = new IntPtr(8003), CenterPos = new Vector3(0.3f, 1.2f, 2.5f) };
                    allyFront.transform.position = new Vector3(0.3f, 0.3f, 2.5f);
                    Assert(VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            allyFront, gunner.Pointer, sameVeh.Pointer, new Vector3(0f, 1.2f, 0f), fwd, 120f, 6f, false, false, true, new Vector3(0f, 1.2f, 80f), 0f),
                        "11C Ally 2.5m directly in front of muzzle must block fire!");

                    var allyCorridor = new Soldier { Pointer = new IntPtr(8004), CenterPos = new Vector3(1.2f, 1.2f, 30f) };
                    allyCorridor.transform.position = new Vector3(1.2f, 0.3f, 30f);
                    var allySafeFlank = new Soldier { Pointer = new IntPtr(8005), CenterPos = new Vector3(10.0f, 1.2f, 30f) };
                    allySafeFlank.transform.position = new Vector3(10.0f, 0.3f, 30f);
                    Assert(VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            allyCorridor, gunner.Pointer, sameVeh.Pointer, new Vector3(0f, 1.2f, 0f), fwd, 120f, 6f, false, false, true, new Vector3(0f, 1.2f, 80f), 0f) &&
                           !VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            allySafeFlank, gunner.Pointer, sameVeh.Pointer, new Vector3(0f, 1.2f, 0f), fwd, 120f, 6f, false, false, true, new Vector3(0f, 1.2f, 80f), 0f),
                        "11C Downrange corridor check failed for 30m in-lane vs 10m lateral!");

                    var allyWideLongRange = new Soldier { Pointer = new IntPtr(8014), CenterPos = new Vector3(6.0f, 1.2f, 120f) };
                    allyWideLongRange.transform.position = new Vector3(6.0f, 0.3f, 120f);
                    var aaGroundFriend = new Soldier { Pointer = new IntPtr(8015), CenterPos = new Vector3(0f, 1.2f, 25f) };
                    aaGroundFriend.transform.position = new Vector3(0f, 0.3f, 25f);
                    Assert(!VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            allyWideLongRange, gunner.Pointer, sameVeh.Pointer, new Vector3(0f, 1.2f, 0f), fwd, 140f, 5f, false, false, true, new Vector3(0f, 1.2f, 140f), 0f) &&
                           !VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            aaGroundFriend, gunner.Pointer, empRoot.Pointer, new Vector3(0f, 1.2f, 0f), new Vector3(0f, 0.5f, 0.866f), 120f, 5f, false, false, true, new Vector3(0f, 61.2f, 103.9f), 0f),
                        "11C Long-range 6m-lateral coax corridor cap or skyward AA clearance failed!");

                    // Non-explosive tripod MG: player & AI standing beside sandbag must not silence gun; player stepping in lane blocks
                    var tripodSidePlayer = new Soldier { Pointer = new IntPtr(8011), IsHumanPlayer = true, CenterPos = new Vector3(1.3f, 1.2f, 1.0f) };
                    tripodSidePlayer.transform.position = new Vector3(1.3f, 0.3f, 1.0f);
                    var tripodSideAi = new Soldier { Pointer = new IntPtr(8012), CenterPos = new Vector3(1.0f, 1.2f, 1.2f) };
                    tripodSideAi.transform.position = new Vector3(1.0f, 0.3f, 1.2f);
                    var tripodInLanePlayer = new Soldier { Pointer = new IntPtr(8013), IsHumanPlayer = true, CenterPos = new Vector3(0.6f, 1.2f, 4.0f) };
                    tripodInLanePlayer.transform.position = new Vector3(0.6f, 0.3f, 4.0f);
                    Assert(!VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            tripodSidePlayer, gunner.Pointer, empRoot.Pointer, new Vector3(0f, 1.2f, 0f), fwd, 120f, 5f, false, false, true, new Vector3(0f, 1.2f, 80f), 0f) &&
                           !VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            tripodSideAi, gunner.Pointer, empRoot.Pointer, new Vector3(0f, 1.2f, 0f), fwd, 120f, 5f, false, false, true, new Vector3(0f, 1.2f, 80f), 0f) &&
                           VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            tripodInLanePlayer, gunner.Pointer, empRoot.Pointer, new Vector3(0f, 1.2f, 0f), fwd, 120f, 5f, false, false, true, new Vector3(0f, 1.2f, 80f), 0f),
                        "11C Non-explosive tripod MG side-wall tolerance / in-lane FF gate failed!");

                    var blastAiClose = new Soldier { Pointer = new IntPtr(8006), CenterPos = new Vector3(12f, 1f, 80f) };
                    blastAiClose.transform.position = new Vector3(12f, 0f, 80f);
                    var blastAiSafe = new Soldier { Pointer = new IntPtr(8007), CenterPos = new Vector3(25f, 1f, 80f) };
                    blastAiSafe.transform.position = new Vector3(25f, 0f, 80f);
                    var blastPlayer = new Soldier { Pointer = new IntPtr(8008), IsHumanPlayer = true, CenterPos = new Vector3(24f, 1f, 80f) };
                    blastPlayer.transform.position = new Vector3(24f, 0f, 80f);
                    Vector3 shellTarget = new Vector3(0f, 1f, 80f);
                    Assert(VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            blastAiClose, gunner.Pointer, sameVeh.Pointer, Vector3.zero, fwd, 120f, 6f, false, true, true, shellTarget, 20f) &&
                           !VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            blastAiSafe, gunner.Pointer, sameVeh.Pointer, Vector3.zero, fwd, 120f, 6f, false, true, true, shellTarget, 20f) &&
                           VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            blastPlayer, gunner.Pointer, sameVeh.Pointer, Vector3.zero, fwd, 120f, 6f, false, true, true, shellTarget, 20f),
                        "11C 75mm blast danger-close check failed for AI 12m/25m or player +6m margin!");

                    var mortarUnderArc = new Soldier { Pointer = new IntPtr(8009), CenterPos = new Vector3(0f, 1f, 45f) };
                    mortarUnderArc.transform.position = new Vector3(0f, 0f, 45f);
                    var mortarImpact = new Soldier { Pointer = new IntPtr(8010), CenterPos = new Vector3(25f, 1f, 140f) };
                    mortarImpact.transform.position = new Vector3(25f, 0f, 140f);
                    Assert(!VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            mortarUnderArc, gunner.Pointer, IntPtr.Zero, Vector3.zero, fwd, 160f, 6f, isIndirect: true, isExplosive: true, true, new Vector3(0f, 1f, 140f), 30f) &&
                           VeteranAndTacticsPatches.TestIsFriendlySoldierInTurretFireDanger(
                            mortarImpact, gunner.Pointer, IntPtr.Zero, Vector3.zero, fwd, 160f, 6f, isIndirect: true, isExplosive: true, true, new Vector3(0f, 1f, 140f), 30f),
                        "11C Indirect mortar must ignore allies beneath high arc and protect impact zone!");

                    // 11D. Aircraft CAS LOS, dive pull-up obstacle ray & runway/carrier probe
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -4f, MaxX = 4f, MinY = -2f, MaxY = 2f, MinZ = 1.5f, MaxZ = 3.5f, IsVehicle = true, RootTransform = planeRoot });
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -2f, MaxX = 2f, MinY = -1f, MaxY = 2f, MinZ = 117f, MaxZ = 123f, IsVehicle = true, RootTransform = enemyTankRoot });
                    Assert(!AiCore.RaycastEnvironment(Vector3.zero, fwd, 116f, planeRoot, out _, ignoreVehicles: true),
                        "11D Aircraft CAS LOS must ignore own nose/prop and target vehicle hull!");
                    Assert(!AiCore.IsDirectionBlockedByEnvironment(Vector3.zero, fwd, 110f, planeRoot, ignoreVehicles: true),
                        "11D Aircraft dive pull-up ray must ignore own nose/prop and dive target hull!");

                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -20f, MaxX = 20f, MinY = -5f, MaxY = 10f, MinZ = 75f, MaxZ = 80f, IsVehicle = false });
                    Assert(AiCore.IsDirectionBlockedByEnvironment(Vector3.zero, fwd, 110f, planeRoot, ignoreVehicles: true),
                        "11D Aircraft dive pull-up ray MUST trigger for terrain/hill at 75m!");

                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -4f, MaxX = 4f, MinY = -2.0f, MaxY = -1.2f, MinZ = -2f, MaxZ = 2f, IsVehicle = true, RootTransform = planeRoot });
                    Assert(!AiCore.RaycastEnvironment(Vector3.up * 1.8f, Vector3.down, 11f, planeRoot, out _, ignoreVehicles: false),
                        "11D Runway probe must ignore plane's own belly/landing gear!");
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -30f, MaxX = 30f, MinY = -6.5f, MaxY = -5.5f, MinZ = -30f, MaxZ = 30f, IsVehicle = true, RootTransform = new Transform() });
                    Assert(AiCore.RaycastEnvironment(Vector3.up * 1.8f, Vector3.down, 11f, planeRoot, out _, ignoreVehicles: false),
                        "11D Runway probe must still detect carrier deck / runway below plane!");

                    // 11E. VisionPatches.IsObserverBlockedByCloseThinWall: shielded gunner vs foot soldier vs point-blank tank
                    Transform obsRoot = new Transform();
                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -2f, MaxX = 2f, MinY = 0f, MaxY = 2f, MinZ = 0.20f, MaxZ = 0.30f, IsVehicle = true, RootTransform = empRoot });
                    Assert(!VisionPatches.TestIsObserverBlockedByCloseThinWall(true, new Vector3(0f, 1.2f, 0f), new Vector3(0f, 0f, 20f), 20f, obsRoot, false),
                        "11E Vehicle/emplacement gunner behind close gun shield must NOT lose sight!");
                    Assert(!VisionPatches.TestIsObserverBlockedByCloseThinWall(false, new Vector3(0f, 1.5f, 0f), new Vector3(0f, 0f, 0.60f), 0.60f, obsRoot, targetIsVehicle: true),
                        "11E Foot soldier 0.60m from enemy tank hull must NOT be sight-blocked by target tank!");

                    Physics.SceneWalls.Clear();
                    Physics.SceneWalls.Add(new Physics.WallBox { MinX = -5f, MaxX = 5f, MinY = 0f, MaxY = 2.5f, MinZ = 0.20f, MaxZ = 0.35f, IsVehicle = false });
                    Assert(VisionPatches.TestIsObserverBlockedByCloseThinWall(false, new Vector3(0f, 1.5f, 0f), new Vector3(0f, 0f, 20f), 20f, obsRoot, false),
                        "11E Foot soldier pressed against solid 0.25m brick wall MUST remain sight-blocked!");

                    // 11F. Tactical Stealth-Crouch triggers, emergency/CQB overrides & footstep acoustic scaling
                    Assert(Mathf.Abs(VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Prone, false) - 0f) < 1e-4f &&
                           Mathf.Abs(VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Prone, true) - 0f) < 1e-4f &&
                           Mathf.Abs(VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Crouch, false) - 4.5f) < 1e-4f &&
                           Mathf.Abs(VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Crouch, true) - 7.0f) < 1e-4f &&
                           Mathf.Abs(VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Standing, false) - 11.5f) < 1e-4f &&
                           Mathf.Abs(VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Standing, true) - 18.0f) < 1e-4f,
                        "11F ComputeFootstepAudibleRadius values mismatch (Prone=0, Crouch=4.5/7.0, Stand=11.5/18.0)!");

                    Assert(CoverAndStancePolicy.EvaluateTacticalStealthCrouch(true, false, false, false, false, false, false, false) &&
                           CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, true, false, false, false, false, false, false) &&
                           CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, false, true, false, false, false, false, false) &&
                           CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, false, false, true, false, false, false, false) &&
                           CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, false, false, false, true, false, false, false),
                        "11F Each of the 5 stealth triggers must enable tactical stealth-crouch when uncompromised!");

                    Assert(!CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, false, false, false, false, false, false, false),
                        "11F Open-field movement with no stealth trigger must stay upright!");

                    Assert(!CoverAndStancePolicy.EvaluateTacticalStealthCrouch(true, true, true, true, true, true, false, false) &&
                           !CoverAndStancePolicy.EvaluateTacticalStealthCrouch(true, true, true, true, true, false, true, false) &&
                           !CoverAndStancePolicy.EvaluateTacticalStealthCrouch(true, true, true, true, true, false, false, true),
                        "11F Emergency/charging, compromised/loud fire, or point-blank CQB must override ALL stealth triggers!");

                    // 11G. H.A.R.M. Prone-for-Safety vs Win-to-Rise utility trade-off
                    // 1) Exposed under fire with low win urgency -> drops prone for safety
                    Assert(CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: false, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: true, enemyDist: 55f, suppression: 30f, smoothedHarm: 0.42f, totalHarm: 0.45f,
                            underFireRecently: true, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.40f, wWin: 0.90f, winUrgency: 0.25f, canHarm: 0.65f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Exposed soldier under fire (TotalHarm=0.45) with low win urgency should choose Prone for safety!");

                    // 2) Already prone exposed during brief lull (hysteresis keeps them down at 0.26 harm)
                    Assert(CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: false,
                            hasVisibleEnemy: false, enemyDist: 999f, suppression: 12f, smoothedHarm: 0.26f, totalHarm: 0.26f,
                            underFireRecently: false, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.35f, wWin: 0.95f, winUrgency: 0.20f, canHarm: 0f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Already prone exposed soldier should stay Prone during brief lull (hysteresis)!");

                    // 3) High Win urgency + ticking objective + bold wWin -> gets them up!
                    Assert(!CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: true, enemyDist: 45f, suppression: 28f, smoothedHarm: 0.35f, totalHarm: 0.38f,
                            underFireRecently: true, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.15f, wWin: 1.35f, winUrgency: 0.85f, canHarm: 0.70f, objectiveTickingAgainst: true, wantsToMoveOrWinPush: false),
                        "11G High Win urgency + ticking objective must lift bot out of Prone!");

                    // 4) Exposed with blocked prone LOF & moderate threat -> rises to shoot, vs extreme fire+shelling -> stays flat!
                    Assert(!CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: false,
                            hasVisibleEnemy: true, enemyDist: 42f, suppression: 22f, smoothedHarm: 0.34f, totalHarm: 0.34f,
                            underFireRecently: true, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.25f, wWin: 1.05f, winUrgency: 0.45f, canHarm: 0.85f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Blocked prone LOF against visible enemy under moderate threat should rise to Crouch!");
                    Assert(CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: false,
                            hasVisibleEnemy: true, enemyDist: 42f, suppression: 70f, smoothedHarm: 0.80f, totalHarm: 0.85f,
                            underFireRecently: true, underShelling: true, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.50f, wWin: 0.90f, winUrgency: 0.30f, canHarm: 0.70f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Extreme fire + shelling must keep pinned soldier Prone even without prone LOF!");

                    // 5) Intact cover under moderate fire -> stays crouched in cover; under shelling -> flattens in cover
                    Assert(!CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: false, inCoverOrShelteredWall: true, hasClearProneLof: false,
                            hasVisibleEnemy: false, enemyDist: 999f, suppression: 30f, smoothedHarm: 0.35f, totalHarm: 0.35f,
                            underFireRecently: true, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.35f, wWin: 0.95f, winUrgency: 0.30f, canHarm: 0.40f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Soldier in intact cover under moderate fire should hold Crouch rather than belly-flopping!");
                    Assert(CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: false, inCoverOrShelteredWall: true, hasClearProneLof: false,
                            hasVisibleEnemy: false, enemyDist: 999f, suppression: 45f, smoothedHarm: 0.60f, totalHarm: 0.75f,
                            underFireRecently: true, underShelling: true, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.45f, wWin: 0.90f, winUrgency: 0.25f, canHarm: 0f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Soldier in cover under active artillery shelling should go Prone!");

                    // 6) Open-ground gunner/marksman (65m, clear prone LOF) -> Prone, unless objective ticks urgently
                    Assert(CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: false, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: true, enemyDist: 65f, suppression: 0f, smoothedHarm: 0.05f, totalHarm: 0.05f,
                            underFireRecently: false, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: true,
                            wSurv: 1.35f, wWin: 0.95f, winUrgency: 0.20f, canHarm: 0.85f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Open-ground MG/Marksman at 65m with clear prone LOF should go Prone!");
                    Assert(!CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: true, enemyDist: 65f, suppression: 0f, smoothedHarm: 0.05f, totalHarm: 0.05f,
                            underFireRecently: false, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: true,
                            wSurv: 1.10f, wWin: 1.35f, winUrgency: 0.90f, canHarm: 0.75f, objectiveTickingAgainst: true, wantsToMoveOrWinPush: false),
                        "11G Urgent ticking objective + high wWin should get open gunner/marksman up!");

                    // 7) Outdoor unmarked under enemy aircraft -> Prone
                    Assert(CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: false, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: false, enemyDist: 999f, suppression: 0f, smoothedHarm: 0f, totalHarm: 0f,
                            underFireRecently: false, underShelling: false, enemyPlaneOverhead: true, isOpenGunnerOrMarksman: false,
                            wSurv: 1.35f, wWin: 0.95f, winUrgency: 0.25f, canHarm: 0f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false),
                        "11G Outdoor bot under enemy aircraft with low win urgency should go Prone!");

                    // 8) Danger cleared, close CQB (10m), or moving push -> never stay Prone
                    Assert(!CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: false, enemyDist: 999f, suppression: 0f, smoothedHarm: 0.05f, totalHarm: 0.05f,
                            underFireRecently: false, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.50f, wWin: 0.85f, winUrgency: 0.20f, canHarm: 0f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false) &&
                           !CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: true, enemyDist: 10f, suppression: 50f, smoothedHarm: 0.70f, totalHarm: 0.80f,
                            underFireRecently: true, underShelling: false, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.60f, wWin: 0.80f, winUrgency: 0.20f, canHarm: 0.90f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: false) &&
                           !CoverAndStancePolicy.EvaluateProneSafetyVsWin(
                            currentlyProne: true, inCoverOrShelteredWall: false, hasClearProneLof: true,
                            hasVisibleEnemy: false, enemyDist: 999f, suppression: 60f, smoothedHarm: 0.70f, totalHarm: 0.80f,
                            underFireRecently: true, underShelling: true, enemyPlaneOverhead: false, isOpenGunnerOrMarksman: false,
                            wSurv: 1.60f, wWin: 0.80f, winUrgency: 0.20f, canHarm: 0f, objectiveTickingAgainst: false, wantsToMoveOrWinPush: true),
                        "11G Safe area, close CQB (10m), or active move push must NEVER choose/stay Prone!");

                    // 11H. Medic enemy-heal safety gate (only when medic themselves is confidently safe)
                    Assert(CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 5.9f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0.15f, patientSpotHarm: 0.19f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false),
                        "11H Calm post-fight lull with zero wounded friendlies should permit enemy POW syringe heal!");
                    Assert(!CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: true),
                        "11H Nearby wounded friendly must ALWAYS block enemy syringe heal!");
                    Assert(!CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 6.0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: true, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: true, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: true,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false),
                        "11H Suppression >= 6, underFire, visible enemy, or nearby combat enemy out of LOS must block enemy heal!");
                    Assert(!CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0.16f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0.20f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: true, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: true,
                            hasWoundedFriendlyNearby: false),
                        "11H Elevated HARM (>=0.16 / patient>=0.20), shelling, or enemy plane overhead must block enemy heal!");
                    Assert(!CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: true, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: false, medicBleeding: false, medicInVehicleOrCarrying: false,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false) &&
                           !CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                            medicAliveAndStanding: true, medicBleeding: false, medicInVehicleOrCarrying: true,
                            suppression: 0f, underFireRecently: false, hasVisibleEnemy: false, hasActiveCombatEnemyNearby: false,
                            medicHarm: 0f, patientSpotHarm: 0f, underShellingOrDangerClose: false, enemyPlaneOverhead: false,
                            hasWoundedFriendlyNearby: false),
                        "11H Bleeding, incapacitated/charging, or in-vehicle/carrying medic must never heal enemies!");

                    // 11I. Blind-smoke traversal high-risk assessment (never charge blindly through smoke without far-side intel)
                    Assert(!CoverAndStancePolicy.EvaluateBlindSmokeTraversalRisk(false, false, false, false, false, 0.12f, out float clearHarm) &&
                           Mathf.Abs(clearHarm - 0.12f) < 1e-4f,
                        "11I Clear path without smoke must preserve known Harm!");
                    Assert(CoverAndStancePolicy.EvaluateBlindSmokeTraversalRisk(true, false, false, false, false, 0.12f, out float blindHarm) &&
                           blindHarm >= 0.68f,
                        "11I Blind smoke ahead with no friendly eyes beyond smoke MUST mark high risk (Harm >= 0.68)!");
                    Assert(!CoverAndStancePolicy.EvaluateBlindSmokeTraversalRisk(true, false, true, false, false, 0.12f, out float spotHarm) &&
                           Mathf.Abs(spotHarm - 0.12f) < 1e-4f,
                        "11I Smoke with calm friendly eyes already beyond it must allow traversal without inflating Harm!");
                    Assert(!CoverAndStancePolicy.EvaluateBlindSmokeTraversalRisk(true, true, false, false, false, 0.15f, out float insideHarm) &&
                           Mathf.Abs(insideHarm - 0.15f) < 1e-4f &&
                           !CoverAndStancePolicy.EvaluateBlindSmokeTraversalRisk(true, false, false, true, false, 0.25f, out float escHarm) &&
                           Mathf.Abs(escHarm - 0.25f) < 1e-4f,
                        "11I Already-inside smoke or hazard-escape/retreat must never trap bots!");
                    Assert(!CoverAndStancePolicy.EvaluateBlindSmokeTraversalRisk(true, false, false, false, true, 0.12f, out float despHarm) &&
                           despHarm >= 0.44f,
                        "11I Desperate overtime/Gyokusai may push through smoke if needed, raising caution floor to 0.44!");

                    // 11J. Large-group, shoulder-bounce, moving-assault & satchel grenade FF clearance
                    Vector3 gThrower = new Vector3(0f, 0f, 0f);
                    Vector3 gTarget = new Vector3(0f, 0f, 25f);
                    Assert(CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 20f, 0f, 10f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f),
                        "11J Clear throw (friendly 20m off lateral arc) must be allowed!");
                    Assert(!CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 0f, 0f, 15f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f),
                        "11J AI friendly within 10m of target must block frag throw!");
                    Assert(!CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 13.5f, 0f, 25f,
                            friendlyIsHumanPlayer: true, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f),
                        "11J Human player (local or remote Co-op) at 13.5m must be protected by 15.0m player envelope!");
                    Assert(!CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 0.4f, 0f, 0.6f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f),
                        "11J Teammate 0.6m ahead / 0.4m lateral (close crowd shoulder bounce) must block throw!");
                    Assert(CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 0f, 0f, -0.8f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f) &&
                           !CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 0f, 0f, -0.8f,
                            friendlyIsHumanPlayer: true, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f),
                        "11J Friendly 0.8m behind thrower should allow AI throw but block close human-player envelope!");
                    Assert(CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 13.5f, 0f, 25f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f) &&
                           !CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 13.5f, 0f, 25f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: true,
                            baseAiSafeRadius: 11.5f, basePlayerSafeRadius: 15.0f),
                        "11J Advancing friendly at 13.5m heading toward target must trigger +3.0m lead buffer!");
                    Assert(!CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 15.0f, 0f, 25f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 16.0f, basePlayerSafeRadius: 16.0f) &&
                           CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            gThrower.x, gThrower.y, gThrower.z, gTarget.x, gTarget.y, gTarget.z, 25f, 18.0f, 0f, 25f,
                            friendlyIsHumanPlayer: false, friendlyMovingTowardTarget: false,
                            baseAiSafeRadius: 16.0f, basePlayerSafeRadius: 16.0f),
                        "11J Heavy satchel/demo scaled radius (16.0m) must block friendly at 15.0m and allow at 18.0m!");

                    // 11K. Player-parity gunfire/tank engine acoustics & rain/combat masking
                    Assert(Mathf.Abs(VisionPatches.ComputeGunfireRainMaskMultiplier(0f) - 1.0f) < 1e-4f &&
                           Mathf.Abs(VisionPatches.ComputeGunfireRainMaskMultiplier(0.5f) - 0.89f) < 1e-4f &&
                           Mathf.Abs(VisionPatches.ComputeGunfireRainMaskMultiplier(1.0f) - 0.78f) < 1e-4f,
                        "11K Gunfire rain mask multiplier must interpolate cleanly from 1.0x down to 0.78x in heavy rain!");

                    float mvTank = VisionPatches.ComputeVehicleEngineAudibleRadius(150f, isTank: true, isMoving: true, rain01: 0f, loudCombatNear: false);
                    float idleTank = VisionPatches.ComputeVehicleEngineAudibleRadius(150f, isTank: true, isMoving: false, rain01: 0f, loudCombatNear: false);
                    float mvTruck = VisionPatches.ComputeVehicleEngineAudibleRadius(90f, isTank: false, isMoving: true, rain01: 0f, loudCombatNear: false);
                    float idleTruck = VisionPatches.ComputeVehicleEngineAudibleRadius(90f, isTank: false, isMoving: false, rain01: 0f, loudCombatNear: false);
                    Assert(mvTank > 100f && mvTank < 150f &&
                           idleTank > 45f && idleTank <= 55f && idleTank < mvTank &&
                           Mathf.Abs(mvTruck - 58.5f) < 1e-3f && mvTruck < 90f &&
                           idleTruck > 20f && idleTruck <= 32f && idleTruck < mvTruck,
                        "11K Bots must hear moving/idling tanks & trucks proportionally while staying strictly below player MaxSoundDistance!");

                    float rainTank = VisionPatches.ComputeVehicleEngineAudibleRadius(150f, isTank: true, isMoving: true, rain01: 1.0f, loudCombatNear: false);
                    float combatTank = VisionPatches.ComputeVehicleEngineAudibleRadius(150f, isTank: true, isMoving: true, rain01: 0f, loudCombatNear: true);
                    float bothTank = VisionPatches.ComputeVehicleEngineAudibleRadius(150f, isTank: true, isMoving: true, rain01: 1.0f, loudCombatNear: true);
                    Assert(Mathf.Abs(rainTank - mvTank * 0.65f) < 0.05f &&
                           Mathf.Abs(combatTank - mvTank * 0.62f) < 0.05f &&
                           bothTank >= mvTank * 0.38f - 0.01f && bothTank < rainTank && bothTank < combatTank,
                        "11K Heavy rain (~0.65x), nearby explosions (~0.62x), and combined masking (>=0.38x) must dampen tank engine range!");

                    float extremeTank = VisionPatches.ComputeVehicleEngineAudibleRadius(300f, isTank: true, isMoving: true, rain01: 0f, loudCombatNear: false);
                    float extremeTruck = VisionPatches.ComputeVehicleEngineAudibleRadius(300f, isTank: false, isMoving: true, rain01: 0f, loudCombatNear: false);
                    Assert(extremeTank <= 155f + 1e-3f && extremeTruck <= 95f + 1e-3f,
                        "11K Moving tank/truck acoustic hearing must honor hard 155m / 95m ceiling!");

                    VisionPatches.ClearRing();
                    Time.time = 200f;
                    AiCore.RainIntensity01 = 0f;
                    VisionPatches.InjectGunfire(new IntPtr(9101), new Vector3(0f, 0f, 185f), "Hungary_axis", 199.5f, 200.0f);
                    Assert(VisionPatches.TryGetNearestEnemyGunfirePosition(Vector3.zero, "Ussr_allies", 250f, 5f, out _) &&
                           VisionPatches.TryGetDominantEnemyGunfireDirection(Vector3.zero, "Ussr_allies", 250f, 5f, out _, out _) &&
                           VisionPatches.TryGetAudibleBattleDirection(Vector3.zero, "Ussr_allies", 9f, 11f, out _, out _),
                        "11K Clear-weather 200m gunfire cap must detect enemy shot at 185m across all gunfire/watch queries!");
                    AiCore.RainIntensity01 = 1.0f;
                    Assert(!VisionPatches.TryGetNearestEnemyGunfirePosition(Vector3.zero, "Ussr_allies", 250f, 5f, out _) &&
                           !VisionPatches.TryGetDominantEnemyGunfireDirection(Vector3.zero, "Ussr_allies", 250f, 5f, out _, out _) &&
                           !VisionPatches.TryGetAudibleBattleDirection(Vector3.zero, "Ussr_allies", 9f, 11f, out _, out _),
                        "11K Heavy rain (RainIntensity01=1.0) must mask 200m rifle report down to 156m so 185m shot is no longer localized!");
                    AiCore.RainIntensity01 = 0f;

                    // 11L. Tiered artillery, grenade & explosion concussive deafening across footsteps, engines, and gunfire
                    Assert(Mathf.Abs(VisionPatches.ComputeFootstepMaskMultiplier(0f, 0f) - 1.0f) < 1e-4f &&
                           Mathf.Abs(VisionPatches.ComputeFootstepMaskMultiplier(0f, 0.35f) - 0.62f) < 1e-4f &&
                           Mathf.Abs(VisionPatches.ComputeFootstepMaskMultiplier(0f, 1.0f) - 0.15f) < 1e-4f &&
                           Mathf.Abs(VisionPatches.ComputeGunfireMaskMultiplier(0f, 0f) - 1.0f) < 1e-4f &&
                           Mathf.Abs(VisionPatches.ComputeGunfireMaskMultiplier(0f, 0.35f) - 1.0f) < 1e-4f &&
                           Mathf.Abs(VisionPatches.ComputeGunfireMaskMultiplier(0f, 1.0f) - 0.55f) < 1e-4f,
                        "11L Mask curves must leave quiet ambient at 1.0x, rifle fire at 0.62x/1.0x, and max artillery deafening at 0.15x footsteps / 0.55x gunfire!");

                    VisionPatches.ClearRing();
                    Time.time = 300f;
                    Assert(VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 300f) == 0f,
                        "11L Quiet ring must yield 0.0 ambient deafening!");

                    // Regular rifle shot at 25m -> 0.35f
                    VisionPatches.InjectGunfire(new IntPtr(9201), new Vector3(25f, 0f, 0f), "Germany_axis", 299.2f, 200.0f);
                    float rifleDeaf = VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 300f);
                    Assert(Mathf.Abs(rifleDeaf - 0.35f) < 1e-4f,
                        $"11L Nearby rifle shot at 25m must yield 0.35 deafening (got {rifleDeaf:F3})!");

                    // Heavy artillery (rad=290m) at 20m, age=1.0s -> 1.0f deafening
                    VisionPatches.ClearRing();
                    VisionPatches.InjectExplosion(new IntPtr(-2001), new Vector3(0f, 0f, 20f), "Germany_axis", 299.0f, 290.0f);
                    float closeArtyDeaf = VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 300f, explosionsOnly: true);
                    float artyTankR = VisionPatches.ComputeVehicleEngineAudibleRadius(150f, isTank: true, isMoving: true, rain01: 0f, deafening01: closeArtyDeaf);
                    Assert(Mathf.Abs(closeArtyDeaf - 1.0f) < 1e-4f &&
                           Mathf.Abs(artyTankR - mvTank * 0.28f) < 0.05f,
                        $"11L Heavy artillery at 20m must yield 1.0 deafening and 0.28x tank engine hearing (deaf={closeArtyDeaf:F3}, r={artyTankR:F2})!");

                    // Mid-range barrage (rad=290m at 55m, age=1.0s) -> > 0.65f
                    VisionPatches.ClearRing();
                    VisionPatches.InjectExplosion(new IntPtr(-2002), new Vector3(0f, 0f, 55f), "Germany_axis", 299.0f, 290.0f);
                    float midArtyDeaf = VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 300f, explosionsOnly: true);
                    Assert(midArtyDeaf > 0.65f && midArtyDeaf < 0.75f,
                        $"11L Heavy artillery at 55m must strongly outweigh small arms (got {midArtyDeaf:F3})!");

                    // Ear-ringing decay curve on close heavy shell (20m)
                    VisionPatches.ClearRing();
                    VisionPatches.InjectExplosion(new IntPtr(-2003), new Vector3(0f, 0f, 20f), "Germany_axis", 295.0f, 290.0f);
                    float decay5s = VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 300.0f, explosionsOnly: true);
                    float decay75s = VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 302.5f, explosionsOnly: true);
                    Assert(decay5s > 0.35f && decay5s < 0.55f && decay75s == 0f,
                        $"11L Heavy blast at 20m must decay partially at 5.0s ({decay5s:F3}) and recover by 7.5s ({decay75s:F3})!");

                    // Light/medium explosion / grenade / mortar (rad=235m at 12m, age=0.5s) -> 0.85f, recovers by 5.0s
                    VisionPatches.ClearRing();
                    VisionPatches.InjectExplosion(new IntPtr(-2004), new Vector3(12f, 0f, 0f), "Germany_axis", 299.5f, 235.0f);
                    float grenadeDeaf = VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 300.0f, explosionsOnly: true);
                    float grenadeAfter5s = VisionPatches.ComputeAmbientAcousticDeafening01(Vector3.zero, 304.5f, explosionsOnly: true);
                    Assert(Mathf.Abs(grenadeDeaf - 0.85f) < 1e-4f && grenadeAfter5s == 0f,
                        $"11L Close grenade/mortar at 12m must yield 0.85 deafening ({grenadeDeaf:F3}) and expire by 5.0s ({grenadeAfter5s:F3})!");

                    // End-to-end gunfire masking: close heavy shell at 15m masks 145m enemy rifle shot (cap -> 110m), while 95m shot remains audible
                    VisionPatches.ClearRing();
                    VisionPatches.InjectExplosion(new IntPtr(-2005), new Vector3(0f, 0f, -15f), "Germany_axis", 299.2f, 290.0f);
                    VisionPatches.InjectGunfire(new IntPtr(9202), new Vector3(0f, 0f, 145f), "Germany_axis", 299.5f, 200.0f);
                    Assert(!VisionPatches.TryGetNearestEnemyGunfirePosition(Vector3.zero, "UnitedStates_allies", 250f, 5f, out _) &&
                           !VisionPatches.TryGetDominantEnemyGunfireDirection(Vector3.zero, "UnitedStates_allies", 250f, 5f, out _, out _),
                        "11L Close heavy artillery at 15m must mask 145m rifle shot below 110m cap!");
                    VisionPatches.InjectGunfire(new IntPtr(9203), new Vector3(95f, 0f, 0f), "Germany_axis", 299.6f, 200.0f);
                    Assert(VisionPatches.TryGetNearestEnemyGunfirePosition(Vector3.zero, "UnitedStates_allies", 250f, 5f, out Vector3 closeGunPos) && closeGunPos.x > 90f &&
                           VisionPatches.TryGetDominantEnemyGunfireDirection(Vector3.zero, "UnitedStates_allies", 250f, 5f, out Vector3 closeGunDir, out _) && closeGunDir.x > 0.9f,
                        "11L Closer 95m rifle shot must still penetrate 110m masked gunfire threshold under artillery blast!");

                    // 11M. Coordinated Banzai Wave Mass & Infantry HVT Priority + Theater Medic Rules
                    Assert(!VeteranAndTacticsPatches.HasCoordinatedChargeWaveMass(3, 3, true, false, 24f) &&
                           !VeteranAndTacticsPatches.HasCoordinatedChargeWaveMass(3, 3, true, true, 24f) &&
                           !VeteranAndTacticsPatches.HasCoordinatedChargeWaveMass(6, 8, false, true, 12f) &&
                           VeteranAndTacticsPatches.HasCoordinatedChargeWaveMass(5, 5, true, false, 28f) &&
                           VeteranAndTacticsPatches.HasCoordinatedChargeWaveMass(3, 5, true, true, 24f) &&
                           VeteranAndTacticsPatches.HasCoordinatedChargeWaveMass(2, 2, true, true, 12f),
                        "11M Coordinated charge must require mass (>=5 or nearby friendlies >=5), living SL, or <=15m CQB for vanilla charge squads!");

                    Assert(!CoverAndStancePolicy.DoesFactionTargetUnarmedMedics("UnitedStates_allies", BattleAtmosphereArchetype.None) &&
                           CoverAndStancePolicy.DoesFactionTargetUnarmedMedics("Japan_axis", BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai) &&
                           CoverAndStancePolicy.DoesFactionTargetUnarmedMedics("Ussr_allies", BattleAtmosphereArchetype.None) &&
                           CoverAndStancePolicy.DoesFactionTargetUnarmedMedics("UnitedStates_allies", BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai),
                        "11M Western Front without brutal theater must spare unarmed medics while Japan/USSR/Pacific target exposed medics!");

                    float rifle50 = CoverAndStancePolicy.ComputeInfantryHvtScore(50f, false, false, false, false, false, false, false, false, false, false, 0.5f, false);
                    float firingMg50 = CoverAndStancePolicy.ComputeInfantryHvtScore(50f, true, false, false, false, false, false, false, true, false, false, 0.5f, false);
                    float atNearArmor50 = CoverAndStancePolicy.ComputeInfantryHvtScore(50f, false, true, true, false, false, false, false, false, false, false, 0.5f, false);
                    float sniperVsSl80 = CoverAndStancePolicy.ComputeInfantryHvtScore(80f, false, false, false, true, false, false, false, false, false, true, 0.5f, false);
                    float sniperVsRifle50 = CoverAndStancePolicy.ComputeInfantryHvtScore(50f, false, false, false, false, false, false, false, false, false, true, 0.5f, false);
                    float westernUnarmedMed = CoverAndStancePolicy.ComputeInfantryHvtScore(40f, false, false, false, false, false, false, true, false, false, false, 0.5f, false);
                    float westernFiringMed = CoverAndStancePolicy.ComputeInfantryHvtScore(40f, false, false, false, false, false, false, true, true, false, false, 0.5f, false);
                    float pacificUnarmedMed = CoverAndStancePolicy.ComputeInfantryHvtScore(40f, false, false, false, false, false, false, true, false, false, false, 0.5f, true);
                    Assert(firingMg50 >= rifle50 + 18f &&
                           atNearArmor50 >= rifle50 + 18f &&
                           sniperVsSl80 >= sniperVsRifle50 + 18f &&
                           westernUnarmedMed < rifle50 &&
                           westernFiringMed > rifle50 &&
                           pacificUnarmedMed > rifle50,
                        $"11M HVT scoring must prioritize MG/AT/SL and enforce theater medic rule (rifle={rifle50:F1}, mg={firingMg50:F1}, at={atNearArmor50:F1}, sl80={sniperVsSl80:F1}, wMed={westernUnarmedMed:F1}, wfMed={westernFiringMed:F1}, pMed={pacificUnarmedMed:F1})!");

                    // 11N. Cover Settling & Quiet Idle Overwatch Hold Duration Matrix
                    float actReg = CoverAndStancePolicy.ComputeCoverSettleDuration(false, false, false, true, 1.0f);
                    float actDef = CoverAndStancePolicy.ComputeCoverSettleDuration(false, true, false, true, 1.0f);
                    float actVan = CoverAndStancePolicy.ComputeCoverSettleDuration(true, false, false, true, 1.0f);
                    float quietReg = CoverAndStancePolicy.ComputeCoverSettleDuration(false, false, false, false, 1.0f);
                    float quietDef = CoverAndStancePolicy.ComputeCoverSettleDuration(false, true, false, false, 1.0f);
                    float quietVan = CoverAndStancePolicy.ComputeCoverSettleDuration(true, false, false, false, 1.0f);
                    float quietAggr = CoverAndStancePolicy.ComputeCoverSettleDuration(false, true, false, false, 0.70f);
                    float quietCaut = CoverAndStancePolicy.ComputeCoverSettleDuration(false, true, false, false, 1.35f);
                    Assert(actReg >= 9.9f && actDef > actReg && actVan > actDef &&
                           quietReg >= 24.9f && quietDef > quietReg && quietVan > quietDef &&
                           quietAggr < quietDef && quietCaut > quietDef,
                        $"11N Cover settle durations must scale by role, state & F6 CoverDiscipline (act={actReg:F1}/{actDef:F1}/{actVan:F1}, quiet={quietReg:F1}/{quietDef:F1}/{quietVan:F1}, disc={quietAggr:F1}/{quietDef:F1}/{quietCaut:F1})!");

                    // 11O. Human Sight Reaction Floor/Caps, Close-Proximity Wake (With Flank Stealth) & Close Flank Halt
                    float pbRecruitSurprised = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        4.0f, 95f, 0.0f, true, false, false, true, false, false, false, false, 0f, 1.0f);
                    float pbVetWatching = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        4.0f, 5f, 1.0f, false, true, false, true, false, false, false, false, 0f, 0.0f);
                    float pbRapidSwitch = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        4.0f, 15f, 0.2f, false, false, true, true, false, false, true, false, 0f, 0.5f);
                    float cqbRecruit = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        11.0f, 80f, 0.0f, true, false, false, true, false, false, false, false, 0f, 1.0f);
                    float cqbVet = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        11.0f, 80f, 1.0f, true, false, false, true, false, false, false, false, 0f, 1.0f);
                    float cqbUnderFire = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        12.0f, 110f, 0.0f, false, false, false, true, false, false, false, true, 40f, 1.0f);
                    float longWatching = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        65.0f, 10f, 0.5f, false, true, false, true, false, false, false, false, 0f, 0.2f);
                    float longCaughtOut = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        65.0f, 120f, 0.0f, true, false, false, true, false, false, false, false, 45f, 1.0f);
                    Assert(pbVetWatching >= 0.119f && pbRecruitSurprised <= 0.281f && pbVetWatching < pbRecruitSurprised &&
                           Mathf.Abs(pbRapidSwitch - 0.10f) < 1e-4f &&
                           cqbVet <= 0.221f && cqbRecruit <= 0.351f && cqbUnderFire <= 0.181f &&
                           longWatching >= 0.12f && longCaughtOut <= 0.651f && longWatching < longCaughtOut,
                        $"11O SightReaction timing bounds violated (pb={pbVetWatching:F2}/{pbRecruitSurprised:F2}/{pbRapidSwitch:F2}, cqb={cqbVet:F2}/{cqbRecruit:F2}/{cqbUnderFire:F2}, long={longWatching:F2}/{longCaughtOut:F2})!");

                    Vector3 bPos = new Vector3(0f, 0f, 0f);
                    Vector3 bFwd = new Vector3(0f, 0f, 1f);
                    Assert(VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 0f, 0f, 20f, InfantryPose.Prone, false) &&
                           VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 4f, 0f, 2f, InfantryPose.Standing, false) &&
                           VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 0f, 0f, -5f, InfantryPose.Standing, false) &&
                           VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 0f, 0f, -5f, InfantryPose.Crouch, true) &&
                           !VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 0f, 0f, -5f, InfantryPose.Crouch, false) &&
                           !VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 0f, 0f, -5f, InfantryPose.Prone, false) &&
                           !VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 0f, 0f, 28f, InfantryPose.Standing, true) &&
                           !VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(bPos.x, bPos.y, bPos.z, bFwd.x, bFwd.z, 0f, 8.0f, 8f, InfantryPose.Standing, false),
                        "11O Close-proximity wake must wake frontal <=25m and loud point-blank <=6m while leaving rear crouch-walk & prone stealth flankers unwoken!");

                    Assert(CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(8.0f, 70f, false, false, false) &&
                           CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(11.5f, 40f, false, false, false) &&
                           !CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(8.0f, 30f, false, false, false) &&
                           CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(8.0f, 25f, false, false, true) &&
                           !CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(13.0f, 70f, false, false, false) &&
                           !CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(8.0f, 70f, true, false, false) &&
                           !CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(8.0f, 70f, false, true, false),
                        "11O Close-flank halt must fire strictly for >35 deg <=12m (or active 0.6s hysteresis) non-charging non-cover-dive encounters!");

                    Assert(VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(false, 99f, 400f) &&
                           VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(true, 40f, 64f) &&
                           VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(true, 17f, 25f) &&
                           VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(true, 40f, 225f) &&
                           !VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(true, 6f, 64f) &&
                           !VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(true, 20f, 225f) &&
                           !VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(true, 40f, 400f) &&
                           VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(true, 0f, 81f),
                        "11O ShouldWakeBotForCloseEnemy must wake bots with no target or facing significantly closer <=18m threats!");

                    Assert(VisionAcousticsPolicy.ShouldProcessUrgentWakeFrame(1, 1, 0.033f) &&
                           !VisionAcousticsPolicy.ShouldProcessUrgentWakeFrame(1, 1, 0.050f) &&
                           VisionAcousticsPolicy.ShouldProcessUrgentWakeFrame(1, 4, 0.022f) &&
                           !VisionAcousticsPolicy.ShouldProcessUrgentWakeFrame(1, 4, 0.030f) &&
                           !VisionAcousticsPolicy.ShouldProcessUrgentWakeFrame(0, 1, 0.010f),
                        "11O ShouldProcessUrgentWakeFrame must keep CQB wakes active down to ~24 FPS (SP/small coop) and ~40 FPS (4+ coop)!");

                    Assert(VisionAcousticsPolicy.ComputeMaxUrgentWakesThisFrame(6, 1, 0.011f) == 2 &&
                           VisionAcousticsPolicy.ComputeMaxUrgentWakesThisFrame(2, 1, 0.011f) == 1 &&
                           VisionAcousticsPolicy.ComputeMaxUrgentWakesThisFrame(6, 1, 0.028f) == 1 &&
                           VisionAcousticsPolicy.ComputeMaxUrgentWakesThisFrame(6, 4, 0.011f) == 1 &&
                           VisionAcousticsPolicy.ComputeMaxUrgentWakesThisFrame(0, 1, 0.011f) == 0,
                        "11O ComputeMaxUrgentWakesThisFrame must scale urgent CQB drain to 2 only on smooth high-FPS low-player bursts!");

                    // 11P. Two-Tier Cover Reservation Exclusivity, Swap-With-Last Integrity, Spatial Spacing & Expiry
                    CoverAndStancePolicy.CoverReservations.Clear();
                    IntPtr botA = new IntPtr(101);
                    IntPtr botB = new IntPtr(102);
                    IntPtr botC = new IntPtr(103);
                    IntPtr enemyBot = new IntPtr(201);
                    IntPtr cov1 = new IntPtr(1001);
                    IntPtr cov2 = new IntPtr(1002);
                    IntPtr cov3 = new IntPtr(1003);
                    IntPtr covNear = new IntPtr(1004);
                    IntPtr covSoft = new IntPtr(1005);
                    IntPtr covClear = new IntPtr(1006);
                    IntPtr covUpper = new IntPtr(1007);

                    // 1) Exact CombatCover exclusivity, self-check pass, and freeing old cover on switch (C1 -> C2)
                    CoverAndStancePolicy.CoverReservations.Register(botA, cov1, 10f, 0f, 10f, "UnitedStates_allies", true, 100f);
                    Assert(CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov1, botB, 101f) &&
                           !CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov1, botA, 101f),
                        "11P Exact CombatCover reservation must block other bots while allowing self-checks!");
                    CoverAndStancePolicy.CoverReservations.Register(botB, cov1, 10f, 0f, 10f, "UnitedStates_allies", true, 101f);
                    Assert(CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov1, botB, 101f),
                        "11P RegisterCoverReservation must not overwrite an active owner on the same CombatCover!");
                    CoverAndStancePolicy.CoverReservations.Register(botA, cov2, 20f, 0f, 10f, "UnitedStates_allies", true, 102f);
                    Assert(!CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov1, botB, 102f) &&
                           CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov2, botB, 102f),
                        "11P Switching covers (C1 -> C2) must immediately release C1 and claim C2!");

                    // 2) Swap-with-last removal integrity across 3 bots (C1, C2, C3 -> remove middle/first -> C3 lookup intact)
                    CoverAndStancePolicy.CoverReservations.Clear();
                    CoverAndStancePolicy.CoverReservations.Register(botA, cov1, 0f, 0f, 0f, "UnitedStates_allies", true, 100f);
                    CoverAndStancePolicy.CoverReservations.Register(botB, cov2, 10f, 0f, 0f, "UnitedStates_allies", true, 100f);
                    CoverAndStancePolicy.CoverReservations.Register(botC, cov3, 20f, 0f, 0f, "UnitedStates_allies", true, 100f);
                    CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(botA);
                    CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(botB);
                    Assert(CoverAndStancePolicy.CoverReservations.Count == 1 &&
                           CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov3, botA, 105f) &&
                           !CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov1, botC, 105f) &&
                           !CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov2, botC, 105f),
                        "11P Swap-with-last removal must keep C3 mapped to BotC in O(1) dictionary!");

                    // 3) Two-tier spatial spacing (0.8m hard, 1.6m soft, 2.5m clear, dy=3.0m multi-floor independent)
                    CoverAndStancePolicy.CoverReservations.Clear();
                    CoverAndStancePolicy.CoverReservations.Register(botA, cov1, 10f, 0f, 10f, "UnitedStates_allies", true, 100f);
                    CoverAndStancePolicy.CoverReservations.EvaluateSpot(covNear, 10.8f, 0f, 10f, "UnitedStates_allies", botB, 101f, AiCore.AreSameSideFactions, out bool eNear, out bool hNear, out float dNearSq);
                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(hNear, dNearSq, out float mNear, out float aNear);
                    CoverAndStancePolicy.CoverReservations.EvaluateSpot(covSoft, 11.6f, 0f, 10f, "UnitedStates_allies", botB, 101f, AiCore.AreSameSideFactions, out bool eSoft, out bool hSoft, out float dSoftSq);
                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(hSoft, dSoftSq, out float mSoft, out float aSoft);
                    CoverAndStancePolicy.CoverReservations.EvaluateSpot(covClear, 12.5f, 0f, 10f, "UnitedStates_allies", botB, 101f, AiCore.AreSameSideFactions, out bool eClr, out bool hClr, out float dClrSq);
                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(hClr, dClrSq, out float mClr, out float aClr);
                    CoverAndStancePolicy.CoverReservations.EvaluateSpot(covUpper, 10.5f, 3.0f, 10f, "UnitedStates_allies", botB, 101f, AiCore.AreSameSideFactions, out bool eUp, out bool hUp, out float dUpSq);
                    Assert(!eNear && hNear && Mathf.Abs(mNear - 16.0f) < 1e-4f && Mathf.Abs(aNear - 600.0f) < 1e-4f &&
                           !eSoft && !hSoft && mSoft >= 2.2f && mSoft <= 5.0f && aSoft >= 25.0f &&
                           !eClr && !hClr && Mathf.Abs(mClr - 1.0f) < 1e-4f && Mathf.Abs(aClr) < 1e-4f &&
                           !eUp && !hUp && dUpSq > 100f,
                        $"11P Two-tier spatial spacing penalties mismatch (near={hNear}/{mNear:F1}, soft={hSoft}/{mSoft:F2}, clr={hClr}/{mClr:F2}, upper={hUp})!");

                    // 4) Cross-faction behavior: enemy reservation blocks same coverPtr globally, but different cover 0.9m across wall does NOT spatially block friendly
                    CoverAndStancePolicy.CoverReservations.Clear();
                    CoverAndStancePolicy.CoverReservations.Register(enemyBot, cov1, 10f, 0f, 10f, "Germany_axis", true, 100f);
                    Assert(CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov1, botA, 101f) &&
                           CoverAndStancePolicy.CoverReservations.IsPositionBlocked(cov1, 10f, 0f, 10f, "UnitedStates_allies", botA, 101f, AiCore.AreSameSideFactions) &&
                           !CoverAndStancePolicy.CoverReservations.IsPositionBlocked(covNear, 10.9f, 0f, 10f, "UnitedStates_allies", botA, 101f, AiCore.AreSameSideFactions),
                        "11P Cross-faction coverPtr must block same node globally while allowing opposite-side neighboring cover at 0.9m!");

                    // 5) Dynamic DestinationWithoutCover (IntPtr.Zero) spatial claim & TTL expiry
                    CoverAndStancePolicy.CoverReservations.Clear();
                    CoverAndStancePolicy.CoverReservations.Register(botA, IntPtr.Zero, 50f, 0f, 50f, "UnitedStates_allies", false, 100f);
                    Assert(CoverAndStancePolicy.CoverReservations.IsPositionBlocked(IntPtr.Zero, 50.4f, 0f, 50f, "UnitedStates_allies", botB, 105f, AiCore.AreSameSideFactions),
                        "11P Dynamic DestinationWithoutCover reservation must block second bot within 0.4m!");
                    CoverAndStancePolicy.CoverReservations.PruneExpired(100f + CoverAndStancePolicy.DynamicCoverReservationTtl + 0.1f);
                    Assert(CoverAndStancePolicy.CoverReservations.Count == 0 &&
                           !CoverAndStancePolicy.CoverReservations.IsPositionBlocked(IntPtr.Zero, 50.4f, 0f, 50f, "UnitedStates_allies", botB, 120f, AiCore.AreSameSideFactions),
                        "11P Expired DestinationWithoutCover reservation must prune cleanly!");

                    // 6) ClearCoverReservations zeroes count and map
                    CoverAndStancePolicy.CoverReservations.Register(botA, cov1, 0f, 0f, 0f, "UnitedStates_allies", true, 120f);
                    CoverAndStancePolicy.CoverReservations.Clear();
                    Assert(CoverAndStancePolicy.CoverReservations.Count == 0 && !CoverAndStancePolicy.CoverReservations.IsReservedByOther(cov1, botB, 121f),
                        "11P ClearCoverReservations must reset count and dictionary cleanly!");

                    // 11Q. v1.1.0 Playtest Fixes, HQ Map Net Round-Trip & Nation Special Edge Checks
                    // 1) Helmet-inclusive FF cone: crouched friendly tucked at (0.08, 1.20, 0.20) in front/beside barrel while torso is 0.90m off-axis
                    Soldier shooterSol = new Soldier();
                    Soldier friendSol = new Soldier
                    {
                        CenterPos = new Vector3(0.90f, 0.55f, -0.10f),
                        headGearPos = new Transform { position = new Vector3(0.08f, 1.20f, 0.25f) }
                    };
                    bool helmetBlocked = VeteranAndTacticsPatches.TestCheckSingleFriendlyInCone(
                        new Vector3(0f, 1.20f, 0f),
                        new Vector3(0f, 0f, 1f),
                        25f,
                        10f,
                        0.45f,
                        shooterSol,
                        friendSol,
                        out _);
                    friendSol.headGearPos.position = new Vector3(0.05f, 1.20f, 0.02f);
                    bool barrelHelmetBlocked = VeteranAndTacticsPatches.TestCheckSingleFriendlyInCone(
                        new Vector3(0f, 1.20f, 0f),
                        new Vector3(0f, 0f, 1f),
                        25f,
                        10f,
                        0.45f,
                        shooterSol,
                        friendSol,
                        out _);
                    friendSol.headGearPos.position = new Vector3(2.20f, 1.20f, 0.25f);
                    bool helmetClear = VeteranAndTacticsPatches.TestCheckSingleFriendlyInCone(
                        new Vector3(0f, 1.20f, 0f),
                        new Vector3(0f, 0f, 1f),
                        25f,
                        10f,
                        0.45f,
                        shooterSol,
                        friendSol,
                        out _);
                    Assert(helmetBlocked && barrelHelmetBlocked && !helmetClear,
                        $"11Q Helmet-inclusive FF check must trigger on friendly headGearPos in cone or barrel overlap and clear once stepped aside (blocked={helmetBlocked}, barrel={barrelHelmetBlocked}, clear={helmetClear})!");

                    // 2) Spatial smoke throw deduplication
                    CoverAndStancePolicy.SmokeThrows.Clear();
                    CoverAndStancePolicy.SmokeThrows.RecordThrow(50f, 0f, 50f, 0, 100f);
                    Assert(AiCore.HasActiveOrPendingSmokeNear(Vector3.zero, new Vector3(56f, 0f, 52f), 0, 105f) &&
                           !AiCore.HasActiveOrPendingSmokeNear(Vector3.zero, new Vector3(56f, 0f, 52f), 1, 105f) &&
                           !AiCore.HasActiveOrPendingSmokeNear(Vector3.zero, new Vector3(95f, 0f, 52f), 0, 105f) &&
                           !AiCore.HasActiveOrPendingSmokeNear(Vector3.zero, new Vector3(56f, 0f, 52f), 0, 125f),
                        "11Q Smoke spatial dedup must dedupe same-side nearby pending throws and expire/isolate across sides & distances!");

                    // 3) Radio-Gated M-Map HQ Net payload round-trip
                    var hqSnap = new HqMapNetSnapshot
                    {
                        HasData = true,
                        SideIdx = 1,
                        ActiveLeverCode = (byte)EmergentEngine.Tier3NetLever.ArtilleryHE,
                        SquadCount = 2,
                        Squads = new[]
                        {
                            new HqMapNetSquadEntry
                            {
                                Callsign = "Alpha,1|A",
                                Role = HqMapNetRoleCode.Building,
                                X = 123.4f,
                                Z = -456.6f,
                                TargetX = 210f,
                                TargetZ = -300f
                            },
                            new HqMapNetSquadEntry
                            {
                                Callsign = "Bravo",
                                Role = HqMapNetRoleCode.Flank,
                                X = 10f,
                                Z = 20f,
                                TargetX = 95f,
                                TargetZ = 140f
                            }
                        }
                    };
                    string hqPayload = CommandAndHqPolicy.SerializeHqSnapshotPayload(in hqSnap);
                    bool hqParsedOk = CommandAndHqPolicy.TryParseHqSnapshotPayload(hqPayload, out var hqParsed);
                    Assert(hqParsedOk &&
                           hqParsed.HasData &&
                           hqParsed.SideIdx == 1 &&
                           hqParsed.ActiveLeverCode == (byte)EmergentEngine.Tier3NetLever.ArtilleryHE &&
                           hqParsed.SquadCount == 2 &&
                           hqParsed.Squads[0].Callsign == "Alpha 1 A" &&
                           hqParsed.Squads[0].Role == HqMapNetRoleCode.Building &&
                           Mathf.Abs(hqParsed.Squads[0].X - 123f) <= 1f &&
                           Mathf.Abs(hqParsed.Squads[0].TargetZ - (-300f)) <= 1f &&
                           hqParsed.Squads[1].Role == HqMapNetRoleCode.Flank,
                        $"11Q HQ Map Net payload round-trip failed (payload='{hqPayload}')!");

                    // 4) Nation Specials physics hooks: Gurkha/NZ -12% CQB reaction edge & Italy +14 MG/AT HVT priority
                    float stdCqb12 = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        12f, 45f, 0.5f, false, false, false, true, false, false, false, false, 0f, 0.5f, false);
                    float gurkhaCqb12 = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
                        12f, 45f, 0.5f, false, false, false, true, false, false, false, false, 0f, 0.5f, true);
                    float baseMgHvt = CoverAndStancePolicy.ComputeInfantryHvtScore(
                        50f, true, false, false, false, false, false, false, true, false, false, 0.5f, false, false);
                    float italyMgHvt = CoverAndStancePolicy.ComputeInfantryHvtScore(
                        50f, true, false, false, false, false, false, false, true, false, false, 0.5f, false, true);
                    Assert(gurkhaCqb12 >= 0.12f && gurkhaCqb12 < stdCqb12 &&
                           Mathf.Abs((italyMgHvt - baseMgHvt) - 14.0f) < 0.01f,
                        $"11Q Nation Specials physics checks failed (std12={stdCqb12:F3}, gurk12={gurkhaCqb12:F3}, baseMg={baseMgHvt:F1}, itaMg={italyMgHvt:F1})!");

                    // 11R. v1.1.1 M-Map Viewport Clipping, Macro Commander Clustering & Parabolic Throwable Arc
                    // 1) Cohen-Sutherland ClipSegmentToRect
                    float inAx = 150f, inAy = 100f, inBx = 300f, inBy = 250f;
                    Assert(CommandAndHqPolicy.ClipSegmentToRect(ref inAx, ref inAy, ref inBx, ref inBy, 100f, 50f, 500f, 350f) &&
                           Mathf.Abs(inAx - 150f) < 1e-3f && Mathf.Abs(inBy - 250f) < 1e-3f,
                        "11R ClipSegmentToRect altered a segment strictly inside bounds!");

                    float outAx = 20f, outAy = 10f, outBx = 60f, outBy = 40f;
                    Assert(!CommandAndHqPolicy.ClipSegmentToRect(ref outAx, ref outAy, ref outBx, ref outBy, 100f, 50f, 500f, 350f),
                        "11R ClipSegmentToRect failed to reject a segment completely outside bounds!");

                    float crossAx = 50f, crossAy = 200f, crossBx = 550f, crossBy = 200f;
                    Assert(CommandAndHqPolicy.ClipSegmentToRect(ref crossAx, ref crossAy, ref crossBx, ref crossBy, 100f, 50f, 500f, 350f) &&
                           Mathf.Abs(crossAx - 100f) < 1e-3f && Mathf.Abs(crossBx - 500f) < 1e-3f &&
                           Mathf.Abs(crossAy - 200f) < 1e-3f && Mathf.Abs(crossBy - 200f) < 1e-3f,
                        $"11R ClipSegmentToRect diagonal/horizontal clip failed (A=({crossAx:F1},{crossAy:F1}), B=({crossBx:F1},{crossBy:F1}))!");

                    float diagAx = 0f, diagAy = 0f, diagBx = 600f, diagBy = 450f;
                    Assert(CommandAndHqPolicy.ClipSegmentToRect(ref diagAx, ref diagAy, ref diagBx, ref diagBy, 100f, 50f, 500f, 350f) &&
                           diagAx >= 99.9f && diagBx <= 500.1f && diagAy >= 49.9f && diagBy <= 350.1f,
                        $"11R ClipSegmentToRect diagonal clip escaped bounds (A=({diagAx:F1},{diagAy:F1}), B=({diagBx:F1},{diagBy:F1}))!");

                    // 2) BuildMacroCommanderClusters consolidates 3 squads pushing same objective into 1 macro cluster,
                    //    while preserving distinct roles / distant objectives
                    var squads11R = new[]
                    {
                        new HqMapNetSquadEntry { Callsign = "1-1", Role = HqMapNetRoleCode.Advance, X = 10f, Z = 10f, TargetX = 200f, TargetZ = 200f },
                        new HqMapNetSquadEntry { Callsign = "1-2", Role = HqMapNetRoleCode.Advance, X = 25f, Z = 18f, TargetX = 210f, TargetZ = 195f },
                        new HqMapNetSquadEntry { Callsign = "1-3", Role = HqMapNetRoleCode.Advance, X = 18f, Z = 28f, TargetX = 205f, TargetZ = 210f },
                        new HqMapNetSquadEntry { Callsign = "2-1", Role = HqMapNetRoleCode.Garrison, X = -180f, Z = -50f, TargetX = -180f, TargetZ = -50f },
                        new HqMapNetSquadEntry { Callsign = "3-1", Role = HqMapNetRoleCode.Flank, X = 15f, Z = 15f, TargetX = 420f, TargetZ = 50f }
                    };
                    var clusters11R = new HqMacroCluster[8];
                    int clusterCnt11R = CommandAndHqPolicy.BuildMacroCommanderClusters(squads11R, squads11R.Length, clusters11R);
                    Assert(clusterCnt11R == 3 &&
                           clusters11R[0].Role == HqMapNetRoleCode.Advance && clusters11R[0].MemberCount == 3 &&
                           clusters11R[1].Role == HqMapNetRoleCode.Garrison && clusters11R[1].MemberCount == 1 &&
                           clusters11R[2].Role == HqMapNetRoleCode.Flank && clusters11R[2].MemberCount == 1,
                        $"11R BuildMacroCommanderClusters unexpected clustering: count={clusterCnt11R}, c0={clusters11R[0].MemberCount}x{clusters11R[0].Role}");

                    // 3) EvaluateParabolicArcPoint rises cleanly above ceiling height at midpoint t=0.5
                    Vector3 arcStart = new Vector3(0f, 1.5f, 0f);
                    Vector3 arcEnd = new Vector3(20f, 1.5f, 0f);
                    Vector3 arcP0 = AiCore.EvaluateParabolicArcPoint(arcStart, arcEnd, 4.0f, 0f);
                    Vector3 arcMid = AiCore.EvaluateParabolicArcPoint(arcStart, arcEnd, 4.0f, 0.5f);
                    Vector3 arcP1 = AiCore.EvaluateParabolicArcPoint(arcStart, arcEnd, 4.0f, 1.0f);
                    Assert(Mathf.Abs(arcP0.y - 1.5f) < 1e-4f &&
                           Mathf.Abs(arcMid.y - 5.5f) < 1e-4f &&
                           Mathf.Abs(arcMid.x - 10f) < 1e-4f &&
                           Mathf.Abs(arcP1.y - 1.5f) < 1e-4f,
                        $"11R EvaluateParabolicArcPoint geometry mismatch (p0={arcP0.y:F2}, mid=({arcMid.x:F2},{arcMid.y:F2}), p1={arcP1.y:F2})!");

                    // 11S. v1.1.3 Adaptive Grenade Ballistics & Barrier Anti-Clip Pop Guards
                    // 1) Level 15m throw lands within 0.15m of target
                    Vector3 gStart = new Vector3(0f, 1.45f, 0f);
                    Vector3 gLevel = new Vector3(15f, 1.45f, 0f);
                    bool levelOk = VeteranAndTacticsPatches.TrySolveAdaptiveBallisticThrow(
                        gStart, gLevel, 15f, 9.81f, null, out Vector3 levelVel, out float levelAngle);
                    float levelVh = MathF.Sqrt(levelVel.x * levelVel.x + levelVel.z * levelVel.z);
                    float levelT = levelVh > 0.1f ? 15f / levelVh : 0f;
                    float levelY = gStart.y + levelVel.y * levelT - 0.5f * 9.81f * levelT * levelT;
                    Assert(levelOk && levelT > 0.1f && Mathf.Abs(levelY - gLevel.y) < 0.15f && Mathf.Abs(levelVel.z) < 0.05f,
                        $"11S level ballistic throw missed (ok={levelOk}, ang={levelAngle:F1}, landY={levelY:F2}, targetY={gLevel.y:F2})!");

                    // 2) Shanghai 2nd/3rd story window (flat=9m, dy=+5.5m) where vanilla 40 deg fails -> solves at steeper angle within 0.15m
                    Vector3 gWin = new Vector3(9f, 6.95f, 0f);
                    bool winOk = VeteranAndTacticsPatches.TrySolveAdaptiveBallisticThrow(
                        gStart, gWin, 15f, 9.81f, null, out Vector3 winVel, out float winAngle);
                    float winVh = MathF.Sqrt(winVel.x * winVel.x + winVel.z * winVel.z);
                    float winT = winVh > 0.1f ? 9f / winVh : 0f;
                    float winY = gStart.y + winVel.y * winT - 0.5f * 9.81f * winT * winT;
                    float winSpeed = MathF.Sqrt(winVel.x * winVel.x + winVel.y * winVel.y + winVel.z * winVel.z);
                    Assert(winOk && winAngle > 45f && winSpeed <= 15.05f && Mathf.Abs(winY - gWin.y) < 0.15f,
                        $"11S elevated Shanghai window throw failed (ok={winOk}, ang={winAngle:F1}, spd={winSpeed:F2}, landY={winY:F2}, tgtY={gWin.y:F2})!");

                    // 3) Blocked medium 40 deg arc automatically lifts to high-lob angle (54/64 deg) to clear barrier
                    Vector3 gBarTgt = new Vector3(14f, 1.45f, 0f);
                    Func<Vector3, Vector3, bool> barBlock = (a, b) =>
                    {
                        float midX = 0.5f * (a.x + b.x);
                        float segMinY = MathF.Min(a.y, b.y);
                        return midX >= 4.0f && midX <= 10.0f && segMinY < 4.5f;
                    };
                    bool barOk = VeteranAndTacticsPatches.TrySolveAdaptiveBallisticThrow(
                        gStart, gBarTgt, 15f, 9.81f, barBlock, out Vector3 barVel, out float barAngle);
                    Assert(barOk && barAngle > 45f && barVel.y > levelVel.y,
                        $"11S barrier-blocked arc did not lift angle cleanly (ok={barOk}, ang={barAngle:F1}, vy={barVel.y:F2}, levelVy={levelVel.y:F2})!");

                    // 4) Out-of-range 32m target clamps gracefully on target bearing at 0.97 * maxSpeed
                    Vector3 gFar = new Vector3(32f, 1.45f, 0f);
                    bool farOk = VeteranAndTacticsPatches.TrySolveAdaptiveBallisticThrow(
                        gStart, gFar, 15f, 9.81f, null, out Vector3 farVel, out _);
                    float farSpeed = MathF.Sqrt(farVel.x * farVel.x + farVel.y * farVel.y + farVel.z * farVel.z);
                    Assert(farOk && farVel.x > 6.0f && Mathf.Abs(farVel.z) < 0.05f && farSpeed <= 15.05f,
                        $"11S out-of-range bearing clamp failed (ok={farOk}, vx={farVel.x:F2}, vz={farVel.z:F2}, spd={farSpeed:F2})!");

                    // 5) Point-blank < 0.5m returns false safely
                    bool pbOk = VeteranAndTacticsPatches.TrySolveAdaptiveBallisticThrow(
                        gStart, new Vector3(0.3f, 1.45f, 0f), 15f, 9.81f, null, out _, out _);
                    Assert(!pbOk, "11S point-blank <0.5m throw should return false!");

                    // 6) ShouldRejectAntiClipVerticalPop: allow <=0.38m floor-sink, reject barrier pops (+0.65m Y or >0.28m horiz)
                    Assert(!AntiClipPolicy.ShouldRejectAntiClipPop(0.03f, 0.25f, 0.04f),
                        "11S ShouldRejectAntiClipVerticalPop falsely rejected minor ground-sink recovery!");
                    Assert(AntiClipPolicy.ShouldRejectAntiClipPop(0.03f, 0.65f, 0.04f),
                        "11S ShouldRejectAntiClipVerticalPop failed to reject +0.65m upward barrier pop!");
                    Assert(AntiClipPolicy.ShouldRejectAntiClipPop(0.45f, 0.10f, 0.00f),
                        "11S ShouldRejectAntiClipVerticalPop failed to reject 0.45m sideways barrier pop!");

                    // 11T. v1.1.4 M-Map Callsign Cleanup, Doorway-Peek Spread & Tank Armor Behavior Helpers
                    Assert(CommandAndHqPolicy.CleanHqCallsign("Baker Squad") == "Baker" &&
                           CommandAndHqPolicy.CleanHqCallsign("George Squad") == "George" &&
                           CommandAndHqPolicy.CleanHqCallsign("  Alpha Platoon  ") == "Alpha" &&
                           CommandAndHqPolicy.CleanHqCallsign("") == "SQ",
                        "11T CleanHqCallsign did not strip Squad/Platoon suffixes or handle empty names cleanly!");

                    float peekClose = CoverAndStancePolicy.ComputePartialExposureSpreadMultiplier(10f, isRapidAutoWeapon: true);
                    float peekMidRifle = CoverAndStancePolicy.ComputePartialExposureSpreadMultiplier(28f, isRapidAutoWeapon: false);
                    float peekMidAuto = CoverAndStancePolicy.ComputePartialExposureSpreadMultiplier(28f, isRapidAutoWeapon: true);
                    Assert(Mathf.Abs(peekClose - 1.0f) < 1e-4f && peekMidRifle > 1.25f && peekMidAuto > peekMidRifle,
                        $"11T ComputePartialExposureSpreadMultiplier unexpected curve (close={peekClose:F2}, midRifle={peekMidRifle:F2}, midAuto={peekMidAuto:F2})!");

                    Assert(VehicleAndTurretPolicy.SelectNextMgSweepClusterIndex(3, 0) == 1 &&
                           VehicleAndTurretPolicy.SelectNextMgSweepClusterIndex(3, 1) == 2 &&
                           VehicleAndTurretPolicy.SelectNextMgSweepClusterIndex(3, 2) == 0 &&
                           VehicleAndTurretPolicy.SelectNextMgSweepClusterIndex(1, 5) == 0,
                        "11T SelectNextMgSweepClusterIndex failed cyclic MG target sweep wrap-around!");

                    float usEscort = VehicleAndTurretPolicy.ComputeInfantryEscortTankSpeedCapKmh(2, hasEnemyNearby: true, EscortDoctrineKind.Standard);
                    float deEscort2 = VehicleAndTurretPolicy.ComputeInfantryEscortTankSpeedCapKmh(2, hasEnemyNearby: true, EscortDoctrineKind.GermanyBlitzkrieg);
                    float deEscort3 = VehicleAndTurretPolicy.ComputeInfantryEscortTankSpeedCapKmh(3, hasEnemyNearby: true, EscortDoctrineKind.GermanyBlitzkrieg);
                    float jpEscort = VehicleAndTurretPolicy.ComputeInfantryEscortTankSpeedCapKmh(3, hasEnemyNearby: true, EscortDoctrineKind.JapanLastStandBanzai);
                    Assert(usEscort > 6.5f && usEscort < 9.0f &&
                           deEscort2 == 0f && deEscort3 > usEscort &&
                           jpEscort == 0f,
                        $"11T ComputeInfantryEscortTankSpeedCapKmh doctrine mismatch (us={usEscort:F1}, de2={deEscort2:F1}, de3={deEscort3:F1}, jp={jpEscort:F1})!");

                    // 11U. v1.1.5 Broken-Wheel/Track Crew Repair Trigger Truth Table
                    Assert(VehicleAndTurretPolicy.ShouldTriggerWheelOrTrackRepair(true, false, false, false),
                        "11U ShouldTriggerWheelOrTrackRepair must preserve vanillaCanBeRepaired=true!");
                    Assert(!VehicleAndTurretPolicy.ShouldTriggerWheelOrTrackRepair(false, false, true, true),
                        "11U ShouldTriggerWheelOrTrackRepair must reject inactive/wrecked vehicles!");
                    Assert(VehicleAndTurretPolicy.ShouldTriggerWheelOrTrackRepair(false, true, true, false),
                        "11U ShouldTriggerWheelOrTrackRepair failed to trigger repair for active flat-wheel vehicle!");
                    Assert(VehicleAndTurretPolicy.ShouldTriggerWheelOrTrackRepair(false, true, false, true),
                        "11U ShouldTriggerWheelOrTrackRepair failed to trigger repair for active broken-track vehicle!");
                    Assert(!VehicleAndTurretPolicy.ShouldTriggerWheelOrTrackRepair(false, true, false, false),
                        "11U ShouldTriggerWheelOrTrackRepair falsely triggered repair on undamaged active vehicle!");

                    // Suite 11V: 30 FPS Rolling-Baseline Pacing & ER2ImmersiveHUD Topographic Map Projection
                    Assert(MathF.Abs(CommandAndHqPolicy.ComputeRelativeSpikeThreshold(0.0167f, 0.0265f, 1.48f) - 0.0265f) < 1e-5f,
                        "11V 60 FPS baseline should preserve minimumPingFloor!");
                    Assert(CommandAndHqPolicy.ComputeRelativeSpikeThreshold(0.0333f, 0.0265f, 1.48f) > 0.048f,
                        "11V 30 FPS baseline must raise PingSkip threshold above 33.3ms steady frame budget!");
                    Assert(MathF.Abs(CommandAndHqPolicy.ComputeRelativeSpikeThreshold(0f, 0.032f, 1.45f) - 0.032f) < 1e-5f,
                        "11V zero baseline must safely fall back to 60Hz floor!");

                    Assert(CommandAndHqPolicy.ComputeImmersiveHudContentLocalPos(300f, 400f, 100f, 200f, 400f, 400f, 800f, 600f, out float cx, out float cy) &&
                           MathF.Abs(cx) < 0.01f && MathF.Abs(cy) < 0.01f,
                        "11V Topo map projection at map center must yield (0, 0)!");
                    Assert(CommandAndHqPolicy.ComputeImmersiveHudContentLocalPos(500f, 600f, 100f, 200f, 400f, 400f, 800f, 600f, out float mx, out float my) &&
                           MathF.Abs(mx - 400f) < 0.01f && MathF.Abs(my - 300f) < 0.01f,
                        "11V Topo map projection at NE corner must yield (+W/2, +H/2)!");
                    Assert(!CommandAndHqPolicy.ComputeImmersiveHudContentLocalPos(100f, 200f, 100f, 200f, 0f, 400f, 800f, 600f, out _, out _),
                        "11V Topo map projection must reject invalid zero MapRect bounds!");

                    // Suite 11W: Extended WWII Map Symbols (Front Line Seam, Pinned Alert, Danger/Smoke Zones & Sound Contacts)
                    Assert(CommandAndHqPolicy.EvaluateSquadPinnedAlert(42f, 0f, false, false), "11W suppression >= 42 must trigger pinned alert!");
                    Assert(CommandAndHqPolicy.EvaluateSquadPinnedAlert(10f, 1.5f, false, false), "11W high recent deaths must trigger pinned alert!");
                    Assert(CommandAndHqPolicy.EvaluateSquadPinnedAlert(0f, 0f, true, false), "11W leader shock must trigger pinned alert!");
                    Assert(CommandAndHqPolicy.EvaluateSquadPinnedAlert(0f, 0f, false, true), "11W holdingForBarrage must trigger pinned alert!");
                    Assert(!CommandAndHqPolicy.EvaluateSquadPinnedAlert(20f, 0.4f, false, false), "11W calm squad must not trigger pinned alert!");

                    var fPts = new[] { new PointXZ(-40f, -100f), new PointXZ(40f, -100f) };
                    var ePts = new[] { new PointXZ(0f, 100f) };
                    Assert(CommandAndHqPolicy.TryComputeFrontLineSeam(fPts, 2, ePts, 1, out float fx0, out float fz0, out float fx1, out float fz1, out float fdx, out float fdz) &&
                           MathF.Abs(fdz - 1f) < 0.08f && MathF.Abs((fz0 + fz1) * 0.5f) < 12f &&
                           MathF.Sqrt((fx1 - fx0) * (fx1 - fx0) + (fz1 - fz0) * (fz1 - fz0)) >= 75f,
                        "11W TryComputeFrontLineSeam failed midpoint/normal/span check!");
                    var farPts = new[] { new PointXZ(0f, 500f) };
                    Assert(!CommandAndHqPolicy.TryComputeFrontLineSeam(fPts, 2, farPts, 1, out _, out _, out _, out _, out _, out _),
                        "11W TryComputeFrontLineSeam must return false when contacts exceed 320m!");

                    var extSnap = new HqMapNetSnapshot
                    {
                        HasData = true,
                        SideIdx = 0,
                        ActiveLeverCode = (byte)EmergentEngine.Tier3NetLever.ArtilleryHE,
                        SquadCount = 2,
                        Squads = new HqMapNetSquadEntry[]
                        {
                            new HqMapNetSquadEntry { Callsign = "Able", Role = HqMapNetRoleCode.Anvil, X = -20f, Z = -80f, TargetX = 0f, TargetZ = 40f, IsPinned = true },
                            new HqMapNetSquadEntry { Callsign = "Baker", Role = HqMapNetRoleCode.Flank, X = 60f, Z = -90f, TargetX = 90f, TargetZ = 80f, IsPinned = false }
                        },
                        HasFrontLine = true,
                        FrontX0 = -60f, FrontZ0 = 0f, FrontX1 = 60f, FrontZ1 = 0f, FrontDirX = 0f, FrontDirZ = 1f,
                        ZoneCount = 3,
                        Zones = new HqMapZoneEntry[]
                        {
                            new HqMapZoneEntry { Kind = HqMapZoneKind.ArtilleryBarrage, X = 10f, Z = 70f, Radius = 35f },
                            new HqMapZoneEntry { Kind = HqMapZoneKind.DangerHotspot, X = -45f, Z = 35f, Radius = 24f },
                            new HqMapZoneEntry { Kind = HqMapZoneKind.SmokeScreen, X = 30f, Z = -10f, Radius = 18f }
                        },
                        ContactCount = 2,
                        Contacts = new HqMapContactEntry[]
                        {
                            new HqMapContactEntry { X = 15f, Z = 25f },
                            new HqMapContactEntry { X = -40f, Z = 12f }
                        }
                    };
                    string extWire = CommandAndHqPolicy.SerializeHqSnapshotPayload(in extSnap);
                    Assert(CommandAndHqPolicy.TryParseHqSnapshotPayload(extWire, out var parsedExt) &&
                           parsedExt.SquadCount == 2 &&
                           parsedExt.Squads[0].IsPinned &&
                           !parsedExt.Squads[1].IsPinned &&
                           parsedExt.HasFrontLine &&
                           MathF.Abs(parsedExt.FrontDirZ - 1f) < 0.05f &&
                           parsedExt.ZoneCount == 3 &&
                           parsedExt.Zones[0].Kind == HqMapZoneKind.ArtilleryBarrage &&
                           parsedExt.Zones[2].Kind == HqMapZoneKind.SmokeScreen &&
                           parsedExt.ContactCount == 2 &&
                           MathF.Abs(parsedExt.Contacts[0].X - 15f) < 1f,
                        "11W Extended HQ payload round-trip failed!");

                    // Suite 11X: Vanilla Night Light Slider + Silent Night Floor Scaling
                    VisionAcousticsPolicy.ComputeNightDarknessAndSightFloor(0.10f, 0.25f, 0.2f, 0f, 0.50f, out float darkLowSlider, out float floorLowSlider);
                    VisionAcousticsPolicy.ComputeNightDarknessAndSightFloor(0.10f, 0.25f, 0.2f, 0f, 1.00f, out float darkNormSlider, out float floorNormSlider);
                    VisionAcousticsPolicy.ComputeNightDarknessAndSightFloor(0.10f, 0.25f, 0.2f, 0f, 1.45f, out float darkBrightSlider, out float floorBrightSlider);
                    Assert(floorLowSlider >= 0.17f && floorLowSlider < 0.24f &&
                           MathF.Abs(floorNormSlider - 0.30f) < 0.005f &&
                           floorBrightSlider > 0.36f && floorBrightSlider <= 0.42f &&
                           darkLowSlider >= darkNormSlider && darkBrightSlider < darkNormSlider,
                        $"11X Night Light slider scaling mismatch (low={floorLowSlider:F3}/{darkLowSlider:F3}, norm={floorNormSlider:F3}/{darkNormSlider:F3}, bright={floorBrightSlider:F3}/{darkBrightSlider:F3})!");

                    float darkSightFloorLow = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(
                        InfantryPose.Standing, false, false, 150f, 80f, 40f, 1.35f,
                        0.95f, 1.0f, 99f, 0f, 1.0f, 1.0f, floorLowSlider);
                    float darkSightFloorBright = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(
                        InfantryPose.Standing, false, false, 150f, 80f, 40f, 1.35f,
                        0.95f, 1.0f, 99f, 0f, 1.0f, 1.0f, floorBrightSlider);
                    Assert(darkSightFloorLow < darkSightFloorBright && darkSightFloorLow <= 150f * 0.25f,
                        $"11X Dark silent floor must tighten at low Night Light slider (low={darkSightFloorLow:F1}m, bright={darkSightFloorBright:F1}m)!");

                    // Suite 11Y: Calmer Cover Commitment, Multi-Vehicle Standoff Fanning & Canal A* Detour Yield
                    float dwellCalm = CoverAndStancePolicy.ComputeAttackerCoverMinDwell(false, 1.0f);
                    float dwellCombat = CoverAndStancePolicy.ComputeAttackerCoverMinDwell(true, 1.0f);
                    Assert(dwellCalm >= 4.0f && dwellCalm <= 7.0f && dwellCombat >= 4.0f && dwellCombat <= 7.0f && dwellCombat <= dwellCalm,
                        $"11Y Attacker cover dwell bounds violated (calm={dwellCalm:F2}s, combat={dwellCombat:F2}s)!");
                    Assert(CoverAndStancePolicy.HasLocalDirectionalCoverBreakThreat(true, false, 99f, 1f) &&
                           CoverAndStancePolicy.HasLocalDirectionalCoverBreakThreat(false, true, 99f, 1f) &&
                           CoverAndStancePolicy.HasLocalDirectionalCoverBreakThreat(false, false, 18f, -0.2f) &&
                           !CoverAndStancePolicy.HasLocalDirectionalCoverBreakThreat(false, false, 40f, 0.8f),
                        "11Y HasLocalDirectionalCoverBreakThreat direction/range gating failed!");

                    float crowdedSlot = VehicleAndTurretPolicy.ScoreMultiVehicleStandoffSlot(0f, 1f, 30f, 12f, 50f, true);
                    float fannedSlotPreferred = VehicleAndTurretPolicy.ScoreMultiVehicleStandoffSlot(45f, 1f, 34f, 48f, 48f, true);
                    float fannedSlotWrongSign = VehicleAndTurretPolicy.ScoreMultiVehicleStandoffSlot(-45f, 1f, 34f, 48f, 48f, true);
                    Assert(fannedSlotPreferred > crowdedSlot + 60f && fannedSlotPreferred > fannedSlotWrongSign,
                        $"11Y Multi-vehicle standoff fanning score failed (crowded={crowdedSlot:F1}, pref={fannedSlotPreferred:F1}, opp={fannedSlotWrongSign:F1})!");

                    Assert(CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(true, 5f) &&
                           CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(false, 52f) &&
                           !CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(false, 22f),
                        "11Y ShouldYieldBoundToAStarDetour water/angle logic failed!");

                    // Suite 11Z: Artillery HQ Status Formatter & Lee-Enfield Clip Reload Clamp
                    string noGunsMsg = CommandAndHqPolicy.FormatArtilleryStatusLine(0, 0, false, false, false, out float noGunsR, out _, out _, out _);
                    string noRadioMsg = CommandAndHqPolicy.FormatArtilleryStatusLine(0, 2, false, false, false, out _, out _, out _, out _);
                    string busyMsg = CommandAndHqPolicy.FormatArtilleryStatusLine(2, 2, true, true, true, out _, out float busyG, out _, out _);
                    string readyMsg = CommandAndHqPolicy.FormatArtilleryStatusLine(1, 1, false, true, false, out _, out float readyG, out _, out _);
                    Assert(noGunsMsg.Contains("UNAVAILABLE") && noGunsR > 0.9f &&
                           noRadioMsg.Contains("near a live radio") &&
                           busyMsg.Contains("BUSY") && busyMsg.Contains("HE + Smoke") && busyG > 0.7f &&
                           readyMsg.Contains("READY (1 battery on radio | HE)") && readyG > 0.9f,
                        $"11Z FormatArtilleryStatusLine mismatch (noGuns='{noGunsMsg}', busy='{busyMsg}', ready='{readyMsg}')!");

                    Assert(CombatAndSupportPolicy.ClampOverrideReloadAmmo(10, 10, 5) == 5 &&
                           CombatAndSupportPolicy.ClampOverrideReloadAmmo(10, 10, 0) == 10 &&
                           CombatAndSupportPolicy.ClampOverrideReloadAmmo(5, 10, 2) == 5 &&
                           CombatAndSupportPolicy.ClampOverrideReloadAmmo(5, 10, 8) == 2,
                        "11Z Lee-Enfield ClampOverrideReloadAmmo over-insert clamp failed!");

                    // Suite 11AA: Enemy Uniform Disguise State Machine & 20s >35m Cooldown Reset
                    bool d0 = VisionAcousticsPolicy.EvaluateDisguiseStateStep(false, false, false, false, 100f, -1f, false, out bool b0, out _, out _);
                    bool d1 = VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, false, true, true, 100f, -1f, false, out bool b1, out _, out _);
                    bool d2 = VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, true, true, true, 105f, -1f, false, out bool b2, out float cs2, out _);
                    bool d3 = VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, false, true, false, 110f, -1f, b2, out bool b3, out float cs3, out _);
                    bool d4 = VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, false, false, false, 115f, cs3, b3, out bool b4, out float cs4, out float prog4);
                    bool d5 = VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, false, false, false, 134.5f, cs4, b4, out bool b5, out float cs5, out float prog5);
                    bool d6 = VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, false, false, false, 135.5f, cs5, b5, out bool b6, out float cs6, out _);
                    Assert(!d0 && !b0 &&
                           d1 && !b1 &&
                           d2 && b2 && cs2 < 0f &&
                           d3 && b3 && cs3 < 0f &&
                           d4 && b4 && MathF.Abs(cs4 - 115f) < 0.01f && prog4 == 0f &&
                           d5 && b5 && MathF.Abs(prog5 - 19.5f) < 0.05f &&
                           d6 && !b6 && cs6 < 0f,
                        $"11AA Disguise state machine mismatch (b1={b1}, b2={b2}, cs4={cs4}, prog5={prog5:F2}, b5={b5}, b6={b6})!");

                    // Suite 11AB: ModCompat Exact-GUID Priority & NamePrefix Rule Matching (Issue #1 late-load plugins)
                    int guidIdx = ModCompatHarness.MatchKnownModRuleIndex("drax.ER2_GunplayOverhaul", "ER2 Grenade Avoidance");
                    int grenadeIdx = ModCompatHarness.MatchKnownModRuleIndex("com.arbitrary.grenadeavoid", "ER2 Grenade Avoidance");
                    int tankIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "AI Tank Ignore");
                    int tweaksIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "ER2 Combat Tweaks");
                    int freeAimIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "Free Aim");
                    int survIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "ER2 Survivability");
                    int foodIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "ER2 AI Food");
                    int reinfIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "Reinforcement Easy Red 2");
                    int maxUnitsIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "Easy Red 2 Max Units and Invader Tickets");
                    int recoilIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "Universal Recoil Control (Dynamic Curve)");
                    int workshopIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", "ER2 - Local Workshop Loader");
                    int unknownIdx = ModCompatHarness.MatchKnownModRuleIndex("org.brand.new.mod", "Brand New Unknown Plugin");
                    Assert(guidIdx >= 0 && ModCompatHarness.GetRuleShortName(guidIdx) == "Gunplay Overhaul" && ModCompatHarness.GetRuleTier(guidIdx) == CompatModTier.CleanCompanion,
                        "11AB Exact GUID must take priority over NamePrefix fallback!");
                    Assert(grenadeIdx >= 0 &&
                           ModCompatHarness.GetRuleTier(grenadeIdx) == CompatModTier.GameplayCompanion &&
                           (ModCompatHarness.GetRuleYieldFlags(grenadeIdx) & CompatYieldFlags.LiveGrenadeReflexes) != 0,
                        "11AB ER2 Grenade Avoidance must match by NamePrefix and yield LiveGrenadeReflexes!");
                    Assert(tankIdx >= 0 && tweaksIdx >= 0 && freeAimIdx >= 0 && survIdx >= 0 && foodIdx >= 0 &&
                           reinfIdx >= 0 && maxUnitsIdx >= 0 && recoilIdx >= 0 && workshopIdx >= 0 &&
                           ModCompatHarness.GetRuleTier(tankIdx) == CompatModTier.CleanCompanion,
                        "11AB Issue #1 plugin NamePrefix rules must classify all expected community plugins!");

                    int ervHudGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("local.er2.battlehud", "Different Name");
                    int ervHudIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.erv", "ER2 Battle HUD");
                    int ervDecalIdx = ModCompatHarness.MatchKnownModRuleIndex("local.erv.decaldrop", "Any");
                    int ervAudioIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.erv2", "ER V Company Gun Audio");
                    int rockIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.rock", "ER2 Rock Traversal Trial");
                    int artyCdGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("easyred2.artillerycooldown", "Any");
                    int artyCdIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.artycd", "Artillery Cooldown");
                    Assert(ervHudGuidIdx >= 0 && ervHudGuidIdx == ervHudIdx &&
                           ModCompatHarness.GetRuleTier(ervHudIdx) == CompatModTier.HeavyOverhaul &&
                           (ModCompatHarness.GetRuleYieldFlags(ervHudIdx) & CompatYieldFlags.NativeDetours) != 0 &&
                           (ModCompatHarness.GetRuleYieldFlags(ervHudIdx) & CompatYieldFlags.RealisticVehicleArmor) != 0 &&
                           (ModCompatHarness.GetRuleYieldFlags(ervHudIdx) & CompatYieldFlags.PlaneAudioSmoothing) != 0 &&
                           ervDecalIdx >= 0 && ModCompatHarness.GetRuleTier(ervDecalIdx) == CompatModTier.CleanCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(ervDecalIdx) == CompatYieldFlags.None &&
                           ervAudioIdx >= 0 && ModCompatHarness.GetRuleTier(ervAudioIdx) == CompatModTier.CleanCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(ervAudioIdx) == CompatYieldFlags.None &&
                           rockIdx >= 0 && ModCompatHarness.GetRuleTier(rockIdx) == CompatModTier.CleanCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(rockIdx) == CompatYieldFlags.None &&
                           artyCdGuidIdx >= 0 && artyCdGuidIdx == artyCdIdx &&
                           ModCompatHarness.GetRuleTier(artyCdIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(artyCdIdx) == CompatYieldFlags.AiArtilleryFactionCooldown,
                        "11AB ER-V Battle HUD (GUID + prefix) must yield NativeDetours/Armor/PlaneAudio, DecalDrop remains CleanCompanion, and Artillery Cooldown (GUID + prefix) must yield AiArtilleryFactionCooldown!");
                    Assert(unknownIdx == -1, "11AB Unregistered third-party plugin must return -1!");
                    Assert(CommandAndHqPolicy.TryParseHqSnapshotPayload("v1|0|1|1|Able,0,10,20,30,40", out var legacySnap) &&
                           legacySnap.SquadCount == 1 &&
                           !legacySnap.Squads[0].IsPinned &&
                           !legacySnap.HasFrontLine &&
                           legacySnap.ZoneCount == 0 &&
                           legacySnap.ContactCount == 0,
                        "11W Legacy 5-part HQ payload compatibility failed!");

                    // Suite 11AC: Hotkey Frame Deduplication Guard (Main Menu & In-Battle F6 / Shift+F6 Resilience)
                    Assert(VisionPatches.ShouldAcceptHotkeyDispatch(100, -1) &&
                           !VisionPatches.ShouldAcceptHotkeyDispatch(100, 100) &&
                           VisionPatches.ShouldAcceptHotkeyDispatch(101, 100),
                        "11AC ShouldAcceptHotkeyDispatch failed same-frame deduplication!");

                    // Suite 11AD: SPA/Katyusha Deep Indirect Standoff vs Unsupported vs Infantry-Screened Tank Standoff
                    VehicleAndTurretPolicy.ComputeVehicleStandoffBand(
                        true, false, false, false, 1, 20f, 0f, 0f,
                        out bool artyHold, out float artyMin, out float artyIdeal, out float artyMax, out bool artyLos);
                    VehicleAndTurretPolicy.ComputeVehicleStandoffBand(
                        false, false, true, false, 1, 22f, 0f, 0f,
                        out bool unsupHold, out float unsupMin, out float unsupIdeal, out float unsupMax, out bool unsupLos);
                    VehicleAndTurretPolicy.ComputeVehicleStandoffBand(
                        false, true, true, false, 1, 22f, 0f, 0f,
                        out bool scrHold, out float scrMin, out float scrIdeal, out float scrMax, out _);
                    VehicleAndTurretPolicy.ComputeVehicleStandoffBand(
                        false, false, false, false, 1, 22f, 0f, 0f,
                        out bool quietHold, out _, out _, out _, out _);
                    VehicleAndTurretPolicy.ComputeVehicleStandoffBand(
                        false, true, true, true, 5, 22f, 0f, 0f,
                        out bool amphHold, out float amphMin, out _, out float amphMax, out _);
                    Assert(artyHold && artyMin >= 150f && artyIdeal >= 180f && artyMax >= 250f && !artyLos,
                        $"11AD Indirect SPA/Katyusha must hold deep standoff without requiring infantry screen or direct LOS (min={artyMin}, ideal={artyIdeal}, max={artyMax})!");
                    Assert(unsupHold && unsupLos && scrHold && unsupMin > scrMin + 15f && unsupIdeal > scrIdeal + 15f && !quietHold,
                        $"11AD Unsupported tank must hold deeper safe standoff ({unsupMin}..{unsupMax}m) than infantry-screened tank ({scrMin}..{scrMax}m)!");
                    Assert(amphHold && amphMin <= scrMin && amphMax >= scrMax + 10f,
                        "11AD Amphibious / dense pack standoff band must widen separation envelope!");

                    // Suite 11AE: Tracked Tank Frontal Hull Armor Facing (Exclude Wheeled Vehicles & Reversing)
                    Assert(ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(true, false, false, false, false, true, true, out int tankMaxY) && tankMaxY == 24,
                        "11AE Tracked stopped/engaging tank must clamp faceDirMaxYAngle to 24 deg!");
                    Assert(!ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(false, false, false, false, false, true, true, out _),
                        "11AE Wheeled vehicles must NEVER trigger neutral-steer hull rotation!");
                    Assert(!ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(true, false, true, false, false, true, true, out _) &&
                           !ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(true, true, false, false, false, true, true, out _) &&
                           !ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(true, false, false, false, true, true, true, out _) &&
                           !ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(true, false, false, true, false, true, true, out _),
                        "11AE Tank reversing, indirect arty, unstucking, or repair routing must suppress hull rotation!");

                    // Suite 11AF: Defender Front-Most Exposure Priority, HQ Defensive Line Breach & Active Frontline Alertness
                    float scoreFrontB = CommandAndHqPolicy.ComputeDefenderFrontlineExposureScore(180f * 180f, 240f * 240f, 0f, 1.0f);
                    float scoreRearA = CommandAndHqPolicy.ComputeDefenderFrontlineExposureScore(390f * 390f, 420f * 420f, 0f, 1.0f);
                    float scoreBackcapA = CommandAndHqPolicy.ComputeDefenderFrontlineExposureScore(390f * 390f, 420f * 420f, 0.55f, 1.0f);
                    Assert(scoreFrontB < scoreRearA && scoreBackcapA < scoreFrontB,
                        $"11AF Frontline flag B ({scoreFrontB:F0}) must outrank safe rear A ({scoreRearA:F0}), while backcapped A ({scoreBackcapA:F0}) spikes urgency!");

                    Assert(!CommandAndHqPolicy.EvaluateDefensiveLineBreach(0f, 100f, 0f, 1f, 80f, 0f, 150f, false, 0.10f) &&
                           CommandAndHqPolicy.EvaluateDefensiveLineBreach(0f, 100f, 0f, 1f, 80f, 10f, 70f, false, 0.10f) &&
                           CommandAndHqPolicy.EvaluateDefensiveLineBreach(0f, 100f, 0f, 1f, 80f, 0f, 150f, true, 0f),
                        "11AF Defensive line breach detection failed enemy-behind-line / lost-anchor logic!");

                    Assert(!CommandAndHqPolicy.IsPointNearOrPastFrontLine(-100f, 0f, 100f, 0f, 0f, 1f, 0f, -120f, 50f) &&
                           CommandAndHqPolicy.IsPointNearOrPastFrontLine(-100f, 0f, 100f, 0f, 0f, 1f, 20f, -35f, 50f) &&
                           CommandAndHqPolicy.IsPointNearOrPastFrontLine(-100f, 0f, 100f, 0f, 0f, 1f, 20f, 40f, 50f),
                        "11AF Active frontline alertness band check failed!");

                    // Suite 11AG: Per-Mission Custom-Map JSON Override Parser & Clamping
                    string sampleJson = "{\n  // Custom map overrides\n  \"atmosphere\": \"UrbanFortress\",\n  \"noRadiomanHqFallback\": false,\n  \"defenderFrontlineBias\": 4.5,\n  \"defenderCounterPush\": true,\n  \"invaderObjectiveGuardRatio\": 0.35,\n  \"invaderCounterFlank\": false,\n  \"flankRatio\": 1.4,\n  \"aggression\": 1.25,\n  \"coverDiscipline\": 1.15,\n  \"tankStandoffMeters\": 95,\n  \"artilleryStandoffMeters\": 220\n}";
                    var parsedOv = CommandAndHqPolicy.ParseMissionOverridesJson(sampleJson);
                    var badOv = CommandAndHqPolicy.ParseMissionOverridesJson("{ broken");
                    Assert(parsedOv.HasOverride &&
                           parsedOv.HasAtmosphereOverride &&
                           parsedOv.AtmosphereOverride == BattleAtmosphereArchetype.UrbanFortress &&
                           !parsedOv.NoRadiomanHqFallback &&
                           MathF.Abs(parsedOv.DefenderFrontlineBias - 2.0f) < 0.01f &&
                           MathF.Abs(parsedOv.InvaderObjectiveGuardRatio - 0.35f) < 0.01f &&
                           !parsedOv.InvaderCounterFlank &&
                           MathF.Abs(parsedOv.TankStandoffMeters - 95f) < 0.01f &&
                           MathF.Abs(parsedOv.ArtilleryStandoffMeters - 220f) < 0.01f &&
                           !badOv.HasOverride,
                        "11AG MissionAiOverrides JSON parser & bounds clamping failed!");

                    // Suite 11AH: YouMoMCallMee Coordinated Counterattacks (Empty Probe, Defended Staging, Link-Up Release, 15s Timeout & All-Lost Rally)
                    var actEmpty = CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(false, true, 85f, 95f, false, 100f, 0f, false);
                    var actStage = CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(true, true, 90f, 110f, false, 100f, 0f, false);
                    var actHold = CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(true, true, 90f, 80f, true, 106f, 115f, false);
                    var actLinkUp = CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(true, true, 90f, 40f, true, 106f, 115f, false);
                    var actTimeout = CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(true, true, 90f, 80f, true, 115.1f, 115f, false);
                    var actUrgent = CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(true, true, 90f, 80f, true, 104f, 115f, true);
                    Assert(actEmpty == CoordinatedCounterattackAction.DirectPush &&
                           actStage == CoordinatedCounterattackAction.StageForReinforcements &&
                           actHold == CoordinatedCounterattackAction.StageForReinforcements &&
                           actLinkUp == CoordinatedCounterattackAction.ReleaseLaunch &&
                           actTimeout == CoordinatedCounterattackAction.ReleaseLaunch &&
                           actUrgent == CoordinatedCounterattackAction.ReleaseLaunch,
                        $"11AH Coordinated Counterattack staging state machine mismatch (empty={actEmpty}, stage={actStage}, link={actLinkUp}, timeout={actTimeout})!");

                    Assert(CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 2, 3, true) &&
                           !CommandAndHqPolicy.ShouldUseAllLostRallyFocus(1, 2, 3, true) &&
                           !CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 1, 3, true) &&
                           !CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 2, 3, false),
                        "11AH ShouldUseAllLostRallyFocus toggle/threshold failed!");

                    // Suite 11AI: v1.1.8 Workstreams A-G Pure Decision Matrices (#1,#2,#6,#14,#16,#17,#22,#26,#29,#31,#33,#34,#35,#39,#40,#41,#45)
                    // A (#45): Broken track repair restoration & player repair/leave dispatch
                    Assert(VehicleAndTurretPolicy.ShouldRestoreBrokenTracksAfterPartRepair(true, (short)10, true) &&
                           !VehicleAndTurretPolicy.ShouldRestoreBrokenTracksAfterPartRepair(false, (short)10, true) &&
                           !VehicleAndTurretPolicy.ShouldRestoreBrokenTracksAfterPartRepair(true, (short)0, true),
                        "11AI-A ShouldRestoreBrokenTracksAfterPartRepair failed!");
                    Assert(VehicleAndTurretPolicy.EvaluatePlayerRepairOrderDispatch(true, true, true, true, false) == PlayerRepairOrderDispatch.FallbackAssignLocalAiMechanic &&
                           VehicleAndTurretPolicy.EvaluatePlayerRepairOrderDispatch(false, true, true, false, true) == PlayerRepairOrderDispatch.RelayToCoopHost &&
                           VehicleAndTurretPolicy.EvaluatePlayerRepairOrderDispatch(true, false, true, true, false) == PlayerRepairOrderDispatch.RunVanilla,
                        "11AI-A EvaluatePlayerRepairOrderDispatch failed!");
                    Assert(VehicleAndTurretPolicy.EvaluatePlayerTankLeaveOrder(true, true, true, false, false, false, true) == PlayerTankLeaveAction.AutoRouteMechanicRepairAndShelterCrew &&
                           VehicleAndTurretPolicy.EvaluatePlayerTankLeaveOrder(true, true, true, true, false, false, true) == PlayerTankLeaveAction.AbandonShipShelterWithPlayer &&
                           VehicleAndTurretPolicy.EvaluatePlayerTankLeaveOrder(true, true, true, false, false, true, true) == PlayerTankLeaveAction.AbandonShipShelterWithPlayer &&
                           VehicleAndTurretPolicy.EvaluatePlayerTankLeaveOrder(false, true, true, false, false, false, true) == PlayerTankLeaveAction.NormalLeave,
                        "11AI-A EvaluatePlayerTankLeaveOrder failed!");

                    // B (#1): 3D multi-floor defender cover spread & incumbency
                    CoverAndStancePolicy.EvaluateDefenderCoverSpread3D(1.0f, 0f, 0.4f, false, false, out bool covNonDef, out _, out _);
                    CoverAndStancePolicy.EvaluateDefenderCoverSpread3D(1.0f, 0f, 0.4f, true, false, out bool covDefSameFloor, out float covSm, out float covAp);
                    CoverAndStancePolicy.EvaluateDefenderCoverSpread3D(1.0f, 0f, 2.25f, true, false, out bool covDefUpperFloor, out _, out _);
                    CoverAndStancePolicy.EvaluateDefenderCoverSpread3D(1.0f, 0f, 0.4f, true, true, out bool covDefIncumbent, out _, out _);
                    Assert(!covNonDef &&
                           covDefSameFloor && covSm > 1.0f && covAp > 0f &&
                           !covDefUpperFloor &&
                           !covDefIncumbent,
                        "11AI-B EvaluateDefenderCoverSpread3D failed!");

                    // C (#2): Flank corridor persistence across combat contact vs task change/expiry
                    IntPtr taskFlkA = new IntPtr(1001);
                    IntPtr taskFlkB = new IntPtr(1002);
                    Assert(VeteranAndTacticsPatches.EvaluateFlankCorridorPersistence(true, taskFlkA, taskFlkA, 50f, 100f, true, false, 49f, false, false, false, 70f) == VeteranAndTacticsPatches.FlankCorridorAction.HoldInContactKeepCorridor &&
                           VeteranAndTacticsPatches.EvaluateFlankCorridorPersistence(true, taskFlkA, taskFlkA, 50f, 100f, false, true, 48f, false, false, false, 70f) == VeteranAndTacticsPatches.FlankCorridorAction.ResumeFlankCorridor &&
                           VeteranAndTacticsPatches.EvaluateFlankCorridorPersistence(true, taskFlkA, taskFlkB, 50f, 100f, false, false, 48f, false, false, false, 70f) == VeteranAndTacticsPatches.FlankCorridorAction.ClearCorridor &&
                           VeteranAndTacticsPatches.EvaluateFlankCorridorPersistence(true, taskFlkA, taskFlkA, 101f, 100f, false, false, 48f, false, false, false, 70f) == VeteranAndTacticsPatches.FlankCorridorAction.ClearCorridor,
                        "11AI-C EvaluateFlankCorridorPersistence failed!");

                    // D (#26,#29,#33,#34,#35): Stale locks, Radio-Net counterattack reassessment, last-2 sticky, phase retirement, transport guard
                    Assert(CommandAndHqPolicy.ShouldReleaseStaleSectorCoverLocks(true, false, false) &&
                           !CommandAndHqPolicy.ShouldReleaseStaleSectorCoverLocks(true, true, false) &&
                           CommandAndHqPolicy.ShouldReleaseStaleSectorCoverLocks(false, false, true),
                        "11AI-D ShouldReleaseStaleSectorCoverLocks failed!");
                    Assert(CommandAndHqPolicy.EvaluateStagedCounterattackReassessment(true, false, 4, 4, false, 10f, 30f) &&
                           CommandAndHqPolicy.EvaluateStagedCounterattackReassessment(true, true, 2, 4, false, 10f, 30f) &&
                           !CommandAndHqPolicy.EvaluateStagedCounterattackReassessment(false, false, 0, 4, true, 10f, 30f) &&
                           CommandAndHqPolicy.EvaluateStagedCounterattackReassessment(false, true, 4, 4, false, 30.1f, 30f),
                        "11AI-D EvaluateStagedCounterattackReassessment Radio-Net gating failed!");
                    Assert(CommandAndHqPolicy.ShouldKeepLastTwoSquadsRoleSticky(2, true, 40f * 40f, 25f * 25f) &&
                           !CommandAndHqPolicy.ShouldKeepLastTwoSquadsRoleSticky(3, true, 40f * 40f, 25f * 25f) &&
                           !CommandAndHqPolicy.ShouldKeepLastTwoSquadsRoleSticky(2, true, 120f * 120f, 10f * 10f),
                        "11AI-D ShouldKeepLastTwoSquadsRoleSticky failed!");
                    IntPtr[] actPhaseTasks = new IntPtr[] { new IntPtr(10), new IntPtr(20) };
                    Assert(!CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(new IntPtr(10), actPhaseTasks, 2) &&
                           CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(new IntPtr(30), actPhaseTasks, 2),
                        "11AI-D IsTaskPtrRetiredFromPhase failed!");
                    Assert(CommandAndHqPolicy.IsSquadUnavailableForHqReinforcement(true, true, false, false, false, false) &&
                           CommandAndHqPolicy.IsSquadUnavailableForHqReinforcement(true, false, false, true, false, false) &&
                           !CommandAndHqPolicy.IsSquadUnavailableForHqReinforcement(true, false, false, false, false, false),
                        "11AI-D IsSquadUnavailableForHqReinforcement failed!");

                    // E (#14,#22): Emplacement role protection + 32m local unreachable shout
                    float multCrew = VehicleAndTurretPolicy.ComputeEmplacementRolePriorityMult(true, false, false, false, false, 3, 0, out bool rejCrew);
                    VehicleAndTurretPolicy.ComputeEmplacementRolePriorityMult(false, false, true, false, false, 5, 0, out bool rejMedic);
                    VehicleAndTurretPolicy.ComputeEmplacementRolePriorityMult(false, false, false, false, true, 4, 1, out bool rejLastAtMg);
                    float multAtOnAtGun = VehicleAndTurretPolicy.ComputeEmplacementRolePriorityMult(false, true, false, false, true, 5, 1, out bool rejAtOnAtGun);
                    VehicleAndTurretPolicy.ComputeEmplacementRolePriorityMult(false, false, false, false, false, 2, 0, out bool rejTinySq);
                    Assert(!rejCrew && multCrew < 0.5f && rejMedic && rejLastAtMg && !rejAtOnAtGun && multAtOnAtGun > 1.0f && rejTinySq,
                        "11AI-E ComputeEmplacementRolePriorityMult failed!");
                    IntPtr empPtrA = new IntPtr(501);
                    IntPtr empPtrB = new IntPtr(502);
                    Assert(VehicleAndTurretPolicy.ShouldSkipUnreachableEmplacementByLocalShout(empPtrA, 20f, 0f, 0f, 10f, empPtrA, 30f, 0f, 0f, 0f, IntPtr.Zero, 0f, 0f, 0f, 0f) &&
                           !VehicleAndTurretPolicy.ShouldSkipUnreachableEmplacementByLocalShout(empPtrA, 40f, 0f, 0f, 10f, empPtrA, 30f, 0f, 0f, 0f, IntPtr.Zero, 0f, 0f, 0f, 0f) &&
                           !VehicleAndTurretPolicy.ShouldSkipUnreachableEmplacementByLocalShout(empPtrA, 10f, 0f, 0f, 35f, empPtrA, 30f, 0f, 0f, 0f, IntPtr.Zero, 0f, 0f, 0f, 0f) &&
                           !VehicleAndTurretPolicy.ShouldSkipUnreachableEmplacementByLocalShout(empPtrB, 10f, 0f, 0f, 10f, empPtrA, 30f, 0f, 0f, 0f, IntPtr.Zero, 0f, 0f, 0f, 0f),
                        "11AI-E ShouldSkipUnreachableEmplacementByLocalShout failed!");

                    // F (#6,#39,#40): Close threat chaining, fast FF recovery, post-dismount shot timer clamp
                    Assert(CoverAndStancePolicy.EvaluateCloseThreatChainSwitch(true, 12f, 20f, 0.4f, true, false) &&
                           !CoverAndStancePolicy.EvaluateCloseThreatChainSwitch(true, 12f, 35f, 0.4f, true, false) &&
                           !CoverAndStancePolicy.EvaluateCloseThreatChainSwitch(true, 12f, 20f, 0.4f, false, false) &&
                           !CoverAndStancePolicy.EvaluateCloseThreatChainSwitch(true, 12f, 20f, 0.4f, true, true),
                        "11AI-F EvaluateCloseThreatChainSwitch failed!");
                    CoverAndStancePolicy.EvaluateFriendlyFireBlockRecovery(true, true, 100f, 100.3f, out bool ffBlk1, out float ffChk1, out float ffUntil1, out bool ffClr1);
                    CoverAndStancePolicy.EvaluateFriendlyFireBlockRecovery(true, false, 100.1f, ffUntil1, out bool ffBlk2, out float ffChk2, out float ffUntil2, out bool ffClr2);
                    Assert(ffBlk1 && !ffClr1 && MathF.Abs(ffChk1 - 100.10f) < 0.01f && !ffBlk2 && ffClr2 && ffUntil2 == 0f && ffChk2 > 100.2f,
                        "11AI-F EvaluateFriendlyFireBlockRecovery failed!");
                    Assert(CoverAndStancePolicy.EvaluatePostDismountShotTimerClamp(true, 50f, 40f, 52.0f, out float dismShot1) &&
                           MathF.Abs(dismShot1 - 50.15f) < 0.01f &&
                           !CoverAndStancePolicy.EvaluatePostDismountShotTimerClamp(true, 50f, 52.0f, 52.0f, out _),
                        "11AI-F EvaluatePostDismountShotTimerClamp failed!");

                    // G (#16,#17,#31): Knee-mortar follow-up danger-close, opportunistic AT grenade gate, aborted grenade re-eval
                    Assert(CombatAndSupportPolicy.EvaluateKneeMortarFollowUpSafety(22f, 40f) == KneeMortarFireSafety.TooCloseSelf &&
                           CombatAndSupportPolicy.EvaluateKneeMortarFollowUpSafety(35f, 14f) == KneeMortarFireSafety.TooCloseFriendly &&
                           CombatAndSupportPolicy.EvaluateKneeMortarFollowUpSafety(35f, 22f) == KneeMortarFireSafety.Safe,
                        "11AI-G EvaluateKneeMortarFollowUpSafety failed!");
                    Assert(!VehicleAndTurretPolicy.ShouldInterruptForOpportunisticAtGrenade(true, 16f, 24f, true, true, 9.5f, true, true, 20f, 19f) &&
                           VehicleAndTurretPolicy.ShouldInterruptForOpportunisticAtGrenade(true, 16f, 24f, true, true, 13.0f, true, true, 20f, 19f) &&
                           VehicleAndTurretPolicy.ShouldInterruptForOpportunisticAtGrenade(true, 16f, 24f, true, false, 999f, true, true, 20f, 19f),
                        "11AI-G ShouldInterruptForOpportunisticAtGrenade failed!");
                    Assert(CombatAndSupportPolicy.EvaluateAbortedGrenadeReeval(true, 10f, 14f, 10.5f, 0f, true, true) == GrenadeReevalDecision.WaitRetryCooldown &&
                           CombatAndSupportPolicy.EvaluateAbortedGrenadeReeval(true, 11f, 14f, 10.5f, 0f, true, true) == GrenadeReevalDecision.RetryThrowNow &&
                           CombatAndSupportPolicy.EvaluateAbortedGrenadeReeval(true, 11f, 14f, 10.5f, 10.6f, true, true) == GrenadeReevalDecision.ExpirePending &&
                           CombatAndSupportPolicy.EvaluateAbortedGrenadeReeval(true, 14.1f, 14f, 10.5f, 0f, true, true) == GrenadeReevalDecision.ExpirePending,
                        "11AI-G EvaluateAbortedGrenadeReeval failed!");

                    // Suite 11AJ: Community Follow-Ups — Ammo-First & Auto/SMG Scavenging + Situational-Only Bayonets
                    float sFriendSmg   = CombatAndSupportPolicy.ScoreScavengeWeaponDistanceMult(true,  false, false, true);
                    float sFriendSemi  = CombatAndSupportPolicy.ScoreScavengeWeaponDistanceMult(false, false, false, true);
                    float sFriendBolt  = CombatAndSupportPolicy.ScoreScavengeWeaponDistanceMult(false, true,  false, true);
                    float sEnemySmg    = CombatAndSupportPolicy.ScoreScavengeWeaponDistanceMult(true,  false, false, false);
                    float sEnemyBolt   = CombatAndSupportPolicy.ScoreScavengeWeaponDistanceMult(false, true,  false, false);
                    Assert(sFriendSmg < sFriendSemi && sFriendSemi < sFriendBolt &&
                           sEnemySmg < sEnemyBolt && sFriendSemi < sEnemyBolt &&
                           (100f * sFriendSmg) < (25f * sEnemyBolt),
                        "11AJ-A Weapon tier & own-faction scavenging score ordering failed!");

                    Assert(!CombatAndSupportPolicy.ShouldAllowDryPrimaryFallbackWeaponPickup(true, false, true, true) &&
                           !CombatAndSupportPolicy.ShouldAllowDryPrimaryFallbackWeaponPickup(false, false, false, true) &&
                           CombatAndSupportPolicy.ShouldAllowDryPrimaryFallbackWeaponPickup(true, false, false, false) &&
                           !CombatAndSupportPolicy.ShouldAllowDryPrimaryFallbackWeaponPickup(true, true, false, false) &&
                           CombatAndSupportPolicy.ShouldAllowDryPrimaryFallbackWeaponPickup(true, true, false, true),
                        "11AJ-B ShouldAllowDryPrimaryFallbackWeaponPickup failed!");

                    Assert(!CombatAndSupportPolicy.ShouldBlockOptionalWeaponSwapForAmmoOrEnemyGear(true, false, true, false) &&
                           CombatAndSupportPolicy.ShouldBlockOptionalWeaponSwapForAmmoOrEnemyGear(true, true, false, true) &&
                           CombatAndSupportPolicy.ShouldBlockOptionalWeaponSwapForAmmoOrEnemyGear(false, true, false, false) &&
                           !CombatAndSupportPolicy.ShouldBlockOptionalWeaponSwapForAmmoOrEnemyGear(false, true, false, true),
                        "11AJ-B ShouldBlockOptionalWeaponSwapForAmmoOrEnemyGear failed!");

                    Assert(CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, false, 0f, false, false, false, false, 100f, 0f) == SituationalBayonetAction.None &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 45f, false, false, false, false, 100f, 0f) == SituationalBayonetAction.None &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(true, true, 60f, false, false, false, false, 100f, 0f) == SituationalBayonetAction.Mount &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 10f, false, false, false, false, 100f, 0f) == SituationalBayonetAction.Mount &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, false, 0f, true, false, false, false, 100f, 0f) == SituationalBayonetAction.Mount &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 18f, false, true, false, false, 100f, 0f) == SituationalBayonetAction.Mount &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, false, 0f, false, false, false, true, 105f, 114f) == SituationalBayonetAction.None &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 20f, false, false, false, true, 120f, 114f) == SituationalBayonetAction.None &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 30f, false, false, false, true, 120f, 114f) == SituationalBayonetAction.Stow &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, false, 0f, false, false, false, true, 120f, 114f) == SituationalBayonetAction.Stow &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 30f, false, false, false, true, 120f, 114f, mountedByMod: false) == SituationalBayonetAction.None &&
                           CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, false, 0f, false, false, false, true, 120f, 114f, mountedByMod: false) == SituationalBayonetAction.None,
                        "11AJ-C EvaluateSituationalBayonetState mount/hold/stow/preserve-premounted state machine failed!");

                    // D: Scaled IMGUI rotation under GUI.matrix = S(uiScale) + BeginClip (1080p / 1440p / 4K off-map drift fix)
                    float[] rotScales = new float[] { 1.0f, 1.3333334f, 2.0f };
                    float[] rotAngles = new float[] { 90.0f, 37.0f };
                    float px = 937.0f + 392.0f;
                    float py = 89.0f + 467.0f;
                    float armLen = 40.0f;
                    for (int si = 0; si < rotScales.Length; si++)
                    {
                        float s = rotScales[si];
                        for (int ai = 0; ai < rotAngles.Length; ai++)
                        {
                            float ang = rotAngles[ai];
                            CommandAndHqPolicy.ComputeScaledGuiRotationParams(s, 0f, 0f, px, py, ang, out float tx, out float ty);
                            double rad = ang * (Math.PI / 180.0);
                            double c = Math.Cos(rad);
                            double sn = Math.Sin(rad);

                            double pivOutX = s * (c * px - sn * py) + tx;
                            double pivOutY = s * (sn * px + c * py) + ty;
                            Assert(Math.Abs(pivOutX - s * px) < 0.01 && Math.Abs(pivOutY - s * py) < 0.01,
                                $"11AJ-D Scaled GUI rotation pivot drifted at scale={s}, ang={ang}: ({pivOutX},{pivOutY}) vs ({s * px},{s * py})");

                            double qx = px + armLen;
                            double qy = py;
                            double endOutX = s * (c * qx - sn * qy) + tx;
                            double endOutY = s * (sn * qx + c * qy) + ty;
                            double expEndX = s * (px + armLen * c);
                            double expEndY = s * (py + armLen * sn);
                            Assert(Math.Abs(endOutX - expEndX) < 0.01 && Math.Abs(endOutY - expEndY) < 0.01,
                                $"11AJ-D Scaled GUI rotation endpoint drifted at scale={s}, ang={ang}: ({endOutX},{endOutY}) vs ({expEndX},{expEndY})");
                        }
                    }

                    // E: Friendly Gunfire Bearing Glance (player + nearby infantry -> direction-only StationaryWatch cue)
                    Assert(!VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(false, false, true, false, true, 0.5f, 0f, 100f, 10, 0, out _, out _) &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, true, true, false, true, 0.5f, 0f, 100f, 10, 0, out _, out _),
                        "11AJ-E Friendly gunfire glance feature/active-contact gate failed!");

                    Assert(VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, false, true, 1.0f, 1.0f, 18.0f * 18.0f, 74, 9, out float pPlayerSq, out float jClamped) &&
                           Math.Abs(jClamped - 7.0f) < 0.001f &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, false, true, 1.0f, 1.0f, 18.5f * 18.5f, 10, 0, out _, out _) &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, false, true, 1.0f, 1.0f, 100f, 75, 0, out _, out _),
                        "11AJ-E Player same-squad 18m radius / 75% hash / jitter clamp failed!");

                    Assert(VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, false, false, false, 1.0f, 1.0f, 14.0f * 14.0f, 49, -12, out float pAiNeighbor, out float jMinClamped) &&
                           Math.Abs(jMinClamped - (-7.0f)) < 0.001f &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, false, false, false, 1.0f, 1.0f, 14.5f * 14.5f, 10, 0, out _, out _) &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, false, false, false, 1.0f, 1.0f, 100f, 50, 0, out _, out _) &&
                           pPlayerSq > 0f && pAiNeighbor > 0f,
                        "11AJ-E AI/neighbor 14m radius / 50% hash / negative jitter clamp failed!");

                    Assert(VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, false, true, 0.5f, 0f, 100f, 10, 0, out float pSameDistPlayer, out _) &&
                           VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, false, false, false, 0.5f, 0f, 100f, 10, 0, out float pSameDistAi, out _) &&
                           pSameDistPlayer < pSameDistAi,
                        "11AJ-E Player same-squad priority should outrank cross-squad AI at equal distance!");

                    Assert(VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, true, true, 1.0f, 0f, 100f, 10, 0, out _, out _) &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, true, false, 1.0f, 0f, 100f, 10, 0, out _, out _) &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, false, true, 3.1f, 0f, 100f, 10, 0, out _, out _) &&
                           !VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(true, false, true, false, true, 1.0f, 5.0f, 100f, 10, 0, out _, out _),
                        "11AJ-E Disguised squad-only / 3.0s expiry / 4.5m vertical separation failed!");

                    // F: Strict Player M-Map Radio Link Modes & Cut-Off AI Squad Filtering
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, false, false, false, false, false) == PlayerHqMapLinkMode.Spectator &&
                           CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(false, true, false, false, false, false) == PlayerHqMapLinkMode.Linked &&
                           CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, true, false, false, false) == PlayerHqMapLinkMode.RunnerNet &&
                           CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, false, false, false, false) == PlayerHqMapLinkMode.NoSignal &&
                           CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, false, true, false, false) == PlayerHqMapLinkMode.Linked &&
                           CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, false, false, true, false) == PlayerHqMapLinkMode.Linked &&
                           CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, false, false, false, true) == PlayerHqMapLinkMode.Relayed,
                        "11AJ-F EvaluatePlayerHqMapLinkMode state resolution failed!");

                    Assert(!CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(true, false, false, false) &&
                           CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(true, false, false, true) &&
                           CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(true, false, true, false) &&
                           CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(true, true, false, false) &&
                           CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(false, false, false, false),
                        "11AJ-F ShouldIncludeSquadInHqMapSnapshot cut-off filtering failed!");

                    // G: BloodWorks v2.0.0 Smoke Queue Sorting & AI Medic Syringe Approach Anti-Stuck
                    Assert(CombatAndSupportPolicy.SelectBloodMaterialTargetQueue("bloodpool_waw", "Universal Render Pipeline/Particles/Simple Lit", false) == 2910 &&
                           CombatAndSupportPolicy.SelectBloodMaterialTargetQueue("BloodSprayPatch", "ER2/BloodSprayPatch", false) == 2910 &&
                           CombatAndSupportPolicy.SelectBloodMaterialTargetQueue("Blood2_Right_Decal_Decal", "KriptoFX/BFX/BFX_Decal", false) == 2910 &&
                           CombatAndSupportPolicy.SelectBloodMaterialTargetQueue("AnyMat", "Universal Render Pipeline/Particles/Unlit", true) == 2910 &&
                           CombatAndSupportPolicy.SelectBloodMaterialTargetQueue("Front Squib", "Universal Render Pipeline/Particles/Simple Lit", false) == 2950 &&
                           CombatAndSupportPolicy.SelectBloodMaterialTargetQueue("LimbBurstSquib1", "Universal Render Pipeline/Particles/Unlit", false) == 2950,
                        "11AJ-G SelectBloodMaterialTargetQueue sorting tier assignment failed!");

                    Assert(!CombatAndSupportPolicy.ShouldAbortStalledMedicApproach(true, 30.0f, 10.0f, 100.0f) &&
                           CombatAndSupportPolicy.ShouldAbortStalledMedicApproach(false, 24.5f, 1.0f, 1.0f) &&
                           CombatAndSupportPolicy.ShouldAbortStalledMedicApproach(false, 18.5f, 0.0f, 40.0f) &&
                           !CombatAndSupportPolicy.ShouldAbortStalledMedicApproach(false, 10.0f, 2.0f, 9.0f) &&
                           CombatAndSupportPolicy.ShouldAbortStalledMedicApproach(false, 8.0f, 6.2f, 9.0f),
                        "11AJ-G ShouldAbortStalledMedicApproach timeout matrix failed!");

                    Assert(CombatAndSupportPolicy.EvaluateMedicApproachDecision(false, 1.0f, 1.0f, 0.1f, 0.1f, 1.0f, false, false) == MedicApproachDecision.AbortStalledOrNoSyringe &&
                           CombatAndSupportPolicy.EvaluateMedicApproachDecision(true, 1.6f, 1.6f, 0.2f, 0.2f, 2.0f, false, false) == MedicApproachDecision.TriggerSyringe &&
                           CombatAndSupportPolicy.EvaluateMedicApproachDecision(true, 1.6f, 1.6f, 0.2f, 1.0f, 2.0f, false, true) == MedicApproachDecision.WaitForReload &&
                           CombatAndSupportPolicy.EvaluateMedicApproachDecision(true, 1.6f, 1.6f, 0.2f, 3.2f, 4.0f, false, true) == MedicApproachDecision.TriggerSyringe &&
                           CombatAndSupportPolicy.EvaluateMedicApproachDecision(true, 4.0f, 4.0f, 0.2f, 1.0f, 3.0f, true, false) == MedicApproachDecision.PathfindApproach &&
                           CombatAndSupportPolicy.EvaluateMedicApproachDecision(true, 4.8f, 4.8f, 0.2f, 0.3f, 2.0f, false, false) == MedicApproachDecision.DirectMicroStep &&
                           CombatAndSupportPolicy.EvaluateMedicApproachDecision(true, 9.0f, 9.0f, 0.2f, 0.0f, 2.0f, false, false) == MedicApproachDecision.PathfindApproach,
                        "11AJ-G EvaluateMedicApproachDecision obstacle/reload/range dispatch failed!");

                    // H: #47 Lights-Out Death (< 1s vanish guard & obituary retention)
                    Assert(DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(false, false, false) &&
                           !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(true, false, false) &&
                           !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(false, true, false) &&
                           !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(false, false, true) &&
                           !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(true, true, false) &&
                           !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(true, false, true) &&
                           !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(false, true, true) &&
                           !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(true, true, true),
                        "11AJ-H ShouldSuppressLightsOutHideOnSetPlayer truth table failed!");

                    Assert(!DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(false, false, 5.0f, true, false, false) &&
                           !DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, true, 5.0f, true, false, false) &&
                           !DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 0.6f, false, false, false) &&
                           DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 0.6f, true, false, false) &&
                           DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 0.6f, false, true, false) &&
                           DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 0.6f, false, false, true) &&
                           DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 2.8f, false, false, false),
                        "11AJ-H ShouldDismissDeathPanelForLightsOutEnd premature <1s vs valid transition failed!");

                    // I: #46 Instant Action eligibility, non-repeating random pick & tail ordering
                    Assert(CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "normandy", "Normandy") &&
                           !CommandAndHqPolicy.IsEligibleInstantActionCampaign(false, true, "workshop_camp", "[Workshop] Foo") &&
                           !CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, false, "unowned_dlc", "Tunisia") &&
                           !CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "conquest_gamemodes", "Operations") &&
                           !CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "aberdeen_training", "Aberdeen") &&
                           !CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "other", "Dynamic Operation Europe") &&
                           !CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "other", "Basic Training") &&
                           !CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "other", "Shooting Range"),
                        "11AJ-I IsEligibleInstantActionCampaign filtering failed!");

                    Assert(CommandAndHqPolicy.IsEligibleInstantActionBattle("Anzio_1", true) &&
                           !CommandAndHqPolicy.IsEligibleInstantActionBattle("Anzio_1", false) &&
                           !CommandAndHqPolicy.IsEligibleInstantActionBattle("", true) &&
                           !CommandAndHqPolicy.IsEligibleInstantActionBattle("VirtualTraining_Infantry", true) &&
                           !CommandAndHqPolicy.IsEligibleInstantActionBattle("VirtualShootingRange_Allies", true),
                        "11AJ-I IsEligibleInstantActionBattle filtering failed!");

                    Assert(CommandAndHqPolicy.SelectInstantActionCandidate(0, -1, 5) == -1 &&
                           CommandAndHqPolicy.SelectInstantActionCandidate(1, 0, 5) == 0,
                        "11AJ-I SelectInstantActionCandidate edge-case count failed!");

                    for (int roll = -3; roll < 15; roll++)
                    {
                        int picked = CommandAndHqPolicy.SelectInstantActionCandidate(5, 2, roll);
                        Assert(picked >= 0 && picked < 5 && picked != 2,
                            $"11AJ-I SelectInstantActionCandidate picked invalid or active index {picked} for roll={roll}!");
                    }

                    // Verify remaining-campaign tail order preservation from chosen sorted index
                    var sortedCamp = new string[] { "M1", "M2", "M3", "M4", "M5" };
                    int startMission = CommandAndHqPolicy.SelectInstantActionCandidate(sortedCamp.Length, 1, 2);
                    var tail = new System.Collections.Generic.List<string>();
                    for (int k = startMission; k < sortedCamp.Length; k++)
                        tail.Add(sortedCamp[k]);
                    Assert(startMission >= 0 && startMission < sortedCamp.Length &&
                           tail.Count == (sortedCamp.Length - startMission) &&
                           tail[0] == sortedCamp[startMission] &&
                           tail[tail.Count - 1] == "M5",
                        "11AJ-I Remaining-campaign tail ordering failed!");

                    // ===== v1.1.9 Workstream Verification Suite (11AK) =====
                    // 11AK-A: Bolt-work reload duck, semi-auto recoil follow-up & calm-cover RecoverLife item (#54, #57, #58)
                    Assert(CoverAndStancePolicy.ShouldDuckCoverForReload(true, false) &&
                           CoverAndStancePolicy.ShouldDuckCoverForReload(false, true) &&
                           !CoverAndStancePolicy.ShouldDuckCoverForReload(false, false),
                        "11AK-A ShouldDuckCoverForReload must only duck for non-bolt reload or empty magazine!");

                    Assert(CoverAndStancePolicy.ShouldAllowSemiAutoFollowUpShot(false, false, false, false, true, false, false, 4.0f, 12.0f, 65.0f, 0, out float saDelay) &&
                           saDelay >= 0.42f && saDelay <= 0.58f &&
                           !CoverAndStancePolicy.ShouldAllowSemiAutoFollowUpShot(true, false, false, false, true, false, false, 4.0f, 12.0f, 65.0f, 0, out _) &&
                           !CoverAndStancePolicy.ShouldAllowSemiAutoFollowUpShot(false, true, false, false, true, false, false, 4.0f, 12.0f, 65.0f, 0, out _) &&
                           !CoverAndStancePolicy.ShouldAllowSemiAutoFollowUpShot(false, false, true, false, true, false, false, 4.0f, 12.0f, 65.0f, 0, out _) &&
                           !CoverAndStancePolicy.ShouldAllowSemiAutoFollowUpShot(false, false, false, false, true, false, false, 4.0f, 40.0f, 65.0f, 0, out _) &&
                           !CoverAndStancePolicy.ShouldAllowSemiAutoFollowUpShot(false, false, false, false, true, false, false, 4.0f, 12.0f, 65.0f, 1, out _),
                        "11AK-A Semi-auto follow-up shot must allow 1 recoil-gated follow-up on semi-auto rifles under low suppression only!");

                    Assert(CombatAndSupportPolicy.ShouldUseOwnedRecoverLifeInCalmCover(45, false, false, false, false, true, 2.0f, 50f, 40f) &&
                           !CombatAndSupportPolicy.ShouldUseOwnedRecoverLifeInCalmCover(85, false, false, false, false, true, 2.0f, 50f, 40f) &&
                           !CombatAndSupportPolicy.ShouldUseOwnedRecoverLifeInCalmCover(45, true, false, false, false, true, 2.0f, 50f, 40f) &&
                           !CombatAndSupportPolicy.ShouldUseOwnedRecoverLifeInCalmCover(45, false, false, false, true, true, 2.0f, 50f, 40f) &&
                           !CombatAndSupportPolicy.ShouldUseOwnedRecoverLifeInCalmCover(45, false, false, false, false, false, 2.0f, 50f, 40f) &&
                           !CombatAndSupportPolicy.ShouldUseOwnedRecoverLifeInCalmCover(45, false, false, false, false, true, 12.0f, 50f, 40f),
                        "11AK-A ShouldUseOwnedRecoverLifeInCalmCover must gate backpack heal on injured calm sheltered lull!");

                    // 11AK-C: Blast shielding, grenade route safety, shelling commitment & outdoor defender shift (#36, #65, #64, #48)
                    int rawSupp = VisionAcousticsPolicy.ComputeBlastSuppressionAmount(28, 4.0f, 5.0f, false);
                    int wallSupp = VisionAcousticsPolicy.ComputeBlastSuppressionAmount(28, 4.0f, 5.0f, true);
                    int fireballSupp = VisionAcousticsPolicy.ComputeBlastSuppressionAmount(28, 1.2f, 5.0f, true);
                    Assert(rawSupp == 28 && wallSupp < rawSupp && wallSupp >= 4 && fireballSupp == 28,
                        $"11AK-C ComputeBlastSuppressionAmount unexpected (raw={rawSupp}, wall={wallSupp}, fireball={fireballSupp})!");

                    Assert(CombatAndSupportPolicy.ScoreGrenadeEscapeCandidate(false, true, 100f, 0, false) < -1000f &&
                           CombatAndSupportPolicy.ScoreGrenadeEscapeCandidate(true, false, 36f, 0, false) > CombatAndSupportPolicy.ScoreGrenadeEscapeCandidate(false, true, 100f, 0, false) &&
                           CombatAndSupportPolicy.ScoreGrenadeEscapeCandidate(true, true, 49f, 1, true) > CombatAndSupportPolicy.ScoreGrenadeEscapeCandidate(true, false, 49f, 1, false),
                        "11AK-C ScoreGrenadeEscapeCandidate must reject blocked paths despite wall shielding!");

                    Assert(CombatAndSupportPolicy.EvaluateShellingEscapeCommitment(true, true, 102f, 109f, 3.0f, 0.5f) == ShellingEscapeStatus.KeepCommitted &&
                           CombatAndSupportPolicy.EvaluateShellingEscapeCommitment(true, true, 105f, 109f, 0.4f, 3.0f) == ShellingEscapeStatus.PickNewExit &&
                           CombatAndSupportPolicy.EvaluateShellingEscapeCommitment(true, false, 110f, 109f, 12.0f, 0.0f) == ShellingEscapeStatus.EscapeComplete,
                        "11AK-C EvaluateShellingEscapeCommitment must commit until escaped or stalled >2.5s!");

                    Assert(!CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, true, 5, true) &&
                           !CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, false, 1, true) &&
                           CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, false, 2, true),
                        "11AK-C Strict YM #48: indoor roofed defenders hunker; exposed outdoor defenders shift after >=2 repeated hits!");

                    // 11AK-D: Amphibious shore hold, Radio-Net-gated armor early unload & SL/Radioman halftrack seat swap (#53, #19, #46)
                    Assert(VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(false, false, true, false) &&
                           !VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(false, false, false, false) &&
                           !VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(false, false, true, true) &&
                           !VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(true, false, true, false),
                        "11AK-D Amphibious transport must stay aboard while afloat unless forced or hull doomed!");

                    Assert(VehicleAndTurretPolicy.ShouldTransportEarlyUnloadForArmor(true, true, false, true, true, 95f, 0f) &&
                           !VehicleAndTurretPolicy.ShouldTransportEarlyUnloadForArmor(true, true, false, false, true, 95f, 0f) &&
                           !VehicleAndTurretPolicy.ShouldTransportEarlyUnloadForArmor(true, true, true, true, true, 95f, 0f) &&
                           VehicleAndTurretPolicy.ShouldTransportEarlyUnloadForArmor(true, true, false, false, false, 999f, 12f),
                        "11AK-D Early armor unload must gate remote armor intel behind Radio Net (unless direct damage)!");

                    Assert(VehicleAndTurretPolicy.ShouldSwapPriorityRoleBeforeTransportUnload(true, true) &&
                           !VehicleAndTurretPolicy.ShouldSwapPriorityRoleBeforeTransportUnload(true, false) &&
                           !VehicleAndTurretPolicy.ShouldSwapPriorityRoleBeforeTransportUnload(false, true),
                        "11AK-D Transport role swap must only pair SL/Radioman with eligible rifleman passenger!");

                    // 11AK-E: Armor repair combat lull, empty-toolbox running-tank retention, partial remount & retreat task lock (#59, #66, #47, #60)
                    Assert(VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(false, false, 3.0f, false, false) &&
                           !VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(false, false, 6.0f, false, false) &&
                           !VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(false, false, 2.0f, false, true) &&
                           !VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(true, false, 1.0f, true, false),
                        "11AK-E AI armor repair must wait 5.5s combat lull unless sheltered/burning/player-ordered!");

                    Assert(!ArmorFacingAndBailoutPolicy.ShouldAllowEmptyToolboxVehicleAbandon(false, false, true, true, true) &&
                           ArmorFacingAndBailoutPolicy.ShouldAllowEmptyToolboxVehicleAbandon(false, false, true, true, false) &&
                           ArmorFacingAndBailoutPolicy.ShouldAllowEmptyToolboxVehicleAbandon(true, false, true, true, true) &&
                           ArmorFacingAndBailoutPolicy.ShouldAllowEmptyToolboxVehicleAbandon(false, false, true, false, true),
                        "11AK-E Operational driving/armed tank with 0 repair kits must not abandon!");

                    Assert(VehicleAndTurretPolicy.ShouldFootCrewmanRemountPartialTank(true, false, false, true, true, true, false, true, false) &&
                           !VehicleAndTurretPolicy.ShouldFootCrewmanRemountPartialTank(true, false, false, true, false, true, false, true, false) &&
                           !VehicleAndTurretPolicy.ShouldFootCrewmanRemountPartialTank(true, false, false, true, true, true, false, true, true),
                        "11AK-E Partial tank remount must reboard idle foot crewmen without stealing active repair/medic tasks!");

                    Assert(CommandAndHqPolicy.ShouldAllowMacroTaskAssignment(false) &&
                           !CommandAndHqPolicy.ShouldAllowMacroTaskAssignment(true),
                        "11AK-E MacroObjectiveDirector must never overwrite retreating squad's MissionTaskRetreat!");

                    // 11AK-F: Range-gated AT switching & 3-6s local-only doorway/MG/bearing memory (#20, #7, #8, #21)
                    var atWaitCloseInf = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: true, dist: 58.0f,
                        g0IsAt: false, g0HasAmmo: true, g0DamageRange: 90f,
                        stowedAtSlot: 1, stowedAtDamageRange: 50f,
                        stowedNonAtSlot: -1, stowedNonAtDamageRange: 0f,
                        hasCloseInfantryThreat: true, closeInfantryDist: 12.0f);
                    var atEngageCloseArmor = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget: true, targetIsArmoredVehicle: true, dist: 28.0f,
                        g0IsAt: false, g0HasAmmo: true, g0DamageRange: 90f,
                        stowedAtSlot: 1, stowedAtDamageRange: 50f,
                        stowedNonAtSlot: -1, stowedNonAtDamageRange: 0f,
                        hasCloseInfantryThreat: true, closeInfantryDist: 12.0f);
                    Assert(atWaitCloseInf.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize &&
                           atEngageCloseArmor.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize,
                        "11AK-F Distant armor with <=18m infantry threat must keep primary firearm until armor enters optimal AT range!");

                    Assert(VisionAcousticsPolicy.ComputeLastKnownSuppressionWindowSeconds(true, false, 40, false) > 3.5f &&
                           VisionAcousticsPolicy.ComputeLastKnownSuppressionWindowSeconds(false, true, 5, false) < 2.0f &&
                           VisionAcousticsPolicy.ComputeLastKnownSuppressionWindowSeconds(true, false, 2, false) == 0f,
                        "11AK-F Stationary MG last-known suppression window must extend (3.5-5.5s) while respecting ammo gate!");

                    Assert(VisionAcousticsPolicy.ShouldShareLastSeenDoorwayCallout(true, true, false, 20f, 10f, 0.8f, true, 225f) &&
                           !VisionAcousticsPolicy.ShouldShareLastSeenDoorwayCallout(false, true, false, 20f, 10f, 0.8f, true, 225f) &&
                           !VisionAcousticsPolicy.ShouldShareLastSeenDoorwayCallout(true, true, false, 20f, 10f, 3.0f, true, 225f),
                        "11AK-F Defender last-seen doorway callout must trigger in 0.25-1.8s age window on defending squads only!");

                    Assert(VisionAcousticsPolicy.ShouldUseUnseenIncomingBearingOnly(14.0f, 10.0f, 18.0f, false, out bool ufExpFalse) && !ufExpFalse &&
                           !VisionAcousticsPolicy.ShouldUseUnseenIncomingBearingOnly(16.5f, 10.0f, 18.0f, false, out bool ufExpTrue) && ufExpTrue &&
                           !VisionAcousticsPolicy.ShouldUseUnseenIncomingBearingOnly(12.0f, 10.0f, 18.0f, true, out _),
                        "11AK-F Unseen incoming fire bearing must decay after 5.5s when attacker stays unseen!");

                    // 11AK-G & H: Player HoldFire protection, flank waypoint continuity, midfield hold release & CQB/HVT priorities (#56, #50, #62, #1, #2)
                    Assert(CombatAndSupportPolicy.ShouldBlockAutoHoldFireCancel(true, false, true, false, false, true, true, false, false, false) &&
                           !CombatAndSupportPolicy.ShouldBlockAutoHoldFireCancel(true, false, true, false, true, true, true, false, false, false) &&
                           !CombatAndSupportPolicy.ShouldBlockAutoHoldFireCancel(true, false, true, false, false, true, true, true, false, false) &&
                           !CombatAndSupportPolicy.ShouldBlockAutoHoldFireCancel(true, false, true, false, false, true, true, false, true, false) &&
                           !CombatAndSupportPolicy.ShouldBlockAutoHoldFireCancel(true, false, true, false, false, true, true, false, false, true),
                        "11AK-G Player HoldFire must survive distant sightings while yielding to explicit Fire-At-Will, spotted/bleeding, or <12m compromise!");

                    Assert(CoverAndStancePolicy.ShouldPreserveFlankWaypointDestination(true, true, false, 25f, false) &&
                           !CoverAndStancePolicy.ShouldPreserveFlankWaypointDestination(true, true, false, 7.5f, false) &&
                           !CoverAndStancePolicy.ShouldPreserveFlankWaypointDestination(true, true, true, 25f, false),
                        "11AK-G Flank DestinationWaypoint must stay protected until within 9m or coverReached!");

                    Assert(CombatAndSupportPolicy.ShouldReleaseStaleMidfieldHoldOrder(true, false, false, true, false, true, false, true, 65f) &&
                           !CombatAndSupportPolicy.ShouldReleaseStaleMidfieldHoldOrder(true, true, false, true, false, true, false, true, 65f) &&
                           !CombatAndSupportPolicy.ShouldReleaseStaleMidfieldHoldOrder(true, false, false, true, true, true, false, true, 65f),
                        "11AK-G Midfield Order.defend must advance back to objective once threat & hold directive clear!");

                    Assert(!CoverAndStancePolicy.ShouldAllowHvtTargetCandidate(25f, 40f, false) &&
                           CoverAndStancePolicy.ShouldAllowHvtTargetCandidate(50f, 65f, false) &&
                           !CoverAndStancePolicy.ShouldAllowHvtTargetCandidate(50f, 75f, false) &&
                           CoverAndStancePolicy.ShouldAllowHvtTargetCandidate(50f, 80f, true) &&
                           !CoverAndStancePolicy.ShouldKeepCommittedTarget(45f, 16f, 5f, 60f, true) &&
                           CoverAndStancePolicy.ShouldAllowUnderFireAttackerSwitch(20f, 25f) &&
                           !CoverAndStancePolicy.ShouldAllowUnderFireAttackerSwitch(20f, 45f),
                        "11AK-H HVT <=30m floor, +20m/+35m cap, <=18m CQB hysteresis override & UnderFire distance guard failed!");

                    // 11AK-I: Artillery cooldown/safety/segment-advance gates & Debug Hotkey toggle (#4, #3)
                    Assert(CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(true, true, 50f, 45f, 75f, true, false) &&
                           CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(false, false, 50f, 45f, 75f, true, false) &&
                           !CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(false, true, 80f, 40f, 75f, false, true) &&
                           !CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(false, true, 150f, 40f, 75f, true, true) &&
                           !CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(false, true, 150f, 40f, 75f, false, false) &&
                           CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(false, true, 150f, 40f, 75f, false, true) &&
                           !VehicleAndTurretPolicy.CanIndirectArtilleryEngageClusterWithoutRadio(true, false) &&
                           VehicleAndTurretPolicy.CanIndirectArtilleryEngageClusterWithoutRadio(true, true) &&
                           VehicleAndTurretPolicy.CanIndirectArtilleryEngageClusterWithoutRadio(false, false),
                        "11AK-I Explosive AI artillery gate & Mageret non-radio indirect targeting block must enforce cooldown, danger-close, and high-value target while leaving direct self-defense, direct-fire HE, player & smoke untouched!");

                    Assert(CommandAndHqPolicy.ShouldRetainFriendlyBarrageZone(55f, 50f, false, 8.0f) &&
                           !CommandAndHqPolicy.ShouldRetainFriendlyBarrageZone(59f, 50f, false, 8.0f) &&
                           CommandAndHqPolicy.DoesAdvanceSegmentIntersectBarrage(0f, 0f, 0f, 0f, 100f, 15f, 0f, 40f, 52f, 65f) &&
                           !CommandAndHqPolicy.DoesAdvanceSegmentIntersectBarrage(0f, 0f, 0f, 0f, -60f, 0f, 0f, 80f, 52f, 65f),
                        "11AK-I Friendly barrage +8s splash-down retention and 65m advance-segment intersection failed!");

                    CommandAndHqPolicy.ComputeProjectedArtilleryTarget(0f, 0f, 0f, 0f, 0f, 50f, out _, out _, out float projArtyZ);
                    Assert(projArtyZ > 135f &&
                           VisionPatches.ShouldAllowDebugHotkey(KeyCode.F8, true) &&
                           !VisionPatches.ShouldAllowDebugHotkey(KeyCode.F8, false) &&
                           !VisionPatches.ShouldAllowDebugHotkey(KeyCode.F9, false) &&
                           !VisionPatches.ShouldAllowDebugHotkey(KeyCode.F10, false) &&
                           VisionPatches.ShouldAllowDebugHotkey(KeyCode.F5, false) &&
                           VisionPatches.ShouldAllowDebugHotkey(KeyCode.F6, false) &&
                           VisionPatches.ShouldAllowDebugHotkey(KeyCode.F7, false) &&
                           VisionPatches.ShouldAllowDebugHotkey(KeyCode.F, false),
                        "11AK-I Artillery projection & EnableDebugHotkeys F8/F9/F10 gating (preserving F5/F6/F7/F) failed!");

                    // 11AK-J: Player-SL HQ order cadence & overwrite protection, Iwo Jima theater readiness & Zombie stall recovery
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               100f, false, PendingHqOrderKind.None, false, false,
                               PendingHqOrderKind.ObjectiveTask, false, 0f, 0f, 0f) ==
                           PlayerHqOrderPostDecision.AllowNew,
                        "11AK-J Fresh player HQ order should be allowed!");
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               105f, true, PendingHqOrderKind.TacticalFlank, false, true,
                               PendingHqOrderKind.TacticalFlank, false, 140f, 120f, 0f) ==
                           PlayerHqOrderPostDecision.RefreshSameTarget,
                        "11AK-J Same-target pending flank must refresh silently!");
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               105f, true, PendingHqOrderKind.ObjectiveTask, false, false,
                               PendingHqOrderKind.TacticalFlank, false, 140f, 120f, 0f) ==
                           PlayerHqOrderPostDecision.SuppressActiveOrder,
                        "11AK-J Distinct TacticalFlank must not overwrite active pending ObjectiveTask!");
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               110f, true, PendingHqOrderKind.TacticalFlank, false, false,
                               PendingHqOrderKind.ObjectiveTask, true, 140f, 120f, 0f) ==
                           PlayerHqOrderPostDecision.SuppressActiveOrder,
                        "11AK-J UrgentDefend must respect 20s urgent floor when preempting!");
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               125f, true, PendingHqOrderKind.TacticalFlank, false, false,
                               PendingHqOrderKind.ObjectiveTask, true, 140f, 120f, 0f) ==
                           PlayerHqOrderPostDecision.AllowNew,
                        "11AK-J UrgentDefend may preempt non-urgent pending order once past 20s urgent floor!");
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               125f, true, PendingHqOrderKind.ObjectiveTask, true, false,
                               PendingHqOrderKind.ObjectiveTask, true, 140f, 120f, 0f) ==
                           PlayerHqOrderPostDecision.SuppressActiveOrder,
                        "11AK-J Active UrgentDefend must not be clobbered by another UrgentDefend!");
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               130f, false, PendingHqOrderKind.None, false, false,
                               PendingHqOrderKind.TacticalFlank, false, 150f, 120f, 0f) ==
                           PlayerHqOrderPostDecision.SuppressCooldown,
                        "11AK-J Non-urgent HQ order must respect cooldown window!");
                    Assert(CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                               155f, false, PendingHqOrderKind.None, false, false,
                               PendingHqOrderKind.ObjectiveTask, false, 150f, 120f, 175f) ==
                           PlayerHqOrderPostDecision.SuppressCommitted,
                        "11AK-J Objective suggestion must respect squad task commitment window!");

                    var iwoBeachAtmo = CommandAndHqPolicy.ResolveBattleAtmosphere(
                        "customterrain",
                        "blackest sands sp_me_iwo jima_a2jem0bj",
                        "UnitedStates_allies",
                        "Japan_axis",
                        string.Empty,
                        string.Empty,
                        1945,
                        false,
                        true,
                        false,
                        false,
                        false);
                    var iwoSuribachiAtmo = CommandAndHqPolicy.ResolveBattleAtmosphere(
                        "customterrain",
                        "suribachi fortress sp_me_iwo jima_u6o3rxm4",
                        "UnitedStates_allies",
                        "Japan_axis",
                        string.Empty,
                        string.Empty,
                        1945,
                        false,
                        false,
                        false,
                        false,
                        true);
                    var iwoMeatGrinderAtmo = CommandAndHqPolicy.ResolveBattleAtmosphere(
                        "customterrain",
                        "the meat grinder sp_me_iwo jima_r5o1rb45",
                        "UnitedStates_allies",
                        "Japan_axis",
                        string.Empty,
                        string.Empty,
                        1945,
                        false,
                        false,
                        false,
                        false,
                        false);
                    Assert(iwoBeachAtmo == BattleAtmosphereArchetype.AmphibiousBeachhead &&
                           iwoSuribachiAtmo == BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai &&
                           iwoMeatGrinderAtmo == BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai,
                        $"11AK-J Iwo Jima atmospheres unexpected: beach={iwoBeachAtmo}, suribachi={iwoSuribachiAtmo}, meat={iwoMeatGrinderAtmo}");

                    var iwoBeachTheater = new AiCore.BattleTheaterSnapshot
                    {
                        BattleDataPtr = new IntPtr(9101),
                        Year = 1945,
                        InvadersFactionId = "UnitedStates_allies",
                        DefendersFactionId = "Japan_axis",
                        LocationLower = "blackest sands sp_me_iwo jima_a2jem0bj",
                        Atmosphere = iwoBeachAtmo,
                        IsAmphibiousBeachMap = true
                    };
                    var iwoInlandTheater = new AiCore.BattleTheaterSnapshot
                    {
                        BattleDataPtr = new IntPtr(9102),
                        Year = 1945,
                        InvadersFactionId = "UnitedStates_allies",
                        DefendersFactionId = "Japan_axis",
                        LocationLower = "the meat grinder sp_me_iwo jima_r5o1rb45",
                        Atmosphere = iwoMeatGrinderAtmo
                    };
                    Assert(VeteranAndTacticsPatches.IsLateWarPacificAttritionBattle(in iwoBeachTheater) &&
                           VeteranAndTacticsPatches.IsLateWarPacificAttritionBattle(in iwoInlandTheater),
                        "11AK-J Both coastal & inland Iwo Jima missions must trigger Late-War Pacific Attrition!");

                    AiCore.CurrentTheater = iwoInlandTheater;
                    AiCore.BattleTheaterGeneration++;
                    var jpnIwoDef = VeteranAndTacticsPatches.GetFactionCommandProfile("Japan_axis");
                    Assert(!jpnIwoDef.AllowGyokusaiDesperation && jpnIwoDef.GarrisonSquadRatio >= 0.30f,
                        $"11AK-J Iwo Jima Japanese defender profile must enforce Kuribayashi defense (banzai={jpnIwoDef.AllowGyokusaiDesperation}, gar={jpnIwoDef.GarrisonSquadRatio})!");

                    Assert(CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, true, false, 0, true, 18f) == ZombieRecoveryAction.None &&
                           CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, false, false, 0, true, 10f) == ZombieRecoveryAction.RepathCurrentDest &&
                           CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, false, false, 0, false, 16f) == ZombieRecoveryAction.RepathCurrentDest &&
                           CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, false, false, 0, true, 16f) == ZombieRecoveryAction.ClearTargetAndRepathTask &&
                           CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, false, false, 1, true, 30f) == ZombieRecoveryAction.ClearTargetAndRepathTask &&
                           CombatAndSupportPolicy.EvaluateZombieStallRecovery(true, false, false, 0, true, 15.5f) == ZombieRecoveryAction.None &&
                           CombatAndSupportPolicy.EvaluateZombieStallRecovery(true, false, false, 0, true, 16.5f) == ZombieRecoveryAction.ForceStopAndClearStalePath &&
                           CombatAndSupportPolicy.EvaluateZombieStallRecovery(true, false, false, 1, true, 32.0f) == ZombieRecoveryAction.ClearTargetAndRepathTask,
                        "11AK-J Zombie stall recovery must escalate cleanly for both no-path and stale-path stalls!");

                    // ===== v1.1.9-beta3 30 FPS Scheduler & Relative Hitch Threshold (11AL) =====
                    Assert(MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(70, 1, 0.005f, 0.005f, 0) - 0f) < 0.001f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(140, 4, 0.005f, 0.005f, 0) - 0f) < 0.001f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(140, 1, 0.005f, 0.005f, 0) - 135f) < 0.001f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(100, 1, 0.0166f, 0.0166f, 60) - 85f) < 0.001f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(140, 1, 0.0333f, 0.0333f, 30) - 55f) < 0.001f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(140, 1, 0.0420f, 0.0333f, 30) - 0f) < 0.001f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(140, 1, 0.0333f, 0.0333f, 0) - 0f) < 0.001f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(140, 2, 0.0333f, 0.0333f, 30) - 50f) < 0.001f,
                        "11AL ComputeDesiredSeqUpdateHz must handle <=75 bots, >=4 players, SP 200/60/30FPS, spikes, struggling uncapped, and Co-op 2p 30FPS!");
                    Assert(CommandAndHqPolicy.ComputeRelativeSpikeThreshold(0.03333f, 0.028f, 1.45f) * 1000f > 45f &&
                           MathF.Abs(CommandAndHqPolicy.ComputeRelativeSpikeThreshold(0.005f, 0.028f, 1.45f) * 1000f - 28f) < 0.01f,
                        "11AL ComputeRelativeSpikeThreshold must raise 30FPS hitch bar (>45ms) and preserve 28ms floor on high FPS!");

                    // ===== v1.1.11 Combined-Arms Standoff, AT Priority, Tank Close-Threat & Counter-Bipod-MG (11AM) =====
                    Assert(VehicleAndTurretPolicy.ShouldHoldArmorStandoffForApproachingInfantry(false, false, false, false, false, true) &&
                           !VehicleAndTurretPolicy.ShouldHoldArmorStandoffForApproachingInfantry(false, false, false, false, true, true) &&
                           !VehicleAndTurretPolicy.ShouldHoldArmorStandoffForApproachingInfantry(false, false, false, false, false, false) &&
                           !VehicleAndTurretPolicy.ShouldHoldArmorStandoffForApproachingInfantry(false, false, true, true, false, true) &&
                           VehicleAndTurretPolicy.ShouldHoldArmorStandoffForApproachingInfantry(true, false, true, false, false, false),
                        "11AM ShouldHoldArmorStandoffForApproachingInfantry must hold when infantry is approaching without a screen, release when screened/alone/overtime!");

                    float capCloseUs = VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(2, 0, true, false, EscortDoctrineKind.Standard);
                    float capMidUs = VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(0, 3, false, true, EscortDoctrineKind.Standard);
                    float capMidDe = VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(0, 3, false, true, EscortDoctrineKind.GermanyBlitzkrieg);
                    float capNoApproach = VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(0, 3, false, false, EscortDoctrineKind.Standard);
                    float capJp = VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(0, 3, false, true, EscortDoctrineKind.JapanLastStandBanzai);
                    Assert(capCloseUs > 0f && capMidUs > capCloseUs && capMidDe > capMidUs && capNoApproach == 0f && capJp == 0f,
                        $"11AM ComputeCombinedArmsCatchupTankSpeedCapKmh mismatch (closeUs={capCloseUs}, midUs={capMidUs}, midDe={capMidDe}, noApp={capNoApproach}, jp={capJp})!");

                    Assert(CoverAndStancePolicy.ShouldAntiTankBotPrioritizeEnemyArmor(true, false, 75f, false, 45f, false) &&
                           CoverAndStancePolicy.ShouldAntiTankBotPrioritizeEnemyArmor(false, true, 32f, false, 45f, false) &&
                           !CoverAndStancePolicy.ShouldAntiTankBotPrioritizeEnemyArmor(false, true, 65f, false, 45f, false) &&
                           !CoverAndStancePolicy.ShouldAntiTankBotPrioritizeEnemyArmor(true, false, 40f, false, 12f, false) &&
                           !CoverAndStancePolicy.ShouldAntiTankBotPrioritizeEnemyArmor(true, false, 40f, false, 40f, true) &&
                           !CoverAndStancePolicy.ShouldAntiTankBotPrioritizeEnemyArmor(false, false, 20f, false, 999f, false),
                        "11AM ShouldAntiTankBotPrioritizeEnemyArmor failed ranged AT / AT grenade / CQB safety gating!");

                    float closeUnmarkedTank = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(55f, true, true, true, false, false, false, false, false, false, false, 0f);
                    float farMarkedSquad = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(280f, true, false, false, false, false, false, true, false, true, true, 10f);
                    float closeAtUnit = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(30f, true, false, false, true, false, false, false, false, false, true, 0f);
                    float midInfantry = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(90f, true, false, false, false, false, false, true, false, false, true, 0f);
                    float midFiringBipodMg = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(90f, true, false, false, false, true, false, true, false, false, true, 0f);
                    Assert(closeUnmarkedTank > farMarkedSquad + 50f &&
                           closeAtUnit > farMarkedSquad + 18f &&
                           closeUnmarkedTank > closeAtUnit &&
                           midFiringBipodMg >= midInfantry + 25f,
                        $"11AM ComputeTurretTargetPriorityScore ordering wrong (tank55={closeUnmarkedTank:F1}, at30={closeAtUnit:F1}, far280={farMarkedSquad:F1}, bipod90={midFiringBipodMg:F1}, inf90={midInfantry:F1})!");

                    float silentBipodVis = VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(85f, 4.0f, 10.0f, false, true, true);
                    float firingBipodVis = VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(85f, 4.0f, 0.2f, true, true, true);
                    float fadingBipodVis = VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(85f, 4.0f, 5.2f, false, true, true);
                    float fadingRifleVis = VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(85f, 4.0f, 5.2f, false, false, false);
                    Assert(silentBipodVis == 0f && firingBipodVis > 120f && fadingBipodVis > 0f && fadingRifleVis == 0f,
                        $"11AM ComputeFiringRevealVisibilityBonus mismatch (silent={silentBipodVis}, firing={firingBipodVis}, fadeBipod={fadingBipodVis}, fadeRifle={fadingRifleVis})!");

                    float rifle40 = CoverAndStancePolicy.ComputeInfantryHvtScore(40f, false, false, false, false, false, false, false, true, false, false, 0.5f, false, false, false);
                    float firingBipodMg70 = CoverAndStancePolicy.ComputeInfantryHvtScore(70f, true, false, false, false, false, false, false, true, true, false, 0.5f, false, false, true);
                    float silentBipodMg70 = CoverAndStancePolicy.ComputeInfantryHvtScore(70f, true, false, false, false, false, false, false, false, true, false, 0.5f, false, false, true);
                    Assert(CoverAndStancePolicy.ShouldAllowHvtTargetCandidate(40f, 70f, false, true) &&
                           !CoverAndStancePolicy.ShouldAllowHvtTargetCandidate(40f, 70f, false, false) &&
                           firingBipodMg70 >= rifle40 + 18f &&
                           silentBipodMg70 < rifle40,
                        $"11AM Counter-bipod-MG HVT score/gate mismatch (rifle40={rifle40:F1}, firingBipod70={firingBipodMg70:F1}, silentBipod70={silentBipodMg70:F1})!");

                    // 11AN v1.1.11 Overnight Tracks A-F: Turn clamp, watch hysteresis, stance dwell, grenade delay, M15 CGMC broadside, RO ModCompat
                    float dtClamped = CoverAndStancePolicy.ClampTurnDeltaForMaxRate(150f, 0.05f, 260f);
                    float dtUnclamped = CoverAndStancePolicy.ClampTurnDeltaForMaxRate(5f, 0.02f, 260f);
                    Assert(dtClamped > 0f && dtClamped < 0.02f &&
                           MathF.Abs(150f * 5f * dtClamped - 260f * 0.05f) < 0.01f &&
                           MathF.Abs(dtUnclamped - 0.02f) < 1e-5f &&
                           CoverAndStancePolicy.ClampTurnDeltaForMaxRate(0f, 0.02f, 260f) == 0f &&
                           CoverAndStancePolicy.ClampTurnDeltaForMaxRate(90f, 0f, 260f) == 0f &&
                           CoverAndStancePolicy.ClampTurnDeltaForMaxRate(90f, 0.02f, 0f) == 0f,
                        $"11AN ClampTurnDeltaForMaxRate mismatch: dtClamped={dtClamped}, dtUnclamped={dtUnclamped}");

                    Assert(!VisionAcousticsPolicy.EvaluateStationaryWatchDirectionSwitch(10.0f, 11.5f, true, 65f, false) &&
                           !VisionAcousticsPolicy.EvaluateStationaryWatchDirectionSwitch(12.0f, 11.5f, true, 20f, false) &&
                           VisionAcousticsPolicy.EvaluateStationaryWatchDirectionSwitch(12.0f, 11.5f, true, 45f, false) &&
                           VisionAcousticsPolicy.EvaluateStationaryWatchDirectionSwitch(10.0f, 11.5f, false, 5f, false) &&
                           VisionAcousticsPolicy.EvaluateStationaryWatchDirectionSwitch(10.0f, 11.5f, true, 5f, true),
                        "11AN EvaluateStationaryWatchDirectionSwitch hysteresis/hold check failed!");

                    Assert(!CoverAndStancePolicy.ShouldBypassPoseLockForTransition(false, true, InfantryPose.Crouch, InfantryPose.Standing, false, 30f, true) &&
                           CoverAndStancePolicy.ShouldBypassPoseLockForTransition(false, true, InfantryPose.Standing, InfantryPose.Crouch, false, 0f, false) &&
                           CoverAndStancePolicy.ShouldBypassPoseLockForTransition(false, false, InfantryPose.Prone, InfantryPose.Standing, true, 0f, false) &&
                           CoverAndStancePolicy.ShouldBypassPoseLockForTransition(false, false, InfantryPose.Standing, InfantryPose.Crouch, false, 30f, false) &&
                           !CoverAndStancePolicy.ShouldBypassPoseLockForTransition(false, false, InfantryPose.Standing, InfantryPose.Crouch, false, 5f, false),
                        "11AN ShouldBypassPoseLockForTransition mismatch!");

                    Assert(CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(true, false, false, false, 900f, false) &&
                           CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, true, false, true, 2.0f * 2.0f, false) &&
                           CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, false, true, true, 14f * 14f, true) &&
                           !CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, true, false, false, 1.0f, false) &&
                           !CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, false, true, true, 25f * 25f, true),
                        "11AN HasCommittedOrSettledCoverDestination musical-cover guard mismatch!");

                    float gRookieFar = GrenadeAvoidancePolicy.EvaluateGrenadeReflexReactionDelay(0f, 4.0f);
                    float gVetFar = GrenadeAvoidancePolicy.EvaluateGrenadeReflexReactionDelay(1f, 4.0f);
                    float gVetClose = GrenadeAvoidancePolicy.EvaluateGrenadeReflexReactionDelay(1f, 2.0f);
                    Assert(gRookieFar > gVetFar && MathF.Abs(gVetClose - gVetFar * 0.5f) < 1e-4f,
                        $"11AN EvaluateGrenadeReflexReactionDelay mismatch: rookie={gRookieFar}, vetFar={gVetFar}, vetClose={gVetClose}");

                    bool okEast = ArmorFacingAndBailoutPolicy.ComputeBroadsideFlankHeading(0f, 1f, 0.9f, 0.4f, out float fEastX, out float fEastZ);
                    bool okWest = ArmorFacingAndBailoutPolicy.ComputeBroadsideFlankHeading(0f, 1f, -0.9f, 0.4f, out float fWestX, out float fWestZ);
                    bool okZero = ArmorFacingAndBailoutPolicy.ComputeBroadsideFlankHeading(0f, 0f, 0f, 1f, out _, out _);
                    Assert(okEast && MathF.Abs(fEastX - 1f) < 1e-4f && MathF.Abs(fEastZ) < 1e-4f &&
                           okWest && MathF.Abs(fWestX + 1f) < 1e-4f && MathF.Abs(fWestZ) < 1e-4f &&
                           !okZero,
                        $"11AN ComputeBroadsideFlankHeading mismatch: east=({fEastX:F2},{fEastZ:F2}), west=({fWestX:F2},{fWestZ:F2})");

                    Assert(ArmorFacingAndBailoutPolicy.EvaluateBroadsideFlankHullFacing(true, false, false, false, false, true, true, out int flankAng) && flankAng == 28 &&
                           !ArmorFacingAndBailoutPolicy.EvaluateBroadsideFlankHullFacing(false, false, false, false, false, true, true, out int noDzAng) && noDzAng == 90 &&
                           !ArmorFacingAndBailoutPolicy.EvaluateBroadsideFlankHullFacing(true, false, false, false, false, true, false, out int airSkipAng) && airSkipAng == 90 &&
                           !ArmorFacingAndBailoutPolicy.EvaluateBroadsideFlankHullFacing(true, false, true, false, false, true, true, out _),
                        "11AN EvaluateBroadsideFlankHullFacing guard mismatch!");

                    int roGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("ca.antoi.er2.tacticalai", "Any Name");
                    int roNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.ro.guid", "Easy Red 2 Realism Overhaul v1.2.4");
                    int roLegacyIdx = ModCompatHarness.MatchKnownModRuleIndex("er2realismfixesnoverhaul", "Any");
                    CompatYieldFlags roExpected =
                        CompatYieldFlags.BoundingOverwatch |
                        CompatYieldFlags.MacroObjectiveDirector |
                        CompatYieldFlags.AntiStacking |
                        CompatYieldFlags.ProactiveEmplacementStaffing |
                        CompatYieldFlags.CombinedArmsPrioritySupport |
                        CompatYieldFlags.ThinCoverPenetration |
                        CompatYieldFlags.SmartApcDismount |
                        CompatYieldFlags.ParachuteWindDrift |
                        CompatYieldFlags.SpectatorHudRetention |
                        CompatYieldFlags.ProceduralMicroCover |
                        CompatYieldFlags.AutoPeekOverCover;
                    Assert(roGuidIdx >= 0 && roGuidIdx == roNameIdx && roGuidIdx != roLegacyIdx &&
                           ModCompatHarness.GetRuleShortName(roGuidIdx) == "ER2 Realism Overhaul" &&
                           ModCompatHarness.GetRuleTier(roGuidIdx) == CompatModTier.HeavyOverhaul &&
                           (ModCompatHarness.GetRuleYieldFlags(roGuidIdx) & roExpected) == roExpected,
                        $"11AN ModCompat ca.antoi.er2.tacticalai rule mismatch: roGuid={roGuidIdx}, roName={roNameIdx}, roLegacy={roLegacyIdx}");

                    int enhAiGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("cochonnes.er2.enhancedai", "Any");
                    int enhAiNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.enhai", "ER2 Enhanced AI 0.3.7");
                    int vehRealGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("cochonnes.er2.vehiclerealism", "Any");
                    int vehRealNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.vehreal", "ER2 Vehicle Realism 1.9.11");
                    int hvtGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("er2.highvaluetarget", "Any");
                    int hvtNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.hvt", "ER2 Veteran HVT 1.2.3");
                    CompatYieldFlags enhAiExpected =
                        CompatYieldFlags.NativeDetours |
                        CompatYieldFlags.LiveGrenadeReflexes |
                        CompatYieldFlags.SmartTankCrewRepair |
                        CompatYieldFlags.CombinedArmsPrioritySupport;
                    CompatYieldFlags vehRealExpected =
                        CompatYieldFlags.RealisticVehicleArmor |
                        CompatYieldFlags.SmartTankCrewRepair |
                        CompatYieldFlags.PlaneAudioSmoothing;
                    Assert(enhAiGuidIdx >= 0 && enhAiGuidIdx == enhAiNameIdx &&
                           ModCompatHarness.GetRuleShortName(enhAiGuidIdx) == "ER2 Enhanced AI" &&
                           ModCompatHarness.GetRuleTier(enhAiGuidIdx) == CompatModTier.HeavyOverhaul &&
                           ModCompatHarness.GetRuleYieldFlags(enhAiGuidIdx) == enhAiExpected &&
                           vehRealGuidIdx >= 0 && vehRealGuidIdx == vehRealNameIdx &&
                           ModCompatHarness.GetRuleShortName(vehRealGuidIdx) == "ER2 Vehicle Realism" &&
                           ModCompatHarness.GetRuleTier(vehRealGuidIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(vehRealGuidIdx) == vehRealExpected &&
                           (ModCompatHarness.GetRuleYieldFlags(vehRealGuidIdx) & CompatYieldFlags.NativeDetours) == 0 &&
                           hvtGuidIdx >= 0 && hvtGuidIdx == hvtNameIdx &&
                           ModCompatHarness.GetRuleShortName(hvtGuidIdx) == "ER2 Veteran HVT" &&
                           ModCompatHarness.GetRuleTier(hvtGuidIdx) == CompatModTier.CleanCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(hvtGuidIdx) == CompatYieldFlags.None,
                        $"v1.1.14 ModCompat Cochonnes/HVT mismatch: enhAi=({enhAiGuidIdx},{enhAiNameIdx}), vehReal=({vehRealGuidIdx},{vehRealNameIdx}), hvt=({hvtGuidIdx},{hvtNameIdx})");

                    int magfixGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("local.er2.magfix", "Any");
                    int magfixNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.magfix", "magfix 0.3.161");
                    Assert(magfixGuidIdx >= 0 && magfixGuidIdx == magfixNameIdx &&
                           ModCompatHarness.GetRuleShortName(magfixGuidIdx) == "Magfix" &&
                           ModCompatHarness.GetRuleTier(magfixGuidIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(magfixGuidIdx) == CompatYieldFlags.TacticalReloadAndBipodCancel &&
                           (ModCompatHarness.GetRuleYieldFlags(magfixGuidIdx) & CompatYieldFlags.NativeDetours) == 0,
                        $"ModCompat Magfix rule mismatch: guidIdx={magfixGuidIdx}, nameIdx={magfixNameIdx}");

                    var cleanQuestishCases = new (string Guid, string SampleName, string ExpectedShort)[]
                    {
                        ("ER2_FreeAim", "Free Aim 1.1.0", "Free Aim"),
                        ("ER2_Aim_Zoom", "Better Zoom 1.0.0", "Better Zoom"),
                        ("er2.leave-redeploy", "ER2 Leave & Redeploy 2.1.0", "Leave & Redeploy"),
                        ("easyred2.biggeratexplosions", "BiggerATExplosions 2.1.1", "Bigger AT Explosions"),
                        ("com.wenyi.er2.customkillsoundframework", "Custom Kill Sound Framework 1.0.0", "Kill Sound Framework"),
                        ("ER2_RealisticSnowfall", "ER2 Realistic Snowfall 0.2.0", "Realistic Snowfall"),
                        ("ER2_RealisticRainfall", "ER2 Realistic Rainfall 0.1.0", "Realistic Rainfall"),
                        ("ER2_TemporalAA", "ER2 Temporal AA 1.0.1", "Temporal AA"),
                        ("rungrit.er2.fsr3", "ER2 FSR 3 0.1.1", "ER2 FSR 3"),
                        ("ER2_stalingradloudspeakers", "Stalingrad Loudspeakers 1.0.0", "Stalingrad Loudspeakers")
                    };
                    foreach (var qc in cleanQuestishCases)
                    {
                        int gIdx = ModCompatHarness.MatchKnownModRuleIndex(qc.Guid, "Unrelated Name");
                        int nIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", qc.SampleName);
                        Assert(gIdx >= 0 && gIdx == nIdx &&
                               ModCompatHarness.GetRuleShortName(gIdx) == qc.ExpectedShort &&
                               ModCompatHarness.GetRuleTier(gIdx) == CompatModTier.CleanCompanion &&
                               ModCompatHarness.GetRuleYieldFlags(gIdx) == CompatYieldFlags.None,
                            $"Questish CleanCompanion ModCompat mismatch for '{qc.Guid}' / '{qc.SampleName}': gIdx={gIdx}, nIdx={nIdx}");
                    }

                    // Ecosystem v1.1.15 checks: zero duplicate non-null GUIDs, >= 130 total rules
                    int ruleCount = ModCompatHarness.GetRuleCount();
                    Assert(ruleCount >= 130, $"Expected >= 130 KnownModRules entries, found {ruleCount}");
                    var seenRuleGuids = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int ri = 0; ri < ruleCount; ri++)
                    {
                        string rg = ModCompatHarness.GetRuleGuid(ri);
                        if (!string.IsNullOrEmpty(rg))
                            Assert(seenRuleGuids.Add(rg), $"Duplicate KnownModRules GUID '{rg}' at index {ri}!");
                    }

                    // Upgraded 8 NamePrefix-only rules now carry exact GUIDs + hotkeys where applicable
                    var upgradedCases = new (string Guid, string SampleName, string ShortName, KeyCode ExpectedHotkey)[]
                    {
                        ("easyred2.aitankignore", "AI Tank Ignore 1.1.0", "AI Tank Ignore", KeyCode.None),
                        ("ER2_Survivability", "ER2 Survivability 1.12.0", "ER2 Survivability", KeyCode.None),
                        ("er2.aifood", "ER2 AI Food 1.4.0", "ER2 AI Food", KeyCode.None),
                        ("er2.combattweaks", "ER2 Combat Tweaks 1.2.2", "ER2 Combat Tweaks", KeyCode.None),
                        ("alkern.reinforcement", "Reinforcement Easy Red 2 2.0.4", "Reinforcement", KeyCode.F10),
                        ("com.ryan.easyred2.maxunitsandtickets", "Easy Red 2 Max Units and Invader Tickets 1.1.0", "Max Units & Tickets", KeyCode.None),
                        ("UniversalRecoilControl", "Universal Recoil Control (Dynamic Curve) 1.3.0", "Universal Recoil", KeyCode.F5),
                        ("com.er2mods.LocalWorkshop", "ER2 - Local Workshop Loader 1.0.0", "Workshop Loader", KeyCode.None)
                    };
                    foreach (var uc in upgradedCases)
                    {
                        int gIdx = ModCompatHarness.MatchKnownModRuleIndex(uc.Guid, "Unrelated");
                        int nIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", uc.SampleName);
                        KeyCode[] hks = ModCompatHarness.GetRuleSharedHotkeys(gIdx);
                        bool hasHk = uc.ExpectedHotkey == KeyCode.None
                            ? (hks == null || hks.Length == 0)
                            : (hks != null && Array.IndexOf(hks, uc.ExpectedHotkey) >= 0);
                        Assert(gIdx >= 0 && gIdx == nIdx &&
                               ModCompatHarness.GetRuleShortName(gIdx) == uc.ShortName &&
                               ModCompatHarness.GetRuleTier(gIdx) == CompatModTier.CleanCompanion &&
                               ModCompatHarness.GetRuleYieldFlags(gIdx) == CompatYieldFlags.None &&
                               hasHk,
                            $"Upgraded rule mismatch for '{uc.Guid}': gIdx={gIdx}, nIdx={nIdx}");
                    }

                    // New GameplayCompanion rules: Advanced Weapon Handling & Easy Red Gate (keep NativeDetours ON)
                    int awhIdx = ModCompatHarness.MatchKnownModRuleIndex("er2.advancedweaponhandling", "Any");
                    int awhNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.awh", "Advanced Weapon Handling 0.10.0");
                    Assert(awhIdx >= 0 && awhIdx == awhNameIdx &&
                           ModCompatHarness.GetRuleTier(awhIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(awhIdx) == CompatYieldFlags.TacticalReloadAndBipodCancel &&
                           (ModCompatHarness.GetRuleYieldFlags(awhIdx) & CompatYieldFlags.NativeDetours) == 0,
                        $"Advanced Weapon Handling rule mismatch: idx={awhIdx}, nameIdx={awhNameIdx}");

                    int ergIdx = ModCompatHarness.MatchKnownModRuleIndex("er2.squadcommand", "Any");
                    int ergNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.erg", "Easy Red Gate 1.4.62");
                    KeyCode[] ergHks = ModCompatHarness.GetRuleSharedHotkeys(ergIdx);
                    Assert(ergIdx >= 0 && ergIdx == ergNameIdx &&
                           ModCompatHarness.GetRuleTier(ergIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(ergIdx) == CompatYieldFlags.MacroObjectiveDirector &&
                           (ModCompatHarness.GetRuleYieldFlags(ergIdx) & CompatYieldFlags.NativeDetours) == 0 &&
                           ergHks != null && Array.IndexOf(ergHks, KeyCode.F8) >= 0 && Array.IndexOf(ergHks, KeyCode.M) >= 0,
                        $"Easy Red Gate rule mismatch: idx={ergIdx}, nameIdx={ergNameIdx}");

                    // Representative newly audited CleanCompanions + NamePrefix specificity + Hotkey guards
                    var ecoSampleCases = new (string Guid, string SampleName, KeyCode[] RequiredHotkeys)[]
                    {
                        ("com.easyred2.hdri", "Easy Red 2 HDRI 0.17.0", new[] { KeyCode.F6, KeyCode.F7, KeyCode.F8, KeyCode.F9, KeyCode.F10 }),
                        ("com.404nosleepfound.er2.forwardairsupport", "ER2 Forward Air Support 0.4.0-beta", new[] { KeyCode.F6, KeyCode.F7, KeyCode.F8, KeyCode.F9 }),
                        ("er2.gore", "ER2 Gore Enhanced 1.4.1", null),
                        ("er2.streaming.overhaul", "Easy Red 2 Asset Streaming Overhaul 2.10.2", null),
                        ("ER2_Spawner", "ER2 Spawner 2.3.0", new[] { KeyCode.F6 }),
                        ("ER2_CheatMenu", "ER2 Cheat Menu 1.4.0", null),
                        ("com.er2.modernuioverhaul", "Modern UI Overhaul 1.0.2", null),
                        ("rockfix", "rockfix 0.1.20", null),
                        ("er2.better_squad_list", "Better_Squad_List 0.2.0", null),
                        ("er2.bettermapnavigation", "BetterMapNavigation 0.2.3", new[] { KeyCode.M }),
                        ("com.wenyi.er2.fovunlock", "ER2 FOV Unlock 1.0.0", new[] { KeyCode.F7, KeyCode.F8 }),
                        ("er2.unitinfooverlay", "ER2 Unit Inspector 1.0.5", new[] { KeyCode.F10 }),
                        ("com.lwb.er2.killfeed", "Easy Red 2 Kill Feed 1.17.9", new[] { KeyCode.F8, KeyCode.F9, KeyCode.F10 }),
                        ("er2.morephysics.unitcollision", "ER2 More Physics - Unit Collision 1.0.8", null),
                        ("er2.morephysics", "ER2 More Physics 0.1.49", null)
                    };
                    foreach (var ec in ecoSampleCases)
                    {
                        int gIdx = ModCompatHarness.MatchKnownModRuleIndex(ec.Guid, "Unrelated");
                        int nIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.guid", ec.SampleName);
                        Assert(gIdx >= 0 && gIdx == nIdx &&
                               ModCompatHarness.GetRuleTier(gIdx) == CompatModTier.CleanCompanion &&
                               ModCompatHarness.GetRuleYieldFlags(gIdx) == CompatYieldFlags.None,
                            $"Ecosystem CleanCompanion mismatch for '{ec.Guid}': gIdx={gIdx}, nIdx={nIdx}");
                        if (ec.RequiredHotkeys != null)
                        {
                            KeyCode[] hks = ModCompatHarness.GetRuleSharedHotkeys(gIdx);
                            foreach (KeyCode rk in ec.RequiredHotkeys)
                                Assert(hks != null && Array.IndexOf(hks, rk) >= 0, $"Missing expected shared hotkey {rk} on '{ec.Guid}'!");
                        }
                    }

                    float hNormal1 = CommandAndHqPolicy.ComputeSquadHeaderAnchoredY(1, 25f, 0f, true, 25f);
                    float hStrandedPilot = CommandAndHqPolicy.ComputeSquadHeaderAnchoredY(1, 25f, 0f, true, 50f);
                    float hOnScreen4 = CommandAndHqPolicy.ComputeSquadHeaderAnchoredY(4, 28f, 30f, true, 142f);
                    float hUnmeasured = CommandAndHqPolicy.ComputeSquadHeaderAnchoredY(2, 0f, 0f, false, 999f);
                    Assert(Mathf.Abs(hNormal1 - 50f) < 0.01f &&
                           Mathf.Abs(hStrandedPilot - 75f) < 0.01f && hStrandedPilot >= 50f + 25f &&
                           Mathf.Abs(hOnScreen4 - 170f) < 0.01f &&
                           Mathf.Abs(hUnmeasured - 75f) < 0.01f,
                        $"ComputeSquadHeaderAnchoredY mismatch: normal1={hNormal1}, stranded={hStrandedPilot}, onScreen4={hOnScreen4}, unmeasured={hUnmeasured}");

                    // Feedback v1.2.10: ER2 Explosive Flamethrower Tank AutoCompat + Voice Cue Acoustic Wake/Damping
                    int ftGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("com.er2mods.FlamethrowerExplode", "Unrelated");
                    int ftNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.ft", "ER2 Explosive Flamethrower Tank 1.0.0");
                    Assert(ftGuidIdx >= 0 && ftGuidIdx == ftNameIdx &&
                           ModCompatHarness.GetRuleTier(ftGuidIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(ftGuidIdx) == CompatYieldFlags.FlamethrowerTankRupture &&
                           (ModCompatHarness.GetRuleYieldFlags(ftGuidIdx) & CompatYieldFlags.NativeDetours) == 0,
                        $"FlamethrowerExplode AutoCompat mismatch: gIdx={ftGuidIdx}, nIdx={ftNameIdx}");

                    int tankAiGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("ER2_TankAIOverhaul", "Unrelated");
                    int tankAiNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.tankai", "Tank AI Overhaul 1.0.0");
                    CompatYieldFlags expectedTankAiFlags =
                        CompatYieldFlags.SmartTankCrewRepair |
                        CompatYieldFlags.CombinedArmsPrioritySupport |
                        CompatYieldFlags.SmartVehicleAmmoSelection |
                        CompatYieldFlags.VehicleRoadAndClearPathing |
                        CompatYieldFlags.UrgentVehicleCruiseSpeed |
                        CompatYieldFlags.SmartApcDismount;
                    Assert(tankAiGuidIdx >= 0 && tankAiGuidIdx == tankAiNameIdx &&
                           ModCompatHarness.GetRuleTier(tankAiGuidIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(tankAiGuidIdx) == expectedTankAiFlags &&
                           (ModCompatHarness.GetRuleYieldFlags(tankAiGuidIdx) & CompatYieldFlags.NativeDetours) == 0,
                        $"ER2_TankAIOverhaul AutoCompat mismatch: gIdx={tankAiGuidIdx}, nIdx={tankAiNameIdx}");

                    int udGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("er2.unitdynamics", "Unrelated");
                    int udNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.ud", "Unit Animation Overhaul 1.18.0");
                    Assert(udGuidIdx >= 0 && udGuidIdx == udNameIdx &&
                           ModCompatHarness.GetRuleTier(udGuidIdx) == CompatModTier.GameplayCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(udGuidIdx) == CompatYieldFlags.AutoPeekOverCover &&
                           (ModCompatHarness.GetRuleYieldFlags(udGuidIdx) & CompatYieldFlags.NativeDetours) == 0,
                        $"Unit Animation Overhaul AutoCompat mismatch: gIdx={udGuidIdx}, nIdx={udNameIdx}");

                    int cblGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("er2.community.cinematicbleedout.lightsoutcompat", "Unrelated");
                    int cblNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.cbl", "Cinematic Bleedout - Lights-out Compatibility 0.1.0");
                    KeyCode[] cblKeys = ModCompatHarness.GetRuleSharedHotkeys(cblGuidIdx);
                    Assert(cblGuidIdx >= 0 && cblGuidIdx == cblNameIdx &&
                           ModCompatHarness.GetRuleTier(cblGuidIdx) == CompatModTier.CleanCompanion &&
                           ModCompatHarness.GetRuleYieldFlags(cblGuidIdx) == CompatYieldFlags.None &&
                           cblKeys != null && Array.IndexOf(cblKeys, KeyCode.F8) >= 0,
                        $"Cinematic Bleedout Lights-Out Compat mismatch: gIdx={cblGuidIdx}, nIdx={cblNameIdx}");

                    // Easy Red 2 Field Kit & Redux Modpack (#187)
                    var fieldKitCases = new (string Guid, string SampleName, KeyCode[] ExpectedHotkeys)[]
                    {
                        ("er2.historicalir", "ER2 Historical IR 0.5.0", new[] { KeyCode.F7, KeyCode.F8 }),
                        ("er2.personalmodpack.qol", "Easy Red 2 Personal Modpack QoL 0.1.20", null),
                        ("er2.reduxcombatfeed", "ER2 Redux CombatFeed 0.2.2", null),
                        ("er2.reduxminimap", "ER2 Redux Minimap 0.1.20", null),
                        ("er2.reduxconfigurator", "Redux Mod Configurator 0.3.0", new[] { (KeyCode)292 }),
                        ("com.animalxavier.er2.formations", "AX Tactical Formations 1.0.0", null),
                        ("com.er2mods.SurrenderAmbush", "ER2 Surrender Ambush 1.0.0", null),
                        ("er2.mission.checkpoints", "Mission Checkpoints 0.1.0", null),
                        ("qhy.er2.artilleryrange", "ER2 Artillery Range 0.7.25", null),
                        ("dwm.er2.overlay", "ER2 DWM Overlay 0.6.3", null),
                        ("ER2MapRuler", "ER2 Map Ruler 0.12.8", null),
                        ("qhy.er2.minimap", "ER2 \u5C0F\u5730\u56FE 0.3.2", null),
                        ("qhy.er2.shellchase", "ER2 Shell Chase Camera 0.7.4", null),
                        ("er2.bayonet.charge", "Bayonet Charge 0.2.2", null)
                    };
                    foreach (var fk in fieldKitCases)
                    {
                        int fgIdx = ModCompatHarness.MatchKnownModRuleIndex(fk.Guid, "Unrelated");
                        int fnIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.fk", fk.SampleName);
                        KeyCode[] fKeys = ModCompatHarness.GetRuleSharedHotkeys(fgIdx);
                        Assert(fgIdx >= 0 && fgIdx == fnIdx &&
                               ModCompatHarness.GetRuleTier(fgIdx) == CompatModTier.CleanCompanion &&
                               ModCompatHarness.GetRuleYieldFlags(fgIdx) == CompatYieldFlags.None,
                            $"FieldKit CleanCompanion mismatch for '{fk.Guid}': gIdx={fgIdx}, nIdx={fnIdx}");
                        if (fk.ExpectedHotkeys == null)
                        {
                            Assert(fKeys == null || fKeys.Length == 0,
                                $"Expected no default shared hotkeys on '{fk.Guid}'!");
                        }
                        else
                        {
                            Assert(fKeys != null && fKeys.Length == fk.ExpectedHotkeys.Length,
                                $"Unexpected shared hotkey count on '{fk.Guid}'!");
                            foreach (KeyCode ek in fk.ExpectedHotkeys)
                                Assert(Array.IndexOf(fKeys, ek) >= 0, $"Missing expected shared hotkey {ek} on '{fk.Guid}'!");
                        }
                    }

                    // Easy Red Command View - RTS & Wargame Mode (#222)
                    {
                        int cvGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("com.mainquestish.er2commandview", "Unrelated");
                        int cvNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.cv", "ER2 Command View 1.7.1");
                        KeyCode[] cvKeys = ModCompatHarness.GetRuleSharedHotkeys(cvGuidIdx);
                        Assert(cvGuidIdx >= 0 && cvGuidIdx == cvNameIdx &&
                               ModCompatHarness.GetRuleTier(cvGuidIdx) == CompatModTier.GameplayCompanion &&
                               ModCompatHarness.GetRuleYieldFlags(cvGuidIdx) == (CompatYieldFlags.MacroObjectiveDirector | CompatYieldFlags.TacticalRetreatsAndRegroup) &&
                               cvKeys != null && cvKeys.Length == 1 && Array.IndexOf(cvKeys, KeyCode.M) >= 0,
                            $"ER2 Command View GameplayCompanion mismatch: gIdx={cvGuidIdx}, nIdx={cvNameIdx}");
                    }

                    // BlastFX (#213)
                    {
                        int bfxGuidIdx = ModCompatHarness.MatchKnownModRuleIndex("er2.blastfx", "Unrelated");
                        int bfxNameIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.bfx", "BlastFX 0.25.0");
                        KeyCode[] bfxKeys = ModCompatHarness.GetRuleSharedHotkeys(bfxGuidIdx);
                        Assert(bfxGuidIdx >= 0 && bfxGuidIdx == bfxNameIdx &&
                               ModCompatHarness.GetRuleTier(bfxGuidIdx) == CompatModTier.CleanCompanion &&
                               ModCompatHarness.GetRuleYieldFlags(bfxGuidIdx) == CompatYieldFlags.None &&
                               bfxKeys != null && bfxKeys.Length == 1 && Array.IndexOf(bfxKeys, KeyCode.F10) >= 0,
                            $"BlastFX CleanCompanion mismatch: gIdx={bfxGuidIdx}, nIdx={bfxNameIdx}");
                    }

                    // ER-V 2.5.36 full suite (local.er2.battlehud + 28 CleanCompanion plugins)
                    Assert(ModCompatHarness.GetRuleTier(ervHudGuidIdx) == CompatModTier.HeavyOverhaul &&
                           (ModCompatHarness.GetRuleYieldFlags(ervHudGuidIdx) & CompatYieldFlags.NativeDetours) != 0,
                        $"ER-V Battle HUD HeavyOverhaul mismatch: idx={ervHudGuidIdx}");
                    var erv25Cases = new (string Guid, string SampleName)[]
                    {
                        ("erv.company.gun-audio", "ER V Company Gun Audio 1.8.0"),
                        ("erv.map.colorgrading", "ER V Map Color Grading 1.2.0"),
                        ("local.erv.decaldrop", "ER V Decal Drag Import 1.0.0"),
                        ("erv.bf1.death", "ER V BF1 Death 1.5.3"),
                        ("erv.campaign.gallery", "ER V Campaign Gallery 1.2.0"),
                        ("erv.public.armory", "ER V Armory 2.5.35"),
                        ("erv.shanghai.briefing", "ER V campaign briefings 1.12.0"),
                        ("erv.iwo.operations", "ER V | Eighteen operations 1.10.3"),
                        ("erv.company.tiers", "ER V | Company finish rows 1.0.2"),
                        ("erv.field.motion", "ER V Field Motion 0.6.0"),
                        ("erv.front.hud", "ER V Front HUD 2.5.19"),
                        ("erv.landing", "ER V Beach Landings 2.5.20"),
                        ("erv.laststand", "ER V Last Squad Music 1.0.0"),
                        ("erv.local.quickheal", "ER V | Field dressing 1.0.0"),
                        ("erv.local.riflecup", "ER V | Rifle cup - local 0.1.8"),
                        ("erv.map.underground", "ER V Operation Underground 1.0.0"),
                        ("erv.menu.continuity", "ER V Menu Music Continuity 1.0.3"),
                        ("erv.typography", "ER V Typography 1.0.2"),
                        ("erv.operations.invite", "ER V | Operations 2.5 1.0.1"),
                        ("erv.private-room-search", "ER V Private Room Search 2.0.77"),
                        ("erv.private.warehouse-collapse", "ER V Panzerstorm warehouse 1.0.2"),
                        ("erv.sandbox.entry", "ER V Sandbox Entry 2.5.16"),
                        ("erv.tank.sight.wheel", "ER V \u00B7 \u624B\u52A8\u70AE\u955C 1.0.0"),
                        ("erv.training.ui", "ER V Training and Chinese UI 1.1.0"),
                        ("erv.transport.return", "ER V | Landing return 1.0.0"),
                        ("erv.underground.localmedia", "Operation Underground installed media 1.0.0"),
                        ("erv.underground.workshop.media", "Operation Underground Workshop Media 1.0.0"),
                        ("erv.vehicle.damage.fx", "ER V Vehicle Damage FX 1.1.0")
                    };
                    foreach (var ev in erv25Cases)
                    {
                        int egIdx = ModCompatHarness.MatchKnownModRuleIndex(ev.Guid, "Unrelated");
                        int enIdx = ModCompatHarness.MatchKnownModRuleIndex("unknown.erv", ev.SampleName);
                        Assert(egIdx >= 0 && egIdx == enIdx &&
                               ModCompatHarness.GetRuleTier(egIdx) == CompatModTier.CleanCompanion &&
                               ModCompatHarness.GetRuleYieldFlags(egIdx) == CompatYieldFlags.None,
                            $"ER-V 2.5.36 CleanCompanion mismatch for '{ev.Guid}': gIdx={egIdx}, nIdx={enIdx}");
                    }

                    string voiceObsFac = "UnitedStates_allies";
                    var voiceRing = new (IntPtr Ptr, Vector3 Pos, string Fac, float Time, bool Urgent)[]
                    {
                        (new IntPtr(0x9101), new Vector3(14f, 0f, 0f), "Germany_axis", 10.0f, false),
                        (new IntPtr(0x9102), new Vector3(6f, 0f, 0f), "UnitedStates_allies", 10.0f, true)
                    };
                    bool VoiceDetected(float nowV, float rainV, float deafV)
                    {
                        for (int vi = 0; vi < voiceRing.Length; vi++)
                        {
                            var ve = voiceRing[vi];
                            float age = nowV - ve.Time;
                            if (age < 0f || age > 2.4f) continue;
                            if (!AiCore.AreEnemyFactions(voiceObsFac, ve.Fac)) continue;
                            float maxR = VisionAcousticsPolicy.ComputeVoiceAudibleRadius(ve.Urgent, rainV, deafV);
                            float dx = ve.Pos.x; float dz = ve.Pos.z;
                            if (dx * dx + dz * dz <= maxR * maxR) return true;
                        }
                        return false;
                    }
                    Assert(VoiceDetected(10.5f, 0.0f, 0.0f) &&
                           !VoiceDetected(10.5f, 1.0f, 0.85f) &&
                           !VoiceDetected(13.0f, 0.0f, 0.0f),
                        "Enemy voice cue acoustic check failed: calm 14m enemy voice must wake, heavy rain+blast or >2.4s expiry must mask, and friendly 6m shout must be ignored!");
                }
                finally
                {
                    Physics.UseSceneWalls = false;
                    Physics.SceneWalls.Clear();
                    AiCore.MockHasWater = false;
                    AiCore.RainIntensity01 = 0f;
                }
            }
            Console.WriteLine($"  -> Verified 11-Suite Physics/Geometry/Vision/Armor Matrix: {_passed} assertions passed (0 failures)");
            return 0;
        }
    }
}
"@

$tmpCs  = Join-Path $buildDir "VerifyPhysicsAndAcoustics_Gen.cs"
$tmpDll = Join-Path $buildDir "VerifyPhysicsAndAcoustics_Gen.dll"
Set-Content -Path $tmpCs -Value $harnessCs -Encoding UTF8

$sdkLine = (& dotnet --list-sdks | Sort-Object -Descending | Select-Object -First 1)
if ($sdkLine -match '^(\S+)\s+\[(.+)\]$') {
    $csc = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
} else {
    $csc = Join-Path $workspace "tools\roslyn\extracted\tasks\netcore\bincore\csc.dll"
}
$cscRuntimeConfig = Join-Path (Split-Path $csc -Parent) "csc.runtimeconfig.json"

$bepRoot = if (Test-Path (Join-Path $workspace "tools\bepinex\extracted\dotnet")) {
    Join-Path $workspace "tools\bepinex\extracted"
} else {
    "D:\SteamLibrary\steamapps\common\Easy Red 2"
}
$dotnetDir = Join-Path $bepRoot "dotnet"

try {
    $cscArgs = @(
        $csc, "/nologo", "/target:exe", "/optimize+", "/nostdlib", "/nowarn:0169",
        "/r:$dotnetDir\System.Private.CoreLib.dll",
        "/r:$dotnetDir\System.Runtime.dll",
        "/r:$dotnetDir\System.Console.dll",
        "/r:$dotnetDir\System.Collections.dll",
        "/r:$dotnetDir\netstandard.dll",
        "/out:$tmpDll",
        $tmpCs
    ) + $logicFiles
    & dotnet $cscArgs
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile VerifyPhysicsAndAcoustics_Gen.cs" }

    & dotnet exec --runtimeconfig $cscRuntimeConfig $tmpDll
    if ($LASTEXITCODE -ne 0) { throw "VerifyPhysicsAndAcoustics_Gen failed!" }

    # Regression Fence (v1.3.4): Every patch returning ref Spottable __result must be guarded by if (!_legacyBepInEx6) in Plugin.cs
    $pluginSrc = Get-Content -Raw (Join-Path $workspace "src\EasyRed2AI\Plugin.cs")
    $srcFiles = Get-ChildItem (Join-Path $workspace "src\EasyRed2AI") -Recurse -Filter "*.cs"
    $refSpotClasses = New-Object System.Collections.Generic.List[string]
    foreach ($sf in $srcFiles) {
        $lines = Get-Content $sf.FullName
        for ($li = 0; $li -lt $lines.Length; $li++) {
            if ($lines[$li] -match 'public static (?:bool|void)\s+(?:Prefix|Postfix|Finalizer)\s*\(') {
                $sig = $lines[$li]
                $lj = $li
                while ($sig -notmatch '\)' -and ($lj + 1) -lt $lines.Length) {
                    $lj++
                    $sig += " " + $lines[$lj].Trim()
                }
                if ($sig -match '\bref\s+Spottable\s+__result\b') {
                    $cls = $null
                    for ($lk = $li; $lk -ge [Math]::Max(0, $li - 60); $lk--) {
                        if ($lines[$lk] -match 'public static class\s+(\w+_Patch)\b') {
                            $cls = $Matches[1]; break
                        }
                    }
                    if (-not $cls) { throw "RegressionFence: Could not find enclosing *_Patch class for ref Spottable __result at $($sf.Name):$($li+1)" }
                    if (-not $refSpotClasses.Contains($cls)) { $refSpotClasses.Add($cls) }
                }
            }
        }
    }
    if ($refSpotClasses.Count -lt 3) { throw "RegressionFence: Expected >= 3 ref Spottable __result patch classes, found $($refSpotClasses.Count)" }
    foreach ($cls in $refSpotClasses) {
        if ($pluginSrc -notmatch "if\s*\(!_legacyBepInEx6\)\s*(?:\{\s*)?(?:SafePatch|InstallSmartDetourOrPatch)\([^;\r\n]*\b$([regex]::Escape($cls))\b") {
            throw "RegressionFence: ref Spottable __result patch '$cls' is NOT guarded by if (!_legacyBepInEx6) in Plugin.cs!"
        }
    }
    Write-Host "  -> Verified legacy be.755 ref-Spottable Regression Fence ($($refSpotClasses.Count) patch classes guarded: $($refSpotClasses -join ', '))" -ForegroundColor Green

    # Regression Fence (v1.3.4): Every HarmonyPatch targeting a native IL2CPP method with Nullable<T> params/return must be guarded by if (!_legacyBepInEx6) in Plugin.cs
    $cecilDll = Join-Path $workspace "tools\gen_interop\Mono.Cecil.dll"
    $bhDll = Join-Path $workspace "build\EasyRed2HumanAI.dll"
    $gameAsmDll = Join-Path $workspace "tools\bepinex\stable_interop\Assembly-CSharp.dll"
    if ((Test-Path $cecilDll) -and (Test-Path $bhDll) -and (Test-Path $gameAsmDll)) {
        [System.Reflection.Assembly]::LoadFrom($cecilDll) | Out-Null
        $bhAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($bhDll)
        $gameAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($gameAsmDll)
        $nullablePatchClasses = New-Object System.Collections.Generic.List[string]
        try {
            $allGameTypes = @($gameAsm.MainModule.GetTypes())
            foreach ($bt in $bhAsm.MainModule.GetTypes()) {
                foreach ($ca in $bt.CustomAttributes) {
                    if ($ca.AttributeType.Name -eq 'HarmonyPatch' -and $ca.ConstructorArguments.Count -ge 2 -and $ca.ConstructorArguments[0].Value -is [Mono.Cecil.TypeReference]) {
                        $tn = $ca.ConstructorArguments[0].Value.FullName
                        $mn = [string]$ca.ConstructorArguments[1].Value
                        $gt = $allGameTypes | Where-Object { $_.FullName -eq $tn } | Select-Object -First 1
                        if ($gt) {
                            foreach ($gm in ($gt.Methods | Where-Object { $_.Name -eq $mn })) {
                                $hasNull = ($gm.ReturnType.FullName -like '*Nullable*') -or (@($gm.Parameters | Where-Object { $_.ParameterType.FullName -like '*Nullable*' }).Count -gt 0)
                                if ($hasNull -and -not $nullablePatchClasses.Contains($bt.Name)) {
                                    $nullablePatchClasses.Add($bt.Name)
                                }
                            }
                        }
                    }
                }
            }
        }
        finally {
            $bhAsm.Dispose()
            $gameAsm.Dispose()
        }
        if ($nullablePatchClasses.Count -lt 2) { throw "RegressionFence: Expected >= 2 Nullable<T> HarmonyPatch classes, found $($nullablePatchClasses.Count)" }
        foreach ($cls in $nullablePatchClasses) {
            if ($pluginSrc -notmatch "if\s*\(!_legacyBepInEx6\)\s*(?:\{\s*)?(?:SafePatch|InstallSmartDetourOrPatch)\([^;\r\n]*\b$([regex]::Escape($cls))\b") {
                throw "RegressionFence: Nullable<T> HarmonyPatch '$cls' is NOT guarded by if (!_legacyBepInEx6) in Plugin.cs!"
            }
        }
        Write-Host "  -> Verified legacy be.755 Nullable<T> Regression Fence ($($nullablePatchClasses.Count) patch classes guarded: $($nullablePatchClasses -join ', '))" -ForegroundColor Green
    } else {
        throw "RegressionFence: Missing Mono.Cecil.dll / EasyRed2HumanAI.dll / stable_interop Assembly-CSharp.dll for Nullable<T> check."
    }
}
finally {
    Remove-Item $tmpCs, $tmpDll -Force -ErrorAction SilentlyContinue
}
