using RimWorld;
using System.Linq;
using Verse;
namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        private static bool CanShareStaticPatientCover(Pawn gun,Pawn mover,Pawn enemy,CoverTransfer held)
        {
            if(held==null || held.PatientCover!=null || held.Mover==mover || held.Enemy!=enemy
                || !CombatClinicalPerimeterHelper.IsRecordedPatient(held.Mover)
                || held.Mover.pather?.Moving==true || held.Mover.carryTracker?.CarriedThing!=null
                || AimTarget(gun)!=enemy || !KeepClinicalPatientCover(gun,held)
                || !Plans.TryGetValue(mover.thingIDNumber,out var plan) || !Valid(plan)
                || !FallbackCohorts.TryGetValue(mover.Map,out var cohort)
                || !SupportAtBlindPost(plan,cohort,mover.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList()))return false;
            // The gun keeps the SAME actual target. No existing moving doctor
            // or fighter can be borrowed. The subsequent move still needs its
            // complete native route, actual projectile, future shot/FF and
            // clinical access proof; this predicate grants no movement itself.
            return true;
        }
        private static CoverTransfer CaptureStaticPatientCover(Pawn gun,Pawn mover,Pawn enemy)
            =>CoverTransfers.TryGetValue(gun,out var held) && CanShareStaticPatientCover(gun,mover,enemy,held)?held:null;
        private static bool RenewSharedPatientCover(Pawn gun,Pawn patient,Pawn enemy)
        {
            if(!CoverTransfers.TryGetValue(gun,out var held) || held.PatientCover==null
                || held.PatientCover.Mover!=patient || held.Enemy!=enemy)return false;
            // ObserveClinicalCover already proved real same-target fire. Keep
            // the exact original patient lease object while the second gun
            // walks. It cannot be overwritten by a new generic cover binding.
            held.PatientCover.Until=Find.TickManager.TicksGame+600;return true;
        }
        private static void RestoreSharedPatientCover(Pawn gun)
        {
            if(!CoverTransfers.TryGetValue(gun,out var held) || held.PatientCover==null
                || ActiveCoverTransfer(gun,held) || KeepArrivalCover(gun,held))return;
            // Arrival, a later mover order or expiry releases only the added
            // movement obligation. Original patient context/lifetime survives;
            // its usual current support/ownership/danger guards still apply.
            CoverTransfers[gun]=held.PatientCover;
            TeamEvent("stationary_patient_cover_restored_after_shared_move",gun,held.Enemy,held.PatientCover.Mover);
        }
    }
}
