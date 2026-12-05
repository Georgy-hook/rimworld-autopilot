using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        private static bool KeepObservedAbductionShot(Pawn pawn,Pawn nextTarget)
        {
            // Another gun's contact defence is not an emergency at this gun.
            // Keep its actual short firing commitment to the escaping carrier;
            // a later idle/cooldown review can select a new task normally.
            if(!Eligible(pawn) || !Plans.TryGetValue(pawn.thingIDNumber,out var plan) || !Valid(plan)
                || pawn.CurJobDef!=JobDefOf.AttackStatic || !CombatOrderHelper.Owned(pawn,pawn.CurJob)
                || pawn.jobs.jobQueue.Any() || CombatNativeHelper.Protected(pawn)
                || CareTriageHelper.QueuedCare(pawn) || TeamImmediateDanger(pawn)
                || CriticalRangedInjury(pawn) || MedicalFunctionWarning(pawn))return false;
            var target=pawn.CurJob.targetA.Thing as Pawn;
            if(target==null || target==nextTarget || !Threat(target) || !CombatNativeHelper.AbductionThreat(target)
                || nextTarget!=null && CombatNativeHelper.AbductionThreat(nextTarget))return false;
            var verb=pawn.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            var busy=pawn.stances.curStance as Stance_Busy;
            if(verb==null || busy?.verb!=verb || busy.focusTarg.Thing!=target
                || !(busy is Stance_Warmup) && verb.state!=VerbState.Bursting
                || !CombatInterceptHelper.CanShootNow(pawn,target))return false;
            TeamEvent("actual_carrier_aim_kept_before_other_gun_support",pawn,target);
            return true;
        }
    }
}
