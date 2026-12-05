using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
namespace RIMAPI.Helpers
{
    public static partial class CombatControlHelper
    {
        private sealed class WithdrawalCoverIntent {public Pawn Gun,Enemy;public CoverTransfer Previous;}
        private static CombatJobStamp CurrentCoverMove(Pawn mover)
        {
            if(!Plans.TryGetValue(mover.thingIDNumber,out var plan) || !Valid(plan)
                || plan.OwnedJob?.def!=JobDefOf.Goto || !Present(mover,plan.OwnedJob))return null;
            return new CombatJobStamp(plan.OwnedJob);
        }
        private static List<WithdrawalCoverIntent> PrepareWithdrawalCover(Pawn mover,Pawn enemy,List<Pawn> threats)
        {
            var result=new List<WithdrawalCoverIntent>();
            if(!Plans.TryGetValue(mover.thingIDNumber,out var plan) || !Valid(plan))return result;
            foreach(var gun in Plans.Values.Where(Valid).Select(p=>p.Pawn).Where(p=>p!=mover && p.Map==mover.Map)
                .OrderBy(IsReservedDoctor).ThenBy(p=>p.thingIDNumber))
            {
                var foe=enemy ?? threats.FirstOrDefault(t=>AimTarget(gun)==t
                    && (FocusedRangedThreat(t,mover) || ObservedVictim(t)==mover));
                if(foe==null || !TeamCoverReady(gun,foe,threats) || !CohortGunFreeFor(gun,mover,foe))continue;
                CoverTransfers.TryGetValue(gun,out var prior);
                // Shared stationary-patient cover retains its existing typed
                // cohort executor; an ordinary retreat cannot appropriate it.
                if(prior?.PatientCover!=null || CaptureStaticPatientCover(gun,mover,foe)!=null)continue;
                result.Add(new WithdrawalCoverIntent{Gun=gun,Enemy=foe,Previous=prior});
                if(result.Count==2)break;
            }
            return result;
        }
        private static void BindWithdrawalCover(Pawn mover,Job move,List<WithdrawalCoverIntent> intents)
        {
            if(move?.def!=JobDefOf.Goto || !Present(mover,move))return;
            var threats=mover.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            foreach(var intent in intents)
            {
                CoverTransfers.TryGetValue(intent.Gun,out var current);
                if(current!=intent.Previous || !TeamCoverReady(intent.Gun,intent.Enemy,threats))continue;
                CoverTransfers[intent.Gun]=new CoverTransfer{Mover=mover,Enemy=intent.Enemy,
                    Move=new CombatJobStamp(move),Until=Find.TickManager.TicksGame+600};
                CoverExecutionEvent("actual_gun_bound_to_exact_withdrawal",intent.Gun,intent.Enemy,mover,move);
                TeamEvent("ordinary_withdrawal_retains_actual_same_enemy_fire",mover,intent.Enemy,intent.Gun);
            }
        }
    }
}
