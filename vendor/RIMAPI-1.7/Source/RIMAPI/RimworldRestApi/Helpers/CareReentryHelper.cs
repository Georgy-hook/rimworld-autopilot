using System.Collections.Generic;
using System.Linq;
using RIMAPI.Models;
using Verse;

namespace RIMAPI.Helpers
{
    // Unsaved evidence of an accepted, exact clinical escape. This is an
    // admission guard for a NEW tend, never a job cancellation or timed ban.
    public static class CareReentryHelper
    {
        private sealed class Record
        {
            public Pawn Doctor, Patient;
            public Thing Threat;
            public Map Map;
        }
        private static readonly Dictionary<int, Record> Records = new Dictionary<int, Record>();
        public static void Remember(Pawn doctor, Pawn patient, Thing threat)
        {
            if (doctor == null || patient == null || threat == null) return;
            Records[doctor.thingIDNumber] = new Record { Doctor=doctor, Patient=patient, Threat=threat, Map=doctor.Map };
        }
        private static bool Live(Pawn p, Map map) => p != null && !p.Dead && p.Spawned && p.Map==map;
        private static bool Exposed(Pawn p, Thing threat) => CombatNativeHelper.ImmediateCareThreat(p, threat)
            && GenSight.LineOfSight(p.Position, threat.Position, p.Map);
        public static bool Blocked(Pawn doctor, Pawn patient)
        {
            if (doctor == null || !Records.TryGetValue(doctor.thingIDNumber, out var record)) return false;
            if (record.Doctor!=doctor) return false; // A stale object must not clear a new pawn's record with a reused ID.
            var threat=record.Threat;
            if (!Find.Maps.Contains(record.Map)
                || !Live(doctor,record.Map) || !Live(record.Patient,record.Map)
                || threat==null || threat.Destroyed || !threat.Spawned || threat.Map!=record.Map
                || threat is Pawn attacker && (attacker.Dead || attacker.Downed))
            { Records.Remove(doctor.thingIDNumber); return false; }
            // Recheck both actual cells after arrival. Leaving the doctor's
            // escape job does not make the original patient safe to approach.
            bool unsafeReturn=Exposed(doctor,threat) || Exposed(record.Patient,threat);
            if (!unsafeReturn) { Records.Remove(doctor.thingIDNumber); return false; }
            return record.Patient==patient;
        }
        public static List<CareReentryBlockDto> BlockedPairs(Map map)
        {
            var result=new List<CareReentryBlockDto>();
            foreach (var record in Records.Values.ToArray())
                if (Blocked(record.Doctor,record.Patient) && record.Map==map)
                    result.Add(new CareReentryBlockDto { DoctorPawnId=record.Doctor.thingIDNumber,
                        PatientPawnId=record.Patient.thingIDNumber, ThreatId=record.Threat.thingIDNumber,
                        Reason="care_retreat_threat_persists" });
            return result;
        }
    }
}
