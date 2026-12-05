using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RIMAPI.Models;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatMedicalHandoffMath
    {
        public static bool EndedMelee(bool owned,bool execution,bool pawnTarget,bool dead,bool downed)
            =>owned && !execution && pawnTarget && (dead || downed);
        public static bool Posture(bool ownedPredecessor,bool nativePosture,bool forced,bool sameJob,int age)
            =>ownedPredecessor && nativePosture && !forced && sameJob && age>=0 && age<=180;
        public static bool ReleaseQueue(bool owned,bool combatShot,bool execution,bool inactivePawnTarget)
            =>owned && combatShot && !execution && inactivePawnTarget;
    }
    // A new first-care intent while a selected defender is still drafted.
    // Existing clinical jobs and later queued instructions never qualify.
    public static class CombatMedicalTransitionHelper
    {
        private sealed class PostureReceipt {public CombatJobStamp Job;public int Tick;}
        private static readonly Dictionary<Pawn,PostureReceipt> Postures=new Dictionary<Pawn,PostureReceipt>();
        private static bool InactiveCombat(Pawn p,Job j)=>j!=null && CombatMedicalHandoffMath.ReleaseQueue(
            CombatOrderHelper.Owned(p,j),j.def==JobDefOf.AttackStatic || j.def==JobDefOf.AttackMelee,j.killIncappedTarget,
            j.targetA.Thing is Pawn target && target.Faction!=Faction.OfPlayer && (target.Dead || target.Downed));
        public static bool CanReleaseCombatQueue(Pawn p)=>p!=null && p.jobs.jobQueue.All(q=>InactiveCombat(p,q.job));
        public static bool DropInactiveCombatQueue(Pawn p)
        {
            if(!ThreatsClear(p.Map) || !CanReleaseCombatQueue(p))return false;
            p.jobs.jobQueue.RemoveAll(p,j=>InactiveCombat(p,j));return true;
        }
        public static void EndInactiveCombatStance(Pawn p)
        {
            if(p==null || !ThreatsClear(p.Map) || !CombatOrderHelper.Owned(p,p.CurJob)
                || !CanReleaseCombatQueue(p) || CombatNativeHelper.HasCareJob(p)
                || CareTriageHelper.QueuedCare(p) || p.carryTracker?.CarriedThing!=null)return;
            var focus=(p.stances.curStance as Stance_Busy)?.focusTarg.Thing as Pawn;
            if(focus==null || !focus.Dead && !focus.Downed)return;
            p.stances.CancelBusyStanceSoft();p.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb?.Reset();
        }
        public static bool ObserveOwnedEnd(Pawn p)=>p!=null && p.Drafted && CombatOrderHelper.Owned(p,p.CurJob)
            && CombatControlHelper.CurrentPlan(p)!=null && !p.jobs.jobQueue.Any()
            && (p.CurJobDef==JobDefOf.AttackStatic || p.CurJobDef==JobDefOf.Wait_Combat
                || p.CurJobDef==JobDefOf.Goto || p.CurJobDef==JobDefOf.AttackMelee && !p.CurJob.killIncappedTarget);
        public static void NativeEnded(Pawn p,bool owned)
        {
            if(p==null)return;Postures.Remove(p);
            if(!owned || !p.Drafted || p.CurJobDef!=JobDefOf.Wait_MaintainPosture
                || p.CurJob.playerForced || p.jobs.jobQueue.Any())return;
            Postures[p]=new PostureReceipt{Job=new CombatJobStamp(p.CurJob),Tick=Find.TickManager.TicksGame};
        }
        public static void Ordered(Pawn p){if(p!=null)Postures.Remove(p);}
        private static bool NativePosture(Pawn p)=>Postures.TryGetValue(p,out var r)
            && CombatMedicalHandoffMath.Posture(true,p.CurJobDef==JobDefOf.Wait_MaintainPosture,
                p.CurJob.playerForced,r.Job.Value==p.CurJob,Find.TickManager.TicksGame-r.Tick);
#if LAYA_COMBAT_LAB
        public static object Diagnostics()=>new{postures=Postures.Select(x=>new{pawn=x.Key.thingIDNumber,
            job=x.Value.Job.Value?.loadID,tick=x.Value.Tick,current=x.Key.CurJob?.loadID}).ToArray()};
#endif
        public static bool ThreatsClear(Map map)
            => map!=null && !CombatMedicalFlightHelper.Blocking(map)
                && !map.mapPawns.AllPawnsSpawned.Any(p=>!p.Dead && !p.Downed
                    && CombatNativeHelper.IsPlayerThreat(p))
                && !map.listerBuildings.allBuildingsNonColonist.Any(CombatNativeHelper.ActiveStructure);

        private static bool SelectedDoctor(Pawn doctor,int jobId,bool self=false)
        {
            if(doctor==null || !doctor.IsColonistPlayerControlled || !doctor.Spawned || doctor.Dead
                || doctor.Downed || doctor.InMentalState || !doctor.Drafted || doctor.CurJob?.loadID!=jobId
                || !CanReleaseCombatQueue(doctor) || doctor.carryTracker?.CarriedThing!=null
                || CombatNativeHelper.HasCareJob(doctor) || CombatNativeHelper.HasCareRetreat(doctor)
                || CombatClinicalPerimeterHelper.ReceivingActualTend(doctor)
                || CareTriageHelper.QueuedCare(doctor) || doctor.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)
                || (doctor.skills?.GetSkill(SkillDefOf.Medicine)?.TotallyDisabled ?? true)
                || !doctor.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)
                || !doctor.health.capacities.CapableOf(PawnCapacityDefOf.Moving)
                || !self && doctor.health.hediffSet.BleedRateTotal>=1.5f
                || doctor.stances.curStance is Stance_Warmup
                || CombatControlHelper.CurrentPlan(doctor)==null)return false;
            var verb=doctor.equipment?.Primary?.TryGetComp<CompEquippable>()?.PrimaryVerb;
            if(verb?.state==VerbState.Bursting)return false;
            return doctor.CurJobDef==JobDefOf.AttackStatic && CombatOrderHelper.Owned(doctor,doctor.CurJob)
                || doctor.CurJobDef==JobDefOf.Wait_MaintainPosture && NativePosture(doctor)
                || doctor.CurJobDef==JobDefOf.AttackMelee
                    && CombatMedicalHandoffMath.EndedMelee(CombatOrderHelper.Owned(doctor,doctor.CurJob),doctor.CurJob.killIncappedTarget,
                        doctor.CurJob.targetA.Thing is Pawn,doctor.CurJob.targetA.Thing is Pawn dead && dead.Dead,
                        doctor.CurJob.targetA.Thing is Pawn down && down.Downed)
                || doctor.CurJobDef==JobDefOf.Wait_Combat
                    && (!doctor.CurJob.playerForced || CombatOrderHelper.Owned(doctor,doctor.CurJob))
                || doctor.CurJobDef==JobDefOf.Goto && CombatOrderHelper.Owned(doctor,doctor.CurJob)
                    && !doctor.CurJob.exitMapOnArrival;
        }

        internal static bool CanRecordIntent(Pawn doctor,Pawn patient,int jobId)
            =>doctor!=patient && patient!=null && SelectedDoctor(doctor,jobId)
                && patient.Spawned && !patient.Dead && patient.Map==doctor.Map && patient.IsColonistPlayerControlled
                && patient.health.hediffSet.BleedRateTotal>0f && patient.health.hediffSet.hediffs.Any(h=>h.Visible && h.TendableNow())
                && !patient.jobs.jobQueue.Any() && patient.carryTracker?.CarriedThing==null
                && (patient.CurJob?.playerForced!=true || CombatOrderHelper.Owned(patient,patient.CurJob))
                && ThreatsClear(doctor.Map);

        public static bool Ready(Pawn doctor,Pawn patient,int jobId,out float travel)
        {
            travel=0f;
            if(patient==null || !SelectedDoctor(doctor,jobId,patient==doctor) || !patient.Spawned
                || patient.Map!=doctor.Map || !patient.IsColonistPlayerControlled || patient.Dead
                || patient!=doctor && !CombatClinicalPerimeterHelper.CanStayForTend(patient)
                || !(patient.health.hediffSet.BleedRateTotal>0f)
                || !patient.health.hediffSet.hediffs.Any(h=>h.Visible && h.TendableNow())
                || CombatNativeHelper.HasClinicalCareJob(patient) || CombatNativeHelper.HasCareRetreat(patient)
                || CareTriageHelper.QueuedCare(patient) || patient.carryTracker?.CarriedThing!=null
                || !ThreatsClear(doctor.Map) || patient.IsForbidden(doctor)
                || !doctor.CanReserveAndReach(patient,PathEndMode.Touch,Danger.Some)
                || !ResilienceAutomationHelper.RoutineRouteSafe(doctor,patient))return false;
            if(doctor.Map.mapPawns.AllPawnsSpawned.Any(p=>p!=doctor
                && (p.CurJobDef==JobDefOf.TendPatient || p.CurJobDef==JobDefOf.Rescue)
                && p.CurJob.targetA.Thing==patient))return false;
            Map map=doctor.Map;
            using(var path=CombatPathBudgetHelper.Query(doctor,doctor.Position,patient.Position,PathEndMode.Touch))
            {
                if(!path.Found || float.IsInfinity(path.TotalCost) || float.IsNaN(path.TotalCost)
                    || path.TotalCost<0f)return false;
                // GET and POST check the same complete native approach.
                if(path.NodesReversed.Any(c=>c.Fogged(map) || c.ContainsStaticFire(map)
                    || map.gasGrid.DensityAt(c,GasType.ToxGas)>0
                    || map.gasGrid.DensityAt(c,GasType.DeadlifeDust)>0
                    || map.gasGrid.DensityAt(c,GasType.RotStink)>0))return false;
                travel=path.TotalCost;
            }
            return true;
        }

        public static List<CombatReleaseTendOptionDto> Options(Map map)
        {
            var result=new List<CombatReleaseTendOptionDto>();
            if(!ThreatsClear(map))return result;
            var patients=map.mapPawns.FreeColonistsSpawned.Where(p=>p.Downed && !p.Dead
                    && p.health.hediffSet.BleedRateTotal>=1.5f)
                .OrderBy(p=>CareTriageHelper.BleedoutTicks(p) ?? float.PositiveInfinity).Take(5).ToArray();
            foreach(var doctor in map.mapPawns.FreeColonistsSpawned.Where(p=>p.CurJob!=null
                    && SelectedDoctor(p,p.CurJob.loadID)).Take(8))
                foreach(var patient in patients)
                {
                CombatPathBudgetHelper.Checkpoint();
                    if(!Ready(doctor,patient,doctor.CurJob.loadID,out var travel))continue;
                    result.Add(new CombatReleaseTendOptionDto{DoctorId=doctor.thingIDNumber,
                            PatientId=patient.thingIDNumber,ReleaseCombatJobId=doctor.CurJob.loadID,
                            ExpectedCurrentJob=doctor.CurJobDef.defName,TravelTicks=travel,
                            LockedTicks=CombatInterceptHelper.MovementLockTicks(doctor),
                            MedicalTendSpeed=doctor.GetStatValue(StatDefOf.MedicalTendSpeed),
                            MedicalTendQuality=doctor.GetStatValue(StatDefOf.MedicalTendQuality),
                            BleedoutTicks=CareTriageHelper.BleedoutTicks(patient),
                            Doctor=doctor.LabelShort,Patient=patient.LabelShort});
                }
            return result;
        }
    }
    [HarmonyPatch(typeof(Pawn_JobTracker),nameof(Pawn_JobTracker.EndCurrentJob))]
    public static class CombatMedicalNativeEndObservation
    {
        public static void Prefix(Pawn ___pawn,out bool __state)=>__state=CombatMedicalTransitionHelper.ObserveOwnedEnd(___pawn);
        public static void Postfix(Pawn ___pawn,bool __state)=>CombatMedicalTransitionHelper.NativeEnded(___pawn,__state);
    }
    [HarmonyPatch]
    public static class CombatMedicalLaterOrderObservation
    {
        public static MethodBase TargetMethod()=>typeof(Pawn_JobTracker).GetMethods(BindingFlags.Public|BindingFlags.Instance)
            .Single(m=>m.Name=="TryTakeOrderedJob" && m.GetParameters().Length>0 && m.GetParameters()[0].ParameterType==typeof(Job));
        public static void Prefix(Pawn ___pawn)=>CombatMedicalTransitionHelper.Ordered(___pawn);
    }
}
