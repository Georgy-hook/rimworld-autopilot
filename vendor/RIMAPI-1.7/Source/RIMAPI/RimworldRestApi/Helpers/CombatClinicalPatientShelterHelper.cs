using System;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static partial class CombatClinicalPerimeterHelper
    {
        // A bedside patient is not an available physician. The area's native
        // forbidden checks prevent new autonomous work at an exposed bed;
        // neither an existing LayDown nor a live Tend is replaced here.
        private static bool PatientAreaReady(Pawn patient)
            =>patient!=null && patient.Spawned && !patient.Dead && !patient.Downed
                && !patient.Drafted && !patient.InMentalState && patient.IsColonistPlayerControlled
                && patient.playerSettings?.SupportsAllowedAreas==true && patient.jobs!=null
                && patient.CurJob!=null && !patient.CurJob.playerForced && !patient.jobs.jobQueue.Any()
                && patient.pather?.Moving!=true && patient.carryTracker?.CarriedThing==null
                && !CombatNativeHelper.HasCareJob(patient) && !CareTriageHelper.QueuedCare(patient)
                && !CaregiverRecoveryHelper.Protected(patient) && !EnvironmentalAreaHelper.Managed(patient)
                && patient.CurJobDef!=JobDefOf.Ingest && patient.CurJobDef!=JobDefOf.LayDown
                && (patient.needs?.food==null || patient.needs.food.CurLevelPercentage>=.25f)
                && (patient.needs?.rest==null || patient.needs.rest.CurLevelPercentage>=.25f);

        private static Pawn BedsideDoctor(Pawn patient)
            =>patient?.Map?.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p!=patient && p.Spawned
                && !p.Dead && !p.Downed && !p.InMentalState && p.jobs!=null
                && p.IsColonistPlayerControlled && p.CurJobDef==JobDefOf.TendPatient
                && CombatNativeHelper.CareTarget(p)==patient);

        // Native current-job evidence, including manual drafted tending,
        // not a generic reservation or skill.
        // Sending this patient to another bedside would break the live Tend.
        internal static bool ReceivingActualTend(Pawn patient)=>BedsideDoctor(patient)!=null;

        private static void EnrollClinicalPatient(CombatClinicalAreaState state,Pawn doctor,Pawn patient,Pawn[] threats)
        {
            if(doctor==patient || !PatientAreaReady(patient) || BedsideDoctor(patient)!=doctor
                || state.Records.Any(r=>r.PawnId==patient.thingIDNumber && r.MapId==patient.Map.uniqueID))return;
            var prior=patient.playerSettings.AreaRestrictionInPawnCurrentMap;
            var job=patient.CurJob;var care=doctor.CurJob;
            var cells=Footprint(patient,prior,threats,new[]{patient.Position,doctor.Position});
            if(cells.Count<4 || !cells.Contains(doctor.Position))return;
            if(!PatientAreaReady(patient) || patient.CurJob!=job || doctor.CurJob!=care
                || BedsideDoctor(patient)!=doctor)return;
            if(!patient.Map.areaManager.TryMakeNewAllowed(out var area))return;
            area.SetLabel("Laya patient "+patient.thingIDNumber);
            foreach(var cell in cells)area[cell]=true;
            state.Records.Add(new CombatClinicalAreaRecord{PawnId=patient.thingIDNumber,
                MapId=patient.Map.uniqueID,AreaId=area.ID,PreviousAreaId=prior?.ID ?? -1,
                Until=Find.TickManager.TicksGame+1800,MaskHash=Hash(cells),PatientId=patient.thingIDNumber,
                PatientRole=true});
            patient.playerSettings.AreaRestrictionInPawnCurrentMap=area;
            if(patient.CurJob!=job || doctor.CurJob!=care)
                throw new InvalidOperationException("Patient area changed an active clinical job");
            Trace(patient,"actual_patient_safe_area_registered_jobs_unchanged",cells.Count);
        }
    }
}
