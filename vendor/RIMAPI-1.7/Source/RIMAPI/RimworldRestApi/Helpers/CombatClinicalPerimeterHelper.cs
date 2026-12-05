using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public sealed class CombatClinicalAreaRecord:IExposable
    {
        public int PawnId,MapId,AreaId,PreviousAreaId=-1,Until,MaskHash,MoveJobId=-1,MoveStart,MoveLock,PatientId=-1;
        public IntVec3 MoveGoal;
        public bool Overridden,MovementOverridden,Refuge,ArrivalObserved,PatientRole,PendingCareRefuge;
        public void ExposeData()
        {
            Scribe_Values.Look(ref PawnId,"pawn");Scribe_Values.Look(ref MapId,"map");
            Scribe_Values.Look(ref AreaId,"area");Scribe_Values.Look(ref PreviousAreaId,"previous",-1);
            Scribe_Values.Look(ref Until,"until");
            Scribe_Values.Look(ref MaskHash,"mask");
            Scribe_Values.Look(ref Overridden,"overridden");
            Scribe_Values.Look(ref MovementOverridden,"movementOverridden");
            Scribe_Values.Look(ref Refuge,"refuge");
            Scribe_Values.Look(ref ArrivalObserved,"arrivalObserved");
            Scribe_Values.Look(ref PatientRole,"patientRole");
            Scribe_Values.Look(ref PendingCareRefuge,"pendingCareRefuge");
            Scribe_Values.Look(ref MoveJobId,"moveJob",-1);Scribe_Values.Look(ref MoveStart,"moveStart");
            Scribe_Values.Look(ref MoveLock,"moveLock");Scribe_Values.Look(ref MoveGoal,"moveGoal");
            Scribe_Values.Look(ref PatientId,"patient",-1);
        }
    }
    // A short civilian work boundary around real ongoing care. Active care
    // is never interrupted. After its native end, an exposed ordinary job
    // may yield to a checked civilian escape; no clinician is drafted.
    public sealed class CombatClinicalAreaState:GameComponent
    {
        public List<CombatClinicalAreaRecord> Records=new List<CombatClinicalAreaRecord>();
        public List<CombatClinicalContinuationRecord> Continuations=new List<CombatClinicalContinuationRecord>();
        private int last;
        public CombatClinicalAreaState(Game game){}
        public override void ExposeData()
        {
            Scribe_Collections.Look(ref Records,"layaCombatClinicalAreas",LookMode.Deep);
            Scribe_Collections.Look(ref Continuations,"layaCombatClinicalContinuations",LookMode.Deep);
            if(Scribe.mode==LoadSaveMode.PostLoadInit && Records==null)Records=new List<CombatClinicalAreaRecord>();
            if(Scribe.mode==LoadSaveMode.PostLoadInit && Continuations==null)Continuations=new List<CombatClinicalContinuationRecord>();
        }
        public override void GameComponentTick()
        {
            if(Find.TickManager==null)return;
            if(Find.TickManager.TicksGame%15==0)CombatClinicalPerimeterHelper.ReviewPatientStays();
            if(Find.TickManager.TicksGame%30==0 && Continuations.Count>0)
                using(CombatPathBudgetHelper.Begin("ClinicalContinuation",2))
                    try{CombatClinicalPerimeterHelper.ReviewContinuations(this);}catch(CombatReviewDeferredException){}
            if(Find.TickManager.TicksGame%15==0)
                using(CombatPathBudgetHelper.Begin("ClinicalEscapeRemainder",1))
                    try{CombatClinicalPerimeterHelper.ReviewMovements(this);}catch(CombatReviewDeferredException){}
            if(Find.TickManager.TicksGame-last<90)return;
            last=Find.TickManager.TicksGame;
            using(CombatPathBudgetHelper.Begin("ClinicalPerimeter",8))
                try{CombatClinicalPerimeterHelper.Review(this);}catch(CombatReviewDeferredException){}
        }
    }
    public static partial class CombatClinicalPerimeterHelper
    {
        private static readonly HashSet<Pawn> Issuing=new HashSet<Pawn>();
        internal static bool InFlight(Pawn p)=>p!=null && p.Spawned && !p.Dead && !p.Downed && !p.Drafted
            && !p.InMentalState && p.CurJobDef==JobDefOf.Goto && !p.jobs.jobQueue.Any()
            && p.carryTracker?.CarriedThing==null && Current.Game.GetComponent<CombatClinicalAreaState>().Records.Any(r=>
                r.PawnId==p.thingIDNumber && r.MapId==p.Map.uniqueID && !r.Overridden && !r.MovementOverridden
                && r.MoveJobId==p.CurJob.loadID && r.MoveGoal==p.CurJob.targetA.Cell && p.CurJob.playerForced
                && p.Position!=r.MoveGoal);
        internal static IEnumerable<Pawn> Enrolled(Map map)=>Current.Game.GetComponent<CombatClinicalAreaState>().Records
            .Where(r=>r.MapId==map.uniqueID && !r.Overridden && !r.MovementOverridden)
            .Select(r=>map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==r.PawnId))
            .Where(p=>p!=null && !p.Dead && !p.Downed && !p.Drafted && !p.InMentalState
                && (CombatNativeHelper.HasClinicalCareJob(p) || InFlight(p))).Take(4);
        // A completed doctor's escape does not make the actual bedside
        // patient disappear from the selected guns' responsibility. This is
        // observed clinical context only; no patient job/area is commandeered.
        internal static bool IsRecordedPatient(Pawn p)=>p!=null && p.Spawned && !p.Dead && !p.Drafted
            && p.IsColonistPlayerControlled && (Current.Game.GetComponent<CombatClinicalAreaState>().Records.Any(r=>
                r.MapId==p.Map.uniqueID && r.PatientId==p.thingIDNumber && !r.Overridden
                && Find.TickManager.TicksGame<r.Until) || ObservedActiveCare(p.Map).Any(pair=>pair.Item2==p));
        internal static IEnumerable<Pawn> CoverSubjects(Map map)
            =>Enrolled(map).Concat(map.mapPawns.FreeColonistsSpawned.ToArray().Where(IsRecordedPatient))
                // Arrival ends the transit lease, but the clinician remains
                // a civilian subject of protection in the exact owned refuge.
                // A later command/queue or area change cannot renew this role.
                .Concat(ArrivedProviders(map).Where(p=>!p.Dead && !p.Drafted && !p.InMentalState
                    && p.CurJob?.playerForced!=true && !p.jobs.jobQueue.Any()))
                .Concat(ObservedActiveCare(map).SelectMany(pair=>new[]{pair.Item1,pair.Item2})).Distinct().Take(8);
        // Only a real completed owned escape and its still-owned civilian
        // area can establish this evidence. A proposed post, active treatment,
        // later human area/order or an in-flight doctor is not a spare medic.
        internal static bool CompletedRefugeEvidence(CombatClinicalAreaRecord r,int tick)
            =>!r.PatientRole && r.Refuge && r.MoveJobId<0 && r.ArrivalObserved && !r.Overridden
                && !r.MovementOverridden && tick<r.Until;
        internal static bool HasArrivedProvider(Map map)
        {
            foreach(var r in Current.Game.GetComponent<CombatClinicalAreaState>().Records)
                if(r.MapId==map.uniqueID && CompletedRefugeEvidence(r,Find.TickManager.TicksGame))return true;
            return false;
        }
        internal static IEnumerable<Pawn> ArrivedProviders(Map map)
        {
            foreach(var r in Current.Game.GetComponent<CombatClinicalAreaState>().Records.Where(r=>
                r.MapId==map.uniqueID && CompletedRefugeEvidence(r,Find.TickManager.TicksGame)).Take(4))
            {
                var p=map.mapPawns.FreeColonistsSpawned.FirstOrDefault(q=>q.thingIDNumber==r.PawnId);
                var area=map.areaManager.AllAreas.FirstOrDefault(a=>a.ID==r.AreaId);
                if(p!=null && area!=null && p.playerSettings?.AreaRestrictionInPawnCurrentMap==area
                    && area[p.Position] && Hash(area.ActiveCells)==r.MaskHash)yield return p;
            }
        }
        public static void Ordered(Pawn p)
        {
            if(p==null || Issuing.Contains(p) || Current.Game==null)return;
            var state=Current.Game.GetComponent<CombatClinicalAreaState>();
            CancelPatientStays(p);
            state.Continuations.RemoveAll(e=>e.DoctorId==p.thingIDNumber || e.PatientId==p.thingIDNumber);
            foreach(var r in state.Records.Where(r=>r.PawnId==p.thingIDNumber))
                r.MovementOverridden=true;
        }
