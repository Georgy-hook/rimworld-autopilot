using System;
using System.Linq;
using System.Collections.Generic;
using RIMAPI.Core;
using RIMAPI.Models;
using RimWorld;
using Verse;
using Verse.AI;
namespace RIMAPI.Helpers {
 public static class ProductionHelper {
  private static bool SafeFeedDef(ThingDef d) => true; // Loaded recipe/filter, including sensitive ingredients, determines permission.
  private static bool EligibleStock(Thing t) => !t.IsForbidden(Faction.OfPlayer) && !t.IsBurning()
   && (t.TryGetComp<CompRottable>()==null || t.TryGetComp<CompRottable>().Stage==RotStage.Fresh);
  private static bool Pending(Bill b) => !(b is Bill_Production p && p.repeatMode==BillRepeatModeDefOf.RepeatCount && p.repeatCount==0);
  private static bool Cook(Pawn p, RecipeDef r) {
   var cooking=DefDatabase<WorkTypeDef>.GetNamedSilentFail("Cooking");
   return cooking!=null && p.IsColonist && !p.Dead && !p.Downed && !p.Drafted && !p.InMentalState
    && p.workSettings!=null && !p.WorkTypeIsDisabled(cooking) && p.workSettings.GetPriority(cooking)>0
    && r.PawnSatisfiesSkillRequirements(p) && p.CurJobDef!=JobDefOf.DoBill && p.CurJobDef!=JobDefOf.TendPatient && p.CurJobDef!=JobDefOf.Rescue && p.CurJobDef!=JobDefOf.FeedPatient;
  }
  private static Bill_Production Reusable(Building_WorkTable t,RecipeDef r) => t.BillStack.Bills.OfType<Bill_Production>().FirstOrDefault(b=>b.recipe==r && !Pending(b));
  private static ThingFilter Effective(Building_WorkTable t,RecipeDef r) => Reusable(t,r)?.ingredientFilter ?? r.defaultIngredientFilter ?? r.fixedIngredientFilter;
  private static bool ReadyCook(Building_WorkTable table, RecipeDef recipe, Pawn pawn, Thing[] stockPool=null, Dictionary<Pawn,Thing[]> reachable=null) {
   var giver=table.GetWorkgiver();
   if(!Cook(pawn,recipe) || giver==null || giver.Worker.MissingRequiredCapacity(pawn)!=null || table.IsForbidden(pawn) || !pawn.CanReserve(table) || !pawn.CanReach(table.InteractionCell,PathEndMode.OnCell,Danger.Some))return false;
   var bill=Reusable(table,recipe) ?? ProductionRecipeHelper.Trial(table,recipe,null,true);
   if(!bill.PawnAllowedToStartAnew(pawn))return false;
   Thing[] stock;
   if(reachable==null || !reachable.TryGetValue(pawn,out stock)) {
    stock=(stockPool ?? table.Map.listerThings.AllThings.Where(t=>t.def.category==ThingCategory.Item && EligibleStock(t)).ToArray()).Where(t=>!t.IsForbidden(pawn) && pawn.CanReserveAndReach(t,PathEndMode.ClosestTouch,Danger.Some)).ToArray();
    if(reachable!=null)reachable[pawn]=stock;
   }
   return ProductionRecipeHelper.Supplies(stock,bill);
  }
  public static ApiResult<object> Context(int mapId) {
   var map = MapHelper.GetMapByID(mapId);
   if(map == null) return ApiResult<object>.Fail("Map not found");
   var stockPool=map.listerThings.AllThings.Where(t=>t.def.category==ThingCategory.Item && EligibleStock(t)).ToArray();
   var reachable=new Dictionary<Pawn,Thing[]>();
   var fuelStocks=map.listerThings.AllThings.Where(t=>t.def.category==ThingCategory.Item && EligibleStock(t)).GroupBy(t=>t.def).ToDictionary(g=>g.Key,g=>g.Sum(t=>t.stackCount));
   var buildings = map.listerBuildings.allBuildingsColonist.Select(b => {
    var fuel = b.TryGetComp<CompRefuelable>(); var power = b.TryGetComp<CompPowerTrader>(); var network=b.TryGetComp<CompPower>()?.PowerNet; var flick = b.TryGetComp<CompFlickable>(); var breakdown = b.TryGetComp<CompBreakdownable>();
    return new { id=b.thingIDNumber, def_name=b.def.defName, label=b.LabelShortCap,
     temperature=b.AmbientTemperature, power_output=power?.PowerOutput, powered=power?.PowerOn,
     connected=network != null, power_net_id=network?.GetHashCode(), net_energy_gain_per_tick=network?.CurrentEnergyGainRate(), net_stored_energy=network?.CurrentStoredEnergy(), net_has_active_source=network?.HasActivePowerSource, switch_on=flick?.SwitchIsOn, flick_pending=flick?.WantsFlick() ?? false,
     eligible_fuel_count=fuel==null?0:fuel.Props.fuelFilter.AllowedThingDefs.Sum(d=>fuelStocks.TryGetValue(d,out int count)?count:0),
     broken_down=breakdown?.BrokenDown ?? false, repair_component_def="ComponentIndustrial", repair_component_count=breakdown?.BrokenDown==true?1:0,
     service_block_reason=breakdown?.BrokenDown==true?"broken_down":power!=null && power.PowerOutput<0 && power.PowerNet==null?"no_connected_power_network":power!=null && power.PowerOutput<0 && !(power.PowerNet?.HasActivePowerSource ?? false) && (power.PowerNet?.CurrentStoredEnergy() ?? 0)<=0?"no_power_source_or_storage":fuel!=null && !fuel.HasFuel?"fuel_empty":"none",
     fuel=fuel?.Fuel, capacity=fuel?.Props.fuelCapacity, fuel_per_day=fuel?.Props.fuelConsumptionRate,
     consume_only_when_used=fuel?.Props.consumeFuelOnlyWhenUsed, auto_refuel=fuel?.allowAutoRefuel,
     can_set_auto_refuel=fuel?.Props.showAllowAutoRefuelToggle ?? false,
     fuel_defs=fuel?.Props.fuelFilter.AllowedThingDefs.Select(d=>d.defName).ToArray() };
   }).Where(b=>b.switch_on.HasValue || b.fuel.HasValue).ToArray();
   var stocks = map.listerThings.AllThings.Where(t=>t.def.category==ThingCategory.Item).GroupBy(t=>t.def.defName)
    .Select(g=>new {def_name=g.Key, count=g.Sum(t=>t.stackCount), nutrition=g.Sum(t=>t.def.ingestible==null ? 0f : t.GetStatValue(StatDefOf.Nutrition)*t.stackCount),
      eligible_nutrition=g.Where(t=>EligibleStock(t) && SafeFeedDef(t.def)).Sum(t=>t.def.ingestible==null ? 0f : t.GetStatValue(StatDefOf.Nutrition)*t.stackCount)}).ToArray();
   var recipe=DefDatabase<RecipeDef>.GetNamedSilentFail("Make_Kibble");
   var feedTables=map.listerBuildings.allBuildingsColonist.OfType<Building_WorkTable>()
    .Where(t=>recipe!=null && recipe.AvailableNow && recipe.AvailableOnNow(t) && t.def.AllRecipes.Contains(recipe)
     && (Reusable(t,recipe)!=null || t.BillStack.Bills.Count<15))
    .Select(t=>new {id=t.thingIDNumber, label=t.LabelShortCap, usable=t.CurrentlyUsableForBills(),
     existing_bill=t.BillStack.Bills.Any(b=>b.recipe==recipe && Pending(b)), eligible_worker_ids=map.mapPawns.FreeColonistsSpawned.Where(p=>ReadyCook(t,recipe,p,stockPool,reachable)).Select(p=>p.thingIDNumber).ToArray(),
     ingredients=recipe.ingredients.Select(i=>new {count=i.GetBaseCount(), units="nutrition", allowed_defs=i.filter.AllowedThingDefs
      .Where(d=>recipe.fixedIngredientFilter.Allows(d) && Effective(t,recipe).Allows(d) && SafeFeedDef(d))
      .Select(d=>d.defName).ToArray()}).ToArray(),
     product=recipe.products.Select(p=>new {def_name=p.thingDef.defName,count=p.count}).ToArray()}).ToArray();
   var perishables=map.listerThings.AllThings.Where(t=>t.def.category==ThingCategory.Item && t.TryGetComp<CompRottable>()!=null)
    .Select(t=>new {id=t.thingIDNumber,def_name=t.def.defName,count=t.stackCount,temperature=t.AmbientTemperature,
     nutrition=t.def.ingestible==null?0f:t.GetStatValue(StatDefOf.Nutrition)*t.stackCount,
     human_edible=t.def.ingestible!=null && !t.def.IsDrug && map.mapPawns.FreeColonistsSpawned.Any(p=>p.RaceProps.CanEverEat(t.def)),
     rot_stage=t.TryGetComp<CompRottable>().Stage.ToString(), hit_points=t.HitPoints,max_hit_points=t.MaxHitPoints,
     deterioration_per_day=t.GetStatValue(StatDefOf.DeteriorationRate), roofed=t.Position.Roofed(map),
     protected_from_deterioration=t.Position.Roofed(map) || (map.haulDestinationManager.SlotGroupAt(t.Position)?.parent is Building_Storage shelf && shelf.def.building?.preventDeteriorationOnTop==true),
     forbidden=t.IsForbidden(Faction.OfPlayer), burning=t.IsBurning(),
     ticks_until_rot=t.TryGetComp<CompRottable>().TicksUntilRotAtCurrentTemp}).ToArray();
   var kibble=DefDatabase<ThingDef>.GetNamedSilentFail("Kibble");
   var animals=map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Where(p=>p.RaceProps.Animal)
    .Select(p=>new {id=p.thingIDNumber,species=p.def.defName,diet=p.RaceProps.foodType.ToString(),can_eat_kibble=kibble!=null && p.RaceProps.CanEverEat(kibble),
     food_level=p.needs?.food?.CurLevelPercentage, can_graze=p.RaceProps.Eats(FoodTypeFlags.Plant), downed=p.Downed}).ToArray();
   var broken = map.listerBuildings.allBuildingsColonist.Where(b=>b.TryGetComp<CompBreakdownable>()?.BrokenDown==true).ToArray();
   var repairing = map.mapPawns.FreeColonistsSpawned.Where(p=>p.CurJobDef?.defName=="FixBrokenDownBuilding" && p.CurJob.targetA.HasThing)
    .Select(p=>p.CurJob.targetA.Thing.thingIDNumber).ToArray();
   var repairOptions = broken.Where(b=>!repairing.Contains(b.thingIDNumber)).SelectMany(b=>map.mapPawns.FreeColonistsSpawned
    .Where(p=>RepairJob(p,b)!=null).Select(p=>new {key=p.thingIDNumber+":"+b.thingIDNumber,worker_id=p.thingIDNumber,building_id=b.thingIDNumber,
     worker=p.LabelShort,label=b.LabelShortCap,component_def="ComponentIndustrial",component_count=1})).ToArray();
   var repairBlockers = broken.Select(b=>new {building_id=b.thingIDNumber,component_def="ComponentIndustrial",component_count=1,
    stock=fuelStocks.TryGetValue(ThingDefOf.ComponentIndustrial,out int count)?count:0,
    in_progress=repairing.Contains(b.thingIDNumber),ready_worker_ids=repairOptions.Where(r=>r.building_id==b.thingIDNumber).Select(r=>r.worker_id).ToArray(),
    note="Native workgiver validates capacities, enabled Construction, reachable component, reservations and protected care; full HP is not a component repair."}).ToArray();
   return ApiResult<object>.Ok(new {buildings, stocks, feed_tables=feedTables, perishables, animals,repair_options=repairOptions,repair_blockers=repairBlockers});
  }
  private static Verse.AI.Job RepairJob(Pawn worker, Building building) {
   var giver=DefDatabase<WorkGiverDef>.GetNamedSilentFail("FixBrokenDownBuilding");
   if(giver==null || worker.Dead || worker.Downed || worker.Drafted || worker.InMentalState || worker.workSettings==null
    || worker.WorkTypeIsDisabled(giver.workType) || worker.workSettings.GetPriority(giver.workType)<=0
    || CombatNativeHelper.HasCareJob(worker) || CareTriageHelper.QueuedCare(worker) || worker.carryTracker?.CarriedThing!=null
    || worker.CurJobDef==JobDefOf.Ingest || worker.CurJobDef?.defName=="FixBrokenDownBuilding"
    || building.TryGetComp<CompBreakdownable>()?.BrokenDown!=true || !ResilienceAutomationHelper.RoutineRouteSafe(worker,building)) return null;
   var scanner=giver.Worker as WorkGiver_Scanner;
   if(scanner==null || scanner.MissingRequiredCapacity(worker)!=null || scanner.ShouldSkip(worker,false)
    || !worker.CanReserveAndReach(building,PathEndMode.Touch,Danger.Some) || !scanner.HasJobOnThing(worker,building,false)) return null;
   var job=scanner.JobOnThing(worker,building,false);
   if(job==null || !job.targetB.HasThing || !ResilienceAutomationHelper.RoutineRouteSafe(worker,job.targetB.Thing))return null;
   return job;
  }
  public static ApiResult<CapabilityOrderResultDto> Policy(ProductionPolicyDto r) {
   var b=MapHelper.GetThingOnMapById(r.MapId,r.BuildingId) as Building;
   if(b==null || b.Faction!=Faction.OfPlayer || !b.Spawned) return ApiResult<CapabilityOrderResultDto>.Fail("Player building missing");
   var result=new CapabilityOrderResultDto {TargetId=r.BuildingId,Reason="unsupported_policy"};
   var fuel=b.TryGetComp<CompRefuelable>(); var flick=b.TryGetComp<CompFlickable>();
   if(r.Policy=="repair_breakdown") {
    var worker=MapHelper.GetThingOnMapById(r.MapId,r.WorkerId) as Pawn;
    var job=worker==null?null:RepairJob(worker,b);
    result.Applied=job!=null && worker.jobs.TryTakeOrderedJob(job);
    result.Reason=result.Applied?"native_component_repair_job_observed; repair_and_output_unverified":"component_repair_worker_material_route_or_reservation_unavailable";
   } else if(r.Policy=="enable_refuel" || r.Policy=="disable_refuel") {
    if(fuel==null || !fuel.Props.showAllowAutoRefuelToggle) return ApiResult<CapabilityOrderResultDto>.Ok(result);
    bool wanted=r.Policy=="enable_refuel"; result.Applied=fuel.allowAutoRefuel!=wanted;
    fuel.allowAutoRefuel=wanted; result.Reason=result.Applied ? "refuel_policy_changed" : "already_configured";
   } else if(r.Policy=="kibble_batch") {
    var table=b as Building_WorkTable; var recipe=DefDatabase<RecipeDef>.GetNamedSilentFail("Make_Kibble");
    if(table==null || recipe==null || !recipe.AvailableNow || !recipe.AvailableOnNow(table) || !table.def.AllRecipes.Contains(recipe)
      || !table.CurrentlyUsableForBills() || !table.Map.mapPawns.FreeColonistsSpawned.Any(p=>ReadyCook(table,recipe,p))
      || !table.Map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Any(p=>p.RaceProps.Animal && p.RaceProps.CanEverEat(DefDatabase<ThingDef>.GetNamed("Kibble")))
      || table.BillStack.Bills.Any(x=>x.recipe==recipe && Pending(x)))
     {result.Reason="feed_bill_unavailable_or_existing";return ApiResult<CapabilityOrderResultDto>.Ok(result);}
    var bill=Reusable(table,recipe);
    bool adding=bill==null;
    if(adding && table.BillStack.Bills.Count>=15) {result.Reason="bill_stack_full";return ApiResult<CapabilityOrderResultDto>.Ok(result);}
    if(adding) bill=ProductionRecipeHelper.Trial(table,recipe,null,true);
    bill.repeatMode=BillRepeatModeDefOf.RepeatCount;bill.repeatCount=1;bill.suspended=false;
    if(adding){bill.InitializeAfterClone();table.BillStack.AddBill(bill);}result.Applied=true;result.Reason="one_feed_batch_bill_accepted_not_produced";
   } else if(r.Policy=="switch_on" || r.Policy=="switch_off") {
    if(flick==null || flick.WantsFlick()) {result.Reason="missing_switch_or_pending_flick";return ApiResult<CapabilityOrderResultDto>.Ok(result);}
    bool wanted=r.Policy=="switch_on";
    var power=b.TryGetComp<CompPowerTrader>();
    if(wanted && ((power!=null && power.PowerOutput<0 && (power.PowerNet==null || !power.PowerNet.HasActivePowerSource && power.PowerNet.CurrentStoredEnergy()<=0)) || fuel!=null && !fuel.HasFuel)) {
     result.Reason="service_unavailable_without_power_or_fuel";return ApiResult<CapabilityOrderResultDto>.Ok(result);
    }
    if(flick.SwitchIsOn==wanted) {result.Reason="already_configured";return ApiResult<CapabilityOrderResultDto>.Ok(result);}
    var command=flick.CompGetGizmosExtra().OfType<Command_Toggle>().FirstOrDefault();
    if(command!=null) {command.toggleAction();result.Applied=true;result.Reason="flick_designation_requested";}
   }
   return ApiResult<CapabilityOrderResultDto>.Ok(result);
  }
 }
}
