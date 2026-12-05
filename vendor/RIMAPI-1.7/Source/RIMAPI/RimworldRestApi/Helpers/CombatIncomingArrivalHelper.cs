using System;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatIncomingArrivalMath
    {
        private static bool Known(float n)=>n>=0 && !float.IsNaN(n) && !float.IsInfinity(n);
        public static bool Entry(float ticks,float remaining)
            =>Known(ticks) && Known(remaining) && ticks>0 && ticks<=180 && ticks<=remaining;
        public static float First(float entry,float locked,float aim)
            =>Known(entry) && Known(locked) && Known(aim)?Math.Max(entry,locked)+aim:float.PositiveInfinity;
        public static bool ObservedImpact(float first,float burst,float flight,float observed,float remaining)
            =>Known(first) && Known(burst) && Known(flight) && Known(observed) && Known(remaining)
                && first+burst+flight+15<=observed && first+burst+flight+15<=remaining;
    }

    public static partial class CombatControlHelper
    {
        private static bool IncomingArrivalShot(Pawn p,Pawn target,int until,out float first)
        {
            first=float.PositiveInfinity;
            if(target.Map!=p.Map || !SelectedMoves.TryGetValue(p,out var selected) || !selected.Goal.IsValid
                || p.Position!=selected.Goal || selected.Value!=p.CurJob
                || p.CurJobDef!=JobDefOf.AttackStatic || !CombatOrderHelper.Owned(p,p.CurJob)
                || p.pather?.Moving==true || p.jobs.jobQueue.Any()
                || p.stances.curStance is Stance_Warmup)return false;
            var v=p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            if(v==null || v.state==VerbState.Bursting || !target.RaceProps.Humanlike
                || target.pather?.Moving!=true || p.Position.DistanceTo(target.Position)<=v.verbProps.range
                || v.CanHitTargetFrom(p.Position,target))return false;
            // This is a range-only idle wait at the exact accepted arrival,
            // never permission to keep an unsafe active warmup/burst. General
            // ranged exposure, fire/gas, care and contact are checked by the
            // original KeepArrivalShot predicate before any movement is held.
            var threats=p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToArray();
            if(threats.Length==0 || threats.Any(e=>!e.RaceProps.Humanlike
                || CombatNativeHelper.AbductionThreat(e)))return false;
            var route=CombatInterceptHelper.ReadObservedRoute(target);
            if(route==null || route.Count<2)return false;
            float remaining=until-Find.TickManager.TicksGame;
            float enemyLock=CombatInterceptHelper.MovementLockTicks(target);
            float aim=v.verbProps.warmupTime*60*p.GetStatValue(StatDefOf.AimingDelayFactor);
            float burst=Math.Max(0,v.verbProps.burstShotCount-1)*v.verbProps.ticksBetweenBurstShots;
            foreach(var step in route.Skip(1))
            {
                CombatPathBudgetHelper.Checkpoint();
                float entry=enemyLock+step.Item2;
                if(!CombatIncomingArrivalMath.Entry(entry,remaining))break;
                if(CombatExposureHelper.CanHitPawnAt(v,target,p.Position,step.Item1)!=true)continue;
                float delay=CombatIncomingArrivalMath.First(entry,CombatInterceptHelper.MovementLockTicks(p),aim);
                float flight=CombatInterceptMath.NativeFlightTicks(p.Position.DistanceTo(step.Item1),
                    v.verbProps.defaultProjectile?.projectile?.SpeedTilesPerTick ?? 0);
                if(!CombatIncomingArrivalMath.ObservedImpact(delay,burst,flight,enemyLock+route[route.Count-1].Item2,remaining))continue;
                float horizon=delay+burst+flight+15;
                if(!CombatInterceptHelper.TryObservedFuturePosition(target,horizon,out var future)
                    || CombatExposureHelper.CanHitPawnAt(v,target,p.Position,future)!=true
                    || !CombatInterceptHelper.FutureFriendlyLaneClear(p,target,p.Position,future,"arrived_incoming_selected_shot"))continue;
                // Contact/own escape reserves include projectile flight too.
                // No path is acquired; only the enemy's borrowed observed route
                // is read. The fixed rejoin lease is not extended by this wait.
                first=delay+flight;return true;
            }
            return false;
        }
    }
}
