using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        private sealed class RefugeArrival
        {
            public CombatJobStamp Move;public IntVec3 Goal;public int Until,Arrived=-1,NextReview;
            public bool CheckedTransition;
            public bool ExitNeeded;public int LastExitReview=-1;
        }
        private static void RememberRefugeMove(Plan plan,Job move)
        {
            plan.Refuge=new RefugeArrival{Move=new CombatJobStamp(move),Goal=move.targetA.Cell,
                Until=Find.TickManager.TicksGame+1200};
        }
        public static void ObserveRefugeJobEnd(Pawn p,JobCondition condition)
        {
            ObserveCoverHandoffEnd(p,condition);
            if(p==null || !Plans.TryGetValue(p.thingIDNumber,out var plan))return;
            var receipt=plan.Refuge;
            if(receipt?.Move?.Value==null || receipt.Move.Value!=p.CurJob)return;
            if(condition!=JobCondition.Succeeded || p.CurJobDef!=JobDefOf.Goto || p.Position!=receipt.Goal)
            {plan.Refuge=null;return;}
            receipt.Arrived=Find.TickManager.TicksGame;receipt.Move=null;
            TeamEvent("refuge_exact_native_arrival",p,plan.Target);
        }
        private static Plan ArrivedRefuge(Pawn p)
        {
            if(p==null || !Plans.TryGetValue(p.thingIDNumber,out var plan) || plan.Refuge==null)return null;
            var r=plan.Refuge;
            // The receipt follows only the existing exact selected control
            // lease. A fresh director renewal is not an expiring generic hold;
            // losing Valid(plan) still ends it, including its wall-clock lease.
            if(Valid(plan) && plan.UntilTick>r.Until)r.Until=plan.UntilTick;
            if(!Valid(plan) || !DefensivePlan(plan.Tactic) || Find.TickManager.TicksGame>r.Until
                || p.Position!=r.Goal || CombatNativeHelper.Protected(p) || CareTriageHelper.QueuedCare(p)
                || CaregiverRecoveryHelper.Protected(p) || p.carryTracker?.CarriedThing!=null
                || p.jobs.jobQueue.Any(q=>!CombatOrderHelper.Owned(p,q.job))
                || p.CurJob!=null && !CombatOrderHelper.Owned(p,p.CurJob)
                    && !(p.CurJobDef==JobDefOf.Wait_Combat && !p.CurJob.playerForced))
            {if(r.Arrived>=0)plan.Refuge=null;return null;}
            return r.Arrived>=0?plan:null;
        }
        private static bool RefugeShotWindow(Plan plan,Pawn target)
        {
            var p=plan.Pawn;
            if(target==null || !Threat(target) || !CombatInterceptHelper.CanShootNow(p,target))return false;
            float limit=IsReservedDoctor(p) || CriticalRangedInjury(p) || MedicalFunctionWarning(p) ? .1f : .6f;
            float cycle=TeamCycle(p);
            float now=IncomingRangedExposure(p,p.Position),after=IncomingRangedExposure(p,p.Position,cycle);
            if(float.IsNaN(now) || float.IsNaN(after) || float.IsInfinity(now) || float.IsInfinity(after)
                || now>limit || after>limit)return false;
            return CoverShotWindow(p,target,p.Position,0);
        }
        // Shared sink: optional group fire, doctor return, formation and range
        // posts cannot silently replace the same arrived defensive refuge.
        public static bool RefugeOrderAllowed(Pawn p,Job requested)
        {
            var plan=ArrivedRefuge(p);
            if(plan==null || requested==null || TeamImmediateDanger(p))return true;
            if(requested.def==JobDefOf.Goto)
            {
                bool allowed=plan.Refuge.CheckedTransition;
                if(!allowed)TeamEvent("refuge_optional_move_requires_fresh_exit",p,plan.Target);
                return allowed;
            }
            if(requested.def!=JobDefOf.AttackStatic)return true;
            return RefugeShotAllowed(p,requested.targetA.Thing as Pawn);
        }
        public static bool RefugeShotAllowed(Pawn p,Pawn target)
        {
            var plan=ArrivedRefuge(p);
            if(plan==null || TeamImmediateDanger(p))return true;
            bool window=RefugeShotWindow(plan,target);
            TeamEvent(window?"refuge_full_shot_window_allowed":"refuge_shot_without_safe_cycle_refused",p,target);
            return window;
        }
        private static void ReviewArrivedRefuges()
        {
            int tick=Find.TickManager.TicksGame;
            foreach(var selected in Plans.Values.Where(Valid).ToArray())
            {
                var p=selected.Pawn;var plan=ArrivedRefuge(p);
                if(plan==null || tick<plan.Refuge.NextReview)continue;
                var r=plan.Refuge;r.NextReview=tick+30;
                try
                {
                    var threats=p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
                    if(threats.Count==0 || threats.All(MeleeThreat)){plan.Refuge=null;continue;}
                    r.ExitNeeded=false;
                    // Existing immediate-contact/clinical handling remains first.
                    if(TeamImmediateDanger(p))continue;
                    ReviewNativeIdleFire(plan);
                    var target=p.CurJob?.targetA.Thing as Pawn ?? AimTarget(p) ?? plan.Target;
                    if(RefugeShotWindow(plan,target))continue;
                    var verb=p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
                    // Finish an actual native burst; block its next unfired
                    // optional order and retain the ordinary cooldown/path proof.
                    if(verb?.state==VerbState.Bursting)continue;
                    if(p.CurJobDef==JobDefOf.AttackStatic && CombatOrderHelper.Owned(p,p.CurJob))
                        StopUnsafeOwnedShot(plan);
                    if(p.CurJobDef==JobDefOf.Wait_Combat && !CombatOrderHelper.Owned(p,p.CurJob))
                    {
                        var hold=JobMaker.MakeJob(JobDefOf.Wait_Combat);hold.playerForced=true;
                        if(!CombatOrderHelper.Take(p,ref hold))continue;
                        plan.OwnedJob=hold;plan.QueuedShot=null;plan.Mode="retreat";
                    }
                    float forecast=IncomingRangedExposure(p,p.Position,TeamCycle(p));
                    r.ExitNeeded=forecast>.2f;
                }
                catch(CombatReviewDeferredException){r.NextReview=tick;throw;}
            }
        }
        // Fire-ready peers receive their unchanged fast phase before ANY
        // owned-path transaction for this refuge. Rotate bounded exit pages.
        private static void ReviewRefugeExits()
        {
            int tick=Find.TickManager.TicksGame;
            foreach(var candidate in Plans.Values.Where(Valid).Where(p=>p.Refuge?.ExitNeeded==true)
                .OrderBy(p=>p.Refuge.LastExitReview).ThenBy(p=>p.Pawn.thingIDNumber).ToArray())
            {
                var plan=ArrivedRefuge(candidate.Pawn);
                if(plan==null)continue;
                var r=plan.Refuge;r.LastExitReview=tick;
                var p=plan.Pawn;
                var threats=p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
                if(threats.Count==0 || TeamImmediateDanger(p))continue;
                r.CheckedTransition=true;
                bool priorUrgent=urgentTeamTransition;urgentTeamTransition=true;
                try
                {
                    if(TryBreakRangedContact(plan,threats,true))
                        TeamEvent("refuge_fresh_checked_exit_before_rejoin",p,plan.Target);
                }
                finally{r.CheckedTransition=false;urgentTeamTransition=priorUrgent;}
                return; // One retained finite native-path page per pulse.
            }
        }
        // Called only after the original cohort's physical route, future
        // shot/FF, deadline, clinical-access and actual-cover proofs. This
        // transfers ownership of the NEXT move, never claims its arrival.
        private static bool TakeCheckedRefugeRejoin(Plan mover,Pawn gun,Pawn enemy,bool firingRejoin,ref Job move)
        {
            var p=mover.Pawn;var arrived=ArrivedRefuge(p);
            if(arrived==null || !firingRejoin)return CombatOrderHelper.Take(p,ref move);
            if(gun==null || !Eligible(gun) || gun==p || enemy==null || !Threat(enemy)
                || !CombatOrderHelper.Owned(gun,gun.CurJob) || AimTarget(gun)!=enemy
                || gun.CurJobDef==JobDefOf.Goto || gun.CurJobDef==JobDefOf.AttackMelee || gun.jobs.jobQueue.Any())return false;
            int tick=Find.TickManager.TicksGame,shot=CombatShotEvidenceHelper.LastTick(gun,enemy.thingIDNumber);
            float cycle=TeamCycle(gun);
            if(shot<0 || shot>tick || float.IsNaN(cycle) || float.IsInfinity(cycle) || cycle<0 || tick-shot>cycle)return false;
            var r=arrived.Refuge;r.CheckedTransition=true;
            try
            {
                if(!CombatOrderHelper.Take(p,ref move))return false;
                // Take's exact native current/queued job readback succeeded.
                // The existing cohort now owns the route and selected shot;
                // the old refuge must not veto its checked follow-up queue.
                mover.Refuge=null;
                TeamEvent("refuge_handoff_to_checked_cohort_move",p,enemy,gun);
                return true;
            }
            finally{r.CheckedTransition=false;}
        }
    }
    [HarmonyPatch(typeof(Pawn_JobTracker),nameof(Pawn_JobTracker.EndCurrentJob))]
    public static class CombatRefugeNativeEndObservation
    {
        public static void Prefix(Pawn ___pawn,JobCondition condition)
            =>CombatControlHelper.ObserveRefugeJobEnd(___pawn,condition);
    }
}
