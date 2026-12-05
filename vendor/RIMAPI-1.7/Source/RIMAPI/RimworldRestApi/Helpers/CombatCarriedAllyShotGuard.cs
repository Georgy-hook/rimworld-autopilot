using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    // An ally inside a carrier is absent from AllPawnsSpawned. If the first
    // projectile drops the carrier, a later projectile in the SAME burst can
    // hit that ally. Recheck before each still-unfired native projectile.
    // Returning false uses Verb.TryCastNextBurstShot's normal burst finish,
    // cooldown and callback; no projectile or weapon property is changed.
    public static class CombatCarriedAllyShotGuard
    {
        private static readonly FieldInfo Intended=typeof(Projectile).GetField("intendedTarget",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
        public static bool HoldNextShot(Verb_LaunchProjectile verb)
        {
            if(verb==null || !verb.CasterIsPawn)return false;
            var actor=verb.CasterPawn;var carrier=verb.CurrentTarget.Thing as Pawn;
            if(actor==null || !actor.Spawned || actor.Dead || actor.Downed || !actor.Drafted
                || actor.Faction!=Faction.OfPlayer || carrier==null || carrier.Dead || carrier.Downed
                || !(carrier.carryTracker?.CarriedThing is Pawn captive) || captive.Dead || captive.Faction!=Faction.OfPlayer
                || actor.CurJobDef!=JobDefOf.AttackStatic || actor.CurJob?.targetA.Thing!=carrier
                || !CombatOrderHelper.Owned(actor,actor.CurJob)
                || actor.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb!=verb)return false;
            bool unknown=Intended==null || Intended.FieldType!=typeof(LocalTargetInfo);
            int[] pending=unknown?Array.Empty<int>():actor.Map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<Projectile>()
                .Where(p=>!p.Destroyed && p.Launcher is Pawn shooter && shooter.Faction==Faction.OfPlayer
                    && ((LocalTargetInfo)Intended.GetValue(p)).Thing==carrier).Take(64).Select(p=>p.thingIDNumber).ToArray();
            if(!unknown && pending.Length==0)return false;
#if LAYA_COMBAT_LAB
            if(Deferrals.Count<128)Deferrals.Add(new{tick=Find.TickManager.TicksGame,actor=actor.thingIDNumber,
                carrier=carrier.thingIDNumber,captive=captive.thingIDNumber,pending_projectiles=pending,unknown,
                reason="next_unfired_carrier_projectile_waits_for_native_impact"});
#endif
            return true;
        }
#if LAYA_COMBAT_LAB
        private static readonly List<object> Deferrals=new List<object>();
        public static object Diagnostics()=>new{bindings_available=Intended!=null && Intended.FieldType==typeof(LocalTargetInfo),deferrals=Deferrals.ToArray()};
        public static void Reset()=>Deferrals.Clear();
#endif
    }
    [HarmonyPatch(typeof(Verb_LaunchProjectile),"TryCastShot")]
    public static class CombatCarriedAllyShotAdmission
    {
        public static bool Prefix(Verb_LaunchProjectile __instance,ref bool __result)
        {
            if(!CombatCarriedAllyShotGuard.HoldNextShot(__instance))return true;
            __result=false;return false;
        }
    }
}
