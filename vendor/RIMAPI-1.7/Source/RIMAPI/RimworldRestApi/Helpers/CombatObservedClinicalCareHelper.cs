using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RIMAPI.Helpers
{
    public static partial class CombatClinicalPerimeterHelper
    {
        // Observed treatment remains real when no safe clinical area exists.
        // This supplies subjects for the existing shot/ownership/FF guards;
        // it licenses no area, movement, care interruption or reserve doctor.
        private static IEnumerable<Tuple<Pawn,Pawn>> ObservedActiveCare(Map map)
        {
            if(map==null || Current.Game==null)yield break;
            var state=Current.Game.GetComponent<CombatClinicalAreaState>();
            if(state==null)yield break;
            int tick=Find.TickManager.TicksGame;
            foreach(var e in state.Continuations.Where(e=>e.MapId==map.uniqueID && tick<e.Until).Take(8))
            {
                if(state.Records.Any(r=>r.PawnId==e.DoctorId && (r.Overridden || r.MovementOverridden)))continue;
                var doctor=map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==e.DoctorId);
                var patient=map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==e.PatientId);
                if(doctor==null || patient==null || doctor==patient || !doctor.Spawned || !patient.Spawned
                    || doctor.Map!=map || patient.Map!=map || doctor.Dead || doctor.Downed || patient.Dead
                    || !doctor.IsColonistPlayerControlled || !patient.IsColonistPlayerControlled
                    || doctor.Drafted || patient.Drafted || doctor.InMentalState || doctor.jobs==null
                    || doctor.carryTracker?.CarriedThing!=null || doctor.CurJobDef!=JobDefOf.TendPatient
                    || CombatNativeHelper.CareTarget(doctor)!=patient)continue;
                yield return Tuple.Create(doctor,patient);
            }
        }
    }
}
