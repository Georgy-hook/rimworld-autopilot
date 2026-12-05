using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatArrivalCoverMath
    {
        private static bool Known(float n)=>n>=0 && !float.IsNaN(n) && !float.IsInfinity(n);
        // Waiting for the already selected first burst is not permission for
        // a new shot, nor retention of the mover's later full rotation role.
        public static bool FirstFits(float contact,float first,float burst,float remaining)
            =>Known(contact) && Known(first) && Known(burst) && Known(remaining)
                && first<=remaining && contact>first+burst+15f;
        public static int Deadline(int arrived,int originalUntil,float first)
            =>arrived<0 || originalUntil<arrived || first<0 || first>600 || float.IsNaN(first) || float.IsInfinity(first)
                ?-1:(int)Math.Min((long)originalUntil,(long)arrived+(long)Math.Ceiling(first)+15L);
    }

    public static partial class CombatControlHelper
    {
        private sealed class ArrivalCover
        {
            public CombatJobStamp Shot;public IntVec3 Goal;
            public int Accepted,Arrived,Until,MoveId,ShotId,TargetId,EnemyId,LastHeld=-1;
        }

        // Read-only native end observation. Capture exact identities before
        // the finished Goto returns to its pool; no order or path is issued.
        private static void ObserveCoverHandoffEnd(Pawn p,JobCondition condition)
        {
            if(p==null || condition!=JobCondition.Succeeded || p.CurJobDef!=JobDefOf.Goto
                || !CombatOrderHelper.Owned(p,p.CurJob) || !Plans.TryGetValue(p.thingIDNumber,out var plan)
                || !Valid(plan) || plan.OwnedJob!=p.CurJob
                || !SelectedMoves.TryGetValue(p,out var selected) || selected.Key!=p.CurJob
                || p.Position!=selected.Goal || selected.Value?.def!=JobDefOf.AttackStatic
                || !(selected.Value.targetA.Thing is Pawn target) || !Present(p,selected.Value)
                || !CombatOrderHelper.Owned(p,selected.Value))return;
            var verb=p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            if(verb==null)return;
            int tick=Find.TickManager.TicksGame;
            float first=CombatInterceptHelper.MovementLockTicks(p)
                +verb.verbProps.warmupTime*60*p.GetStatValue(StatDefOf.AimingDelayFactor);
            foreach(var pair in CoverTransfers.Where(x=>x.Value.Mover==p && x.Value.Move?.Value==p.CurJob).ToArray())
            {
                var cover=pair.Value;int until=CombatArrivalCoverMath.Deadline(tick,cover.Until,first);
                if(until<=tick)continue;
                cover.Arrival=new ArrivalCover{Shot=new CombatJobStamp(selected.Value),Goal=selected.Goal,
                    Accepted=selected.AcceptedTick,Arrived=tick,Until=until,MoveId=p.CurJob.loadID,
                    ShotId=selected.Value.loadID,TargetId=target.thingIDNumber,EnemyId=cover.Enemy.thingIDNumber};
                ArrivalCoverEvent("exact_native_arrival_armed_first_shot_handoff",pair.Key,cover,cover.Arrival);
            }
        }

        private static bool EndArrivalCover(Pawn gun,CoverTransfer cover,string reason)
        {
            var a=cover.Arrival;cover.Arrival=null;
            ArrivalCoverEvent(reason,gun,cover,a);return false;
        }

        private static bool CurrentArrivalFirstWindow(Pawn p,Pawn target,List<Pawn> threats,float remaining)
        {
            if(!CombatInterceptHelper.CanShootNow(p,target))return false;
            var v=p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;if(v==null)return false;
            float first=v.state==VerbState.Bursting?0:
                p.stances.curStance is Stance_Warmup w && w.focusTarg.Thing==target?w.ticksLeft:
                CombatInterceptHelper.MovementLockTicks(p)+v.verbProps.warmupTime*60*p.GetStatValue(StatDefOf.AimingDelayFactor);
            float burst=Math.Max(0,v.verbProps.burstShotCount-1)*v.verbProps.ticksBetweenBurstShots;
            float contact=threats.Where(MeleeThreat).Select(e=>Math.Min(CombatInterceptHelper.ContactTicks(e,p),
                CombatInterceptMath.StationaryContact(p.Position.DistanceTo(e.Position),Math.Max(1f,e.TicksPerMoveCardinal
                    *(e.CurJob?.locomotionUrgency==LocomotionUrgency.Sprint?.75f:1f)),CombatInterceptHelper.MovementLockTicks(e))))
                .DefaultIfEmpty(10000f).Min();
            if(!CombatArrivalCoverMath.FirstFits(contact,first,burst,remaining))return false;
            float exposure=IncomingRangedExposure(p,p.Position,first+burst+15f);
            return exposure>=0 && !float.IsNaN(exposure) && !float.IsInfinity(exposure) && exposure<=.6f
                && CoverShotWindow(p,target,p.Position,0) && RefugeShotAllowed(p,target);
        }

        private static bool KeepArrivalCover(Pawn gun,CoverTransfer cover)
        {
            var a=cover.Arrival;if(a==null || urgentTeamTransition)return false;
            int tick=Find.TickManager.TicksGame;var mover=cover.Mover;var shot=a.Shot.Value;
            if(tick>a.Until || tick>cover.Until)return EndArrivalCover(gun,cover,"arrival_cover_deadline_expired");
            if(!Eligible(gun) || !Eligible(mover) || gun.Map!=mover.Map || !CohortOwned(gun) || !CohortOwned(mover)
                || CombatNativeHelper.Protected(gun) || CombatNativeHelper.Protected(mover)
                || CareTriageHelper.QueuedCare(gun) || CareTriageHelper.QueuedCare(mover)
                || CaregiverRecoveryHelper.Protected(gun) || CaregiverRecoveryHelper.Protected(mover)
                || gun.carryTracker?.CarriedThing!=null || mover.carryTracker?.CarriedThing!=null
                || gun.jobs.jobQueue.Any() || mover.jobs.jobQueue.Any()
                || !Plans.TryGetValue(mover.thingIDNumber,out var plan) || !Valid(plan)
                || !SelectedMoves.TryGetValue(mover,out var selected) || selected.AcceptedTick!=a.Accepted
                || selected.Value!=shot || shot==null || mover.CurJob!=shot || !CombatOrderHelper.Owned(mover,shot)
                || mover.CurJobDef!=JobDefOf.AttackStatic || mover.Position!=a.Goal || mover.pather?.Moving==true
                || !(shot.targetA.Thing is Pawn target) || target.thingIDNumber!=a.TargetId
                || !Threat(target) || !Threat(cover.Enemy) || cover.Enemy.thingIDNumber!=a.EnemyId)
                return EndArrivalCover(gun,cover,"arrival_cover_exact_job_or_clinical_owner_changed");
            if(CombatShotEvidenceHelper.LastCurrentTick(mover,target.thingIDNumber)>=a.Arrived)
                return EndArrivalCover(gun,cover,"arrival_cover_released_after_exact_current_projectile");
            if(TeamImmediateDanger(gun) || TeamImmediateDanger(mover)
                || CriticalRangedInjury(gun) || MedicalFunctionWarning(gun)
                || CriticalRangedInjury(mover) || MedicalFunctionWarning(mover))
                return EndArrivalCover(gun,cover,"arrival_cover_personal_or_clinical_safety_changed");
            var threats=gun.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            if(!CurrentArrivalFirstWindow(mover,target,threats,a.Until-tick))
                return EndArrivalCover(gun,cover,"arrival_cover_current_first_shot_window_unavailable");
            // Neither a blind gun nor a historical projectile is continuing
            // cover. Existing full gun/FF/escape proof still has to hold.
            if(!CoverJobTargets(gun,cover.Enemy) || !CohortCoverWindow(gun,cover.Enemy,threats)
                || !CombatCoverCommitmentMath.Keep(tick,a.Until,true,true,false,false,true,false,
                    EarliestContact(gun,threats),CombatInterceptHelper.MovementLockTicks(gun)+a.Until-tick))
                return EndArrivalCover(gun,cover,"arrival_cover_gun_window_or_exit_deadline_changed");
            if(a.LastHeld!=tick)
            {a.LastHeld=tick;ArrivalCoverEvent("arrival_cover_kept_before_selected_first_projectile",gun,cover,a);}
            return true;
        }

        [System.Diagnostics.Conditional("LAYA_COMBAT_LAB")]
        private static void ArrivalCoverEvent(string reason,Pawn gun,CoverTransfer cover,ArrivalCover a)
        {
#if LAYA_COMBAT_LAB
            if(ArrivalCoverGame!=Current.Game){ArrivalCoverGame=Current.Game;ArrivalCoverRows.Clear();ArrivalCoverCounts.Clear();}
            ArrivalCoverCounts[reason]=ArrivalCoverCounts.TryGetValue(reason,out var n)?n+1:1;
            if(gun==null || a==null)return;
            if(!ArrivalCoverRows.TryGetValue(gun.thingIDNumber,out var rows))
            {if(ArrivalCoverRows.Count>=8)return;ArrivalCoverRows[gun.thingIDNumber]=rows=new List<object>();}
            rows.Add(new{tick=Find.TickManager.TicksGame,reason,gun=gun.thingIDNumber,mover=cover.Mover.thingIDNumber,
                cover_enemy=cover.Enemy?.thingIDNumber,move_id=a.MoveId,shot_id=a.ShotId,return_target=a.TargetId,
                accepted=a.Accepted,arrived=a.Arrived,until=a.Until,original_until=cover.Until,
                goal_x=a.Goal.x,goal_z=a.Goal.z,current_mover_job=cover.Mover.CurJob?.loadID,
                current_gun_job=gun.CurJob?.loadID,
                exact_current_projectile=CombatShotEvidenceHelper.LastCurrentTick(cover.Mover,a.TargetId)});
            if(rows.Count>32)rows.RemoveAt(8);
#endif
        }
#if LAYA_COMBAT_LAB
        private static Game ArrivalCoverGame;
        private static readonly Dictionary<int,List<object>> ArrivalCoverRows=new Dictionary<int,List<object>>();
        private static readonly Dictionary<string,int> ArrivalCoverCounts=new Dictionary<string,int>();
        private static object ArrivalCoverDiagnostics()=>new{per_gun=ArrivalCoverRows.ToDictionary(x=>x.Key,x=>x.Value.ToArray()),
            reasons=new Dictionary<string,int>(ArrivalCoverCounts),max_guns=8,max_rows=32,
            meaning="Exact native arrival, finite cover retention and current-job first projectile; no movement, shot, hit or battle win is inferred from intent."};
#endif
    }
}
