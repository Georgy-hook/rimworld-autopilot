using System;
using System.Linq;
using RimWorld;
using Verse;

namespace RIMAPI.Helpers
{
    public static class CombatSelfTendWindowMath
    {
        // Native JobDriver_TendPatient waits 600 / loaded MedicalTendSpeed
        // before its first FinalizeTend. This is not time to heal every wound,
        // nor proof of medicine pickup, arrival or a completed treatment.
        public static float FirstTendTicks(float speed)
            => speed>0 && !float.IsNaN(speed) && !float.IsInfinity(speed)?600f/speed:float.PositiveInfinity;

        public static bool Safe(float first,float contact,Func<float,float> exposure)
        {
            if(!(first>0) || float.IsNaN(first) || float.IsInfinity(first)
                || float.IsNaN(contact) || contact<=first+60f)return false;
            float horizon=first+60f;
            int steps=Math.Max(1,(int)Math.Ceiling(Math.Min(32f,horizon/30f)));
            for(int i=0;i<=steps;i++)
            {
                float lane=exposure(horizon*i/steps);
                if(float.IsNaN(lane) || float.IsInfinity(lane) || lane>.1f)return false;
            }
            return true;
        }
    }
    public static partial class CombatControlHelper
    {
        // Admission advice for NEW self-care only. Never cancels current care,
        // authorizes a new clinical pair or borrows a native PawnPath.
        public static bool? NewSelfTendWindowSafe(Pawn p)
        {
            if(p==null || !p.Spawned || p.Dead || !p.RaceProps.Humanlike
                || CombatNativeHelper.HasClinicalCareJob(p) || CareTriageHelper.QueuedCare(p)
                || !p.health.hediffSet.hediffs.Any(h=>h.Visible && h.TendableNow()))return null;
            var threats=p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToArray();
            if(threats.Length==0)return null;
            float first=CombatSelfTendWindowMath.FirstTendTicks(p.GetStatValue(StatDefOf.MedicalTendSpeed));
            float contact=threats.Where(MeleeThreat).Select(e=>CombatInterceptHelper.ContactTicks(e,p))
                .DefaultIfEmpty(float.PositiveInfinity).Min();
            return CombatSelfTendWindowMath.Safe(first,contact,t=>IncomingRangedExposure(p,p.Position,t));
        }
    }
}
