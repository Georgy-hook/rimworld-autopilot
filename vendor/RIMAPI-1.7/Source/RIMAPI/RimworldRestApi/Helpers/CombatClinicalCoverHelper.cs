using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        private static Pawn ClinicalCoverDoctor(Pawn gun,Pawn enemy)
            =>CombatClinicalPerimeterHelper.CoverSubjects(gun.Map).Where(p=>p!=gun && FocusedRangedThreat(enemy,p)
                && CohortGunFreeFor(gun,p,enemy)).OrderBy(p=>p.health.summaryHealth.SummaryHealthPercent)
                .ThenBy(p=>p.thingIDNumber).FirstOrDefault();
        private static Pawn ClinicalCoverTarget(Pawn gun,List<Pawn> threats)
        {
            if(TeamImmediateDanger(gun) || CriticalRangedInjury(gun) || MedicalFunctionWarning(gun))return null;
            return threats.Where(e=>ClinicalCoverDoctor(gun,e)!=null && CombatInterceptHelper.CanShootNow(gun,e))
                .OrderBy(NextRangedBurst).ThenBy(e=>e.thingIDNumber).FirstOrDefault();
        }
        private static bool ObserveClinicalCover(Pawn gun,Pawn enemy,List<Pawn> threats)
        {
            var doctor=ClinicalCoverDoctor(gun,enemy);
            if(doctor==null || !TeamCoverReady(gun,enemy,threats)
                || AimTarget(gun)!=enemy && gun.CurJob?.targetA.Thing!=enemy)return false;
            if(RenewSharedPatientCover(gun,doctor,enemy))return true;
            bool newlyBound=!CoverTransfers.TryGetValue(gun,out var old) || old.Mover!=doctor || old.Enemy!=enemy;
            if(!newlyBound && old.Arrival!=null && KeepArrivalCover(gun,old))return true;
            CoverTransfers[gun]=new CoverTransfer{Mover=doctor,Enemy=enemy,Until=Find.TickManager.TicksGame+600,Move=CurrentCoverMove(doctor)};
            if(newlyBound)TeamEvent(CombatClinicalPerimeterHelper.IsRecordedPatient(doctor)
                ?"actual_bedside_patient_same_enemy_cover_bound":"actual_unselected_clinician_same_enemy_cover_bound",gun,enemy,doctor);
            return true;
        }
        internal static void BindClinicalEscapeCover(Pawn doctor)
        {
            if(!CombatClinicalPerimeterHelper.InFlight(doctor))return;
            var threats=doctor.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            foreach(var plan in Plans.Values.Where(p=>Valid(p) && p.Pawn.Map==doctor.Map).Take(32).ToArray())
            {
                var gun=plan.Pawn;var enemy=AimTarget(gun);
                if(enemy==null || !threats.Contains(enemy))continue;
                ObserveClinicalCover(gun,enemy,threats);
            }
        }
        private static bool KeepClinicalPatientCover(Pawn gun,CoverTransfer cover)
        {
            if(!CombatClinicalPerimeterHelper.IsRecordedPatient(cover.Mover) || !Threat(cover.Enemy)
                || Find.TickManager.TicksGame>cover.Until || !Eligible(gun)
                || !FocusedRangedThreat(cover.Enemy,cover.Mover) || TeamImmediateDanger(gun)
                || CriticalRangedInjury(gun) || MedicalFunctionWarning(gun)
                || !CombatOrderHelper.Owned(gun,gun.CurJob)
                || gun.jobs.jobQueue.Any(q=>!CombatOrderHelper.Owned(gun,q.job)))return false;
            var threats=gun.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            // A stationary patient's lease needs current real support. It
            // cannot hold a blind gun, steal a different mover's cover,
            // bypass personal danger or authorize an unsafe friendly lane.
            return !threats.Any(e=>FocusedRangedThreat(e,gun)) && TeamCoverReady(gun,cover.Enemy,threats);
        }
        private static bool ClinicalCoverInFlight(Pawn gun,CoverTransfer cover)
        {
            if(!CombatClinicalPerimeterHelper.InFlight(cover.Mover))return false;
            bool foreign=!CombatOrderHelper.Owned(gun,gun.CurJob)
                || gun.jobs.jobQueue.Any(q=>!CombatOrderHelper.Owned(gun,q.job));
            var threats=gun.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            // Intent retention is independent from next-shot/FF admission.
            // Actual arrival, a later job/queue, expiry and personal danger
            // release this lease; the clinician remains an undrafted civilian.
            return CombatCoverCommitmentMath.Keep(Find.TickManager.TicksGame,cover.Until,true,true,false,foreign,
                !CriticalRangedInjury(gun) && !MedicalFunctionWarning(gun),TeamImmediateDanger(gun),
                EarliestContact(gun,threats),CombatInterceptHelper.MovementLockTicks(gun));
        }
    }
}
