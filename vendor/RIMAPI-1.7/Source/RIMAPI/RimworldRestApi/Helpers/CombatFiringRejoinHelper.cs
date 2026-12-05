using System;
using System.Linq;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;
namespace RIMAPI.Helpers
{
    public static class CombatFiringRejoinMath
    {
        private static bool Known(float v)=>v>=0 && !float.IsNaN(v) && !float.IsInfinity(v);
        // Ordinary support can use the existing1.4 firing-line envelope under
        // real cover. This never changes the retained physician's.6 ceiling.
        public static bool Support(float peak,float terminal,float travel,float cycle)
            =>Known(peak) && Known(terminal) && Known(travel) && Known(cycle)
                && peak<=1.4f && terminal<=1.4f && travel>0 && travel<=180 && travel+cycle<=480;
    }
    public static partial class CombatControlHelper
    {
        private static bool ShelteredProviderReady(Pawn p)
            =>p!=null && p.IsColonistPlayerControlled && !p.Drafted && NativeDoctor(p)
                && !Plans.ContainsKey(p.thingIDNumber) && !CriticalRangedInjury(p)
                && p.health.hediffSet.BleedRateTotal==0 && p.health.summaryHealth.SummaryHealthPercent>=.85f
                && p.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness)>=.75f
                && p.health.capacities.GetLevel(PawnCapacityDefOf.Moving)>=.75f
                && p.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation)>=.75f
                && p.workSettings?.GetPriority(WorkTypeDefOf.Doctor)>0
                && p.needs?.food?.CurLevelPercentage>=.25f && p.needs?.rest?.CurLevelPercentage>=.25f
                && p.CurJobDef!=JobDefOf.Ingest && p.CurJobDef!=JobDefOf.LayDown
                && p.CurJob?.playerForced!=true && !p.jobs.jobQueue.Any()
                && p.carryTracker?.CarriedThing==null && !TeamImmediateDanger(p)
                && DoctorProjectedExposure(p,p.Position,600)<=.1f;
        private static Pawn ShelteredClinicalReserve(Map map)
            =>CombatClinicalPerimeterHelper.ArrivedProviders(map).FirstOrDefault(ShelteredProviderReady);
        private static bool HealthyBlindPost(Plan plan,FallbackCohort cohort,List<Pawn> threats)
        {
            var p=plan.Pawn;
            bool reached=cohort.Posts.TryGetValue(p,out var post) && p.Position==post
                || DoctorBounds.TryGetValue(p,out var bound) && DoctorBoundEligible(p,bound) && p.Position==bound.Goal;
            return CohortOwned(p) && reached && p.CurJobDef!=JobDefOf.Goto && p.CurJobDef!=JobDefOf.AttackMelee
                && p.CurJobDef!=JobDefOf.Ingest && !p.jobs.jobQueue.Any() && p.carryTracker?.CarriedThing==null
                && !(p.stances.curStance is Stance_Warmup) && !CriticalRangedInjury(p)
                && !MedicalFunctionWarning(p) && p.health.hediffSet.BleedRateTotal==0
                && p.health.summaryHealth.SummaryHealthPercent>=.85f && !TeamImmediateDanger(p)
                && !threats.Any(t=>CombatInterceptHelper.CanShootNow(p,t));
        }
        private static bool SupportAtBlindPost(Plan plan,FallbackCohort cohort,List<Pawn> threats)
            =>plan.Pawn!=cohort.Doctor && !IsReservedDoctor(plan.Pawn) && HealthyBlindPost(plan,cohort,threats);
        private static float FiringRejoinTravel(Pawn p,CombatPathBudgetHelper.Observation path,bool remaining=false)
        {
            if(!path.Found)return float.PositiveInfinity;
            float ticks=remaining?0:CombatInterceptHelper.MovementLockTicks(p);var previous=p.Position;
            var cells=remaining?RemainingRangedCells(p,path):path.NodesReversed.Reverse().Skip(1);
            foreach(var cell in cells)
            {
                CombatPathBudgetHelper.Checkpoint("firing_rejoin_duration");
                ticks+=remaining && previous==p.Position && p.pather.Moving && cell==p.pather.nextCell
                    ?Math.Max(1,p.pather.nextCellCostLeft):CombatInterceptHelper.PlannedJogStepTicks(p,previous,cell);
                previous=cell;
            }
            return ticks;
        }
        private static bool CoveredSupportRejoin(Pawn p,CombatPathBudgetHelper.Observation path,bool remaining=false)
        {
            if(!path.Found || IsReservedDoctor(p) || CriticalRangedInjury(p) || MedicalFunctionWarning(p)
                || !CombatInterceptHelper.MovementSafe(p,path))return false;
            float ticks=remaining?0:CombatInterceptHelper.MovementLockTicks(p),peak=IncomingRangedExposure(p,p.Position);
            var previous=p.Position;
            var cells=(remaining?RemainingRangedCells(p,path):path.NodesReversed.Reverse().Skip(1)).ToArray();
            if(cells.Length>24)return false;
            foreach(var cell in cells)
            {
                CombatPathBudgetHelper.Checkpoint("covered_support_rejoin");
                ticks+=remaining && previous==p.Position && p.pather.Moving && cell==p.pather.nextCell
                    ?Math.Max(1,p.pather.nextCellCostLeft):CombatInterceptHelper.PlannedJogStepTicks(p,previous,cell);
                peak=Math.Max(peak,IncomingRangedExposure(p,cell,ticks));previous=cell;
            }
            return CombatFiringRejoinMath.Support(peak,IncomingRangedExposure(p,previous,ticks+TeamCycle(p)),Math.Max(1,ticks),TeamCycle(p));
        }
    }
}
