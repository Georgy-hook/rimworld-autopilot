using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatCoverPreparationMath
    {
        private static bool Known(float n)=>n>=0 && !float.IsNaN(n) && !float.IsInfinity(n);
        // Preparation is not permission to move. The actual path, future shot,
        // physician access and real covering projectile are still admitted later.
        public static bool Due(float contact,float cycle,float escape)
            =>Known(contact) && Known(cycle) && Known(escape) && cycle>0
                && contact<=cycle*2+escape+180;
        public static bool Handoff(float contact,float oldContact,float remaining,float oldTail,
            float first,float burst,float flight,float escape)
            =>Known(contact) && Known(oldContact) && Known(remaining) && Known(oldTail)
                && Known(first) && Known(burst) && Known(flight) && Known(escape)
                && contact+30<oldContact && contact>first+burst+flight+30
                && contact<=remaining+oldTail+first+burst+flight+escape+60;
        public static int Lease(float first,float burst)
            =>Known(first) && Known(burst)?(int)Math.Ceiling(Math.Min(600,Math.Max(30,first+burst+60))):0;
    }

    public static partial class CombatControlHelper
    {
        private static float PreparationDeadline(Pawn mover,Pawn enemy)
            =>MeleeThreat(enemy) && CombatInterceptHelper.Pursuing(enemy,mover)
                ?CombatInterceptHelper.ContactTicks(enemy,mover)
                :FocusedRangedThreat(enemy,mover)?NextRangedBurst(enemy):float.PositiveInfinity;

        private static bool PreparationMover(Plan plan,FallbackCohort c,List<Pawn> threats)
        {
            var p=plan.Pawn;
            // Preparing someone else's gun does not require this threatened
            // actor to have a current shot. Short-range/blocked guns need that
            // preparation before their pursuer enters their own range. Actual
            // departure still requires the original route/future-shot proofs.
            if(!CohortStationary(plan,threats)
                || TeamImmediateDanger(p) || KeepArrivalShot(p)
                || CombatNativeHelper.Protected(p) || CareTriageHelper.QueuedCare(p))return false;
            // Native arrival can precede the cohort's next review. An unstaged
            // actor standing at its exact completed goal is NOT a fresh mover.
            // The same dwell/first-shot/pressure rule must apply in that gap.
            if(FallbackMoves.TryGetValue(p,out var arrival) && p.Position==arrival.Goal)
                return CanRenewCohortBound(p,arrival,threats);
            if(!c.Staged.Contains(p))return true;
            // A second approach may require another bound. It must not steal
            // a fresh arrival's first real volley or reset an in-flight receipt.
            return FallbackMoves.TryGetValue(p,out var done) && done.Arrived>=0
                && CanRenewCohortBound(p,done,threats);
        }

        private static bool PreparationGun(Plan plan,Pawn mover,Pawn enemy,List<Pawn> threats)
        {
            var p=plan.Pawn;
            if(p==mover || !CohortStationary(plan,threats) || TeamImmediateDanger(p)
                || KeepArrivalShot(p) || KeepCoverTurn(p,enemy) || HoldingRecovery(plan,plan.Tactic)
                || !CohortGunFreeFor(p,mover,enemy) || !CohortCoverWindow(p,enemy,threats,true))return false;
            var v=p.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
            if(v.state==VerbState.Bursting)return CoverJobTargets(p,enemy) && AimTarget(p)==enemy;
            var warm=p.stances.curStance as Stance_Warmup;
            if(warm==null || warm.focusTarg.Thing==enemy)return true;
            // A different native warmup is useful work. Replace it only for a
            // genuinely earlier observed melee deadline which cannot wait for
            // that volley AND a new aim/flight/escape window. Never shorten aim.
            if(!MeleeThreat(enemy) || !(warm.focusTarg.Thing is Pawn old) || !Threat(old))return false;
            var oldVictim=ObservedVictim(old);
            float oldContact=oldVictim!=null && oldVictim.Faction==Faction.OfPlayer
                ?PreparationDeadline(oldVictim,old):10000;
            float first=v.verbProps.warmupTime*60*p.GetStatValue(StatDefOf.AimingDelayFactor);
            float burst=Math.Max(0,v.verbProps.burstShotCount-1)*v.verbProps.ticksBetweenBurstShots;
            float flight=CombatInterceptMath.NativeFlightTicks(p.Position.DistanceTo(enemy.Position),
                v.verbProps.defaultProjectile?.projectile?.SpeedTilesPerTick ?? 0);
            return CombatCoverPreparationMath.Handoff(PreparationDeadline(mover,enemy),oldContact,warm.ticksLeft,
                burst+p.equipment.Primary.GetStatValue(StatDefOf.RangedWeapon_Cooldown)*60,
                first,burst,flight,8f/Math.Max(.1f,Speed(mover))*60f);
        }

        private static void PrepareCohortCover(Plan[] plans,List<Pawn> threats,FallbackCohort c)
        {
            PromoteSecondaryCohort(c);
            bool parallel=PendingCohort(c);
            if(parallel && (plans.Length<4 || c.Departed.Count<2 || !threats.All(MeleeThreat)
                || SecondaryCohortValid(c)))return;
            if(!SecondaryCohortValid(c))ClearSecondaryCohort(c);
            var pairs=plans.Where(p=>PreparationMover(p,c,threats)
                    && (!parallel || p.Pawn!=c.PendingMover && p.Pawn!=c.PendingGun))
                .SelectMany(p=>threats.Select(e=>new{Mover=p,Enemy=e,Deadline=PreparationDeadline(p.Pawn,e)}))
                .Where(x=>!float.IsInfinity(x.Deadline) && !float.IsNaN(x.Deadline)
                    && (!MeleeThreat(x.Enemy) || CombatCoverPreparationMath.Due(x.Deadline,TeamCycle(x.Mover.Pawn),
                        8f/Math.Max(.1f,Speed(x.Mover.Pawn))*60f)))
                // Use the movement review's fair ordering here too. A fully
                // rejected page must not reselect the same nearer actor before
                // a never-reviewed threatened physician/peer gets its turn.
                .OrderBy(x=>c.Departed.Contains(x.Mover.Pawn))
                .ThenBy(x=>c.LastMemberReview.TryGetValue(x.Mover.Pawn,out var reviewed)?reviewed:-1)
                .ThenBy(x=>x.Deadline).ThenByDescending(x=>x.Mover.Pawn==c.Doctor)
                .ThenBy(x=>x.Mover.Pawn.thingIDNumber).ToArray();
            foreach(var pair in pairs)
            {
                var mover=pair.Mover;var enemy=pair.Enemy;
                var gun=plans.Where(candidate=>(!parallel || CombatParallelCoverMath.Independent(
                        c.PendingMover.thingIDNumber,c.PendingGun.thingIDNumber,mover.Pawn.thingIDNumber,candidate.Pawn.thingIDNumber))
                        && PreparationGun(candidate,mover.Pawn,enemy,threats))
                    .OrderByDescending(candidate=>CoverJobTargets(candidate.Pawn,enemy) && AimTarget(candidate.Pawn)==enemy)
                    .ThenBy(candidate=>candidate.Pawn.stances.curStance is Stance_Warmup && AimTarget(candidate.Pawn)!=enemy)
                    .ThenBy(candidate=>candidate.Pawn==c.Doctor).ThenBy(candidate=>candidate.Pawn.thingIDNumber).FirstOrDefault();
                if(gun==null)continue;
                var p=gun.Pawn;var v=p.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
                var old=p.stances.curStance as Stance_Warmup;
                bool handoff=old!=null && old.focusTarg.Thing!=enemy;
                var shot=JobMaker.MakeJob(JobDefOf.AttackStatic,enemy);shot.playerForced=true;
                if(!CombatOrderHelper.Take(p,ref shot) || p.CurJob!=shot || shot.targetA.Thing!=enemy)continue;
                // Native ordered AttackStatic can retain the old target's
                // stance. An urgent transfer must restart the loaded aim, not
                // report the new job as an already firing covering gun.
                if(handoff && p.stances.curStance==old && v.state!=VerbState.Bursting)
                {p.stances.CancelBusyStanceSoft();v.Reset();}
                gun.OwnedJob=shot;gun.QueuedShot=null;gun.Target=enemy;gun.Mode="shoot";
                if(c.Staged.Contains(mover.Pawn))ReopenCompletedCohortBound(c,mover.Pawn);
                float first=p.stances.curStance is Stance_Warmup current && current.focusTarg.Thing==enemy
                    ?current.ticksLeft:CombatInterceptHelper.MovementLockTicks(p)
                        +v.verbProps.warmupTime*60*p.GetStatValue(StatDefOf.AimingDelayFactor);
                int until=Find.TickManager.TicksGame+CombatCoverPreparationMath.Lease(first,
                    Math.Max(0,v.verbProps.burstShotCount-1)*v.verbProps.ticksBetweenBurstShots);
                if(parallel)
                {c.PreparedMover=mover.Pawn;c.PreparedGun=p;c.PreparedEnemy=enemy;c.PreparedUntil=until;}
                else
                {c.PendingMover=mover.Pawn;c.PendingGun=p;c.PendingEnemy=enemy;c.PendingUntil=until;}
                CoverExecutionEvent(handoff?"next_approach_cover_restarts_full_native_aim":"continuous_same_enemy_cover_prepared",
                    p,enemy,mover.Pawn);
                TeamEvent("same_enemy_cover_prepared_before_generic_fire",p,enemy,mover.Pawn);
                if(parallel)TeamEvent("independent_secondary_cover_prepared",p,enemy,mover.Pawn);
                return;
            }
        }

        private static void ReleaseCompletedPreparation(FallbackCohort c,Pawn mover)
        {
            // This boundary is reached only after a normally completed route
            // page with no accepted move. Budget deferral unwinds before it;
            // successful admission returns before it. Retire optional metadata
            // only: native fire, an owned move and actual cover leases stay put.
            if(c.PendingMover!=mover)return;
            CoverExecutionEvent("completed_route_page_yields_cover_preparation",c.PendingGun,c.PendingEnemy,mover);
            c.PendingMover=c.PendingGun=c.PendingEnemy=null;c.PendingUntil=0;
        }
    }
}