#if LAYA_COMBAT_LAB
        private static readonly List<object> Events=new List<object>();
        private static readonly Dictionary<string,int> EscapeCounts=new Dictionary<string,int>();
        private static readonly HashSet<string> EscapeSamples=new HashSet<string>();
        private static readonly List<object> EscapeChecks=new List<object>();
        internal static void EscapeCheck(Pawn p,IntVec3 c,string reason,object facts=null)
        {
            EscapeCounts[reason]=EscapeCounts.TryGetValue(reason,out var n)?n+1:1;
            string key=p.thingIDNumber+":"+Find.TickManager.TicksGame+":"+reason;
            if(EscapeChecks.Count<256 && EscapeSamples.Add(key))EscapeChecks.Add(new{tick=Find.TickManager.TicksGame,
                pawn=p.thingIDNumber,x=p.Position.x,z=p.Position.z,goal_x=c.x,goal_z=c.z,reason,facts});
        }
        public static object Diagnostics()=>new{events=Events.ToArray(),escape_counts=new Dictionary<string,int>(EscapeCounts),escape_checks=EscapeChecks.ToArray(),records=Current.Game.GetComponent<CombatClinicalAreaState>()?.Records.Select(r=>new{r.PawnId,r.MapId,r.AreaId,r.PreviousAreaId,r.Until,r.ArrivalObserved,r.MoveJobId,r.Refuge,r.Overridden,r.MovementOverridden,goal_x=r.MoveGoal.x,goal_z=r.MoveGoal.z}).ToArray(),continuations=Current.Game.GetComponent<CombatClinicalAreaState>()?.Continuations.Select(e=>new{e.DoctorId,e.PatientId,e.MapId,e.Until,e.ClearTick,e.AcceptedJobId,e.RefusalReason}).ToArray()};
