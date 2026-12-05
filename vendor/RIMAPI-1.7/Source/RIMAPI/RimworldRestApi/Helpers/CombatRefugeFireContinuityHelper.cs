using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        // This is a preference among independently checked escapes, never a
        // requirement that an urgent clinical exit must retain a firing lane.
        private static bool MaySeekFiringRefuge(Plan plan)
        {
            var p=plan.Pawn;
            return Valid(plan) && CohortOwned(p) && !IsReservedDoctor(p)
                && !CriticalRangedInjury(p) && !MedicalFunctionWarning(p) && !TeamImmediateDanger(p)
                && !CombatNativeHelper.Protected(p) && !CareTriageHelper.QueuedCare(p)
                && !CaregiverRecoveryHelper.Protected(p) && p.carryTracker?.CarriedThing==null;
        }

        private static IEnumerable<IntVec3> RankFiringRefuges(Plan plan,IEnumerable<IntVec3> cells,List<Pawn> threats)
        {
            if(!MaySeekFiringRefuge(plan))return cells;
            var p=plan.Pawn;var verb=p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            if(verb==null)return cells;
            var targets=threats.Where(Threat).OrderByDescending(t=>ObservedVictim(t)==p)
                .ThenBy(t=>t.Position.DistanceToSquared(p.Position)).Take(4).ToArray();
            // Fixed, small native-cell ranking page. No path/route authority,
            // extra movement slot or RNG; the original suffix remains available.
            var head=cells.Take(24).ToArray();var ranked=new List<Tuple<IntVec3,bool,int>>();
            for(int i=0;i<head.Length;i++)
            {
                CombatPathBudgetHelper.Checkpoint("refuge_firing_edge_hint");
                bool lane=targets.Any(t=>CombatExposureHelper.CanHitPawnAt(verb,t,head[i],t.Position)==true);
                ranked.Add(Tuple.Create(head[i],lane,i));
            }
            return ranked.OrderByDescending(x=>x.Item2).ThenBy(x=>x.Item3).Select(x=>x.Item1)
                .Concat(cells.Skip(head.Length));
        }

        private static Pawn CheckedRefugeFollowup(Plan plan,IntVec3 cell,float travel,List<Pawn> threats)
        {
            if(!MaySeekFiringRefuge(plan) || travel<0 || float.IsNaN(travel) || float.IsInfinity(travel))return null;
            var p=plan.Pawn;
            float arrival=CombatInterceptHelper.MovementLockTicks(p)+travel,cycle=TeamCycle(p);
            if(cycle<0 || float.IsNaN(cycle) || float.IsInfinity(cycle))return null;
            // Same ordinary refuge .6 ceiling; clinical actors retain .1 in
            // their existing reviewer. Check a full cycle, not just arrival.
            foreach(float horizon in new[]{arrival,arrival+cycle})
            {
                float risk=IncomingRangedExposure(p,cell,horizon);
                if(risk<0 || float.IsNaN(risk) || float.IsInfinity(risk) || risk>.6f)return null;
            }
            foreach(var enemy in threats.Where(Threat).OrderByDescending(t=>ShotQuality(p,t,cell)))
            {
                CombatPathBudgetHelper.Checkpoint("refuge_selected_return_shot");
                if(CoverShotWindow(p,enemy,cell,travel)
                    && RangedShotAfterMove(p,cell,travel,new List<Pawn>{enemy})==enemy)return enemy;
            }
            return null;
        }
    }
}
