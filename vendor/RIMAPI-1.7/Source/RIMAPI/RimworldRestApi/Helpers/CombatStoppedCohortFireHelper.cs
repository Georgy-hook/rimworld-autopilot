using System;
using System.Linq;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        private static bool ReviewOrdinaryCohortTransit(Plan plan,FallbackCohort cohort,List<Pawn> threats)
        {
            // Keep the exact admitted-move receipt while the common reviewer
            // proves retention, replacement or a real current firing handoff.
            // Deleting it first makes every downstream ownership proof fail.
            // Review once per cohort pulse, preserving its original freshness;
            // a deferred proof unwinds before any metadata is retired.
            bool handled=ReviewRangedWithdrawal(plan,threats,freshCohortReview:true);
            if(!CohortInTransit(plan))
            {FallbackMoves.Remove(plan.Pawn);cohort.Posts.Remove(plan.Pawn);cohort.Staged.Remove(plan.Pawn);}
            return handled;
        }

        [System.Diagnostics.Conditional("LAYA_COMBAT_LAB")]
        private static void StoppedFireRefusal(Pawn p,string reason,float? exposure=null,float? horizon=null)
        {
#if LAYA_COMBAT_LAB
            GroupOptionEvent("stopped_fire_"+reason,p,exposure:exposure,horizon:horizon);
#endif
        }
        // Called only AFTER a complete fresh remaining-route refusal and no
        // checked replacement. A justified stop may already be a useful firing
        // point; activate a checked native shot instead of losing ownership to
        // an unselected idle job. Never report the original Goto as arrived.
        private static bool TryStoppedCohortFire(Plan plan)
        {
            var p=plan.Pawn;
            if(!CohortLive(p,out var c) || !CohortInTransit(plan)
                || !FallbackMoves.TryGetValue(p,out var move) || !move.FromCohort
                || move.PhysicianRejoin || move.SupportRejoin || p==c.Doctor
                || CriticalRangedInjury(p) || MedicalFunctionWarning(p) || TeamImmediateDanger(p)
                || CombatNativeHelper.Protected(p) || CareTriageHelper.QueuedCare(p)
                || !CohortCell(p,p.Position))
            {StoppedFireRefusal(p,"actor_or_owned_route_gate");return false;}
            if(p.jobs.jobQueue.Count!=1
                || plan.QueuedShot==null || p.jobs.jobQueue.First().job!=plan.QueuedShot
                || plan.QueuedShot.def!=JobDefOf.AttackStatic
                || !CombatOrderHelper.Owned(p,plan.QueuedShot)
                || !SelectedMoves.TryGetValue(p,out var selected) || selected.Key!=p.CurJob || selected.Value!=plan.QueuedShot)
            {StoppedFireRefusal(p,"exact_queue_gate");return false;}
            float locked=CombatInterceptHelper.MovementLockTicks(p),horizon=locked+TeamCycle(p);
            if(!(horizon>=0 && horizon<=600)){StoppedFireRefusal(p,"unknown_horizon");return false;}
            float exposure=IncomingRangedExposure(p,p.Position,horizon);
            // This actor was explicitly excluded from physician/clinical roles.
            // Use the existing healthy ordinary firing-post ceiling; stopping
            // does not create an additional movement or exposure allowance.
            if(!CombatPhysicianLineMath.Terminal(exposure,false))
            {StoppedFireRefusal(p,"current_exposure",exposure,horizon);return false;}
            var threats=p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            if(threats.Any(t=>MeleeThreat(t) && CombatInterceptHelper.ContactTicks(t,p)<=horizon+90))
            {StoppedFireRefusal(p,"melee_contact_window",exposure,horizon);return false;}
            // An obsolete follow-up target may be blocked/dead while another
            // observed enemy is shootable. Couple BOTH native/FF lanes to the
            // actual new target, as for other healthy ordinary firing posts.
            var target=CohortArrivalShot(p,p.Position,0,threats,locked,requireCurrent:true);
            if(target==null){StoppedFireRefusal(p,"no_current_future_shot",exposure,horizon);return false;}
            // Take retains an equivalent QUEUED job without starting it. The
            // exact sole owned follow-up is obsolete once this unsafe route
            // stops; remove it only after all firing/clinical/foreign proofs.
            CombatOrderHelper.DropQueued(p);
            var shot=JobMaker.MakeJob(JobDefOf.AttackStatic,target);shot.playerForced=true;
            bool accepted,wasUrgent=urgentTeamTransition;urgentTeamTransition=true;
            try{accepted=CombatOrderHelper.Take(p,ref shot);}finally{urgentTeamTransition=wasUrgent;}
            if(!accepted || p.CurJob!=shot || !CombatOrderHelper.Owned(p,shot))
            {StoppedFireRefusal(p,"native_current_job_not_observed");return false;}
            plan.OwnedJob=shot;plan.QueuedShot=null;plan.Target=target;plan.Mode="shoot";
            plan.RangedWithdrawal=null;plan.RecoveryUntilTick=0;
            FallbackMoves.Remove(p);c.Posts.Remove(p);c.Staged.Remove(p);
            SelectedMoves.Remove(p);RetreatJobs.Remove(p);
            TeamEvent("unsafe_remaining_route_handed_to_checked_current_fire",p,target);
            return true;
        }
    }
}
