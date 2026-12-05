using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatFallbackMath
    {
        private static bool Known(float x)=>x>=0 && !float.IsNaN(x) && !float.IsInfinity(x);
        public static bool LeaveFormation(bool critical,bool immediate,float before,float after)
            =>critical || immediate || !(before>=0) || !(after>=0) || float.IsInfinity(before)
                || float.IsInfinity(after) || after<=before+1;
        public static bool Protected(float exposure)=>exposure>=0 && !float.IsInfinity(exposure) && exposure<=.1f;
        public static float FutureShotHorizon(float travel,float locked,float aim,float burst,float flight)
            =>Known(travel) && Known(locked) && Known(aim) && Known(burst) && Known(flight)
                && travel+locked+aim+burst+flight+30<=600
                ?travel+locked+aim+burst+flight+30:float.PositiveInfinity;
        public static bool CoverObserved(int created,int shot,int now,float cycle)
            =>shot>=created && now>=shot && Known(cycle) && now-shot<=cycle+60;
        public static bool ArrivalMargin(float contactAfter,float first,float burst,bool realCover)
            =>Known(contactAfter) && Known(first) && Known(burst)
                && contactAfter>first+burst+(realCover?60:120);
        public static bool MoveSlot(int moving,int stationary,bool meleeOnly)
            =>moving==0 || meleeOnly && moving==1 && stationary>=2;
        public static bool OptionalOwner(bool live,bool capable,bool owned,bool meleeOnly,bool abduction)
            =>live && capable && owned && meleeOnly && !abduction;
        public static bool GroupFirst(bool safe,float contact)
            =>safe && Known(contact) && contact>120;
        public static bool PendingCover(bool owned,bool safe,bool sameThreat,int now,int until)
            =>owned && safe && sameThreat && now<until;
        public static bool FutureClinicalOrigin(bool physicianMoving,bool routeChecked,bool exactOwnedMove)
            =>physicianMoving && routeChecked || exactOwnedMove;
        public static bool Access(float cost,float available,bool routeSafe)
            =>Known(cost) && Known(available) && routeSafe && cost<=180 && cost+600<available;
        public static float BoundDistance(float cycle,float speed)
            =>Known(cycle) && Known(speed) && cycle>0 && speed>0?Math.Min(4f,cycle*speed/180f):0;
        public static bool WaitForMovingPeers(bool healthy,bool moving,bool useful,float contact,float cycle)
            =>healthy && moving && useful && Known(contact) && Known(cycle) && contact>cycle+90f;
        public static bool RenewCompleted(bool meleeOnly,bool moving,bool reached,bool fired,int age,float contact,float cycle,float escape)
            =>meleeOnly && !moving && reached && fired && age>=30
                && Known(contact) && Known(cycle) && Known(escape) && cycle>0
                && contact<=cycle+escape+90f;
        public static bool RenewUnprotectedArrival(bool meleeOnly,bool moving,bool reached,bool selectedAttack,
            bool protectsFirstShot,int age,float contact,float cycle,float escape)
            =>selectedAttack && !protectsFirstShot
                && RenewCompleted(meleeOnly,moving,reached,true,age,contact,cycle,escape);
        public static bool RenewalSeparation(float before,float after)
            =>Known(before) && Known(after) && after>=before+1f;
        public static bool FormationAuthority(bool meleeOnly,int committedBounds)
            =>meleeOnly || committedBounds>0;
    }

    public static partial class CombatControlHelper
    {
        private sealed class FallbackCohort
        {
            // A tactical reference is required; a free combat physician is not.
            // Neither field grants ownership of a manual or clinical job.
            public Pawn Leader,Doctor; public IntVec3 Origin,Anchor;
            public int Created,Until,NextReview,NextRenew; public int[] Members;
            public Pawn PendingMover,PendingGun,PendingEnemy;public int PendingUntil;
            public Pawn PreparedMover,PreparedGun,PreparedEnemy;public int PreparedUntil;
            public Pawn WakeMover,WakeGun,WakeEnemy;public int WakeShot=-1;
            public PreparedCohortDeparture Departure;
            public readonly HashSet<Pawn> DepartureWaited=new HashSet<Pawn>();
            public readonly HashSet<Pawn> Staged=new HashSet<Pawn>();
            // Physical completed departures in this formation epoch. A
            // reopened bound must not erase who is still on the original line.
            // This is review priority only, never native job/cover authority.
            public readonly HashSet<Pawn> Departed=new HashSet<Pawn>();
            public readonly HashSet<Pawn> Renewed=new HashSet<Pawn>();
            public readonly Dictionary<Pawn,IntVec3> Posts=new Dictionary<Pawn,IntVec3>();
            public readonly Dictionary<Pawn,int> LastMemberReview=new Dictionary<Pawn,int>();
            public readonly Dictionary<Pawn,IntVec3> Offsets=new Dictionary<Pawn,IntVec3>();
        }
        private sealed class FallbackMove
        {public CombatJobStamp Job;public IntVec3 Goal;public int Until,Arrived=-1;public bool PhysicianRejoin,SupportRejoin,FromCohort;public float AcceptedRangedPeak=float.NaN;}
        private static readonly Dictionary<Map,FallbackCohort> FallbackCohorts=new Dictionary<Map,FallbackCohort>();
        private static readonly Dictionary<Pawn,FallbackMove> FallbackMoves=new Dictionary<Pawn,FallbackMove>();
        private static void ReopenCompletedCohortBound(FallbackCohort cohort,Pawn pawn)
        {
            // The caller has an actual arrived bound whose first volley has
            // fired or no longer has its existing safety protection. Rearm only this
            // actor's next finite preparation; preserve first-line priority,
            // other actors' holds and all real native jobs/cover receipts.
            cohort.Renewed.Add(pawn);cohort.DepartureWaited.Remove(pawn);
            if(cohort.Departure?.Mover==pawn)cohort.Departure=null;
            cohort.Staged.Remove(pawn);
            cohort.Posts.Remove(pawn);
            FallbackMoves.Remove(pawn);
            cohort.LastMemberReview.Remove(pawn);
        }
        private static int CohortMovingCount(Plan[] plans)
            =>plans.Count(p=>CohortInTransit(p) || DoctorBoundInTransit(p)
                || p.Pawn.CurJobDef==JobDefOf.Goto && CombatOrderHelper.Owned(p.Pawn,p.Pawn.CurJob));
        private static IntVec3 CohortFormationPost(FallbackCohort cohort,Pawn pawn)
            =>cohort.Anchor+(cohort.Offsets.TryGetValue(pawn,out var offset)?offset:IntVec3.Zero);
#if LAYA_COMBAT_LAB
        private static readonly List<object> FallbackProofs=new List<object>();
        private static readonly Dictionary<string,int> FallbackReasons=new Dictionary<string,int>();
        private static readonly List<object> FallbackReviews=new List<object>();
        private static readonly List<object> MemberReceipts=new List<object>();
        private static readonly Dictionary<Map,int> LastMemberReceipt=new Dictionary<Map,int>();
        private static object FallbackDiagnostics()=>new{proofs=FallbackProofs.ToArray(),reasons=new Dictionary<string,int>(FallbackReasons),reviews=FallbackReviews.ToArray(),
            current_roles=FallbackCohorts.Select(kv=>new{map=kv.Key.uniqueID,tactical_reference=kv.Value.Leader?.thingIDNumber,
                physician=kv.Value.Doctor?.thingIDNumber,members=kv.Value.Members.ToArray(),
                clinical_access=kv.Value.Doctor==null?"unavailable_no_free_combat_physician":"not_proven_until_per_move_route_check"}).ToArray(),
            member_receipts=MemberReceipts.ToArray(),group_options=GroupOptionDiagnostics(),
            meaning="Native route/cover/access checks at acceptance, not arrival, treatment or battle victory"};
#endif

        [System.Diagnostics.Conditional("LAYA_COMBAT_LAB")]
        private static void RecordCohortReceipts(FallbackCohort cohort,Plan[] plans)
        {
#if LAYA_COMBAT_LAB
            int tick=Find.TickManager.TicksGame;var map=plans[0].Pawn.Map;
            if(MemberReceipts.Count>=96 || tick-cohort.Created>1200
                || LastMemberReceipt.TryGetValue(map,out var last) && tick-last<60)return;
            LastMemberReceipt[map]=tick;
            foreach(var plan in plans.Take(4))
            {
                var p=plan.Pawn;bool hasPost=cohort.Posts.TryGetValue(p,out var post);
                FallbackMoves.TryGetValue(p,out var done);
                MemberReceipts.Add(new{tick,pawn=p.thingIDNumber,staged=cohort.Staged.Contains(p),
                    x=p.Position.x,z=p.Position.z,has_post=hasPost,post_x=hasPost?(int?)post.x:null,post_z=hasPost?(int?)post.z:null,
                    job=p.CurJobDef?.defName,current_id=p.CurJob?.loadID,selected_id=plan.OwnedJob?.loadID,
                    withdrawal_id=plan.RangedWithdrawal?.Value?.loadID,receipt_id=done?.Job.Value?.loadID,
                    arrived=done?.Arrived,until=done?.Until,native_moving=p.pather.Moving,native_path_found=p.pather.curPath?.Found,
                    queued=p.jobs.jobQueue.Select(q=>new{id=q.job.loadID,def=q.job.def.defName,owned=CombatOrderHelper.Owned(p,q.job)}).ToArray()});
            }
#endif
        }

        [System.Diagnostics.Conditional("LAYA_COMBAT_LAB")]
        private static void CohortTrace(string reason,Pawn pawn=null,Pawn enemy=null,IntVec3? cell=null,float? exposure=null,float? horizon=null)
        {
#if LAYA_COMBAT_LAB
            if(pawn!=null)GroupOptionEvent(reason,pawn,enemy,cell,exposure:exposure);
            FallbackReasons[reason]=FallbackReasons.TryGetValue(reason,out var n)?n+1:1;
            if(FallbackReviews.Count<320)FallbackReviews.Add(new{tick=Find.TickManager.TicksGame,reason,
                pawn=pawn?.thingIDNumber,enemy=enemy?.thingIDNumber,x=cell?.x,z=cell?.z,
                job=pawn?.CurJobDef?.defName,job_id=pawn?.CurJob?.loadID,
                actor_x=pawn?.Position.x,actor_z=pawn?.Position.z,
                exposure_known=exposure.HasValue && !float.IsNaN(exposure.Value) && !float.IsInfinity(exposure.Value),
                exposure=exposure.HasValue && !float.IsNaN(exposure.Value) && !float.IsInfinity(exposure.Value)?exposure:null,
                horizon});
#endif
        }
        private static bool CohortOwned(Pawn p)=>Eligible(p) && !CaregiverRecoveryHelper.Protected(p)
            && !p.jobs.jobQueue.Any(q=>!CombatOrderHelper.Owned(p,q.job))
            && (CombatOrderHelper.Owned(p,p.CurJob)
                || p.CurJobDef==JobDefOf.Wait_Combat && !p.CurJob.playerForced);
        private static bool CohortCell(Pawn p,IntVec3 c)=>c.InBounds(p.Map) && c.Standable(p.Map)
            && !c.Fogged(p.Map) && !c.ContainsStaticFire(p.Map)
            && p.Map.gasGrid.DensityAt(c,GasType.ToxGas)==0
            && p.Map.gasGrid.DensityAt(c,GasType.DeadlifeDust)==0
            && !c.GetThingList(p.Map).Any(t=>t is Building_Trap || t is Pawn other && other!=p);
        private static bool CohortShelterEdge(Pawn p,IntVec3 cell)
            =>GenAdj.CardinalDirections.Any(d=>(cell+d).InBounds(p.Map)
                && (cell+d).GetEdifice(p.Map) is Building cover && cover.def.Fillage!=FillCategory.None);

        // Cheap directional ranking only: a wall BEHIND a candidate does not
        // shelter it from an enemy in front. This native cover read grants no
        // hit, route, future exposure or medical-access authority.
        private static float CohortShelterHint(Pawn p,IntVec3 cell)
        {
            float uncovered=0;
            foreach(var enemy in p.Map.mapPawns.AllPawnsSpawned.Where(t=>Threat(t)
                && t.equipment?.Primary?.def.IsRangedWeapon==true))
            {
                float block=CoverUtility.CalculateOverallBlockChance(new LocalTargetInfo(cell),enemy.Position,p.Map);
                if(float.IsNaN(block) || float.IsInfinity(block) || block<0 || block>1)return float.PositiveInfinity;
                uncovered+=1-block;
            }
            return uncovered;
        }

        private static IOrderedEnumerable<IntVec3> RankCohortCells(IEnumerable<IntVec3> cells,Pawn pawn,
            FallbackCohort cohort,bool meleeOnly,bool firingRejoin)
        {
            bool tail=meleeOnly && !firingRejoin && (cohort.Renewed.Contains(pawn)
                || cohort.Departed.Count>0 && !cohort.Departed.Contains(pawn));
            var post=CohortFormationPost(cohort,pawn);
            return cells.Where(c=>!tail || c.DistanceToSquared(post)<pawn.Position.DistanceToSquared(post))
                // A real building edge is a search hint. The unchanged future
                // endpoint, route, clinical corridor and FF gates decide safety.
                .OrderBy(c=>!meleeOnly && !firingRejoin && CohortShelterEdge(pawn,c)?0:1)
                .ThenBy(c=>!meleeOnly && !firingRejoin?CohortShelterHint(pawn,c):0)
                // Once peers have arrived, first try the smallest progressing
                // step for a gun still on the original line. A distant final
                // post must not spend its remaining shot/contact window.
                .ThenBy(c=>tail?c.DistanceToSquared(pawn.Position):firingRejoin || !meleeOnly
                    ?c.DistanceToSquared(pawn.Position)+c.DistanceToSquared(cohort.Anchor)*.05f
                    :c.DistanceToSquared(post)+c.DistanceToSquared(pawn.Position)*1.5f)
                .ThenBy(c=>tail?c.DistanceToSquared(post):0);
        }
        private static bool CohortLive(Pawn p,out FallbackCohort c)
        {
            if(!FallbackCohorts.TryGetValue(p.Map,out c) || !c.Members.Contains(p.thingIDNumber)
                || Find.TickManager.TicksGame>c.Until || !CohortOwned(p))return false;
            return c.Leader!=null && CohortOwned(c.Leader) && c.Leader.Map==p.Map
                && !p.Map.mapPawns.AllPawnsSpawned.Any(t=>Threat(t) && CombatNativeHelper.AbductionThreat(t));
        }
        private static bool CohortInTransit(Plan plan)
            =>CohortLive(plan.Pawn,out _) && FallbackMoves.TryGetValue(plan.Pawn,out var move)
                && Find.TickManager.TicksGame<=move.Until && move.Job.Value==plan.Pawn.CurJob
                && plan.OwnedJob==plan.Pawn.CurJob && plan.Pawn.CurJobDef==JobDefOf.Goto
                && plan.Pawn.CurJob.targetA.Cell==move.Goal;
        private static bool MeleeCohort(Map map,List<Pawn> threats)
            =>FallbackCohorts.TryGetValue(map,out var c) && threats.Count>0
                && CombatFallbackMath.OptionalOwner(Find.TickManager.TicksGame<=c.Until,
                    c.Leader!=null && Eligible(c.Leader) && c.Leader.Map==map,
                    c.Leader!=null && CohortOwned(c.Leader),threats.All(MeleeThreat),threats.Any(CombatNativeHelper.AbductionThreat));
        private static bool PrioritizeMeleeCohort()
        {
            var groups=Plans.Values.Where(Valid).GroupBy(p=>p.Pawn.Map).ToArray();
            return groups.Length>0 && groups.All(group=>{
                var threats=group.Key.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
                return group.Count()>=2 && threats.Count>0 && threats.All(MeleeThreat)
                    && !threats.Any(CombatNativeHelper.AbductionThreat)
                    && group.All(p=>CombatFallbackMath.GroupFirst(!TeamImmediateDanger(p.Pawn) && !CriticalRangedInjury(p.Pawn)
                        && !MedicalFunctionWarning(p.Pawn),EarliestContact(p.Pawn,threats)));
            });
        }
        private static bool KeepCheckedCohortCover(Plan plan,List<Pawn> threats)
        {
            var p=plan.Pawn;
            if(!MeleeCohort(p.Map,threats) || !CoverTransfers.TryGetValue(p,out var cover)
                || Find.TickManager.TicksGame>cover.Until || !Plans.TryGetValue(cover.Mover.thingIDNumber,out var moving) || !CohortInTransit(moving)
                || AimTarget(p)!=cover.Enemy || !CombatOrderHelper.Owned(p,p.CurJob)
                || TeamImmediateDanger(p) || CriticalRangedInjury(p) || MedicalFunctionWarning(p)
                || !CoverGunWindow(p,cover.Enemy,threats) || !TeamCoverReady(p,cover.Enemy,threats))return false;
            CohortTrace("checked_cohort_cover_kept_during_transit",p,cover.Enemy);return true;
        }
        private static bool PendingCohort(FallbackCohort c)
        {
            var p=c.PendingMover;var gun=c.PendingGun;var enemy=c.PendingEnemy;
            if(p==null || gun==null || enemy==null || p.Map==null || gun.Map!=p.Map)return false;
            var threats=p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            bool owned=CohortLive(p,out var live) && live==c && CohortOwned(gun)
                && Plans.TryGetValue(gun.thingIDNumber,out var gp) && CohortStationary(gp,threats)
                && !c.Staged.Contains(p) && p.CurJobDef!=JobDefOf.Goto && p.CurJobDef!=JobDefOf.AttackMelee;
            if(!CombatFallbackMath.PendingCover(owned,!TeamImmediateDanger(p) && !TeamImmediateDanger(gun)
                && !MedicalFunctionWarning(gun),Threat(enemy),Find.TickManager.TicksGame,c.PendingUntil))return false;
            return threats.Any() && CohortGunFreeFor(gun,p,enemy)
                && CohortCoverWindow(gun,enemy,threats);
        }
        private static bool CohortStationary(Plan p,List<Pawn> threats)
            =>threats.All(MeleeThreat)?OwnStationaryGun(p):DoctorReserveStationary(p);
        private static bool CohortCompatible(string tactic,bool meleeOnly,bool enrolled)
            =>DefensivePlan(tactic) || meleeOnly && enrolled && RangedPlans.Contains(tactic) && tactic!="intercept_kidnapper"
                || !meleeOnly && new[]{"kite","backstep_fire","spread_out"}.Contains(tactic);
        private static bool CohortGunFreeFor(Pawn gun,Pawn mover,Pawn enemy)
        {
            RestoreSharedPatientCover(gun);
            if(FallbackCohorts.TryGetValue(gun.Map,out var reserved)
                && !SecondaryCohortFreeFor(reserved,gun,mover,enemy))return false;
            // Preparation must obey the same real-cover lease that Take will
            // protect. Otherwise we wait for a second target's projectile from
            // a gun that is correctly forbidden to abandon the first mover.
            // Even the same enemy cannot overwrite another in-flight mover.
            // A stationary patient's exact lease may be retained as a child
            // while this gun keeps that enemy for a fully checked support move.
            if(!CoverTransfers.TryGetValue(gun,out var held)
                || !ActiveCoverTransfer(gun,held) && !KeepTransferredCover(gun,null))return true;
            return held.Mover==mover && held.Enemy==enemy
                || held.PatientCover?.Mover==mover && held.Enemy==enemy
                || CanShareStaticPatientCover(gun,mover,enemy,held);
        }
        private static Pawn CohortCoverTarget(Pawn p)
        {
            if(!FallbackCohorts.TryGetValue(p.Map,out var c))return null;
            if(c.PendingGun==p && PendingCohort(c))return c.PendingEnemy;
            return c.PreparedGun==p && SecondaryCohortValid(c)?c.PreparedEnemy:null;
        }
        private static bool KeepCohortCover(Pawn p,Pawn next=null)
        {
            var target=CohortCoverTarget(p);
            if(target==null || next==target || !CombatOrderHelper.Owned(p,p.CurJob))return false;
            // Preserve only a finite autonomous covering target, never a
            // foreign/manual/clinical action or an unsafe/current contact.
            CohortTrace("pending_cover_target_kept",p,target);return true;
        }
        private static bool KeepCohortIntent(Pawn p,string tactic,IntVec3? next=null)
        {
            if(!CohortLive(p,out var cohort) || TeamImmediateDanger(p))return false;
            bool enrolledMelee=cohort.Members.Contains(p.thingIDNumber) && RangedPlans.Contains(tactic)
                && tactic!="intercept_kidnapper" && MeleeCohort(p.Map,p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList());
            var threats=p.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
            if(!CohortCompatible(tactic,threats.All(MeleeThreat),enrolledMelee))return false;
            // Selecting a rally is not an accepted formation transaction. A
            // ranged cohort with ZERO admitted bounds used to prevent ordinary
            // checked firing/escape positions while never moving anyone itself.
            // Independent medical intent, exact moves and cover leases retain
            // their own authority even when this optional proposal has none.
            int committed=cohort.Posts.Count(kv=>FallbackMoves.TryGetValue(kv.Key,out var move)
                && move.FromCohort && (move.Job.Value!=null && kv.Key.CurJob==move.Job.Value
                    || kv.Key.Position==move.Goal && cohort.Staged.Contains(kv.Key)));
            if(!CombatFallbackMath.FormationAuthority(threats.All(MeleeThreat),committed))return false;
            if(Plans.TryGetValue(p.thingIDNumber,out var plan) && CohortInTransit(plan))return true;
            if(!cohort.Posts.TryGetValue(p,out var post) || p.Position!=post)
            {
                if(!next.HasValue)return false;
                bool release=CombatFallbackMath.LeaveFormation(CriticalRangedInjury(p) || MedicalFunctionWarning(p),
                    TeamImmediateDanger(p),p.Position.DistanceTo(CohortFormationPost(cohort,p)),next.Value.DistanceTo(CohortFormationPost(cohort,p)));
                if(!release)TeamEvent("cohort_optional_departure_refused",p);
                return !release;
            }
            if(!CombatFallbackMath.Protected(IncomingRangedExposure(p,post,TeamCycle(p))))return false;
            var close=p.Map.mapPawns.AllPawnsSpawned.Where(t=>Threat(t) && MeleeThreat(t));
            if(close.Any(t=>CombatInterceptHelper.ContactTicks(t,p)<=TeamCycle(p)+90))return false;
            if(!threats.Any(t=>CombatInterceptHelper.CanShootNow(p,t)) && !KeepCohortCover(p))
            {
                if(!next.HasValue)return false;
                var v=p.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
                bool local=next.Value.InHorDistOf(CohortFormationPost(cohort,p),4f)
                    && CombatFallbackMath.Protected(IncomingRangedExposure(p,next.Value,TeamCycle(p)))
                    && threats.Any(t=>v.CanHitTargetFrom(next.Value,t)
                        && CombatInterceptHelper.FriendlyLaneClear(p,t,next.Value));
                return !local;
            }
            return !next.HasValue || next.Value!=post;
        }

        // This proof concerns the real prospective physician route, not radius
        // or a role label. It owns no pooled path after Query returns.
        private static bool CohortAccess(FallbackCohort c,Pawn member,IntVec3 post,float arrival,out float maximumCost)
        {
            maximumCost=0;
            var doctor=c.Doctor;
            // No available selected physician is a real limitation, not a veto
            // on every ordinary group withdrawal. The actor/cover/path/arrival
            // checks still apply. Do not manufacture a clinical route, provider
            // or treatment success from the tactical reference pawn.
            if(doctor==null)
            {CohortTrace("no_free_combat_physician_access_unavailable",member);return true;}
            if(!NativeDoctor(doctor) || !CohortOwned(doctor))return false;
            // Only this physician's fully checked proposed route licenses its
            // prospective origin. Other members use the physician's REAL cell.
            // A stale assigned post, manual move or clinical job cannot stand
            // in for a destination the physician has never reached.
            var from=CombatFallbackMath.FutureClinicalOrigin(member==doctor,true,false)?post:doctor.Position;
            var patients=member.Map.mapPawns.FreeColonistsSpawned.Where(p=>!p.Dead && p.Downed
                && p.Position.InHorDistOf(c.Origin,20)).ToArray();
            var destinations=patients.Length==0?new[]{post}:patients.Select(p=>p.Position).ToArray();
            foreach(var destination in destinations)
                using(var path=CombatPathBudgetHelper.Query(doctor,from,destination,PathEndMode.Touch))
                {
                    float deadline=patients.Length==0?10000:patients.Select(p=>CareTriageHelper.BleedoutTicks(p) ?? 0).Min();
                    // A healthy shooter's prospective corridor is not already
                    // an active treatment job. Real patients retain the full
                    // protected native clinical route and deadline requirement.
                    bool clinical=patients.Length>0 || !member.Map.mapPawns.AllPawnsSpawned.Any(t=>Threat(t)
                        && t.equipment?.Primary?.def.IsRangedWeapon==true);
                    bool safe=path.Found && CombatInterceptHelper.MovementSafe(doctor,path)
                        && path.NodesReversed.All(cell=>clinical
                            ?CombatFallbackMath.Protected(IncomingRangedExposure(doctor,cell,Math.Min(600,arrival+TeamCycle(doctor))))
                            :CombatPhysicianLineMath.Terminal(IncomingRangedExposure(doctor,cell,Math.Min(600,arrival+TeamCycle(doctor))),member==doctor));
                    if(!CombatFallbackMath.Access(path.TotalCost,deadline,safe)){CohortTrace("clinical_access_rejected",member,null,destination);return false;}
                    maximumCost=Math.Max(maximumCost,path.TotalCost);
                }
            return true;
        }

        private static FallbackCohort NewCohort(Plan[] plans,List<Pawn> threats,bool renewingMelee=false)
        {
            if(plans.Length<2 || threats.Count==0)return null;
            var map=plans[0].Pawn.Map;var doctor=ReservedDoctor(map);
            if(doctor!=null && (!plans.Any(p=>p.Pawn==doctor) || !CohortOwned(doctor)))doctor=null;
            var leader=doctor ?? plans.OrderBy(p=>IncomingRangedExposure(p.Pawn,p.Pawn.Position))
                .ThenByDescending(p=>Speed(p.Pawn)).ThenBy(p=>p.Pawn.thingIDNumber).First().Pawn;
            // The tactical rally is relative to the CURRENT combat group. Beds
            // remain a clinical destination, not an instruction to put short
            // ranged guns behind an opaque room before they can fire again.
            bool meleeOnly=threats.All(MeleeThreat);
            IntVec3 medicalPost=IntVec3.Invalid;
            bool sharedPost=doctor!=null && !meleeOnly && TryDoctorBoundAnchor(doctor,out medicalPost);
            var front=sharedPost?plans.Where(p=>p.Pawn!=doctor).ToArray():plans;
            var combatPositions=front.Select(p=>p.Pawn.Position).ToArray();
            var origin=new IntVec3((int)combatPositions.Average(c=>c.x),0,(int)combatPositions.Average(c=>c.z));
            var patients=map.mapPawns.FreeColonistsSpawned.Where(p=>p.Downed && !p.Dead && p.Position.InHorDistOf(origin,20)).ToArray();
            if(patients.Any())origin=patients.OrderBy(p=>CareTriageHelper.BleedoutTicks(p) ?? 0).First().Position;
            float dx=origin.x-(float)threats.Average(t=>t.Position.x),dz=origin.z-(float)threats.Average(t=>t.Position.z);
            float length=(float)Math.Sqrt(dx*dx+dz*dz);if(length<1)return null;
            // One bound is at most one third of the shortest loaded firing
            // cycle, capped by the local neighborhood. The old six-cell rear
            // put the first SMG out of fire for189ticks before others moved.
            float bound=plans.Min(p=>CombatFallbackMath.BoundDistance(TeamCycle(p.Pawn),Speed(p.Pawn)));
            if(bound<=0)return null;
            var rear=new IntVec3(origin.x+(int)Math.Round(dx/length*bound),0,origin.z+(int)Math.Round(dz/length*bound));
            // Rank physical positions only; each route, endpoint, covering gun
            // and clinical corridor is independently rechecked before issuing.
            // A short melee bound and a rear firing edge are different search
            // spaces. The old ranged disc inspected only open ground around
            // the front row; each rejected exposed point excluded the entire
            // group. The finite cursor now also reaches existing shelter edges.
            // Admission still requires the same forecast, future shot, route,
            // actual covering projectile and physician-access proof.
            var anchors=GenRadial.RadialCellsAround(rear,meleeOnly?4:12,true).Where(c=>CohortCell(leader,c)
                && c.DistanceTo(origin)<=(meleeOnly?12:18) && plans.All(p=>c.DistanceTo(p.Anchor)<=26))
                .OrderBy(c=>!meleeOnly && CohortShelterEdge(leader,c)?0:1).ThenBy(c=>c.DistanceToSquared(rear));
            foreach(var cell in meleeOnly?anchors.Take(6):ReviewEscapeCells(leader,threats.First(),"ranged_cohort_anchor",anchors,8))
            {
                CombatPathBudgetHelper.Checkpoint("cohort_anchor");
                float exposure=IncomingRangedExposure(leader,cell,Math.Min(600,TeamCycle(leader)*2+240));
                if(meleeOnly?!CombatFallbackMath.Protected(exposure):!CombatPhysicianLineMath.Terminal(exposure,false))
                {
#if LAYA_COMBAT_LAB
                    GroupOptionEvent("anchor_exposure",leader,cell:cell,exposure:exposure);
#endif
                    continue;
                }
                if(threats.Where(MeleeThreat).Any(t=>cell.DistanceTo(t.Position)<12)
                    && !(renewingMelee && meleeOnly && RenewalFormationSeparates(plans,threats,origin,cell)))
                {
#if LAYA_COMBAT_LAB
                    GroupOptionEvent("anchor_close_contact",leader,cell:cell);
#endif
                    continue;
                }
                if(!meleeOnly && !CohortAnchorHasShot(plans,cell,threats))
                {
#if LAYA_COMBAT_LAB
                    GroupOptionEvent("anchor_no_future_shot",leader,cell:cell);
#endif
                    continue;
                }
                var cohort=new FallbackCohort{Leader=leader,Doctor=doctor,Origin=origin,Anchor=cell,Created=Find.TickManager.TicksGame,
                    Until=Find.TickManager.TicksGame+1800,Members=plans.Select(p=>p.Pawn.thingIDNumber).ToArray()};
                // Translate the actual line instead of funneling four
                // independently pursued guns into one three-cell rally disc.
                // Native path, future-shot/FF and clinical checks remain below.
                CaptureCohortOffsets(cohort,plans,origin);
                if(sharedPost && !patients.Any())cohort.Posts[doctor]=medicalPost;
                TeamEvent(doctor==null?"cohort_tactical_anchor_without_combat_physician":"cohort_clinical_anchor_selected",leader);return cohort;
            }
            return null;
        }

        // A cell not yet reached need not shoot the target's OLD location.
        // Actual covering fire still uses CanShootNow and a real projectile.
        // This candidate's follow-up needs only the loaded native future Pawn
        // geometry at the measured move/aim/burst/flight horizon.
        private static bool CohortCurrentPostLane(Pawn p,Pawn enemy,IntVec3 cell)
        {
            var v=p?.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            return v!=null && enemy!=null && Threat(enemy)
                && CombatExposureHelper.CanHitPawnAt(v,enemy,cell,enemy.Position)==true
                && CombatInterceptHelper.FutureFriendlyLaneClear(p,enemy,cell,enemy.Position,"cohort_current_firing_post");
        }

        private static Pawn CohortArrivalShot(Pawn p,IntVec3 cell,float travel,List<Pawn> threats,float? movementLock=null,
            bool requireCurrent=false,Pawn protectedPeer=null)
        {
            var v=p.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
            float locked=movementLock ?? CombatInterceptHelper.MovementLockTicks(p);
            float aim=v.verbProps.warmupTime*60*p.GetStatValue(StatDefOf.AimingDelayFactor);
            float burst=Math.Max(0,v.verbProps.burstShotCount-1)*v.verbProps.ticksBetweenBurstShots;
            float baseHorizon=CombatFallbackMath.FutureShotHorizon(travel,locked,aim,burst,0);
            if(float.IsInfinity(baseHorizon))return null;
            // Return the cover to the gun which stayed behind. Pure melee
            // pressure scores tie; roster order must not focus every returning
            // gun on the first enemy while its covering peer is pursued.
            foreach(var t in threats.OrderByDescending(t=>protectedPeer!=null && ObservedVictim(t)==protectedPeer)
                .ThenByDescending(t=>ObservedRangedPressure(t,new[]{p})))
            {
                CombatPathBudgetHelper.Checkpoint("cohort_future_shot");
                // Couple both proofs to the RETURN target selected here. A
                // general firing post need not shoot the covering gun's enemy,
                // but current enemy A cannot license a future-only enemy B.
                if(requireCurrent && !CohortCurrentPostLane(p,t,cell))continue;
                if(!CombatInterceptHelper.TryObservedFuturePosition(t,baseHorizon,out var future))continue;
                float flight=CombatInterceptMath.NativeFlightTicks(cell.DistanceTo(future),
                    v.verbProps.defaultProjectile?.projectile?.SpeedTilesPerTick ?? 0);
                float horizon=CombatFallbackMath.FutureShotHorizon(travel,locked,aim,burst,flight);
                if(float.IsInfinity(horizon) || !CombatInterceptHelper.TryObservedFuturePosition(t,horizon,out future))continue;
                if(CombatExposureHelper.CanHitPawnAt(v,t,cell,future)==true
                    && CombatInterceptHelper.FutureFriendlyLaneClear(p,t,cell,future,"cohort_arrival_shot"))return t;
            }
            return null;
        }

        private static bool CohortReadyMeleeMover(Plan plan,List<Pawn> threats)
            =>!threats.All(MeleeThreat) || CriticalRangedInjury(plan.Pawn) || MedicalFunctionWarning(plan.Pawn)
                || threats.Any(t=>CombatInterceptHelper.CanShootNow(plan.Pawn,t));

        private static bool CohortPostUseful(Plan plan,FallbackCohort cohort,List<Pawn> threats)
            =>CombatNativeHelper.HasClinicalCareJob(plan.Pawn)
                || !PhysicianAtBlindPost(plan,cohort,threats)
                    && (threats.All(MeleeThreat) || threats.Any(t=>CombatInterceptHelper.CanShootNow(plan.Pawn,t)));

        // Prepare before generic fire on every approach, including a completed
        // bound's next pursuer. This phase issues no movement or owned path.
        private static void PrepareOpeningCohortCover()
        {
            int tick=Find.TickManager.TicksGame;
            foreach(var group in Plans.Values.Where(Valid).GroupBy(p=>p.Pawn.Map).ToArray())
            {
                var threats=group.Key.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
                if(!threats.Any() || threats.Any(CombatNativeHelper.AbductionThreat))continue;
                var plans=group.Where(p=>CohortOwned(p.Pawn) && CohortCompatible(p.Tactic,threats.All(MeleeThreat),
                    FallbackCohorts.TryGetValue(group.Key,out var existing) && existing.Members.Contains(p.Pawn.thingIDNumber))).ToArray();
                if(plans.Length<2)continue;
                if(!FallbackCohorts.TryGetValue(group.Key,out var c) || tick>c.Until || !CohortRosterCurrent(c,plans))
                {
                    var prior=c;c=NewCohort(plans,threats);if(c==null)continue;
                    CarryCohortReceipts(prior,c,plans);FallbackCohorts[group.Key]=c;
                }
                PrepareCohortCover(plans,threats,c);
            }
        }

        private static void RefreshCohortMedicalRole(FallbackCohort c,Plan[] plans)
        {
            if(c==null || Find.TickManager.TicksGame>c.Until || plans.Length<2 || c.Leader==null
                || !plans.Any(p=>p.Pawn==c.Leader) || !CohortOwned(c.Leader)
                || !plans.All(p=>CohortOwned(p.Pawn) && p.Pawn.Map==c.Leader.Map)
                || !c.Members.OrderBy(i=>i).SequenceEqual(plans.Select(p=>p.Pawn.thingIDNumber).OrderBy(i=>i)))return;
            var doctor=ReservedDoctor(c.Leader.Map);
            if(doctor!=null && !plans.Any(p=>p.Pawn==doctor))doctor=null;
            if(c.Doctor==doctor)return;
            // Same real group, different current medical availability. Keep
            // exact moves/posts/cover epochs. A new formation is not required
            // to let an already arrived healthy gun resume its checked role.
            c.Doctor=doctor;c.NextReview=Math.Min(c.NextReview,Find.TickManager.TicksGame);
            TeamEvent("cohort_medical_role_refreshed_without_reanchoring",doctor ?? c.Leader);
        }
        private static bool CohortRosterCurrent(FallbackCohort c,Plan[] plans)
        {
            if(plans.Length<2 || c.Leader==null || !plans.Any(p=>p.Pawn==c.Leader) || !CohortOwned(c.Leader)
                || !c.Members.OrderBy(i=>i).SequenceEqual(plans.Select(p=>p.Pawn.thingIDNumber).OrderBy(i=>i)))return false;
            var physician=ReservedDoctor(plans[0].Pawn.Map);
            if(physician!=null && !plans.Any(p=>p.Pawn==physician))physician=null;
            return c.Doctor==physician;
        }

        // A role change retires only the optional rally metadata. Import exact
        // current owned moves/real completed posts without cancelling, taking
        // or reissuing native jobs, queues, shots or another gun's cover lease.
        private static void CarryCohortReceipts(FallbackCohort prior,FallbackCohort next,Plan[] plans)
        {
            if(prior==null)return;
            foreach(var plan in plans.Where(p=>CohortOwned(p.Pawn) && prior.Renewed.Contains(p.Pawn)))
                next.Renewed.Add(plan.Pawn);
            // Preserve who has physically left while any current peer is
            // still waiting. A fully completed line starts a fresh epoch.
            if(plans.Any(p=>!prior.Departed.Contains(p.Pawn)))
                foreach(var plan in plans.Where(p=>CohortOwned(p.Pawn) && prior.Departed.Contains(p.Pawn)))
                    next.Departed.Add(plan.Pawn);
            foreach(var plan in plans)
            {
                var p=plan.Pawn;
                if(!CohortOwned(p))continue;
                if(!FallbackMoves.TryGetValue(p,out var receipt) || Find.TickManager.TicksGame>receipt.Until)continue;
                bool current=receipt.Job.Value==p.CurJob && p.CurJobDef==JobDefOf.Goto
                    && plan.OwnedJob==p.CurJob && CombatOrderHelper.Owned(p,p.CurJob);
                bool arrived=receipt.Arrived>=0 && p.Position==receipt.Goal && p.pather?.Moving!=true;
                if(!current && !arrived)continue;
                next.Posts[p]=receipt.Goal;
                if(arrived && prior.Staged.Contains(p))next.Staged.Add(p);
                if(prior.LastMemberReview.TryGetValue(p,out var last))next.LastMemberReview[p]=last;
            }
        }

        private static void ReviewFallbackCohorts()
        {
            int tick=Find.TickManager.TicksGame;
            foreach(var map in FallbackCohorts.Keys.ToArray())
                if(!Find.Maps.Contains(map) || tick>FallbackCohorts[map].Until || !Plans.Values.Any(p=>Valid(p) && p.Pawn.Map==map))
                    FallbackCohorts.Remove(map);
            foreach(var p in FallbackMoves.Keys.ToArray())
                if(!p.Spawned || p.Dead || tick>FallbackMoves[p].Until || !FallbackCohorts.ContainsKey(p.Map))FallbackMoves.Remove(p);
            foreach(var group in Plans.Values.Where(Valid).GroupBy(p=>p.Pawn.Map).ToArray())
            {
                var map=group.Key;var threats=map.mapPawns.AllPawnsSpawned.Where(Threat).ToList();
                FallbackCohorts.TryGetValue(map,out var enrolled);
                var plans=group.Where(p=>CohortCompatible(p.Tactic,threats.All(MeleeThreat),
                    enrolled!=null && enrolled.Members.Contains(p.Pawn.thingIDNumber)) && CohortOwned(p.Pawn)).ToArray();
                if(plans.Length<2 || !threats.Any() || threats.Any(CombatNativeHelper.AbductionThreat))
                {CohortTrace("no_owned_defensive_group_or_abduction");FallbackCohorts.Remove(map);continue;}
                RefreshCohortMedicalRole(enrolled,plans);
                if(!FallbackCohorts.TryGetValue(map,out var cohort) || tick>cohort.Until || !CohortRosterCurrent(cohort,plans))
                {
                    bool pressure=plans.Any(p=>IncomingRangedExposure(p.Pawn,p.Pawn.Position,Math.Min(600,TeamCycle(p.Pawn)*2+180))>=.6f
                        || threats.Any(t=>MeleeThreat(t) && CombatInterceptHelper.Pursuing(t,p.Pawn)
                            && CombatInterceptHelper.ContactTicks(t,p.Pawn)<=TeamCycle(p.Pawn)*2+180));
                    if(!pressure){FallbackCohorts.Remove(map);CohortTrace("no_pressure");continue;}
                    var prior=cohort;
                    cohort=NewCohort(plans,threats);
                    if(cohort==null){FallbackCohorts.Remove(map);CohortTrace("no_anchor");continue;}
                    CarryCohortReceipts(prior,cohort,plans);FallbackCohorts[map]=cohort;
                    if(threats.All(MeleeThreat) && CoverTurns.TryGetValue(map,out var obsolete))
                        EndCoverTurn(map,obsolete,"cover_turn_role_superseded_by_checked_cohort");
                }
                PromoteSecondaryCohort(cohort);
                if(tick<cohort.NextReview && !WakeCohortOnActualCover(cohort))continue;cohort.NextReview=tick+30;
                // The deadline guard and the formation controller share the
                // same exact owned native withdrawals. Record that committed
                // move, rather than treating its actor as stationary or waiting
                // forever for a cohort-only receipt that was never created.
                // This records an accepted goal, not arrival or clinical access.
                foreach(var movingPlan in plans.Where(p=>p.Mode=="retreat"
                    && p.Pawn.CurJobDef==JobDefOf.Goto && p.OwnedJob==p.Pawn.CurJob
                    && CombatOrderHelper.Owned(p.Pawn,p.Pawn.CurJob)))
                {
                    var p=movingPlan.Pawn;var move=p.CurJob;
                    if(FallbackMoves.TryGetValue(p,out var oldMove) && oldMove.Job.Value==move)
                    {cohort.Posts[p]=oldMove.Goal;continue;}
                    var goal=move.targetA.Cell;
                    if(!goal.InBounds(map) || goal==p.Position)continue;
                    cohort.Posts[p]=goal;cohort.Staged.Remove(p);
                    FallbackMoves[p]=new FallbackMove{Job=new CombatJobStamp(move),Goal=goal,Until=tick+900};
                    CohortTrace("owned_deadline_withdrawal_joined_cohort",p,movingPlan.Target,goal);
                }
                // A physician can acquire a checked early bound after a cohort
                // already exists. Do not leave the other guns on its old rally.
                // Existing cohort movers keep their exact covering transaction.
                if(cohort.Doctor!=null && TryDoctorBoundAnchor(cohort.Doctor,out var committed)
                    && (!cohort.Posts.TryGetValue(cohort.Doctor,out var heldPost) || heldPost!=committed)
                    && !plans.Any(CohortInTransit))
                {
                    var shared=NewCohort(plans,threats);
                    if(shared!=null)
                    {CarryCohortReceipts(cohort,shared,plans);shared.NextReview=tick+30;FallbackCohorts[map]=cohort=shared;CohortTrace("cohort_synced_to_checked_physician_bound");}
                }
                if(threats.All(MeleeThreat) && plans.All(p=>cohort.Staged.Contains(p.Pawn))
                    && !plans.Any(p=>p.Pawn.CurJobDef==JobDefOf.Goto)
                    && plans.Any(p=>EarliestContact(p.Pawn,threats)<=TeamCycle(p.Pawn)*2+180))
                {
                    var next=NewCohort(plans,threats);
                    if(next!=null){CarryCohortReceipts(cohort,next,plans);FallbackCohorts[map]=cohort=next;CohortTrace("next_checked_group_bound");}
                }
                // Against observed melee-only pressure two staggered movers may
                // use two remaining stationary guns. Each move STILL needs its
                // own actual same-enemy projectile and checked route/deadline.
                // Ranged keeps one exposed mover; a separately checked wholly
                // unexposed physician transit may coexist with two real guns.
                foreach(var arrived in plans.Where(p=>cohort.Posts.TryGetValue(p.Pawn,out var goal) && p.Pawn.Position==goal))
                {
                    // Arrival is physical, but a healthy blind physician has
                    // not fulfilled a firing role. Marking every melee arrival
                    // staged excluded this actor from the only rejoin review;
                    // the separate renewal also required an observed shot.
                    bool useful=CohortPostUseful(arrived,cohort,threats);
                    if(useful && cohort.Staged.Add(arrived.Pawn))TeamEvent("cohort_native_arrival",arrived.Pawn,arrived.Target);
                    if(FallbackMoves.TryGetValue(arrived.Pawn,out var completed) && completed.Goal==arrived.Pawn.Position)
                    {
                        if(completed.Arrived<0)completed.Arrived=tick;
                        if(arrived.Pawn.pather?.Moving!=true && cohort.Departed.Add(arrived.Pawn))
                            TeamEvent("cohort_first_departure_physically_completed",arrived.Pawn,arrived.Target);
                    }
                    if(!useful)cohort.Staged.Remove(arrived.Pawn);
                }
                // Arrival completes one bound, not the whole fight. Waiting
                // for ALL original members to stage leaves the first arrivals
                // locked at a post that a fresh observed pursuer has reached.
                // Keep a viable first volley. If its original protection has
                // ended, waiting for that now-unsafe shot cannot lock renewal.
                RecordCohortReceipts(cohort,plans);
                if(tick>=cohort.NextRenew && threats.All(MeleeThreat))
                {
                    var renew=plans.Where(p=>cohort.Staged.Contains(p.Pawn)
                        && FallbackMoves.TryGetValue(p.Pawn,out var done)
                        && CanRenewCohortBound(p.Pawn,done,threats)).ToArray();
                    if(renew.Length>0)
                    {
                        var next=NewCohort(plans,threats,renewingMelee:cohort.Departed.Count>=2);
                        if(next!=null)
                        {
                            AdoptRenewedCohortFormation(cohort,next);
                            cohort.NextRenew=tick+(int)plans.Min(p=>TeamCycle(p.Pawn));
                            foreach(var renewed in renew)
                            {
                                // Retire the OLD receipt atomically with its
                                // staged flag. Keeping Posts made the next
                                // review re-stage the same unmoved actor and
                                // silently cancel the reopened withdrawal.
                                var previous=FallbackMoves[renewed.Pawn];
                                bool fired=threats.Any(t=>CombatShotEvidenceHelper.LastTick(renewed.Pawn,t.thingIDNumber)>=previous.Arrived);
                                ReopenCompletedCohortBound(cohort,renewed.Pawn);
                                TeamEvent(fired
                                    ?"completed_bound_reopened_after_actual_fire"
                                    :"completed_bound_reopened_after_expired_first_shot_protection",renewed.Pawn,renewed.Target);
                            }
                            // Existing epoch/expiry, actual covering leases,
                            // posts and checked jobs stay intact. Every new
                            // route/shot/access proof is still made below.
                        }
                    }
                }
                RefreshRangedCohortProposal(cohort,plans,threats);
                int moving=CohortMovingCount(plans);
                bool protectedPhysicianMoving=plans.Any(p=>DoctorBoundInTransit(p) && KeepDoctorBoundIntent(p.Pawn));
                if(!CombatFallbackMath.MoveSlot(moving,plans.Count(p=>CohortStationary(p,threats))-1,threats.All(MeleeThreat) || protectedPhysicianMoving))
                {CohortTrace("owned_move_slots_full");continue;}
                // Primary fire has already run. A short stationary preparation
                // needs the same complete future route/contact/clinical proof;
                // the actual departure still waits for a native projectile.
                if(PrepareCohortDeparture(cohort,plans,threats))return;
                if(TryActualCohortTransactions(cohort,plans,threats))return;
                var mover=PendingCohort(cohort)?plans.FirstOrDefault(p=>p.Pawn==cohort.PendingMover):plans.Where(p=>!cohort.Staged.Contains(p.Pawn))
                    .Where(p=>p.Pawn.CurJobDef!=JobDefOf.Goto && p.Pawn.CurJobDef!=JobDefOf.AttackMelee)
                    .Where(p=>CohortReadyMeleeMover(p,threats) || PhysicianAtBlindPost(p,cohort,threats)
                        || SupportAtBlindPost(p,cohort,threats))
                    // Preserve one actually capable physician before spending
                    // both doctors as covering guns for nonmedical movers.
                    // R left only an actor with native Doctor disabled; the
                    // clear battlefield could not stop untreated blood loss.
                    // Immediate danger still runs before this optional phase;
                    // every actual route, deadline and covering shot is checked.
                    // One finite refusal is not a veto on all later actors.
                    // Keep a pending actual-cover transaction, otherwise review
                    // the least recently examined gun before returning to an
                    // unshootable physician or an exposed first candidate.
                    // At the same review age the earlier melee deadline comes
                    // first; physician preference breaks that tie. Ranged order
                    // and the preceding emergency-care phase remain unchanged.
                    .OrderBy(p=>cohort.Departed.Contains(p.Pawn))
                    .ThenBy(p=>cohort.LastMemberReview.TryGetValue(p.Pawn,out var reviewed)?reviewed:-1)
                    .ThenBy(p=>threats.All(MeleeThreat)?EarliestContact(p.Pawn,threats):10000)
                    .ThenByDescending(p=>p.Pawn==cohort.Doctor)
                    .ThenByDescending(p=>p.Pawn.health.hediffSet.BleedRateTotal).FirstOrDefault();
                if(mover==null){CohortTrace("no_unstaged_stationary_mover");continue;}
                var pawn=mover.Pawn;var verb=pawn.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
                cohort.LastMemberReview[pawn]=tick;
                bool physicianRejoin=PhysicianAtBlindPost(mover,cohort,threats);
                bool supportRejoin=SupportAtBlindPost(mover,cohort,threats);
                bool firingRejoin=physicianRejoin || supportRejoin;
                if(TeamImmediateDanger(pawn) || !threats.All(MeleeThreat) && pawn.stances.curStance is Stance_Warmup || verb.state==VerbState.Bursting){CohortTrace("mover_contact_or_warmup",pawn);continue;}
                var enemy=PendingCohort(cohort)?cohort.PendingEnemy:threats.OrderByDescending(t=>ObservedVictim(t)==pawn?1000:0)
                    .ThenByDescending(t=>MeleeThreat(t)?CombatInterceptMath.MeleePriority(CombatInterceptHelper.ContactTicks(t,pawn)):
                        ObservedRangedPressure(t,new[]{pawn})*60).First();
                var gun=PendingCohort(cohort)?plans.FirstOrDefault(p=>p.Pawn==cohort.PendingGun):plans.Where(p=>p!=mover && CohortStationary(p,threats) && CohortGunFreeFor(p.Pawn,pawn,enemy) && CohortCoverWindow(p.Pawn,enemy,threats) && !KeepCoverTurn(p.Pawn,enemy))
                    .OrderByDescending(p=>AimTarget(p.Pawn)==enemy).ThenBy(p=>p.Pawn==cohort.Doctor).FirstOrDefault();
                bool actual=gun!=null && CoverExecutionReady(gun.Pawn,enemy) && AimTarget(gun.Pawn)==enemy && CombatFallbackMath.CoverObserved(cohort.Created,
                    CombatShotEvidenceHelper.LastTick(gun.Pawn,enemy.thingIDNumber),tick,TeamCycle(gun.Pawn));
                // A blind physician need not borrow a gun for an independently
                // chosen, unshootable enemy. Bind the pair that is REALLY
                // firing now, then require the physician's future shot to that
                // exact same enemy. This is not a relaxation of cover safety.
                if(firingRejoin && !actual && !PendingCohort(cohort)
                    && TryPhysicianCoverPair(mover,cohort,plans,threats,out var observedGun,out var observedEnemy))
                {gun=observedGun;enemy=observedEnemy;actual=true;CohortTrace("physician_actual_cover_pair_selected",pawn,enemy);}
                if(actual && !PendingCohort(cohort))
                {
                    cohort.PendingMover=pawn;cohort.PendingGun=gun.Pawn;cohort.PendingEnemy=enemy;
                    cohort.PendingUntil=tick+(int)Math.Min(180,TeamCycle(gun.Pawn)+30);
                    CohortTrace("actual_cover_reserved_during_route_review",pawn,enemy);
                }
                CohortTrace(actual?"actual_cover":gun==null?"no_cover_gun":"no_same_enemy_projectile",pawn,enemy);
                if(!actual)
                {
                    if(gun!=null && !PendingCohort(cohort))
                    {
                        cohort.PendingMover=pawn;cohort.PendingGun=gun.Pawn;cohort.PendingEnemy=enemy;
                        cohort.PendingUntil=tick+(int)Math.Min(180,TeamCycle(gun.Pawn)+30);
                        CohortTrace("pending_same_enemy_cover_bound",pawn,enemy);
                    }
                    if(gun!=null && !(gun.Pawn.stances.curStance is Stance_Warmup)
                        && gun.Pawn.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb.state!=VerbState.Bursting)
                    {
                        var shot=JobMaker.MakeJob(JobDefOf.AttackStatic,enemy);shot.playerForced=true;
                        if(CombatOrderHelper.Take(gun.Pawn,ref shot))
                        {gun.OwnedJob=shot;gun.Target=enemy;gun.Mode="shoot";TeamEvent("cohort_cover_prepared",gun.Pawn,enemy,pawn);}
                    }
                    // No proof of fire is not a covering transaction. Existing
                    // independent emergency exits remain authoritative.
                    continue;
                }
                if(TryCommitCohortMove(cohort,mover,gun,enemy,threats,physicianRejoin,supportRejoin))return;
                ReleaseCompletedPreparation(cohort,pawn);
            }
        }

        private static bool CanRenewCohortBound(Pawn p,FallbackMove done,List<Pawn> threats)
        {
            if(done.Arrived<0 || !CohortOwned(p))return false;
            bool fired=threats.Any(t=>CombatShotEvidenceHelper.LastTick(p,t.thingIDNumber)>=done.Arrived);
            bool moving=p.CurJobDef==JobDefOf.Goto;
            int age=Find.TickManager.TicksGame-done.Arrived;
            float contact=EarliestContact(p,threats),cycle=TeamCycle(p),escape=8f/Math.Max(.1f,Speed(p))*60f;
            return CombatFallbackMath.RenewCompleted(threats.All(MeleeThreat),moving,p.Position==done.Goal,
                    fired,age,contact,cycle,escape)
                || CombatFallbackMath.RenewUnprotectedArrival(threats.All(MeleeThreat),moving,p.Position==done.Goal,
                    p.CurJobDef==JobDefOf.AttackStatic && CombatOrderHelper.Owned(p,p.CurJob),
                    KeepArrivalShot(p),age,contact,cycle,escape);
        }

        // A renewed rally is only a proposal. A fixed twelve-cell radius at
        // its centre can reject EVERY short rear bound after contact closes.
        // Require the translated position of EVERY member to gain separation
        // from every observed melee threat; native per-mover timing, route,
        // real cover, return shot and clinical access still decide admission.
        private static bool RenewalFormationSeparates(Plan[] plans,List<Pawn> threats,IntVec3 origin,IntVec3 anchor)
            =>plans.All(p=>threats.Where(MeleeThreat).All(t=>CombatFallbackMath.RenewalSeparation(
                p.Pawn.Position.DistanceTo(t.Position),(anchor+p.Pawn.Position-origin).DistanceTo(t.Position))));

        private static void CaptureCohortOffsets(FallbackCohort cohort,Plan[] plans,IntVec3 origin)
        {
            foreach(var plan in plans)cohort.Offsets[plan.Pawn]=plan.Pawn.Position-origin;
        }

        private static void AdoptRenewedCohortFormation(FallbackCohort cohort,FallbackCohort next)
        {
            // New origin and offsets are one proposal snapshot. Combining a
            // current rally with the original line's offsets can place a new
            // goal forward/sideways while the actor is meant to leave again.
            cohort.Anchor=next.Anchor;cohort.Origin=next.Origin;
            cohort.Offsets.Clear();foreach(var offset in next.Offsets)cohort.Offsets[offset.Key]=offset.Value;
        }

        // A first real projectile can arrive between scheduled30-tick reviews
        // while the gun's short native burst still provides a valid window.
        // Wake completion of the EXISTING prepared pair after primary fire;
        // do not change its jobs, acquire a path here or increase a pass quota.
        private static bool WakeCohortOnActualCover(FallbackCohort c)
        {
            var gun=c.PendingGun;var mover=c.PendingMover;var enemy=c.PendingEnemy;
            if(gun==null || mover==null || enemy==null || !CoverExecutionReady(gun,enemy))return false;
            int shot=CombatShotEvidenceHelper.LastCurrentTick(gun,enemy.thingIDNumber);
            if(!CombatFallbackMath.CoverObserved(c.Created,shot,Find.TickManager.TicksGame,TeamCycle(gun))
                || !PendingCohort(c))return false;
            if(c.WakeMover==mover && c.WakeGun==gun && c.WakeEnemy==enemy && shot<=c.WakeShot)return false;
            c.WakeMover=mover;c.WakeGun=gun;c.WakeEnemy=enemy;c.WakeShot=shot;
            CoverExecutionEvent("actual_cover_projectile_woke_pending_move_review",gun,enemy,mover);
            TeamEvent("actual_cover_projectile_woke_pending_move_review",mover,enemy,gun);
            return true;
        }

        // An old rally can become exposed before anyone reaches it. Retire
        // only that proposal, not exact accepted goals, cover transactions,
        // native jobs or their first return shots. NewCohort uses the existing
        // bounded native candidate cursor and the same admission thresholds.
        private static bool RefreshRangedCohortProposal(FallbackCohort cohort,Plan[] plans,List<Pawn> threats)
        {
            if(cohort?.Leader==null || threats.Count==0 || threats.All(MeleeThreat))return false;
            CombatPathBudgetHelper.Checkpoint("ranged_cohort_proposal");
            float horizon=Math.Min(600,TeamCycle(cohort.Leader)*2+240);
            float exposure=IncomingRangedExposure(cohort.Leader,cohort.Anchor,horizon);
            if(CombatPhysicianLineMath.Terminal(exposure,false) && CohortAnchorHasShot(plans,cohort.Anchor,threats))return false;
            CohortTrace("ranged_sector_old_proposal_invalid",cohort.Leader,cell:cohort.Anchor,exposure:exposure,horizon:horizon);
            var next=NewCohort(plans,threats);
            if(next==null || !CombatPhysicianLineMath.Terminal(IncomingRangedExposure(cohort.Leader,next.Anchor,horizon),false))return false;
            cohort.Anchor=next.Anchor;cohort.Origin=next.Origin;
            cohort.Offsets.Clear();
            foreach(var offset in next.Offsets)cohort.Offsets[offset.Key]=offset.Value;
            // These are detached proposal-cell cursors, never PawnPaths. A
            // changed anchor/formation must not keep testing the old disc.
            // Independent medical/escape searches and accepted goals stay put.
            foreach(var plan in plans)
                if(EscapeSearches.TryGetValue(plan.Pawn,out var searches))searches.Remove("cohort");
            CohortTrace("ranged_sector_proposal_refreshed",cohort.Leader,cell:cohort.Anchor);
            return true;
        }

        // The whole rally can already be several bounds away from the last
        // covering gun. Offer a short intermediate step toward its own post,
        // in addition to the final-post disc. This grants no movement: the
        // unchanged duration, route, cover, shot, access and Take checks follow.
        private static IEnumerable<IntVec3> CohortBoundCandidates(Pawn pawn,FallbackCohort cohort,bool meleeOnly)
        {
            var post=CohortFormationPost(cohort,pawn);
            var final=GenRadial.RadialCellsAround(post,meleeOnly?2:3,true);
            float radius=CombatFallbackMath.BoundDistance(TeamCycle(pawn),Speed(pawn));
            if(radius<=0)return final;
            float before=pawn.Position.DistanceToSquared(post);
            var intermediate=GenRadial.RadialCellsAround(pawn.Position,radius,false)
                .Where(cell=>cell.DistanceToSquared(post)<before);
            return final.Concat(intermediate).Distinct();
        }

        // All original route/future-shot/contact/clinical/FF admission is
        // shared by the ordinary preparation and the actual-pair review. A
        // proposal acquires no exclusive metadata until Take succeeds below.
        private static bool TryCommitCohortMove(FallbackCohort cohort,Plan mover,Plan gun,Pawn enemy,
            List<Pawn> threats,bool physicianRejoin,bool supportRejoin,float preparationWait=0)
        {
            var pawn=mover.Pawn;int tick=Find.TickManager.TicksGame;
            bool preparing=preparationWait>0;
            var verb=pawn.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
            bool firingRejoin=physicianRejoin || supportRejoin,meleeOnly=threats.All(MeleeThreat);
            bool firingPost=!meleeOnly && !firingRejoin && !CriticalRangedInjury(pawn)
                && !MedicalFunctionWarning(pawn) && pawn.health.hediffSet.BleedRateTotal==0
                && pawn.health.summaryHealth.SummaryHealthPercent>=.85f;
            // A blind physician is already at a real refuge. Searching
            // only the front group's three-cell rally disc can offer
            // nothing except crossfire. Search a short local firing edge
            // from that refuge; the same actual cover, clinical corridor,
            // measured route, future shot and FF checks still follow.
            var region=firingRejoin?GenRadial.RadialCellsAround(pawn.Position,10,false):
                CohortBoundCandidates(pawn,cohort,threats.All(MeleeThreat));
            // A translated open-ground line is not a row of real cover. Offer
            // each ordinary ranged member its own nearby existing cover edge,
            // still inside the finite group neighborhood. No route is granted.
            if(!meleeOnly && !firingRejoin)region=region.Concat(GenRadial.RadialCellsAround(pawn.Position,10,false)
                .Where(c=>c.DistanceToSquared(cohort.Origin)<=18*18 && CohortShelterEdge(pawn,c))).Distinct();
            var cells=RankCohortCells(region.Where(c=>c!=pawn.Position && CohortCell(pawn,c)
                && !CellClaimed(pawn,c) && !cohort.Posts.Any(kv=>kv.Key!=pawn && kv.Value==c)),pawn,cohort,meleeOnly,firingRejoin);
            int firingPaths=0;
            foreach(var cell in ReviewEscapeCells(pawn,enemy,firingRejoin?"firing_rejoin":"cohort",cells,firingRejoin || firingPost?24:meleeOnly?2:8,
                proposal:firingRejoin?(IntVec3?)null:CohortFormationPost(cohort,pawn)))
            {
                CohortTrace("candidate",pawn,enemy,cell);
                // A short firing rejoin is judged over measured travel and
                // its actual shot cycle below, not a long persistent-post
                // forecast before the route is even known. Current danger
                // still rejects here; full future route/shot checks remain.
                float terminalHorizon=physicianRejoin?0:supportRejoin?0:Math.Min(600,TeamCycle(pawn)*2+240);
                float terminalExposure=IncomingRangedExposure(pawn,cell,terminalHorizon);
                if(threats.All(MeleeThreat)?!CombatFallbackMath.Protected(terminalExposure):!CombatPhysicianLineMath.Terminal(terminalExposure,pawn==cohort.Doctor))
                {CohortTrace("endpoint_exposed",pawn,enemy,cell,terminalExposure,terminalHorizon);continue;}
                // A healthy firing post must see the same live enemy NOW as
                // well as after the checked travel/aim horizon. Wounded safe
                // withdrawals retain their clinical/refuge purpose; a blocked
                // refuge is never promoted to actual firing support.
                if(firingRejoin && !CohortCurrentPostLane(pawn,enemy,cell))
                {CohortTrace("current_firing_post_lane_rejected",pawn,enemy,cell);continue;}
                if((firingRejoin || firingPost) && CohortArrivalShot(pawn,cell,
                    pawn.Position.DistanceTo(cell)*pawn.TicksPerMoveCardinal,
                    firingRejoin?new List<Pawn>{enemy}:threats,requireCurrent:firingPost,protectedPeer:firingRejoin?null:gun.Pawn)==null)
                {CohortTrace("local_physician_edge_has_no_shot",pawn,enemy,cell);continue;}
                // Spend at most two detached path transactions, while a
                // bounded geometry-only prefix can skip blind near cells.
                if(firingPaths++>=2)break;
                using(var path=CombatPathBudgetHelper.Query(pawn,pawn.Position,cell,PathEndMode.OnCell))
                {
                    float moveLimit=threats.All(MeleeThreat)?Math.Min(120f,TeamCycle(pawn)*.5f):480f;
                    float locked=preparing && pawn.stances.curStance is Stance_Warmup?0:CombatInterceptHelper.MovementLockTicks(pawn);
                    float travel=firingRejoin?FiringRejoinTravel(pawn,path):locked+path.TotalCost;
                    float arrival=preparationWait+travel;
                    bool? physicalSafe=null;
                    if(path.Found && travel>0 && travel<=moveLimit)physicalSafe=CombatTacticsHelper.RetreatRouteSafe(pawn,path);
#if LAYA_COMBAT_LAB
                    GroupOptionEvent("cohort_route_duration_review",pawn,enemy,cell,
                        routeTravel:float.IsInfinity(travel)?(float?)null:travel,
                        routeCost:float.IsInfinity(path.TotalCost)?(float?)null:path.TotalCost,
                        moveLock:locked,moveLimit:moveLimit,routeFound:path.Found,physicalSafe:physicalSafe);
#endif
                    if(physicalSafe!=true){CohortTrace("actor_route_rejected",pawn,enemy,cell);continue;}
                    float admittedPeak=float.NaN;
                    if(threats.Any(t=>t.equipment?.Primary?.def.IsRangedWeapon==true)
                        && !(physicianRejoin?CoveredPhysicianRejoin(pawn,path):supportRejoin?CoveredSupportRejoin(pawn,path):SaferRangedRoute(pawn,path,false,out _,
                            acceptedRisk:(peak,terminal)=>admittedPeak=peak)))
                    {CohortTrace("ranged_route_rejected",pawn,enemy,cell);continue;}
                    var rejoin=CohortArrivalShot(pawn,cell,preparing?arrival:firingRejoin?travel:path.TotalCost,
                        firingRejoin?new List<Pawn>{enemy}:threats,preparing || firingRejoin?(float?)0:null,
                        requireCurrent:firingPost,protectedPeer:firingRejoin?null:gun.Pawn);
                    if(rejoin==null && !MedicalFunctionWarning(pawn)){CohortTrace("no_future_rejoin_shot",pawn,enemy,cell);continue;}
                    float after=10000;
                    foreach(var pursuer in threats.Where(t=>MeleeThreat(t) && CombatInterceptHelper.Pursuing(t,pawn)).Take(2))
                        using(var pursuit=CombatPathBudgetHelper.Query(pursuer,pursuer.Position,cell,PathEndMode.Touch))
                        {if(!pursuit.Found){after=0;break;}after=Math.Min(after,pursuit.TotalCost+CombatInterceptHelper.MovementLockTicks(pursuer)-arrival);}
#if LAYA_COMBAT_LAB
                    GroupOptionEvent("cohort_contact_return_review",pawn,enemy,cell,contact:after,
                        first:verb.verbProps.warmupTime*60*pawn.GetStatValue(StatDefOf.AimingDelayFactor),
                        burst:Math.Max(0,verb.verbProps.burstShotCount-1)*verb.verbProps.ticksBetweenBurstShots,
                        escape:60,routeTravel:travel,moveLock:locked);
#endif
                    if(!CombatFallbackMath.ArrivalMargin(after,verb.verbProps.warmupTime*60*pawn.GetStatValue(StatDefOf.AimingDelayFactor),
                        Math.Max(0,verb.verbProps.burstShotCount-1)*verb.verbProps.ticksBetweenBurstShots,true)){CohortTrace("contact_deadline_rejected",pawn,enemy,cell);continue;}
                    if(!CohortAccess(cohort,pawn,cell,preparing?arrival:travel,out var accessCost))continue;
                    if(!CohortGunFreeFor(gun.Pawn,pawn,enemy))continue;
                    if(preparing)
                    {
                        var ownWarmup=pawn.stances.curStance as Stance_Warmup;
                        if(ownWarmup==null || !CombatPreparedDepartureMath.NeedsHold(after,preparationWait,ownWarmup.ticksLeft,
                            TeamCycle(pawn),verb.verbProps.warmupTime*60*pawn.GetStatValue(StatDefOf.AimingDelayFactor),
                            Math.Max(0,verb.verbProps.burstShotCount-1)*verb.verbProps.ticksBetweenBurstShots))
                        {CohortTrace("own_volley_still_fits_before_departure",pawn,enemy,cell);continue;}
                        return TakePreparedCohortHold(cohort,mover,gun,enemy,cell,preparationWait);
                    }
                    var patientCover=CaptureStaticPatientCover(gun.Pawn,pawn,enemy);
                    var move=JobMaker.MakeJob(JobDefOf.Goto,cell);move.playerForced=true;move.locomotionUrgency=LocomotionUrgency.Jog;
                    urgentTeamTransition=true;bool accepted;
                    try{accepted=TakeCheckedRefugeRejoin(mover,gun.Pawn,enemy,firingRejoin,ref move);}finally{urgentTeamTransition=false;}
                    if(!accepted){CohortTrace("native_take_rejected",pawn,enemy,cell);continue;}
                    cohort.Renewed.Remove(pawn);
                    CohortTrace("native_take_accepted",pawn,enemy,cell);
                    cohort.PendingMover=cohort.PendingGun=cohort.PendingEnemy=null;
                    var follow=rejoin==null?null:CombatOrderHelper.QueueShot(pawn,rejoin);
                    move=RememberMove(pawn,move,follow);mover.OwnedJob=move;mover.QueuedShot=follow;mover.Target=rejoin ?? enemy;
                    mover.Mode="retreat";mover.LastMoveTick=tick;mover.RangedWithdrawal=new CombatJobStamp(move);
                    RetreatJobs[pawn]=new CombatJobStamp(move);cohort.Posts[pawn]=cell;
                    FallbackMoves[pawn]=new FallbackMove{Job=new CombatJobStamp(move),Goal=cell,Until=tick+(int)Math.Min(900,travel+TeamCycle(pawn)*2+120),PhysicianRejoin=physicianRejoin,SupportRejoin=supportRejoin,FromCohort=true,AcceptedRangedPeak=admittedPeak};
                    CoverTransfers[gun.Pawn]=new CoverTransfer{Mover=pawn,Enemy=enemy,Until=tick+600,PatientCover=patientCover,Move=new CombatJobStamp(move)};
                    if(patientCover!=null)TeamEvent("same_enemy_support_move_preserved_stationary_patient_cover",gun.Pawn,enemy,pawn);
#if LAYA_COMBAT_LAB
                    if(FallbackProofs.Count<72)FallbackProofs.Add(new{tick,pawn=pawn.thingIDNumber,
                        job_id=move.loadID,goal_x=cell.x,goal_z=cell.z,rejoin_target=rejoin?.thingIDNumber,queued_shot_id=follow?.loadID,anchor_x=cohort.Anchor.x,anchor_z=cohort.Anchor.z,
                        tactical_reference=cohort.Leader.thingIDNumber,doctor=cohort.Doctor?.thingIDNumber,
                        clinical_access=cohort.Doctor==null?"unavailable_no_free_combat_physician":"checked_route_only",
                        cover_gun=gun.Pawn.thingIDNumber,target=enemy.thingIDNumber,
                        cover_shot_tick=CombatShotEvidenceHelper.LastTick(gun.Pawn,enemy.thingIDNumber),
                        cohort_created=cohort.Created,travel_ticks=travel,contact_after_arrival=after,access_cost=cohort.Doctor==null?(float?)null:accessCost,
                        clinical_origin_x=cohort.Origin.x,clinical_origin_z=cohort.Origin.z});
#endif
                    TeamEvent(physicianRejoin?"physician_post_arrival_firing_rejoin":"cohort_move_after_actual_cover_and_access",pawn,enemy,gun.Pawn);
                    if(cohort.PreparedMover==pawn)ClearSecondaryCohort(cohort);
                    PromoteSecondaryCohort(cohort);
                    return true;
                }
            }
            return false;
        }

        private static bool TryActualCohortTransactions(FallbackCohort cohort,Plan[] plans,List<Pawn> threats)
        {
            int tick=Find.TickManager.TicksGame;
            // Keep a genuinely firing pending pair's existing route page.
            // A future-shot preparation does not veto other complete actions.
            if(PendingCohort(cohort) && CoverExecutionReady(cohort.PendingGun,cohort.PendingEnemy)
                && CombatFallbackMath.CoverObserved(cohort.Created,
                    CombatShotEvidenceHelper.LastTick(cohort.PendingGun,cohort.PendingEnemy.thingIDNumber),tick,TeamCycle(cohort.PendingGun)))return false;
            bool meleeOnly=threats.All(MeleeThreat);int attempted=0;
            var movers=plans.Where(p=>!cohort.Staged.Contains(p.Pawn) && PreparationMover(p,cohort,threats)
                    && (CohortReadyMeleeMover(p,threats) || PhysicianAtBlindPost(p,cohort,threats) || SupportAtBlindPost(p,cohort,threats)))
                .OrderBy(p=>cohort.Departed.Contains(p.Pawn))
                .ThenBy(p=>cohort.LastMemberReview.TryGetValue(p.Pawn,out var reviewed)?reviewed:-1)
                .ThenBy(p=>meleeOnly?EarliestContact(p.Pawn,threats):10000)
                .ThenByDescending(p=>p.Pawn==cohort.Doctor)
                .ThenByDescending(p=>p.Pawn.health.hediffSet.BleedRateTotal);
            foreach(var mover in movers)
            {
                CombatPathBudgetHelper.Checkpoint("complete_cohort_transaction");
                var pawn=mover.Pawn;var verb=pawn.equipment.Primary.TryGetComp<CompEquippable>().PrimaryVerb;
                if(!meleeOnly && pawn.stances.curStance is Stance_Warmup || verb.state==VerbState.Bursting)continue;
                var enemy=threats.OrderByDescending(t=>ObservedVictim(t)==pawn?1000:0)
                    .ThenByDescending(t=>MeleeThreat(t)?CombatInterceptMath.MeleePriority(CombatInterceptHelper.ContactTicks(t,pawn)):
                        ObservedRangedPressure(t,new[]{pawn})*60).FirstOrDefault();
                if(enemy==null)continue;
                var gun=plans.Where(g=>g!=mover && CohortStationary(g,threats)
                        && CohortGunFreeFor(g.Pawn,pawn,enemy) && CohortCoverWindow(g.Pawn,enemy,threats)
                        && !KeepCoverTurn(g.Pawn,enemy) && CoverExecutionReady(g.Pawn,enemy)
                        && CombatFallbackMath.CoverObserved(cohort.Created,
                            CombatShotEvidenceHelper.LastTick(g.Pawn,enemy.thingIDNumber),tick,TeamCycle(g.Pawn)))
                    .OrderBy(g=>g.Pawn==cohort.Doctor).ThenBy(g=>g.Pawn.thingIDNumber).FirstOrDefault();
                if(gun==null)continue;
                cohort.LastMemberReview[pawn]=tick;
                TeamEvent("complete_cohort_transaction_review",pawn,enemy,gun.Pawn);
                // No PendingMover/Gun/Enemy mutation here. Failed or deferred
                // proofs preserve native work and do not claim the group.
                if(TryCommitCohortMove(cohort,mover,gun,enemy,threats,
                    PhysicianAtBlindPost(mover,cohort,threats),SupportAtBlindPost(mover,cohort,threats)))
                {TeamEvent("complete_cohort_transaction_committed",pawn,enemy,gun.Pawn);return true;}
                TeamEvent("complete_cohort_transaction_rejected",pawn,enemy,gun.Pawn);
                if(++attempted>=2)break;
            }
            return false;
        }

        // A native post-arrival idle can already be aiming at the selected
        // enemy. Keep that exact primary-verb commitment without adopting its
        // Job as ours or restarting the aim with an equivalent AttackStatic.
        private static bool KeepCohortNativeCommitment(Pawn p,Pawn target)
        {
            if(p==null || target==null || !CohortOwned(p)
                || !Plans.TryGetValue(p.thingIDNumber,out var plan) || !Valid(plan)
                || TeamImmediateDanger(p) || p.CurJobDef!=JobDefOf.Wait_Combat
                || p.CurJob.playerForced && !CombatOrderHelper.Owned(p,p.CurJob)
                || p.jobs.jobQueue.Any())return false;
            var verb=p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            var busy=p.stances.curStance as Stance_Busy;
            return verb!=null && busy?.verb==verb && busy.focusTarg.Thing==target
                && (busy is Stance_Warmup || verb.state==VerbState.Bursting)
                && Threat(target) && CombatInterceptHelper.CanShootNow(p,target);
        }
        private static bool CohortHasOtherPendingMove(Pawn p)
            =>p.CurJobDef==JobDefOf.Goto && CombatOrderHelper.Owned(p,p.CurJob)
                && (!p.CurJob.targetA.Cell.IsValid || p.Position!=p.CurJob.targetA.Cell)
                || p.jobs.jobQueue.Any(q=>q.job.def==JobDefOf.Goto && CombatOrderHelper.Owned(p,q.job));
        private static bool ReviewCohortMember(Plan plan,List<Pawn> threats)
        {
            var p=plan.Pawn;
            if(!CohortLive(p,out var cohort) || !cohort.Posts.TryGetValue(p,out var goal))return false;
            if(CohortInTransit(plan))
            {
                if(PendingOwnedRangedMove(plan))return true;
                var move=FallbackMoves[p];
                if(move.FromCohort && !move.PhysicianRejoin && !move.SupportRejoin && p!=cohort.Doctor
                    && plan.Mode=="retreat" && plan.RangedWithdrawal?.Value==p.CurJob
                    && threats.Any(t=>t.equipment?.Primary?.def.IsRangedWeapon==true))
                    return ReviewOrdinaryCohortTransit(plan,cohort,threats);
                var path=p.pather.curPath;
                using(var observed=CombatPathBudgetHelper.Borrowed(path))
                    if(observed.Found && CombatInterceptHelper.MovementCellsSafe(p,RemainingRangedCells(p,observed))
                        && (FallbackMoves[p].PhysicianRejoin?RejoinRemainingSafe(plan,observed):FallbackMoves[p].SupportRejoin?CoveredSupportRejoin(p,observed,true):
                            !threats.Any(t=>t.equipment?.Primary?.def.IsRangedWeapon==true) || SaferRangedRoute(p,observed,true,out _)))return true;
                FallbackMoves.Remove(p);return false;
            }
            // Standing at an OLD cohort post does not complete a newer owned
            // medical/escape/positioning move. Yield to its normal route owner,
            // including native-start latency; do not suppress its safety review.
            if(CohortHasOtherPendingMove(p))
            {TeamEvent("cohort_old_post_yields_to_current_owned_move",p);return false;}
            if(p.Position!=goal || TeamImmediateDanger(p) || (threats.All(MeleeThreat)
                ?!CombatFallbackMath.Protected(IncomingRangedExposure(p,goal,TeamCycle(p)))
                :!CombatPhysicianLineMath.Terminal(IncomingRangedExposure(p,goal,TeamCycle(p)),p==cohort.Doctor)))return false;
            if(threats.Any(t=>MeleeThreat(t) && CombatInterceptHelper.ContactTicks(t,p)<=TeamCycle(p)+90))return false;
            var target=CoordinatedTarget(p,threats) ?? threats.Where(t=>CombatInterceptHelper.CanShootNow(p,t))
                .OrderByDescending(t=>ObservedRangedPressure(t,new[]{p})).FirstOrDefault();
            if(KeepCohortNativeCommitment(p,target))
            {TeamEvent("cohort_native_same_target_commitment_kept",p,target);return true;}
            if(target!=null && (p.CurJobDef!=JobDefOf.AttackStatic || p.CurJob.targetA.Thing!=target))
            {
                var shot=JobMaker.MakeJob(JobDefOf.AttackStatic,target);shot.playerForced=true;
                if(CombatOrderHelper.Take(p,ref shot))
                {plan.OwnedJob=shot;plan.Target=target;plan.Mode="shoot";TeamEvent("cohort_arrived_rejoined_fire",p,target);}
            }
            return target!=null;
        }
    }
}