#endif
        private static void Trace(Pawn p,string reason,int cells=0)
        {
#if LAYA_COMBAT_LAB
            if(Events.Count<128)Events.Add(new{tick=Find.TickManager.TicksGame,pawn=p?.thingIDNumber,reason,cells,
                job=p?.CurJobDef?.defName,job_id=p?.CurJob?.loadID,x=p?.Position.x,z=p?.Position.z});
#endif
        }
        private static Area Previous(Map map,CombatClinicalAreaRecord r)=>r.PreviousAreaId<0?null:map.areaManager.AllAreas.FirstOrDefault(a=>a.ID==r.PreviousAreaId);
        private static int Hash(IEnumerable<IntVec3> cells)=>cells.OrderBy(c=>c.x).ThenBy(c=>c.z).Aggregate(17,(a,c)=>unchecked(a*31+c.GetHashCode()));
        private static void Restore(CombatClinicalAreaState state,CombatClinicalAreaRecord r,Pawn p,Map map)
        {
            var area=map?.areaManager.AllAreas.FirstOrDefault(a=>a.ID==r.AreaId);
            var previous=map==null?null:Previous(map,r);
            if(area!=null && Hash(area.ActiveCells)==r.MaskHash && p?.playerSettings?.AreaRestrictionInPawnCurrentMap==area && (r.PreviousAreaId<0 || previous!=null))
                p.playerSettings.AreaRestrictionInPawnCurrentMap=previous;
            state.Records.Remove(r);
            if(area!=null && !map.mapPawns.AllPawnsSpawned.Any(x=>x.playerSettings?.AreaRestrictionInPawnCurrentMap==area))area.Delete();
            Trace(p,"clinical_previous_area_restored_or_later_override_kept");
        }
        internal static bool Physical(Pawn p,IntVec3 c,Area prior)
        {
            var map=p.Map;
            if(!c.InBounds(map) || !c.Walkable(map) || c.Fogged(map)
                || prior!=null && !prior[c] || c.ContainsStaticFire(map)
                || c.GetThingList(map).Any(t=>t is Building_Trap && t.Faction==Faction.OfPlayer)
                || map.gasGrid.DensityAt(c,GasType.ToxGas)>0 || map.gasGrid.DensityAt(c,GasType.DeadlifeDust)>0
                || map.gasGrid.DensityAt(c,GasType.RotStink)>0
                || FalloutShelterHelper.Active(map) && FalloutShelterHelper.Susceptible(p) && !c.Roofed(map))return false;
            float temperature=c.GetTemperature(map);
            if(temperature<p.GetStatValue(StatDefOf.ComfyTemperatureMin)-10 || temperature>p.GetStatValue(StatDefOf.ComfyTemperatureMax)+10)return false;
            return true;
        }
        private static bool Safe(Pawn p,IntVec3 c,Area prior,Pawn[] threats,bool escape=false)
        {
            if(!Physical(p,c,prior))
            {
#if LAYA_COMBAT_LAB
                if(escape)EscapeCheck(p,c,"candidate_physical_or_prior_area");
#endif
                return false;
            }
            foreach(var t in threats)
            {
                CombatPathBudgetHelper.Checkpoint("clinical_area_cell");
                var v=t.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
                if(v==null || v.IsMeleeAttack){if(c.InHorDistOf(t.Position,8))
                    {
#if LAYA_COMBAT_LAB
                        if(escape)EscapeCheck(p,c,"candidate_melee_contact",new{enemy=t.thingIDNumber});
#endif
                        return false;
                    }continue;}
                if(!CombatInterceptHelper.TryObservedFuturePosition(t,180,out var future))
                {
#if LAYA_COMBAT_LAB
                    if(escape)EscapeCheck(p,c,"candidate_unknown_enemy_route",new{enemy=t.thingIDNumber});
#endif
                    return false;
                }
                if(CombatExposureHelper.CanHitPawnAt(v,p,t.Position,c)!=false)
                {
#if LAYA_COMBAT_LAB
                    if(escape)EscapeCheck(p,c,"candidate_current_lane",new{enemy=t.thingIDNumber,enemy_x=t.Position.x,enemy_z=t.Position.z});
#endif
                    return false;
                }
                if(CombatExposureHelper.CanHitPawnAt(v,p,future,c)!=false)
                {
#if LAYA_COMBAT_LAB
                    if(escape)EscapeCheck(p,c,"candidate_future_lane",new{enemy=t.thingIDNumber,future_x=future.x,future_z=future.z});
#endif
                    return false;
                }
            }
            return true;
        }
        private static HashSet<IntVec3> Footprint(Pawn p,Area prior,Pawn[] threats,IEnumerable<IntVec3> required=null,bool refuge=false)
        {
            // Explicitly local/bounded; no map-wide or unseen shelter claim.
            var candidates=new HashSet<IntVec3>(GenRadial.RadialCellsAround(p.Position,7,true).Where(c=>Safe(p,c,prior,threats)));
            var cells=new HashSet<IntVec3>();if(!candidates.Contains(p.Position))return cells;
            var queue=new Queue<IntVec3>();queue.Enqueue(p.Position);cells.Add(p.Position);
            var parents=new Dictionary<IntVec3,IntVec3>();
            while(queue.Count>0)
            {
                var current=queue.Dequeue();
                foreach(var d in GenAdj.CardinalDirections)
                {var c=current+d;if(candidates.Contains(c) && cells.Add(c)){parents[c]=current;queue.Enqueue(c);}}
            }
            // A bounded emergency refuge is real checked ground, not a new
            // settlement. Requiring Home here would imprison a civilian in
            // an entirely exposed former treatment area. The prior human
            // restriction and all physical/current/future lane checks remain.
            if(refuge)return cells;
            var home=cells.Where(c=>p.Map.areaManager.Home[c]).ToArray();
            if(home.Length==0)return new HashSet<IntVec3>();
            var allowed=new HashSet<IntVec3>(home);var destinations=new List<IntVec3>(home);
            // Field tending may start just outside Home. Include ONLY its
            // actual cells and the safe connected bridge to existing Home;
            // outside cells do not become arbitrary extra work territory.
            destinations.AddRange(required ?? Enumerable.Empty<IntVec3>());
            foreach(var destination in destinations)
            {
                if(!cells.Contains(destination))return new HashSet<IntVec3>();
                var c=destination;allowed.Add(c);
                while(c!=p.Position){c=parents[c];allowed.Add(c);}
            }
            return allowed;
        }
        private static bool FreeAfterCare(Pawn p,CombatClinicalAreaRecord r)
            =>!r.MovementOverridden && !p.Dead && !p.Downed && !p.Drafted && !p.InMentalState
                && p.CurJob!=null && (!p.CurJob.playerForced || MedicalTendReviewHelper.OwnsCurrentReview(p))
                && !p.jobs.jobQueue.Any()
                && p.carryTracker?.CarriedThing==null && !CombatNativeHelper.HasCareJob(p)
                && !CareTriageHelper.QueuedCare(p) && !CaregiverRecoveryHelper.Protected(p)
                && p.CurJobDef!=JobDefOf.LayDown && p.CurJobDef!=JobDefOf.Ingest
                && !EnvironmentalAreaHelper.Managed(p) && (!r.PatientRole || BedsideDoctor(p)==null);
        private static bool EscapeAfterCare(Pawn p,CombatClinicalAreaRecord r,Area managed,Area prior,Pawn[] threats)
        {
            if(!FreeAfterCare(p,r) || threats.Length==0)return false;
            var original=p.CurJob;int id=original.loadID;
            var proposals=GenRadial.RadialCellsAround(p.Position,12,false)
                .Where(c=>Safe(p,c,prior,threats,true)
                    && !c.GetThingList(p.Map).OfType<Pawn>().Any())
                .OrderBy(c=>c.DistanceToSquared(p.Position));
            foreach(var cell in CombatControlHelper.ClinicalShelterPage(p,threats[0],proposals))
            {
                CombatPathBudgetHelper.Checkpoint("postclinical_shelter");
                using(var path=CombatPathBudgetHelper.Query(p,p.Position,cell,PathEndMode.OnCell))
                {
                    if(!CombatControlHelper.ClinicalShelterRoute(p,path,prior,cell))continue;
                    if(p.CurJob!=original || original.loadID!=id || !FreeAfterCare(p,r))return false;
                    bool created=managed==null;
                    if(created)
                    {
                        if(!p.Map.areaManager.TryMakeNewAllowed(out var allowed))return false;
                        allowed.SetLabel("Laya clinical escape "+p.thingIDNumber);managed=allowed;
                    }
                    var before=managed.ActiveCells.ToArray();
                    // Ordinary paths still obey the prior human restriction.
                    // Include only this checked escape corridor in our area.
                    managed.Clear();foreach(var c in path.NodesReversed)managed[c]=true;
                    var move=JobMaker.MakeJob(JobDefOf.Goto,cell);move.playerForced=true;
                    move.locomotionUrgency=LocomotionUrgency.Jog;
                    bool accepted;Issuing.Add(p);
                    try{accepted=p.jobs.TryTakeOrderedJob(move) && p.CurJob==move;}
                    finally{Issuing.Remove(p);}
                    if(!accepted)
                    {
                        if(created)managed.Delete();
                        else {managed.Clear();foreach(var c in before)managed[c]=true;r.MaskHash=Hash(before);}
                        return false;
                    }
                    if(created){r.AreaId=managed.ID;p.playerSettings.AreaRestrictionInPawnCurrentMap=managed;}
                    r.PendingCareRefuge=false;r.Refuge=true;r.ArrivalObserved=false;r.MaskHash=Hash(managed.ActiveCells);r.MoveJobId=move.loadID;
                    r.MoveStart=Find.TickManager.TicksGame;r.MoveGoal=cell;r.MoveLock=(int)CombatInterceptHelper.MovementLockTicks(p);
                    CombatNativeHelper.RememberCareRetreat(p,move);CombatControlHelper.BindClinicalEscapeCover(p);
                    Trace(p,"postclinical_checked_civilian_escape_accepted",path.NodesReversed.Count);
                    return true;
                }
            }
            Trace(p,"postclinical_no_checked_escape_current_job_kept");return false;
        }
        private static bool CollapseArrivedCorridor(Pawn p,CombatClinicalAreaRecord r,Area managed)
        {
            if(p.Position!=r.MoveGoal || !r.Refuge || r.Overridden || r.MovementOverridden
                || managed==null || p.playerSettings?.AreaRestrictionInPawnCurrentMap!=managed
                || Hash(managed.ActiveCells)!=r.MaskHash || CombatNativeHelper.HasClinicalCareJob(p)
                || CareTriageHelper.QueuedCare(p) || p.carryTracker?.CarriedThing!=null
                || p.CurJobDef==JobDefOf.Ingest || p.CurJobDef==JobDefOf.LayDown
                || p.CurJob?.playerForced==true && p.CurJob.loadID!=r.MoveJobId)return false;
            // The checked passage licensed this escape, not future wandering
            // back towards the enemy. Hold only its actually reached cell
            // until the existing <=90tick review grows a fresh safe connected
            // refuge or seeks another exit. No job/need/care is interrupted.
            managed.Clear();managed[p.Position]=true;r.MaskHash=Hash(managed.ActiveCells);
            return true;
        }
        public static void ReviewMovements(CombatClinicalAreaState state)
        {
            foreach(var r in state.Records.Where(r=>r.MoveJobId>=0).ToArray())
            {
                var map=Find.Maps.FirstOrDefault(m=>m.uniqueID==r.MapId);
                var p=map?.mapPawns.AllPawnsSpawned.FirstOrDefault(x=>x.thingIDNumber==r.PawnId);
                if(p==null)continue;
                if(p.Position==r.MoveGoal)
                {
                    var managed=map.areaManager.AllAreas.FirstOrDefault(a=>a.ID==r.AreaId);
                    if(CollapseArrivedCorridor(p,r,managed))Trace(p,"postclinical_arrival_corridor_closed_pending_safe_expansion",1);
                    r.ArrivalObserved=true;r.MoveJobId=-1;Trace(p,"postclinical_actual_shelter_arrival");continue;
                }
                if(!InFlight(p))
                {r.MoveJobId=-1;Trace(p,"postclinical_later_job_or_override_kept");continue;}
                bool pending=p.pather?.Moving!=true || p.pather.curPath?.Found!=true;
                if(pending && Find.TickManager.TicksGame-r.MoveStart<=r.MoveLock+Math.Max(90,p.TicksPerMoveCardinal*3))continue;
                using(var remaining=CombatPathBudgetHelper.Borrowed(p.pather.curPath))
                {
                    if(!pending && CombatControlHelper.ClinicalShelterRoute(p,remaining,Previous(map,r),r.MoveGoal,true))continue;
                }
                // Replace only this recorded civilian escape, never care,
                // a later queue, carrying, need work or a human instruction.
                if(!InFlight(p))continue;
                var wait=JobMaker.MakeJob(JobDefOf.Wait);wait.playerForced=true;
                wait.expiryInterval=90;wait.checkOverrideOnExpire=true;
                bool stopped;Issuing.Add(p);
                try{stopped=p.jobs.TryTakeOrderedJob(wait) && p.CurJob==wait;}
                finally{Issuing.Remove(p);}
                if(stopped){r.MoveJobId=-1;Trace(p,"postclinical_changed_route_or_stall_checked_stop");}
            }
        }
        public static void Review(CombatClinicalAreaState state)
        {
            int tick=Find.TickManager.TicksGame;
            foreach(var r in state.Records.OrderBy(r=>r.PatientRole).ToArray())
            {
                var map=Find.Maps.FirstOrDefault(m=>m.uniqueID==r.MapId);
                var p=map?.mapPawns.AllPawnsSpawned.FirstOrDefault(x=>x.thingIDNumber==r.PawnId);
                // A living carried/caravan physician may return. Do not delete
                // its area or invent a death merely from absence on this map.
                if(p==null && PawnHelper.FindPawnById(r.PawnId) is Pawn absent && !absent.Dead)continue;
                if(r.PendingCareRefuge)
                {ReviewPendingCareRefuge(state,r,p,map,tick);continue;}
                var managed=map?.areaManager.AllAreas.FirstOrDefault(a=>a.ID==r.AreaId);
                if(r.Overridden)
                {
                    if(map==null || p==null || p.Dead || !CombatControlHelper.ClinicalDefenseActive(map)
                        || CombatMedicalTransitionHelper.ThreatsClear(map) || tick>=r.Until)state.Records.Remove(r);
                    continue;
                }
                if(p!=null && !p.Dead && (p.playerSettings?.AreaRestrictionInPawnCurrentMap?.ID!=r.AreaId
                    || managed==null || Hash(managed.ActiveCells)!=r.MaskHash))
                {
                    // Keep an opt-out until this defense lease ends; otherwise
                    // the enrollment loop would immediately overwrite a later
                    // area assignment/paint edit with another "safe" area.
                    if(managed!=null && !map.mapPawns.AllPawnsSpawned.Any(x=>x.playerSettings?.AreaRestrictionInPawnCurrentMap==managed))managed.Delete();
                    r.Overridden=true;Trace(p,"later_area_override_clinical_reenrollment_blocked");continue;
                }
                if(p==null || p.Dead || CombatMedicalTransitionHelper.ThreatsClear(map) || tick>=r.Until)
                {Restore(state,r,p,map);continue;}
                if(r.PatientRole && (p.needs?.food!=null && p.needs.food.CurLevelPercentage<.25f
                    || p.needs?.rest!=null && p.needs.rest.CurLevelPercentage<.25f))
                {Restore(state,r,p,map);continue;}
                if(CombatControlHelper.ClinicalDefenseActive(map))r.Until=tick+1800;
                // Recheck against actual current/future firing geometry. A new
                // unsafe footprint is not permission to interrupt current care
                // or to describe the earlier area as a current safe shelter.
                var threats=map.mapPawns.AllPawnsSpawned.Where(t=>!t.Dead && !t.Downed && !t.Position.Fogged(map)
                    && CombatNativeHelper.IsPlayerThreat(t)).ToArray();
                var job=p.CurJob;
                if(CombatNativeHelper.HasClinicalCareJob(p) && CombatNativeHelper.CareTarget(p) is Pawn currentPatient
                    && currentPatient.IsColonistPlayerControlled)r.PatientId=currentPatient.thingIDNumber;
                var treating=r.PatientRole?BedsideDoctor(p):null;
                var required=CombatNativeHelper.HasClinicalCareJob(p)?new[]{job.targetA,job.targetB,job.targetC}.Where(t=>t.IsValid).Select(t=>t.Cell)
                    :treating!=null?new[]{p.Position,treating.Position}:Enumerable.Empty<IntVec3>();
                var cells=Footprint(p,Previous(map,r),threats,required,r.Refuge);
                if(cells.Count>=4 && (!CombatNativeHelper.HasClinicalCareJob(p)
                    || new[]{job.targetA,job.targetB,job.targetC}.Where(t=>t.IsValid).All(t=>cells.Contains(t.Cell))))
                {
                    managed.Clear();foreach(var c in cells)managed[c]=true;r.MaskHash=Hash(cells);
                }
                else if(!EscapeAfterCare(p,r,managed,Previous(map,r),threats))
                    Trace(p,"clinical_new_geometry_unresolved_current_job_kept");
            }
            foreach(var map in Find.Maps.Where(CombatControlHelper.ClinicalDefenseActive))
            {
                var threats=map.mapPawns.AllPawnsSpawned.Where(t=>!t.Dead && !t.Downed && !t.Position.Fogged(map)
                    && CombatNativeHelper.IsPlayerThreat(t)).ToArray();
                if(threats.Length==0 || map.listerBuildings.allBuildingsNonColonist.Any(CombatNativeHelper.ActiveStructure))continue;
                foreach(var p in map.mapPawns.FreeColonistsSpawned.Where(p=>!p.Dead && !p.Downed && !p.Drafted && !p.InMentalState
                    && p.playerSettings?.SupportsAllowedAreas==true && CombatNativeHelper.HasClinicalCareJob(p)
                    && CombatNativeHelper.CareTarget(p) is Pawn patient && patient.IsColonistPlayerControlled).Take(4))
                {
                    ObserveContinuation(state,p,CombatNativeHelper.CareTarget(p) as Pawn);
                    EnrollClinicalPatient(state,p,CombatNativeHelper.CareTarget(p) as Pawn,threats);
                    if(state.Records.Any(r=>r.PawnId==p.thingIDNumber && r.MapId==map.uniqueID))continue;
                    if(p.jobs.jobQueue.Any(q=>!MedicalTendReviewHelper.OwnsQueuedReview(p,q.job))
                        || p.carryTracker?.CarriedThing is Pawn || EnvironmentalAreaHelper.Managed(p))continue;
                    var prior=p.playerSettings.AreaRestrictionInPawnCurrentMap;var job=p.CurJob;
                    var cells=Footprint(p,prior,threats,new[]{job.targetA,job.targetB,job.targetC}.Where(t=>t.IsValid).Select(t=>t.Cell));
                    if(cells.Count<4 || new[]{job.targetA,job.targetB,job.targetC}.Where(t=>t.IsValid).Any(t=>!cells.Contains(t.Cell)))
                    {
                        if(!RecordPendingCareRefuge(state,p,job,prior,tick))
                            Trace(p,"no_checked_clinical_footprint_current_care_kept");
                        continue;
                    }
                    if(!map.areaManager.TryMakeNewAllowed(out var area))continue;
                    area.SetLabel("Laya clinical "+p.thingIDNumber);foreach(var c in cells)area[c]=true;
                    state.Records.Add(new CombatClinicalAreaRecord{PawnId=p.thingIDNumber,MapId=map.uniqueID,AreaId=area.ID,
                        PreviousAreaId=prior?.ID ?? -1,Until=tick+1800,MaskHash=Hash(cells),
                        PatientId=(CombatNativeHelper.CareTarget(p) as Pawn)?.thingIDNumber ?? -1});
                    p.playerSettings.AreaRestrictionInPawnCurrentMap=area;
                    if(p.CurJob!=job)throw new InvalidOperationException("Clinical area changed active treatment");
                    Trace(p,"clinical_footprint_registered_current_care_unchanged",cells.Count);
                }
            }
        }
    }
    public static partial class CombatControlHelper
    {
        internal static IEnumerable<IntVec3> ClinicalShelterPage(Pawn p,Pawn target,IEnumerable<IntVec3> cells)
            =>ReviewEscapeCells(p,target,"postclinical_shelter",cells,6);
        // Same finite 600-tick horizon for moving and holding. Unarmed doctors
        // have no fictional firing cycle. Native paths are detached observations.
        internal static bool ClinicalShelterRoute(Pawn p,CombatPathBudgetHelper.Observation path,Area prior,IntVec3 goal,bool continuing=false)
        {
            // Native TotalCost includes area-avoidance search penalties. The
            // temporary clinical area must not make its own checked exit
            // look like thousands of physical walking ticks.
            string rejection=!path.Found?"route_missing":path.NodesReversed.Count>32?"route_too_long":
                !CombatInterceptHelper.MovementSafe(p,path)?"route_movement_hazard":
                !CombatTacticsHelper.RetreatRouteSafe(p,path)?"route_contact_or_trap":
                path.NodesReversed.Any(c=>!CombatClinicalPerimeterHelper.Physical(p,c,prior))?"route_physical_or_prior_area":null;
            if(rejection!=null)
            {
#if LAYA_COMBAT_LAB
                CombatClinicalPerimeterHelper.EscapeCheck(p,goal,rejection,new{cost=path.Found?path.TotalCost:(float?)null,cells=path.NodesReversed.Count});
#endif
                return false;
            }
            float ticks=CombatInterceptHelper.MovementLockTicks(p),before=IncomingRangedExposure(p,p.Position,ticks),holding=before;
            float total=ticks*before,held=total,peak=before;var previous=p.Position;bool prefix=true;
            var cells=continuing?path.NodesReversed.Reverse().SkipWhile(c=>c==p.Position):path.NodesReversed.Reverse().Skip(1);
            foreach(var cell in cells)
            {
                CombatPathBudgetHelper.Checkpoint("postclinical_route_exposure");
                float step=continuing && previous==p.Position && p.pather.Moving && cell==p.pather.nextCell
                    ?Math.Max(1,p.pather.nextCellCostLeft):CombatInterceptHelper.PlannedJogStepTicks(p,previous,cell);ticks+=step;
                if(!CombatClinicalTravelMath.Within(ticks))
                {
#if LAYA_COMBAT_LAB
                    CombatClinicalPerimeterHelper.EscapeCheck(p,goal,"route_physical_duration_exceeded",new{ticks,search_cost=path.TotalCost});
#endif
                    return false;
                }
                float exposure=IncomingRangedExposure(p,cell,ticks),stationary=IncomingRangedExposure(p,p.Position,ticks);
                total+=step*(before+exposure)*.5f;held+=step*(holding+stationary)*.5f;
                prefix &= CombatDoctorTransitMath.Prefix(exposure,stationary,total,held,ticks);
                peak=Math.Max(peak,exposure);
                before=exposure;holding=stationary;previous=cell;
            }
            if(!prefix)
            {
#if LAYA_COMBAT_LAB
                CombatClinicalPerimeterHelper.EscapeCheck(p,goal,"route_worse_prefix",new{ticks,total,held});
#endif
                return false;
            }
            float terminal=DoctorProjectedExposure(p,goal,600),holdingTerminal=DoctorProjectedExposure(p,p.Position,600);
            bool accepted=CombatCoverTurnMath.ProtectedArrivalImproves(total,held,terminal,holdingTerminal,ticks,Math.Max(30,600-ticks))
                || continuing && CombatDoctorReserveMath.UnexposedRoute(peak,terminal);
#if LAYA_COMBAT_LAB
            CombatClinicalPerimeterHelper.EscapeCheck(p,goal,accepted?"route_proved":terminal>.1f?"route_terminal_exposed":"route_no_equal_horizon_gain",new{ticks,total,held,terminal,holdingTerminal});
#endif
            return accepted;
        }
    }
    public static class CombatClinicalTravelMath
    {
        public static bool Within(float physicalTicks)=>physicalTicks>=0 && physicalTicks<=480
            && !float.IsNaN(physicalTicks) && !float.IsInfinity(physicalTicks);
    }
}
