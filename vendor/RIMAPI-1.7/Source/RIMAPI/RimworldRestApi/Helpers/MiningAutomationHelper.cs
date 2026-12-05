using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using RIMAPI.Core;
using RIMAPI.Models;
namespace RIMAPI.Helpers {
 public static class MiningAutomationHelper {
  private static object lastProfile;
  // Sort cheap distances before testing costly native reservations and full paths.
  // LINQ's stable ordering preserves the previous nearest-feasible choice and ties.
  public static T ClosestFeasible<T>(IEnumerable<T> candidates,Func<T,float> distance,Func<T,bool> feasible) {
   // Mono's OrderedEnumerable.FirstOrDefault(predicate) can test every predicate
   // before choosing a minimum. Explicit iteration must stop costly native work.
   foreach(var candidate in candidates.OrderBy(distance))if(feasible(candidate))return candidate;
   return default(T);
  }
  public static List<int> ConnectedBatch(Dictionary<int,int[]> adjacency,int start,int limit) {
   var result=new List<int>();var seen=new HashSet<int>();var queue=new Queue<int>();queue.Enqueue(start);seen.Add(start);
   while(queue.Count>0 && result.Count<limit) {int id=queue.Dequeue();result.Add(id);
    foreach(int next in adjacency[id])if(seen.Add(next))queue.Enqueue(next);}
   return result;
  }
  // Loaded 1.6 JobDriver_Mine: a pick hit every rounded 100/MiningSpeed
  // ticks, 40 ore HP (80 natural-rock HP). Excludes travel, interruptions,
  // needs, damage modifiers and mod patches; it is not measured throughput.
  public static int EstimatedWorkTicks(int[] hp,float speed,bool naturalRock) {
   if(speed<=0f)return int.MaxValue;
   int hitTicks=Math.Max(1,(int)Math.Round(100f/speed));
   return hp.Sum(value=>(int)Math.Ceiling((double)value/(naturalRock?80:40))*hitTicks);
  }
  static bool MinerReady(Pawn p) => OrdinaryWorkSafety.Worker(p,WorkTypeDefOf.Mining)
   && p.needs?.food!=null && p.needs.food.CurCategory<HungerCategory.UrgentlyHungry && OrdinaryWorkSafety.OriginSafe(p);
  static List<MiningPlanDto> Plans(Map m) {
   var total=System.Diagnostics.Stopwatch.StartNew();long routeTicks=0,roofTicks=0;int pathChecks=0,roofChecks=0;
   var result=new List<MiningPlanDto>();
   var mine=m.listerThings.AllThings.OfType<Mineable>().Where(t=>!t.Position.Fogged(m) && !t.IsForbidden(Faction.OfPlayer)
    && t.def.building?.mineableThing!=null && m.designationManager.DesignationAt(t.Position,DesignationDefOf.Mine)==null).ToArray();
   foreach(var group in mine.GroupBy(t=>t.def)) {
    var byId=group.ToDictionary(t=>t.thingIDNumber);var byCell=group.ToDictionary(t=>t.Position);
    var adjacency=group.ToDictionary(t=>t.thingIDNumber,t=>GenAdj.CardinalDirections.Select(d=>t.Position+d).Where(byCell.ContainsKey).Select(c=>byCell[c].thingIDNumber).ToArray());
    var unseen=new HashSet<int>(byId.Keys);
    while(unseen.Count>0) {
     var vein=ConnectedBatch(adjacency,unseen.Min(),int.MaxValue);unseen.ExceptWith(vein);
     foreach(var worker in m.mapPawns.FreeColonistsSpawned.Where(MinerReady)) {
      // Touching an impassable rock requires an adjacent walkable cell now.
      // Keep interior blocks in vein/batch geometry, but do not pathfind to each of them.
      var first=ClosestFeasible(vein.Select(id=>byId[id]).Where(t=>GenAdj.CellsAdjacent8Way(t).Any(c=>c.InBounds(m) && c.Walkable(m))),
       t=>t.Position.DistanceToSquared(worker.Position),
       t=>{long at=System.Diagnostics.Stopwatch.GetTimestamp();pathChecks++;
        try{return worker.CanReserveAndReach(t,PathEndMode.Touch,Danger.Some)
         && OrdinaryWorkSafety.Route(worker,worker.Position,t.Position,PathEndMode.Touch);}
        finally{routeTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-at;}});
      if(first==null)continue;
      var batch=ConnectedBatch(adjacency,first.thingIDNumber,12).Select(id=>byId[id]).ToArray();
      // Test the whole batch as absent, not each block as if its neighbors remained.
      long roofAt=System.Diagnostics.Stopwatch.GetTimestamp();
      while(batch.Length>0) {
       // All blocks share this exact exclusion set; invalidate support facts on shrink.
       var removed=new HashSet<IntVec3>(batch.Select(b=>b.Position));var support=new Dictionary<IntVec3,bool>();
       if(!batch.Any(t=>{roofChecks++;return ResilienceAutomationHelper.RemovalWouldEndangerRoof(t,support,removed);}))break;
       batch=batch.Take(batch.Length-1).ToArray();
      }
      roofTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-roofAt;
      if(batch.Length==0)continue;
      int amount=group.Key.building.EffectiveMineableYield*batch.Length;
      result.Add(new MiningPlanDto{Key=$"{worker.thingIDNumber}:"+string.Join(",",batch.Select(t=>t.thingIDNumber)),WorkerId=worker.thingIDNumber,Worker=worker.LabelShortCap,
       OreDef=group.Key.defName,ProductDef=group.Key.building.mineableThing.defName,VeinCells=vein.Count,
       ThingIds=batch.Select(t=>t.thingIDNumber).ToList(),Cells=batch.Select(t=>new PositionDto{X=t.Position.x,Y=0,Z=t.Position.z}).ToList(),
       RemainingHp=batch.Sum(t=>t.HitPoints),BaseYield=amount,NominalMarketValue=amount*group.Key.building.mineableThing.GetStatValueAbstract(StatDefOf.MarketValue),
       MiningSpeed=worker.GetStatValue(StatDefOf.MiningSpeed),MiningYield=worker.GetStatValue(StatDefOf.MiningYield),MiningSkill=worker.skills.GetSkill(SkillDefOf.Mining).Level,
       TravelDistance=worker.Position.DistanceTo(first.Position),
       EstimatedWorkTicks=EstimatedWorkTicks(batch.Select(t=>t.HitPoints).ToArray(),worker.GetStatValue(StatDefOf.MiningSpeed),group.Key.building.isNaturalRock)});
     }
    }
   }
   var products=new HashSet<ThingDef>(DefDatabase<ThingDef>.AllDefsListForReading.Where(d=>d.mineable && d.building?.mineableThing!=null).Select(d=>d.building.mineableThing));
   var hauler=DefDatabase<WorkGiverDef>.AllDefsListForReading.FirstOrDefault(d=>d.Worker is WorkGiver_HaulGeneral)?.Worker as WorkGiver_Scanner;
   if(hauler!=null)foreach(var item in m.listerThings.AllThings.Where(t=>t.Spawned && !t.Position.Fogged(m) && products.Contains(t.def)))
    foreach(var worker in m.mapPawns.FreeColonistsSpawned.Where(p=>OrdinaryWorkSafety.Worker(p,WorkTypeDefOf.Hauling))) {
     if(!hauler.HasJobOnThing(worker,item,true))continue;
     var job=hauler.JobOnThing(worker,item,true);
     if(job==null || !job.targetB.IsValid || !OrdinaryWorkSafety.Route(worker,worker.Position,item.Position,PathEndMode.Touch)
      || !OrdinaryWorkSafety.Route(worker,item.Position,job.targetB.Cell,PathEndMode.OnCell))continue;
     result.Add(new MiningPlanDto{Kind="haul",Key=$"haul:{worker.thingIDNumber}:{item.thingIDNumber}:{job.targetB.Cell.x}:{job.targetB.Cell.z}",WorkerId=worker.thingIDNumber,Worker=worker.LabelShortCap,
      ProductDef=item.def.defName,ThingIds=new List<int>{item.thingIDNumber},Cells=new List<PositionDto>{new PositionDto{X=item.Position.x,Z=item.Position.z},new PositionDto{X=job.targetB.Cell.x,Z=job.targetB.Cell.z}},
      BaseYield=job.count,NominalMarketValue=item.GetStatValue(StatDefOf.MarketValue)*job.count,TravelDistance=worker.Position.DistanceTo(item.Position)});
    }
   lastProfile=new {total_ms=total.Elapsed.TotalMilliseconds,path_ms=routeTicks*1000d/System.Diagnostics.Stopwatch.Frequency,
    roof_ms=roofTicks*1000d/System.Diagnostics.Stopwatch.Frequency,path_checks=pathChecks,roof_checks=roofChecks};
   return result;
  }
  public static ApiResult<object> Context(int mapId) {
   var m=MapHelper.GetMapByID(mapId);if(m==null)return ApiResult<object>.Fail("map_missing");
   var plans=Plans(m);
   var workers=m.mapPawns.FreeColonistsSpawned.Select(p=>new{pawn_id=p.thingIDNumber,current_job=p.CurJobDef?.defName,
    blocker=OrdinaryWorkSafety.WorkerBlocker(p,WorkTypeDefOf.Mining) ?? (p.needs?.food==null || p.needs.food.CurCategory>=HungerCategory.UrgentlyHungry ? "urgently_hungry_or_food_unknown" : !OrdinaryWorkSafety.OriginSafe(p) ? "current_cell_environment_unsafe" : null),
    comfortable_min=p.GetStatValue(StatDefOf.ComfyTemperatureMin),temperature=p.Position.GetTemperature(m)}).ToArray();
   var ores=m.listerThings.AllThings.OfType<Mineable>().Where(t=>!t.Position.Fogged(m) && t.def.building?.mineableThing!=null)
    .GroupBy(t=>t.def).Select(g=>new{ore_def=g.Key.defName,product_def=g.Key.building.mineableThing.defName,visible_cells=g.Count(),
     designated_cells=g.Count(t=>m.designationManager.DesignationAt(t.Position,DesignationDefOf.Mine)!=null),
     ready_plans=plans.Count(p=>p.Kind=="extract" && p.OreDef==g.Key.defName)}).ToArray();
   return ApiResult<object>.Ok(new{available=true,options=plans,performance=lastProfile,diagnostics=new{workers,ores,
    no_options_meaning="No fresh ordinary worker/reservation/route/whole-batch roof plan. This is not a model decision to reject a mineral; undelivered output is not stock."},
    product_stocks=m.listerThings.AllThings.Where(t=>t.Spawned && !t.Position.Fogged(m) && t.def.category==ThingCategory.Item).GroupBy(t=>t.def).Select(g=>new{product_def=g.Key.defName,count=g.Sum(t=>t.stackCount)}).ToArray(),completion="visible ore and prospective ordinary work; not mined goods or income"});
  }
  public static ApiResult<object> Order(MiningOrderDto request) {
   var m=MapHelper.GetMapByID(request.MapId);if(m==null)return ApiResult<object>.Fail("map_missing");
   var plan=Plans(m).FirstOrDefault(p=>p.Key==request.Key);if(plan==null)return ApiResult<object>.Ok(new{applied=false,reason="mining_plan_changed"});
   var worker=m.mapPawns.FreeColonistsSpawned.First(p=>p.thingIDNumber==plan.WorkerId);
   var targets=plan.ThingIds.Select(id=>m.listerThings.AllThings.First(t=>t.thingIDNumber==id)).ToArray();
   if(plan.Kind=="haul") {
    var haulGiver=DefDatabase<WorkGiverDef>.AllDefsListForReading.First(d=>d.Worker is WorkGiver_HaulGeneral).Worker as WorkGiver_Scanner;
    var haul=haulGiver.JobOnThing(worker,targets[0],true);if(haul!=null)worker.jobs.TryTakeOrderedJob(haul);
    bool moving=haul!=null && worker.CurJob==haul;
    return ApiResult<object>.Ok(new{applied=moving,reason=moving?"mineral_haul_started":"mineral_haul_not_started",completion="arrival_storage_sale_unverified"});
   }
   var giver=DefDatabase<WorkGiverDef>.AllDefsListForReading.FirstOrDefault(d=>d.Worker is WorkGiver_Miner);
   if(giver==null || giver.requiredCapacities?.Any(c=>!worker.health.capacities.CapableOf(c))==true)
    return ApiResult<object>.Ok(new{applied=false,reason="native_miner_unavailable"});
   var added=targets.Select(t=>new Designation(t.Position,DesignationDefOf.Mine)).ToArray();
   foreach(var d in added)m.designationManager.AddDesignation(d);
   var scanner=(WorkGiver_Scanner)giver.Worker;
   var job=giver.scanCells ? (scanner.HasJobOnCell(worker,targets[0].Position,true)?scanner.JobOnCell(worker,targets[0].Position,true):null)
    : (scanner.HasJobOnThing(worker,targets[0],true)?scanner.JobOnThing(worker,targets[0],true):null);
   if(job!=null)worker.jobs.TryTakeOrderedJob(job);
   bool started=job!=null && worker.CurJob==job;
   if(!started){foreach(var d in added)m.designationManager.RemoveDesignation(d);return ApiResult<object>.Ok(new{applied=false,reason="native_mining_job_not_started"});}
   worker.workSettings.SetPriority(WorkTypeDefOf.Mining,1);
   return ApiResult<object>.Ok(new{applied=true,reason="exact_vein_mining_started",worker_id=worker.thingIDNumber,thing_ids=plan.ThingIds,completion="ordinary_mining_job_observed; output_haul_sale_unverified"});
  }
 }
}
