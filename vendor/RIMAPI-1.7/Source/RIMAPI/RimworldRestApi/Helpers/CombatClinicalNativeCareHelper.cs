using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using RIMAPI.Core;
using RIMAPI.Models;
using RIMAPI.Services;
namespace RIMAPI.Helpers
{
    public static partial class CombatClinicalPerimeterHelper
    {
        private sealed class PatientStay
        {public Pawn Doctor;public CombatJobStamp Care,Wait;public int Until;public bool Cancelled;}
        private static readonly Dictionary<Pawn,PatientStay> PatientStays=new Dictionary<Pawn,PatientStay>();
        private static Game PatientStayGame;
        private static void ResetPatientStaysForGame()
        {if(PatientStayGame!=Current.Game){PatientStays.Clear();PatientStayGame=Current.Game;}}

        internal static bool OwnsPatientStay(Pawn p)=>PatientStayGame==Current.Game && p!=null && PatientStays.TryGetValue(p,out var s)
            && !s.Cancelled && s.Wait.Value==p.CurJob && p.CurJob!=null && Find.TickManager.TicksGame<s.Until;
        internal static bool CanStayForTend(Pawn p)
        {
            if(p==null || !p.Spawned || p.Dead || p.InMentalState || p.jobs==null || p.jobs.jobQueue.Any()
                || p.carryTracker?.CarriedThing!=null || CombatNativeHelper.HasClinicalCareJob(p)
                || CombatNativeHelper.HasCareRetreat(p) || CareTriageHelper.QueuedCare(p)
                || CaregiverRecoveryHelper.Protected(p) || EnvironmentalAreaHelper.Managed(p))return false;
            // Existing bed rest stays untouched. A journey named LayDown is
            // not actual bed arrival and cannot support a stationary tend.
            if(p.InBed() && p.pather?.Moving!=true)return true;
            if(p.Downed)return p.pather?.Moving!=true;
            if(p.CurJobDef==JobDefOf.LayDown || p.CurJobDef==JobDefOf.Ingest
                || p.needs?.food!=null && !(p.needs.food.CurLevelPercentage>=.25f)
                || p.needs?.rest!=null && !(p.needs.rest.CurLevelPercentage>=.25f))return false;
            if(p.Drafted)return CombatOrderHelper.Owned(p,p.CurJob)
                && CombatControlHelper.CurrentPlan(p)!=null && !p.CurJob.killIncappedTarget;
            if(p.pather?.Moving==true)return false;
            if(OwnsPatientStay(p) || MedicalTendReviewHelper.OwnsCurrentReview(p))return true;
            // A native fear job can keep cowering at its reached destination
            // after its threat dies. It need not block the recorded physician
            // indefinitely. This grants no stay during movement or danger;
            // actual accepted care still binds the finite patient wait below.
            if(p.CurJobDef==JobDefOf.FleeAndCower && !p.CurJob.playerForced
                && p.CurJob.targetA.Cell.IsValid && p.Position==p.CurJob.targetA.Cell)
                return CombatMedicalTransitionHelper.ThreatsClear(p.Map)
                    && Physical(p,p.Position,p.playerSettings?.AreaRestrictionInPawnCurrentMap);
            return p.CurJob!=null && !p.CurJob.playerForced && (p.CurJobDef==JobDefOf.Wait
                || p.CurJobDef==JobDefOf.Wait_Wander || p.CurJobDef==JobDefOf.Wait_MaintainPosture);
        }
        private static bool HoldAcceptedPatient(Pawn doctor,Pawn patient,float travel)
        {
            if(doctor==patient || patient.InBed() || patient.Downed)return true;
            if(!CanStayForTend(patient) || !CombatMedicalTransitionHelper.ThreatsClear(patient.Map)
                || doctor.CurJobDef!=JobDefOf.TendPatient || doctor.CurJob.targetA.Thing!=patient
                || !Physical(patient,patient.Position,patient.playerSettings?.AreaRestrictionInPawnCurrentMap))return false;
            bool finishedNativeFear=patient.CurJobDef==JobDefOf.FleeAndCower;
            float speed=doctor.GetStatValue(StatDefOf.MedicalTendSpeed);
            float duration=travel+600f/Math.Max(.1f,speed)+180f;
            if(float.IsNaN(duration) || float.IsInfinity(duration) || duration<0f || duration>1800f)return false;
            ResetPatientStaysForGame();
            var care=new CombatJobStamp(doctor.CurJob);
            var wait=JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
            wait.playerForced=true;wait.expiryInterval=Math.Max(180,(int)Math.Ceiling(duration));wait.checkOverrideOnExpire=true;
            Issuing.Add(patient);
            try
            {
                if(patient.Drafted)
                {
                    // Clear only the exact selected combat job before undraft.
                    // Native undraft then cannot start a competing bed journey.
                    patient.jobs.EndCurrentJob(JobCondition.InterruptForced,false);
                    patient.drafter.Drafted=false;
                }
                if(!patient.jobs.TryTakeOrderedJob(wait))return false;
                var stamp=new CombatJobStamp(wait);
                if(stamp.Value==null || patient.CurJob!=stamp.Value && !patient.jobs.jobQueue.Any(q=>q.job==stamp.Value))return false;
                PatientStays[patient]=new PatientStay{Doctor=doctor,Care=care,Wait=stamp,
                    Until=Find.TickManager.TicksGame+wait.expiryInterval};
                if(finishedNativeFear)Trace(patient,"postclear_finished_native_flee_patient_stay_accepted");
                Trace(patient,"postclear_exact_tend_patient_stay_accepted");return true;
            }
            finally{Issuing.Remove(patient);}
        }
        private static void CancelPatientStays(Pawn p)
        {
            foreach(var pair in PatientStays.Where(x=>x.Key==p || x.Value.Doctor==p))pair.Value.Cancelled=true;
        }
        public static void ReviewPatientStays()
        {
            ResetPatientStaysForGame();
            foreach(var pair in PatientStays.ToArray())
            {
                var p=pair.Key;var s=pair.Value;var wait=s.Wait.Value;
                if(p.Dead || p.jobs?.jobQueue==null){PatientStays.Remove(p);continue;}
                bool pending=wait!=null && p.jobs.jobQueue.Any(q=>q.job==wait);
                bool foreign=p.jobs.jobQueue.Any(q=>q.job!=wait);
                bool keep=!s.Cancelled && wait!=null && (p.CurJob==wait || pending)
                    && !foreign && p.Spawned && !p.Downed && !p.Drafted && !p.InMentalState
                    && s.Doctor!=null && s.Doctor.Spawned && !s.Doctor.Dead && !s.Doctor.Downed
                    && s.Doctor.Map==p.Map && s.Doctor.CurJob==s.Care.Value && s.Care.Value!=null
                    && s.Care.Value.targetA.Thing==p && Find.TickManager.TicksGame<s.Until
                    && CombatMedicalTransitionHelper.ThreatsClear(p.Map)
                    && (p.needs?.food==null || p.needs.food.CurLevelPercentage>=.25f)
                    && (p.needs?.rest==null || p.needs.rest.CurLevelPercentage>=.25f);
                if(keep)continue;
                PatientStays.Remove(p);
                // No blanket ForceWait cleanup: a later job or recycled load
                // ID is never ended. Only our exact current/queued wait ends.
                if(wait!=null && p.CurJob==wait)p.jobs.EndCurrentJob(JobCondition.Succeeded);
                else if(wait!=null)p.jobs.jobQueue.RemoveAll(p,j=>j==wait);
                Trace(p,"postclear_exact_patient_stay_released");
            }
        }
        internal static void RecordPostclearIntent(Pawn doctor,Pawn patient)
        {
            if(doctor==patient)return;
            var state=Current.Game.GetComponent<CombatClinicalAreaState>();
            if(state.Continuations.Any(e=>e.DoctorId==doctor.thingIDNumber && e.PatientId==patient.thingIDNumber)
                || state.Continuations.Count>=8)return;
            state.Continuations.Add(new CombatClinicalContinuationRecord{DoctorId=doctor.thingIDNumber,
                PatientId=patient.thingIDNumber,MapId=doctor.Map.uniqueID,Until=Find.TickManager.TicksGame+1800,
                ClearTick=Find.TickManager.TicksGame,IntentOnly=true});
            Trace(doctor,"selected_postclear_care_intent_recorded_not_completed_tend");
        }
        internal static ApiResult<MedicalTendResultDto> IssuePostclearTend(Pawn doctor,Pawn patient,int? release,float travel)
        {
            Issuing.Add(doctor);
            try
            {
                var result=new PawnJobService().AssignTendJob(new MedicalTendRequestDto{DoctorPawnId=doctor.thingIDNumber,
                    PatientPawnId=patient.thingIDNumber,SelfTend=doctor==patient,ReviewAfterTend=true,ReleaseCombatJobId=release});
                if(result.Success && result.Data?.Applied==true)
                {
                    var state=Current.Game.GetComponent<CombatClinicalAreaState>();
                    if(doctor==patient)ObserveAcceptedSelfContinuation(state,doctor);
                    else ObserveContinuation(state,doctor,patient);
                    if(!HoldAcceptedPatient(doctor,patient,travel))Trace(patient,"postclear_patient_stay_not_accepted");
                }
                return result;
            }
            finally{Issuing.Remove(doctor);}
        }
    }
    // A vanilla work scan is not a later human command. Refuse only a NEW
    // autonomous medical job by a pawn that is itself an actual Tend recipient.
    [HarmonyPatch(typeof(WorkGiver_Tend),nameof(WorkGiver_Tend.HasJobOnThing))]
    public static class CombatNativeReceivingPatientWorkGuard
    {
        public static bool Prefix(Pawn pawn,bool forced,ref bool __result)
        {
            if(forced || !CombatClinicalPerimeterHelper.ReceivingActualTend(pawn))return true;
            __result=false;return false;
        }
    }
}
