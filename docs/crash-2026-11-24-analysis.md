# Tournament round-win crash, 2026-11-24 05:23:02 UTC (client PID 2572)

Source: `workspace/2026-11-24_00-29-08_client_2572_e410f2c8/dump.dmp` (1.04 GB, the watchdog's second pass with the managed heap).
Read on Linux with a stdlib minidump reader plus the assembly metadata recovered from the dump (scripts:
`workspace/tournament-crash/dumpwork/`). Managed method names come from each assembly's own metadata inside the dump, so no
symbols or SOS were needed.

## Verdict
**It is RTS Camera's code path, and the compat module can fix it.** The fatal exception is a native access violation inside RTS
Camera's agent component. The component resets an agent's outline while Coop is removing that agent with an instant fade.
The brief's Hypothesis A (a half-built tournament participant in the bracket UI) is **wrong**. The stack has no bracket, UI or
tableau frames, so F2 was not written.

The session ran **without** the compat module (launch token has no `DedicatedServer.RTSCameraCoopCompat`; it is also absent
from the dump's module list).

## Exception record
| | |
|---|---|
| Thread | `0x686c`, the main/game thread (engine loop -> `Managed.ApplicationTick`) |
| Code | `0xE0434352` (managed). `ExceptionAddress 0x7ff815d85369` = `KERNELBASE!RaiseException` (expected) |
| Parameter-0 | `0x80131604` COR_E_TARGETINVOCATION |
| Parameter-4 | `0x7fff0d540000` = `clr.dll` base (the CLR's own raise, not a mod) |

## The exception objects (managed heap)
- There is exactly one `System.Reflection.TargetInvocationException` on the heap: `0x253fba32f50` (MT `0x7fff0d1be170`),
  HResult `0x80131604`, message "Exception has been thrown by the target of an invocation."
- **Inner exception:** `0x253fba32db0`, **`System.AccessViolationException`**, HResult `0x80004003`, `_xcode 0xE0434352`, message
  "Attempted to read or write protected memory. This is often an indication that other memory is corrupt."
- The inner object's `_stackTrace` field is null. Its stack trace array is still on the heap at about `0x253fba31600`. It was found by
  searching for StackTraceElement records `{ip, sp, MethodDesc, flags}` that reference `Handle_SessionUpdated`'s
  MethodDesc. Every MethodDesc was resolved to a token against the module metadata in the dump.

### Inner stack (AccessViolationException), innermost first
```
TaleWorlds.MountAndBlade.MBAgentVisuals.SetContourColor                       <- native AV here
RTSCameraAgentComponent.RTSCameraComponent.ClearContourColor                  <- RTS Camera 5.5.5
TaleWorlds.MountAndBlade.Mission.OnAgentRemoved (Harmony DynamicMethod _Patch1)
ManagedCallbacks.CoreCallbacksGenerated.Mission_OnAgentRemoved
TaleWorlds.MountAndBlade.Agent.FadeOut
Missions.Tournaments.TournamentMatchLifecycle.<ClearNativeAgents>b__20_0     <- agent.FadeOut(true, true)
Common.GameThread.<WrapSafe>b__0 / Run / RunSafe
Missions.Tournaments.TournamentMatchLifecycle.ClearNativeAgents
Missions.Tournaments.TournamentMatchLifecycle.ClearAgents
Missions.Tournaments.TournamentMatchLifecycle.TryBeginMatch
Missions.Tournaments.CoopTournamentController.BeginUpdatedMatch
Missions.Tournaments.CoopTournamentController.ApplySessionUpdate
Missions.Tournaments.CoopTournamentController.<>c__DisplayClass63_0.<Handle_SessionUpdated>b__0
Common.GameThread.<WrapSafe>b__0 / Run / RunSafe
Missions.Tournaments.CoopTournamentController.Handle_SessionUpdated            <- the reflected method
```
### Outer stack (TargetInvocationException)
```
mscorlib RuntimeMethodHandle.InvokeMethod / RuntimeMethodInfo.Invoke (4 frames)
Common.Messaging.WeakDelegate.Invoke          <- reflective dispatch: why it surfaces as TargetInvocationException
Common.Messaging.MessageBroker.Publish
GameInterface.Services.Tournaments.Handlers.TournamentSessionHandler.<Handle_Snapshot>b__0
Common.GameThread.<WrapSafe>b__0 / RunQueuedTask / DrainFrame / Update
Common.UpdateableList.UpdateAll -> Coop.CoopMod.OnApplicationTick -> Module.OnApplicationTick -> Managed.ApplicationTick
```

## Mechanism
1. The tournament final (`round:1:match:1`) ends at 00:22:58. The next server snapshot reaches
   `CoopTournamentController.ApplySessionUpdate`, and `BeginUpdatedMatch` requests arena cleanup.
   `TournamentMatchLifecycle.ClearNativeAgents` calls `agent.FadeOut(hideInstantly: true, hideMount: true)` on every agent.
   This round was mounted (lance and horseman's shield in the rgl log); the round 0 transition, on foot, worked.
2. The engine reports the removal synchronously, from inside FadeOut, through `Mission.OnAgentRemoved` to the agent
   components. RTS Camera's `RTSCameraComponent` had an outline set on that agent (`_shouldClearColorOnRemove`). It calls
   `ClearContourColor`, which calls `AgentVisuals.SetContourColor(null)` on visuals the instant fade already tore down: a native
   access violation.
3. On .NET Framework an AccessViolationException is a corrupted-state exception. `catch (Exception)` does not catch it,
   neither RTS Camera's own try/catch in ClearContourColor nor Coop's `GameThread.WrapSafe`. That is why Coop logged
   nothing. The reflective `WeakDelegate.Invoke` wraps it in a TargetInvocationException, which is still uncatchable, and the process
   exits with 0xE0434352.

## How the HandleClosingHold NRE fits in
At the end of an earlier tournament (00:14:08), the same `ClearNativeAgents -> FadeOut(main agent)` path threw the
`MissionGauntletMainAgentControlModeView.HandleClosingHold` NullReferenceException. It was thrown in the mission-behavior loop
of `Mission.OnAgentRemoved`, before `Agent.OnRemove` runs the agent components, so RTS Camera's ClearContourColor never ran for
that agent. Fixing only that NRE (v0.2.4) would let tournament end reach this same crashing call. v0.2.5 fixes both.

## Fix (v0.2.5, compat module only)
`InstantFadeContourGuard` adds a prefix and finalizer on `Agent.FadeOut` that keep a per-thread depth count of instant fades.
A prefix on `RTSCameraComponent.ClearContourColor` skips the outline reset while that count is above zero. The agent
disappears on that frame, so it has no outline left to clear. Normal deaths and slow fades (`hideInstantly: false`)
are unchanged. Setting: `GuardInstantFadeContour`.

Verified: both targets exist with these signatures in game 1.5.7 / RTS 5.5.5. A Harmony 2.4.2 harness covers: rider and mount
skipped, slow fade unaffected, depth restored after both a return and an exception, and exceptions still propagate.
**Not verified in game** (Bannerlord cannot run here).

## Upstream notes (not patched)
- RTS Camera: `ClearContourColor` / `SetColor` touch `AgentVisuals` during removal, and a try/catch cannot protect a native
  call there on .NET Framework.
- Coop: `ClearNativeAgents` runs inside a reflective message-broker dispatch, so any corrupted-state exception there kills
  the client and shows up as a misleading TargetInvocationException. Coop's `MobilePartyVisualManagerPatches` already
  documents the same class of AV (a freed scene entity).

## Corrections to the brief's Phase 1 claims
| Claim | What the files show |
|---|---|
| Equipment ERR "1133+ times in one round" | 31 full-stack entries in the whole session (about 70 KB of the 398 KB log). Coop's `CallSiteLogLimiter` already logs only the first hit per call site. |
| `PlayerOrderController.Owner is null` is RTSCamera-adjacent | It is a vanilla `Debug.Print` in `MissionAgentLabelView` (TaleWorlds.MountAndBlade.View 1.5.7). It is in the rgl log, not the Coop log, and also appears in sessions 1788 (5x). It is harmless and not patched. |
| HandleClosingHold NRE happens because RTSCamera leaves a torn-down datasource | RTS Camera 5.5.5 does not reference `MissionGauntletMainAgentControlModeView` at all. Vanilla `HandleClosingHold` null-checks `_dataSource`. The null is `MissionView.MissionScreen`, which `MissionScreen.OnEndMission` clears (`UnregisterView`) before Coop's `CoopTournamentController.OnLeaving -> TournamentMatchLifecycle.Dispose -> ClearNativeAgents -> Agent.FadeOut(main)`. This is a vanilla/Coop ordering bug. Fixed by F4 (v0.2.4); see the section on how the HandleClosingHold NRE fits in. |
| "eleven occurrences" of Hero before CharacterObject | 10 in `Coop_client-4.log` (00:11:54 to 00:15:47), each paired with a `Hero_HitPoints_SetNetworkMessage` NRE. |

