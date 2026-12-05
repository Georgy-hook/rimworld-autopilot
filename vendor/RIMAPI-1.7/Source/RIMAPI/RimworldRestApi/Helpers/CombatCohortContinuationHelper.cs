using System;
using System.Linq;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatCohortContinuationMath
    {
        private static bool Known(float n)=>n>=0 && !float.IsNaN(n) && !float.IsInfinity(n);
        // No new route is licensed. Retain only an exact previously admitted
        // ordinary crossing with no larger native peak and a covered endpoint,
        // comparing remaining travel AND one loaded firing cycle on both sides.
        public static bool Fits(float route,float holding,float peak,float admittedPeak,
            float terminal,float holdingTerminal,float travel,float settle)
            =>Known(route) && Known(holding) && Known(peak) && Known(admittedPeak)
                && Known(terminal) && Known(holdingTerminal) && Known(travel) && Known(settle)
                && travel>0 && settle>0 && peak<=admittedPeak+.001f && terminal<=.6f
                && route+terminal*settle<=holding+holdingTerminal*settle-(travel+settle)*.1f;
    }

    public static partial class CombatControlHelper
    {
        private static bool KeepAdmittedCohortRoute(Pawn p,IntVec3 goal,float total,float holding,
            float peak,float terminal,float holdingTerminal,float travel,float settle)
        {
            if(!CohortLive(p,out var c) || !Plans.TryGetValue(p.thingIDNumber,out var plan)
                || !CohortInTransit(plan) || !FallbackMoves.TryGetValue(p,out var move)
                || !move.FromCohort || move.PhysicianRejoin || move.SupportRejoin || p==c.Doctor
                || move.Goal!=goal || p.CurJob!=move.Job.Value || plan.OwnedJob!=p.CurJob
                || CriticalRangedInjury(p) || MedicalFunctionWarning(p) || TeamImmediateDanger(p)
                || CombatNativeHelper.Protected(p) || CareTriageHelper.QueuedCare(p)
                || p.jobs.jobQueue.Any(q=>!CombatOrderHelper.Owned(p,q.job))
                || !(plan.QueuedShot?.targetA.Thing is Pawn target) || !Threat(target)
                || !Present(p,plan.QueuedShot)
                || !CombatCohortContinuationMath.Fits(total,holding,peak,move.AcceptedRangedPeak,
                    terminal,holdingTerminal,travel,settle))return false;
            // The original same target must still offer both actual-current
            // and measured-arrival native Pawn lanes with friendly-fire checks.
            // No path is acquired here; the caller just checked the live cursor.
            var threats=new List<Pawn>{target};
            if(CohortArrivalShot(p,goal,travel,threats,0,requireCurrent:true)!=target)return false;
            TeamEvent("admitted_cohort_crossing_kept_within_original_risk",p,target);
            return true;
        }
    }
}
