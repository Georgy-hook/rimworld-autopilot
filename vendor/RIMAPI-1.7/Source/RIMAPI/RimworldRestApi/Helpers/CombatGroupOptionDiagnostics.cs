#if LAYA_COMBAT_LAB
using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RIMAPI.Helpers
{
    // Passive LAB evidence. Never call a selector, acquire a path, issue a job,
    // advance time or draw RNG here. Shot alternatives are passed by the actual
    // fire reviewer after its existing native/FF tests, not recomputed here.
    public static partial class CombatControlHelper
    {
        private static Game GroupOptionGame;
        private static readonly List<object> GroupOptionFrames=new List<object>();
        private static readonly Dictionary<int,List<object>> GroupOptionRows=new Dictionary<int,List<object>>();
        private static readonly Dictionary<string,int> GroupOptionCounts=new Dictionary<string,int>();
        private static readonly Dictionary<int,int> GroupOptionTicks=new Dictionary<int,int>();
        private static double GroupOptionMs;

        private static void ResetGroupOptionEvidence()
        {
            if(GroupOptionGame==Current.Game)return;
            GroupOptionGame=Current.Game;GroupOptionFrames.Clear();GroupOptionRows.Clear();
            GroupOptionCounts.Clear();GroupOptionTicks.Clear();GroupOptionMs=0;
        }
        private static object GroupOptionActor(Plan plan)
        {
            var p=plan.Pawn;
            CoverTransfers.TryGetValue(p,out var cover);
            return new{pawn=p.thingIDNumber,x=p.Position.x,z=p.Position.z,
                job=p.CurJobDef?.defName,job_id=p.CurJob?.loadID,
                job_target=p.CurJob?.targetA.Thing?.thingIDNumber,aim=AimTarget(p)?.thingIDNumber,
                selected_id=plan.OwnedJob?.loadID,plan_target=plan.Target?.thingIDNumber,mode=plan.Mode,
                moving=p.pather?.Moving,health=p.health.summaryHealth.SummaryHealthPercent,
                bleeding=p.health.hediffSet.BleedRateTotal,stance=p.stances.curStance?.GetType().Name,
                warmup=(p.stances.curStance as Stance_Warmup)?.ticksLeft,
                queued=p.jobs.jobQueue.Take(4).Select(q=>new{id=q.job.loadID,job=q.job.def.defName}).ToArray(),
                cover_enemy=cover?.Enemy?.thingIDNumber,cover_mover=cover?.Mover?.thingIDNumber,
                cover_until=cover?.Until};
        }
        private static void RecordGroupFireOptions(Map map,Plan[] group,
            Dictionary<Pawn,Pawn[]> available,Pawn[] threats,Pawn target)
        {
            ResetGroupOptionEvidence();int tick=Find.TickManager.TicksGame;
            if(GroupOptionTicks.TryGetValue(map.uniqueID,out var prior) && tick-prior<30)return;
            GroupOptionTicks[map.uniqueID]=tick;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            FallbackCohorts.TryGetValue(map,out var c);
            GroupOptionFrames.Add(new{tick,map=map.uniqueID,group_target=target?.thingIDNumber,
                doctor=c?.Doctor?.thingIDNumber,anchor_x=c?.Anchor.x,anchor_z=c?.Anchor.z,
                pending_mover=c?.PendingMover?.thingIDNumber,pending_gun=c?.PendingGun?.thingIDNumber,
                pending_enemy=c?.PendingEnemy?.thingIDNumber,pending_until=c?.PendingUntil,
                secondary_mover=c?.PreparedMover?.thingIDNumber,secondary_gun=c?.PreparedGun?.thingIDNumber,
                secondary_enemy=c?.PreparedEnemy?.thingIDNumber,secondary_until=c?.PreparedUntil,
                actors=group.Take(8).Select(p=>new{actor=GroupOptionActor(p),
                    stationary_options_reviewed=available.ContainsKey(p.Pawn),
                    legal_shot_ids=available.TryGetValue(p.Pawn,out var shots)?shots.Select(t=>t.thingIDNumber).ToArray():null,
                    staged=c?.Staged.Contains(p.Pawn)}).ToArray(),
                enemies=threats.Take(12).Select(p=>new{pawn=p.thingIDNumber,x=p.Position.x,z=p.Position.z,
                    job=p.CurJobDef?.defName,target=p.CurJob?.targetA.Thing?.thingIDNumber,
                    aim=AimTarget(p)?.thingIDNumber,moving=p.pather?.Moving,
                    health=p.health.summaryHealth.SummaryHealthPercent}).ToArray()});
            if(GroupOptionFrames.Count>80)GroupOptionFrames.RemoveAt(40);
            GroupOptionMs+=watch.Elapsed.TotalMilliseconds;
        }
        private static void GroupOptionEvent(string reason,Pawn pawn,Pawn enemy=null,IntVec3? cell=null,
            float? contact=null,float? first=null,float? burst=null,float? escape=null,float? exposure=null,
            float? routeTravel=null,float? routeCost=null,float? moveLock=null,float? moveLimit=null,
            bool? routeFound=null,bool? physicalSafe=null,float? horizon=null)
        {
            ResetGroupOptionEvidence();if(pawn==null)return;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            GroupOptionCounts[reason]=GroupOptionCounts.TryGetValue(reason,out var count)?count+1:1;
            if(!GroupOptionRows.TryGetValue(pawn.thingIDNumber,out var rows))
            {if(GroupOptionRows.Count>=8)return;GroupOptionRows[pawn.thingIDNumber]=rows=new List<object>();}
            Plans.TryGetValue(pawn.thingIDNumber,out var plan);
            rows.Add(new{tick=Find.TickManager.TicksGame,reason,pawn=pawn.thingIDNumber,enemy=enemy?.thingIDNumber,
                x=cell?.x,z=cell?.z,contact,first,burst,escape,exposure,horizon,
                route_travel=routeTravel,route_cost=routeCost,move_lock=moveLock,move_limit=moveLimit,
                route_found=routeFound,physical_safe=physicalSafe,
                actor=plan==null?null:GroupOptionActor(plan)});
            if(rows.Count>80)rows.RemoveAt(16);
            GroupOptionMs+=watch.Elapsed.TotalMilliseconds;
        }
        private static object GroupOptionDiagnostics()=>new{frames=GroupOptionFrames.ToArray(),
            per_actor=GroupOptionRows.ToDictionary(x=>x.Key,x=>x.Value.ToArray()),
            reasons=new Dictionary<string,int>(GroupOptionCounts),read_ms=GroupOptionMs,
            max_frames=80,first_frames=40,max_rows_per_actor=80,first_rows_per_actor=16,
            meaning="Actual reviewed native/FF shot alternatives and executed refusal branches. Unreviewed actors are explicitly unknown; raw leases are metadata, not proof of live authority. No extra path, RNG, job, selector or clock operations."};
    }
}
#endif
