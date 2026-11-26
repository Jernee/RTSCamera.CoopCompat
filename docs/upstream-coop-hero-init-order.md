# Upstream report (Coop 0.1.8+ff01e7c): Hero property sync applied before the Hero's CharacterObject

Not patched in RTSCamera.CoopCompat. This is a Coop defect.

## Symptom
On a client, AutoSync applies `Hero_HitPoints_SetNetworkMessage` to a freshly created Hero whose `CharacterObject` is
still null. `Hero.set_HitPoints` (Coop-patched, `set_HitPoints_Patch5`) dereferences it and throws a NullReferenceException.
`HeroCreatorHandler.Handle_NetworkInitializeNewHero` then logs that the hero "reached initialization without CharacterObject"
and republishes `ChangeCharacterObject`. Until then, the hero is half built: no CharacterObject, and HitPoints is not applied.
Any UI that renders that hero (tournament bracket rows, CharacterTableau) sees a dangling reference.

## Samples (client log `Coop_client-4.log`, PID 2572, all 10 in the session)
```
00:11:54 Hero_Created_4149 ({FIRSTNAME} of {VILLAGE_NAME})  CharacterObject_Created_27108717  HitPoints handle 235037
00:12:34 Hero_Created_4151 ({FIRSTNAME} of {VILLAGE_NAME})  CharacterObject_Created_27108719  HitPoints handle 235956
00:12:43 Hero_Created_4153 ({FIRSTNAME} Stewbones)          CharacterObject_Created_27108721  HitPoints handle 236135
00:12:46 Hero_Created_4155 ({FIRSTNAME} of {VILLAGE_NAME})  CharacterObject_Created_27108723
00:13:02 Hero_Created_4157 (Fathid)                         CharacterObject_Created_27108725
00:13:07 Hero_Created_4159 (Arnvula)                        CharacterObject_Created_27108727
00:14:02 Hero_Created_4161 ({FIRSTNAME} the Fisherman)      CharacterObject_Created_27108729
00:14:53 Hero_Created_4163 ({FIRSTNAME} the Mad)            CharacterObject_Created_27108731
00:15:17 Hero_Created_4165 (Manachild)                      CharacterObject_Created_27108733
00:15:47 Hero_Created_4167 ({FIRSTNAME} the Engineer)       CharacterObject_Created_27108735
```
Each is preceded by:
```
ERR AutoSync.Hero_Handler Failed to apply Hero_HitPoints_SetNetworkMessage to Hero Hero_Created_41xx with handle N
System.NullReferenceException
   at TaleWorlds.CampaignSystem.Hero.set_HitPoints_Patch5(Hero this, Int32 value)
   at AutoSync.Hero_Handler.<>c.<.ctor>b__1_39(Hero instance, Hero_HitPoints_SetNetworkMessage data)
   at GameInterface.Utils.GenericHandler`2...<SubscribeNetwork>b__2()
   at Common.GameThread...<WrapSafe>b__0()
```
The same pattern is in `Coop_client-3.log` (PID 27064, e.g. Hero_Created_4119/4121 at 23:55:27).

## Cause (source at ff01e7c, unchanged on development as of 8321312ac)
`HeroCreatorHandler.Handle_NetworkInitializeNewHero` assumes that "the field sync sends the CharacterObject earlier on this
ordered stream". But the AutoSync property messages (`Hero_HitPoints_SetNetworkMessage`) go to `Hero_Handler` as soon as the
Hero handle resolves. Nothing makes them wait for the CharacterObject handle. The ordering assumption holds for
`NetworkInitializeNewHero` itself, not for the independent property-sync messages.

## Proposed fix
In the client-side Hero property apply path (AutoSync `Hero_Handler` / `GenericHandler.MarshalApply` for `Hero`), queue
property messages for a Hero whose `CharacterObject` is null. Key the queue by hero id. Drain it in
`HeroCreatorHandler.Handle_NetworkInitializeNewHero` (or on `ChangeCharacterObject`) once the CharacterObject resolves. Bound
it in time and size, and log one WRN per hero that times out. Do not drop the messages: HitPoints applied late is correct,
and dropped is a desync.

The tournament round-win crash turned out to be unrelated to this (see crash-2026-11-24-analysis.md: an access
violation in RTS Camera's outline reset during Coop's instant agent fade). This defect is still real and still Coop's.
