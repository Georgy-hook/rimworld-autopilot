using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using RIMAPI.Models;
using RIMAPI.Services;
namespace RIMAPI.Helpers
{
    public sealed class CombatClinicalContinuationRecord:IExposable
    {
        public int DoctorId,PatientId,MapId,Until,ClearTick=-1,AcceptedJobId=-1;
        public bool IntentOnly,SelfCare;
        public int RefusedTick;public long RefusedUtc;public string RefusalState,RefusalReason;
        public void ExposeData()
        {
            Scribe_Values.Look(ref IntentOnly,"intentOnly");
            Scribe_Values.Look(ref SelfCare,"selfCare");
            Scribe_Values.Look(ref DoctorId,"doctor");Scribe_Values.Look(ref PatientId,"patient");
            Scribe_Values.Look(ref MapId,"map");Scribe_Values.Look(ref Until,"until");
            Scribe_Values.Look(ref ClearTick,"clearTick",-1);Scribe_Values.Look(ref AcceptedJobId,"acceptedJob",-1);
            Scribe_Values.Look(ref RefusedTick,"refusedTick");Scribe_Values.Look(ref RefusedUtc,"refusedUtc");
            Scribe_Values.Look(ref RefusalState,"refusalState");
            Scribe_Values.Look(ref RefusalReason,"refusalReason");
        }
    }
    public static class CombatClinicalContinuationMath
    {
        public static bool Backoff(bool same,int tick,long utc,int refusedTick,long refusedUtc)
            =>same && (tick-refusedTick<2000 || utc-refusedUtc<TimeSpan.TicksPerSecond*30);
    }
    public static partial class CombatClinicalPerimeterHelper
    {
        private static Pawn RecordedContinuationPawn(int id)
        {
            // PawnHelper's map/world registry can omit a pawn temporarily
            // held by another pawn. Resolve that exact native identity before
            // declaring the care context unavailable; this licenses no tend
            // or carrier interruption while the patient remains unspawned.
            var held=Find.Maps.SelectMany(m=>m.mapPawns.AllPawnsSpawned)
                .Select(p=>p.carryTracker?.CarriedThing as Pawn).FirstOrDefault(p=>p!=null && p.thingIDNumber==id);
            return held ?? PawnHelper.FindPawnById(id);
        }
        private static void ObserveContinuation(CombatClinicalAreaState state,Pawn doctor,Pawn patient)
        {
            if(patient==null || doctor==patient || doctor.CurJobDef!=JobDefOf.TendPatient
                || !patient.IsColonistPlayerControlled || patient.Dead
                || state.Records.Any(r=>r.PawnId==doctor.thingIDNumber && (r.MovementOverridden || r.Overridden)))return;
            var old=state.Continuations.FirstOrDefault(e=>e.DoctorId==doctor.thingIDNumber && e.PatientId==patient.thingIDNumber);
            if(old!=null){old.Until=Find.TickManager.TicksGame+1800;old.IntentOnly=false;return;}
            if(state.Continuations.Count>=8)return;
            state.Continuations.Add(new CombatClinicalContinuationRecord{DoctorId=doctor.thingIDNumber,
                PatientId=patient.thingIDNumber,MapId=doctor.Map.uniqueID,Until=Find.TickManager.TicksGame+1800});
            Trace(doctor,"actual_patient_care_continuation_recorded");
        }
        private static void ObserveAcceptedSelfContinuation(CombatClinicalAreaState state,Pawn doctor)
        {
            if(doctor==null || doctor.CurJobDef!=JobDefOf.TendPatient || doctor.CurJob.targetA.Thing!=doctor
                || doctor.playerSettings?.selfTend!=true || !doctor.IsColonistPlayerControlled || doctor.Dead
                || state.Records.Any(r=>r.PawnId==doctor.thingIDNumber && (r.MovementOverridden || r.Overridden)))return;
            var old=state.Continuations.FirstOrDefault(e=>e.DoctorId==doctor.thingIDNumber && e.PatientId==doctor.thingIDNumber);
            if(old!=null){old.SelfCare=true;old.IntentOnly=false;old.Until=Find.TickManager.TicksGame+1800;return;}
            if(state.Continuations.Count>=8)return;
            state.Continuations.Add(new CombatClinicalContinuationRecord{DoctorId=doctor.thingIDNumber,
                PatientId=doctor.thingIDNumber,MapId=doctor.Map.uniqueID,Until=Find.TickManager.TicksGame+1800,
                ClearTick=Find.TickManager.TicksGame,SelfCare=true});
            Trace(doctor,"accepted_self_tend_continuation_recorded");
        }
        private static bool ContinuationReady(Pawn doctor,Pawn patient,bool recordedSelf=false)
        {
            if(doctor==null || patient==null || doctor==patient && (!recordedSelf || doctor.playerSettings?.selfTend!=true)
                || !doctor.Spawned || doctor.Dead || doctor.Downed
                || !patient.Spawned || patient.Dead || doctor.Map!=patient.Map || !doctor.IsColonistPlayerControlled
                || !patient.IsColonistPlayerControlled || doctor.Drafted || doctor.InMentalState
                || doctor.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)
                || (doctor.skills?.GetSkill(SkillDefOf.Medicine)?.TotallyDisabled ?? true)
                || doctor.workSettings==null || doctor.workSettings.GetPriority(WorkTypeDefOf.Doctor)<=0
                || !doctor.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)
                || !(doctor.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness)>.1f)
                || !(doctor.health.capacities.GetLevel(PawnCapacityDefOf.Moving)>.1f)
                || doctor!=patient && doctor.health.hediffSet.BleedRateTotal>=1.5f || CareTriageHelper.DiseaseCareProtected(doctor)
                || doctor.CurJob?.playerForced==true && !MedicalTendReviewHelper.OwnsCurrentReview(doctor) || doctor.jobs.jobQueue.Any()
                || doctor.carryTracker?.CarriedThing!=null || CombatNativeHelper.HasClinicalCareJob(doctor)
                || ReceivingActualTend(doctor)
                || CombatNativeHelper.HasCareRetreat(doctor) || CaregiverRecoveryHelper.Protected(doctor)
                || EnvironmentalAreaHelper.Managed(doctor) || doctor.CurJobDef==JobDefOf.Ingest
                || doctor.CurJobDef==JobDefOf.LayDown
                || doctor.needs?.food!=null && !(doctor.needs.food.CurLevelPercentage>=.25f)
                || doctor.needs?.rest!=null && !(doctor.needs.rest.CurLevelPercentage>=.25f) || patient.pather?.Moving==true
                || patient.CurJobDef==JobDefOf.LayDown && !patient.InBed() || patient.jobs.jobQueue.Any()
                || patient.CurJob?.playerForced==true && !MedicalTendReviewHelper.OwnsCurrentReview(patient)
                    && !OwnsPatientStay(patient) || CombatNativeHelper.HasClinicalCareJob(patient)
                || CombatNativeHelper.HasCareRetreat(patient) || CareTriageHelper.QueuedCare(patient))return false;
            return (doctor==patient || CanStayForTend(patient)) && patient.health.hediffSet.BleedRateTotal>0f
                && patient.health.hediffSet.hediffs.Any(h=>h.TendableNow());
        }
        public static void ContinueCareAfterClear(Map map)
        {
            if(map==null || !CombatMedicalTransitionHelper.ThreatsClear(map))return;
            var state=Current.Game.GetComponent<CombatClinicalAreaState>();
            // Remove only our area through the existing exact override-aware
            // restore. A safe patient bed must not remain outside a stale
            // escape-only corridor after native whole-map threat clearance.
            foreach(var r in state.Records.Where(r=>r.MapId==map.uniqueID).ToArray())
                Restore(state,r,map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==r.PawnId),map);
            using(CombatPathBudgetHelper.Begin("ClinicalContinuationImmediate",2))
                try{ReviewContinuations(state,map);}catch(CombatReviewDeferredException){}
        }
        public static void ReviewContinuations(CombatClinicalAreaState state,Map onlyMap=null)
        {
            int tick=Find.TickManager.TicksGame;
            foreach(var e in state.Continuations.OrderBy(e=>CareTriageHelper.BleedoutTicks(RecordedContinuationPawn(e.PatientId)) ?? float.PositiveInfinity).ToArray())
            {
                var map=Find.Maps.FirstOrDefault(m=>m.uniqueID==e.MapId);
                if(onlyMap!=null && map!=onlyMap)continue;
                var doctor=RecordedContinuationPawn(e.DoctorId);var patient=RecordedContinuationPawn(e.PatientId);
                if(map==null || doctor==null || patient==null || doctor.Dead || patient.Dead
                    || tick>e.Until && e.ClearTick<0 || e.ClearTick>=0 && tick-e.ClearTick>6000)
                {state.Continuations.Remove(e);continue;}
                if(CombatControlHelper.ClinicalDefenseActive(map))e.Until=tick+1800;
                if(!CombatMedicalTransitionHelper.ThreatsClear(map))continue;
                if(e.ClearTick<0)e.ClearTick=tick;
                if(!(patient.health.hediffSet.BleedRateTotal>0f))
                {state.Continuations.Remove(e);continue;}
                // A real carried patient is awaiting delivery, not lost or
                // reachable for a new tend. Never interrupt that transfer.
                bool self=doctor==patient && e.SelfCare;
                if(!patient.Spawned || doctor.Map!=map || patient.Map!=map || !ContinuationReady(doctor,patient,self))continue;
                if(state.Records.Any(r=>r.PawnId==doctor.thingIDNumber))continue;
                if(!self && (!doctor.CanReserveAndReach(patient,PathEndMode.Touch,Danger.Some)
                    || !ResilienceAutomationHelper.RoutineRouteSafe(doctor,patient))
                    || map.mapPawns.AllPawnsSpawned.Any(p=>p!=doctor && CombatNativeHelper.HasClinicalCareJob(p)
                        && CombatNativeHelper.CareTarget(p)==patient))continue;
                string signature=doctor.CurJob?.loadID+":"+patient.CurJob?.loadID+":"+doctor.Position+":"+patient.Position
                    +":"+Math.Round(patient.health.hediffSet.BleedRateTotal,1)+":"+patient.CurrentBed()?.thingIDNumber;
                if(CombatClinicalContinuationMath.Backoff(e.RefusalState==signature,tick,DateTime.UtcNow.Ticks,e.RefusedTick,e.RefusedUtc))continue;
                var original=doctor.CurJob;int id=original?.loadID ?? -1;
                if(self)
                {
                    // No self path or patient relocation. Keep urgency ordering
                    // with peer patients and never interrupt a running Tend.
                    if(!Physical(doctor,doctor.Position,doctor.playerSettings?.AreaRestrictionInPawnCurrentMap)
                        || !ContinuationReady(doctor,patient,true) || !CombatMedicalTransitionHelper.ThreatsClear(map))continue;
                    var resumed=IssuePostclearTend(doctor,doctor,null,0f);
                    if(resumed.Success && resumed.Data?.Applied==true)
                    {e.AcceptedJobId=doctor.CurJob.loadID;e.RefusalState=null;Trace(doctor,"recorded_self_tend_continuation_accepted");}
                    else
                    {e.RefusalState=signature;e.RefusalReason=resumed.Data?.Reason ?? string.Join(";",resumed.Errors);e.RefusedTick=tick;e.RefusedUtc=DateTime.UtcNow.Ticks;}
                    continue;
                }
                using(var path=CombatPathBudgetHelper.Query(doctor,doctor.Position,patient.Position,PathEndMode.Touch))
                {
                    if(!path.Found || !CombatInterceptHelper.MovementSafe(doctor,path))continue;
                    var prior=doctor.playerSettings?.AreaRestrictionInPawnCurrentMap;
                    if(prior!=null && path.NodesReversed.Any(c=>!prior[c]))continue;
                    if(doctor.CurJob!=original || (doctor.CurJob?.loadID ?? -1)!=id
                        || !ContinuationReady(doctor,patient) || !CombatMedicalTransitionHelper.ThreatsClear(map))continue;
                    var result=IssuePostclearTend(doctor,patient,null,path.TotalCost);
                    if(result.Success && result.Data?.Applied==true)
                    {e.AcceptedJobId=doctor.CurJob.loadID;e.RefusalState=null;Trace(doctor,"recorded_patient_native_tend_continuation_accepted");}
                    else
                    {e.RefusalState=signature;e.RefusalReason=result.Data?.Reason ?? string.Join(";",result.Errors);e.RefusedTick=tick;e.RefusedUtc=DateTime.UtcNow.Ticks;Trace(doctor,"recorded_patient_continuation_native_refused_backoff");}
                }
            }
        }
    }
}
