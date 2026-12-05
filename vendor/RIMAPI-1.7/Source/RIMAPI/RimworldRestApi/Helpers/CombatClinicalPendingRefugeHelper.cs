using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static partial class CombatClinicalPerimeterHelper
    {
        private static bool RecordPendingCareRefuge(CombatClinicalAreaState state,Pawn p,Job care,Area prior,int tick)
        {
            if(care==null || p.CurJob!=care || care.def!=JobDefOf.TendPatient || !care.endAfterTendedOnce
                || !p.jobs.jobQueue.Any(q=>MedicalTendReviewHelper.OwnsQueuedReview(p,q.job))
                || p.jobs.jobQueue.Any(q=>!MedicalTendReviewHelper.OwnsQueuedReview(p,q.job))
                || state.Records.Any(r=>r.PawnId==p.thingIDNumber && r.MapId==p.Map.uniqueID))return false;
            // The current cell is exposed. Record the accepted finite clinical
            // transaction without painting an unsafe "safe area" or stopping
            // it. Only native completion can make its owned review movable.
            state.Records.Add(new CombatClinicalAreaRecord{PawnId=p.thingIDNumber,MapId=p.Map.uniqueID,
                AreaId=-1,PreviousAreaId=prior?.ID ?? -1,Until=tick+1800,PendingCareRefuge=true,
                PatientId=(CombatNativeHelper.CareTarget(p) as Pawn)?.thingIDNumber ?? -1});
            if(CombatNativeHelper.CareTarget(p)==p)ObserveAcceptedSelfContinuation(state,p);
            Trace(p,"exposed_finite_care_recorded_without_area_or_interruption");return true;
        }

        private static void ReviewPendingCareRefuge(CombatClinicalAreaState state,CombatClinicalAreaRecord r,Pawn p,Map map,int tick)
        {
            if(map==null || p==null || p.Dead || tick>=r.Until || CombatMedicalTransitionHelper.ThreatsClear(map))
            {state.Records.Remove(r);return;}
            int currentArea=p.playerSettings?.AreaRestrictionInPawnCurrentMap?.ID ?? -1;
            if(r.Overridden || r.MovementOverridden || currentArea!=r.PreviousAreaId)
            {
                // No area was ever assigned by this receipt. A subsequent
                // human area/order wins; never restore over it or re-enroll.
                r.Overridden=true;return;
            }
            if(CombatNativeHelper.HasClinicalCareJob(p))
            {r.Until=tick+1800;return;}
            if(!FreeAfterCare(p,r))return;
            var threats=map.mapPawns.AllPawnsSpawned.Where(t=>!t.Dead && !t.Downed
                && !t.Position.Fogged(map) && CombatNativeHelper.IsPlayerThreat(t)).ToArray();
            if(threats.Length==0)return;
            // Allocation and assignment of the narrow corridor occur only
            // after the existing complete native safety/path checks succeed.
            EscapeAfterCare(p,r,null,Previous(map,r),threats);
        }
    }
}
