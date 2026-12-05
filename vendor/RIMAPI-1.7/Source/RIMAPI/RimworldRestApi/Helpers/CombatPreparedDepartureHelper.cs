using System;
using System.Linq;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatPreparedDepartureMath
    {
        private static bool Known(float n)=>n>=0 && !float.IsNaN(n) && !float.IsInfinity(n);
        // Do not sacrifice a useful own volley when it can finish, cool down,
        // move and still return fire before the same measured contact limit.
        public static bool NeedsHold(float afterHold,float wait,float ownWarmup,float cycle,float aim,float burst)
            =>Known(afterHold) && Known(wait) && Known(ownWarmup) && Known(cycle) && Known(aim) && Known(burst)
                && cycle>=aim+burst && !CombatFallbackMath.ArrivalMargin(
                    afterHold+wait-ownWarmup-(cycle-aim),aim,burst,true);
    }

    public static partial class CombatControlHelper
    {
        private sealed class PreparedCohortDeparture
        {
            public Pawn Mover,Gun,Enemy;
            public CombatJobStamp Hold;
            public int Created,Until;
            public IntVec3 Goal;
        }

        // This is a short, accepted stationary job after ALL prospective
        // departure proofs, not a movement or a promise that the gun will fire.
        // It may cancel this mover's own warmup, never a burst or cooldown.
        private static bool TakePreparedCohortHold(FallbackCohort c,Plan mover,Plan gun,Pawn enemy,IntVec3 goal,float wait)
        {
            var p=mover.Pawn;var old=p.stances.curStance as Stance_Warmup;
            if(old==null || c.DepartureWaited.Contains(p) || wait<=0 || wait>600 || float.IsNaN(wait)
                || !CohortOwned(p) || p.CurJobDef!=JobDefOf.AttackStatic || !CombatOrderHelper.Owned(p,p.CurJob)
                || p.jobs.jobQueue.Any() || CombatNativeHelper.Protected(p) || CareTriageHelper.QueuedCare(p)
                || KeepArrivalShot(p) || TeamImmediateDanger(p) || MedicalFunctionWarning(p)
                || KeepTransferredCover(p,null) || KeepCoverTurn(p))return false;
            var v=p.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
            if(v.state==VerbState.Bursting || !CoverJobTargets(gun.Pawn,enemy)
                || !(gun.Pawn.stances.curStance is Stance_Warmup ready) || ready.focusTarg.Thing!=enemy)return false;
            var hold=JobMaker.MakeJob(JobDefOf.Wait_Combat);hold.playerForced=true;
            hold.expiryInterval=(int)Math.Ceiling(wait);hold.checkOverrideOnExpire=true;
            // The explicit cover veto above is required: an unsafe-shot stop
            // uses the same Wait_Combat def and must bypass ordinary cover
            // retention. This preparatory hold has no such safety authority.
            if(!CombatOrderHelper.Take(p,ref hold))return false;
            if(p.CurJob!=hold || !CombatOrderHelper.Owned(p,hold))
            {
                p.jobs.jobQueue.RemoveAll(p,j=>j==hold && CombatOrderHelper.Owned(p,j));
                return false;
            }
            if(p.stances.curStance==old && v.state!=VerbState.Bursting)
            {p.stances.CancelBusyStanceSoft();v.Reset();}
            mover.OwnedJob=hold;mover.QueuedShot=null;mover.Target=enemy;mover.Mode="shoot";
            int tick=Find.TickManager.TicksGame;
            c.Departure=new PreparedCohortDeparture{Mover=p,Gun=gun.Pawn,Enemy=enemy,Hold=new CombatJobStamp(hold),
                Created=tick,Until=tick+hold.expiryInterval,Goal=goal};
            c.DepartureWaited.Add(p);
            TeamEvent("finite_departure_hold_after_full_route_proof",p,enemy,gun.Pawn);
            return true;
        }

        // No actual cover projectile means no departure. A bounded wait can
        // prevent the next own volley consuming the checked escape window.
        // The actual move will repeat the complete proof AFTER observed fire.
        private static bool PrepareCohortDeparture(FallbackCohort c,Plan[] plans,List<Pawn> threats)
        {
            if(threats.Count==0 || !threats.All(MeleeThreat) || !PendingCohort(c))return false;
            var mover=plans.FirstOrDefault(p=>p.Pawn==c.PendingMover);
            var gun=plans.FirstOrDefault(p=>p.Pawn==c.PendingGun);
            if(mover==null || gun==null || c.DepartureWaited.Contains(mover.Pawn)
                || !PreparationMover(mover,c,threats) || c.Staged.Contains(mover.Pawn)
                || !(mover.Pawn.stances.curStance is Stance_Warmup)
                || PhysicianAtBlindPost(mover,c,threats) || SupportAtBlindPost(mover,c,threats)
                || !CoverJobTargets(gun.Pawn,c.PendingEnemy)
                || !(gun.Pawn.stances.curStance is Stance_Warmup warm) || warm.focusTarg.Thing!=c.PendingEnemy
                || !CohortCoverWindow(gun.Pawn,c.PendingEnemy,threats,true))return false;
            if(CoverExecutionReady(gun.Pawn,c.PendingEnemy) && CombatFallbackMath.CoverObserved(c.Created,
                CombatShotEvidenceHelper.LastCurrentTick(gun.Pawn,c.PendingEnemy.thingIDNumber),Find.TickManager.TicksGame,TeamCycle(gun.Pawn)))return false;
            float wait=Math.Max(1,warm.ticksLeft)+30;
            if(!CombatPhysicianLineMath.Terminal(IncomingRangedExposure(mover.Pawn,mover.Pawn.Position,wait),mover.Pawn==c.Doctor))return false;
            return TryCommitCohortMove(c,mover,gun,c.PendingEnemy,threats,false,false,wait);
        }

        // This authority lasts only for its exact accepted hold, ready gun and
        // original deadline. It cannot veto care, a later manual order, urgent
        // safety, an in-progress burst or the fully checked real departure.
        private static bool KeepPreparedCohortDeparture(Pawn p)
        {
            if(urgentTeamTransition || !CohortLive(p,out var c) || c.Departure==null)return false;
            var h=c.Departure;int tick=Find.TickManager.TicksGame;
            if(h.Mover!=p || tick>=h.Until || p.CurJob!=h.Hold.Value || !CombatOrderHelper.Owned(p,p.CurJob)
                || p.jobs.jobQueue.Any() || CombatNativeHelper.Protected(p) || CareTriageHelper.QueuedCare(p)
                || TeamImmediateDanger(p) || MedicalFunctionWarning(p) || !Eligible(h.Gun)
                || h.Gun.Map!=p.Map || h.Gun.jobs.jobQueue.Any() || !Threat(h.Enemy)
                || !CoverJobTargets(h.Gun,h.Enemy) || TeamImmediateDanger(h.Gun)
                || CriticalRangedInjury(h.Gun) || MedicalFunctionWarning(h.Gun)
                || !CombatInterceptHelper.CanShootNow(h.Gun,h.Enemy))return false;
            bool sameWarmup=h.Gun.stances.curStance is Stance_Warmup warm && warm.focusTarg.Thing==h.Enemy;
            int shot=CombatShotEvidenceHelper.LastCurrentTick(h.Gun,h.Enemy.thingIDNumber);
            bool fired=shot>=h.Created && shot<=tick;
            if(!sameWarmup && !fired)return false;
            TeamEvent("finite_prepared_departure_waits_for_actual_cover",p,h.Enemy,h.Gun);
            return true;
        }
    }
}
