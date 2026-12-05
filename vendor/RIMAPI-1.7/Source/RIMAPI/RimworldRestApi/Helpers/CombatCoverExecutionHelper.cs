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
        // A previous primary-verb cooldown can still name enemy A after the
        // current owned AttackStatic has changed to B. That is not continuing
        // same-enemy cover. Keep proposal geometry separate from admission.
        private static bool CoverJobTargets(Pawn gun,Pawn enemy)
        {
            bool same=gun?.CurJobDef==JobDefOf.AttackStatic && enemy!=null
                && gun.CurJob.targetA.Thing==enemy && CombatOrderHelper.Owned(gun,gun.CurJob)
                && gun.pather?.Moving!=true && !gun.jobs.jobQueue.Any();
            if(!same && gun!=null && enemy!=null && AimTarget(gun)==enemy)
                CoverExecutionEvent("stale_stance_is_not_current_cover",gun,enemy);
            return same;
        }
        private static bool CoverExecutionReady(Pawn gun,Pawn enemy)
            =>CoverJobTargets(gun,enemy) && AimTarget(gun)==enemy && !KeepArrivalShot(gun);

        private static Pawn TransferredCoverTarget(Pawn gun)
        {
            if(!CoverTransfers.TryGetValue(gun,out var cover) || !Threat(cover.Enemy)
                || !KeepTransferredCover(gun,null)
                || !CombatInterceptHelper.CanShootNow(gun,cover.Enemy))return null;
            CoverExecutionEvent("active_transfer_keeps_its_enemy",gun,cover.Enemy);
            return cover.Enemy;
        }
        private static bool KeepSelectedArrivalFire(Pawn pawn,Job next)
        {
            if(next?.def!=JobDefOf.AttackStatic || next.targetA.Thing==pawn.CurJob?.targetA.Thing
                || next.targetA.Thing is Pawn urgent && CombatNativeHelper.AbductionThreat(urgent)
                || !KeepArrivalShot(pawn))return false;
            CoverExecutionEvent("finite_selected_followup_kept_at_order_boundary",pawn,pawn.CurJob.targetA.Thing as Pawn);
            return true;
        }

        private static void CoverExecutionEvent(string reason,Pawn p,Pawn enemy,Pawn mover=null,Job move=null)
        {
#if LAYA_COMBAT_LAB
            if(CoverExecutionGame!=Current.Game){CoverExecutionRows.Clear();CoverExecutionGame=Current.Game;}
            if(!CoverExecutionRows.TryGetValue(p.thingIDNumber,out var rows))
            {
                if(CoverExecutionRows.Count>=8)return;
                CoverExecutionRows[p.thingIDNumber]=rows=new List<object>();
            }
            rows.Add(new{tick=Find.TickManager.TicksGame,reason,pawn=p.thingIDNumber,target=enemy?.thingIDNumber,
                job=p.CurJobDef?.defName,job_id=p.CurJob?.loadID,job_target=p.CurJob?.targetA.Thing?.thingIDNumber,
                stance_target=AimTarget(p)?.thingIDNumber,x=p.Position.x,z=p.Position.z,
                native_shot_tick=enemy==null?-1:CombatShotEvidenceHelper.LastTick(p,enemy.thingIDNumber),
                cover_mover=mover?.thingIDNumber,cover_move_id=move?.loadID,goal_x=move?.targetA.Cell.x,goal_z=move?.targetA.Cell.z});
            // Preserve first8 and latest24 per actor, not only the earliest
            // group-wide events that hide later clinical/route failures.
            if(rows.Count>32)rows.RemoveAt(8);
#endif
        }
#if LAYA_COMBAT_LAB
        private static Game CoverExecutionGame;
        private static readonly Dictionary<int,List<object>> CoverExecutionRows=new Dictionary<int,List<object>>();
        private static object CoverExecutionDiagnostics()=>new{per_actor=CoverExecutionRows.ToDictionary(p=>p.Key,p=>p.Value.ToArray()),
            max_actors=8,first_per_actor=8,last_per_actor=24,meaning="Native current-target/finite-order admission facts; no promised hit, cover or successful retreat."};
#endif
    }
}
