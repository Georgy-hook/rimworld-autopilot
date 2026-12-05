using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        internal static bool WaitForIncomingMelee(Pawn pawn,Pawn target)
            =>target.equipment?.Primary?.def.IsRangedWeapon!=true
                && !CombatInterceptHelper.CanShootNow(pawn,target)
                && CombatInterceptHelper.IncomingToRange(pawn,target,pawn.Position,out _);

        internal static bool TrySelectedOpeningShot(Pawn pawn,Pawn target)
        {
            // This is the already selected public tactic's first real shot,
            // not an observer drafting an unselected pawn or borrowing care.
            // Optional positioning must not exhaust the shared review before
            // a safe, currently available opening receives a native job.
            if(target==null || !Eligible(pawn) || !Threat(target)
                || Plans.TryGetValue(pawn.thingIDNumber,out var existing) && Valid(existing)
                || CombatNativeHelper.Protected(pawn) || CareTriageHelper.QueuedCare(pawn)
                || CaregiverRecoveryHelper.Protected(pawn) || pawn.jobs.jobQueue.Any()
                || pawn.carryTracker?.CarriedThing!=null
                || pawn.CurJob?.playerForced==true && !CombatOrderHelper.Owned(pawn,pawn.CurJob)
                || TeamImmediateDanger(pawn) || CriticalRangedInjury(pawn) || MedicalFunctionWarning(pawn)
                || pawn.stances.curStance is Stance_Warmup
                || pawn.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb?.state==VerbState.Bursting
                || IncomingRangedExposure(pawn,pawn.Position)>.6f
                || !CombatInterceptHelper.CanShootNow(pawn,target))return false;
            var shot=JobMaker.MakeJob(JobDefOf.AttackStatic,target);shot.playerForced=true;
            if(!CombatOrderHelper.Take(pawn,ref shot))return false;
            TeamEvent("selected_opening_native_shot_before_optional_positioning",pawn,target);
            return true;
        }
    }
}
