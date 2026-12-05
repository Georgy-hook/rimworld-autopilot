using System;
using System.Linq;
using RIMAPI.Core;
using RIMAPI.Helpers;
using RIMAPI.Models;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Services
{
    public class PawnJobService : IPawnJobService
    {
        public PawnJobService() { }

        public ApiResult AddPrisonerOrganPlan(PrisonerOrganPlanRequestDto request)
        {
            try
            {
                Pawn prisoner = PawnHelper.FindPawnById(request.PrisonerPawnId);
                if (prisoner == null || !prisoner.IsPrisonerOfColony || prisoner.Dead)
                    return ApiResult.Fail("Selected pawn is not a living colony prisoner.");
                string organ = (request.OrganDefName ?? "").Trim();
                if (!new[] { "Kidney", "Lung", "Heart", "Liver" }.Contains(organ))
                    return ApiResult.Fail("Organ must be Kidney, Lung, Heart, or Liver.");
                if (!request.AllowLethal && (organ == "Heart" || organ == "Liver"))
                    return ApiResult.Fail("Heart and liver removal require an explicit lethal plan.");
                RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("RemoveBodyPart");
                BodyPartRecord part = recipe?.Worker?.GetPartsToApplyOn(prisoner, recipe)
                    .FirstOrDefault(p => p.def?.defName == organ);
                if (part == null || !recipe.AvailableOnNow(prisoner, part))
                    return ApiResult.Fail($"No removable {organ} is available on this prisoner.");
                HealthCardUtility.CreateSurgeryBill(prisoner, recipe, part, null, true);
                return ApiResult.Ok();
            }
            catch (Exception ex)
            {
                return ApiResult.Fail(ex.Message);
            }
        }

        public ApiResult AssignJob(PawnJobRequestDto request)
        {
            try
            {
                Pawn pawn = PawnHelper.FindPawnById(request.PawnId);
                if (pawn == null)
                {
                    return ApiResult.Fail($"Pawn not found: {request.PawnId}");
                }

                // These extensions validate an immediate observed state, not an enqueued future job.
                if (request.Queue && (request.OptionalMeal || request.KillIncappedTarget || request.CancelFinishingTargetId.HasValue))
                    return ApiResult.Fail("queue_not_supported_for_immediate_action");

                if (request.CancelFinishingTargetId.HasValue)
                {
                    if (!request.MapId.HasValue || !pawn.Spawned || pawn.Map == null
                        || pawn.Map.uniqueID != request.MapId.Value || !pawn.IsColonistPlayerControlled
                        || pawn.Faction != Faction.OfPlayer || pawn.Dead
                        || pawn.CurJobDef != JobDefOf.AttackMelee || !pawn.CurJob.killIncappedTarget
                        || pawn.CurJob.targetA.Thing?.thingIDNumber != request.CancelFinishingTargetId.Value)
                        return ApiResult.Fail("finishing_cancel_job_or_map_changed");
                    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                    return ApiResult.Ok();
                }

                JobDef jobDef = DefDatabase<JobDef>.GetNamedSilentFail(request.JobDef);
                if (jobDef == null)
                {
                    return ApiResult.Fail($"JobDef not found: {request.JobDef}");
                }

                if (request.OptionalMeal && jobDef != JobDefOf.Ingest)
                    return ApiResult.Fail("validation: optional_meal_requires_ingest");
                if (jobDef == JobDefOf.Ingest && request.OptionalMeal) return AssignIngestJob(pawn, request);

                bool attackJob = jobDef == JobDefOf.AttackMelee || jobDef == JobDefOf.AttackStatic
                    || (jobDef.driverClass != null &&
                        (typeof(JobDriver_AttackMelee).IsAssignableFrom(jobDef.driverClass)
                         || typeof(JobDriver_AttackStatic).IsAssignableFrom(jobDef.driverClass)));
                if (attackJob && pawn.WorkTagIsDisabled(WorkTags.Violent))
                    return ApiResult.Fail("attack_incapable_of_violence");
                if (request.RequestDraftForFinishing && !request.KillIncappedTarget)
                    return ApiResult.Fail("draft_for_finishing_requires_explicit_finish");
                if (request.KillIncappedTarget && jobDef != JobDefOf.AttackMelee)
                    return ApiResult.Fail("finish_downed_requires_attack_melee");

                LocalTargetInfo target = LocalTargetInfo.Invalid;

                if (request.TargetThingId.HasValue)
                {
                    Thing thing = FindSpawnedJobTarget(pawn.Map, request.TargetThingId.Value);
                    if (thing == null)
                    {
                        return ApiResult.Fail($"Target thing not found on the worker's map: {request.TargetThingId}");
                    }
                    target = thing;
                }
                else if (request.TargetPosition != null)
                {
                    target = new IntVec3(
                        request.TargetPosition.X, 0, request.TargetPosition.Z);
                }

                if (attackJob && target.Thing is Pawn alliedTarget && MentalSafetyHelper.Allied(alliedTarget)
                    && !MentalSafetyHelper.ActiveAlliedAggressor(alliedTarget))
                    return ApiResult.Fail("allied_attack_target_no_longer_active");
                if (attackJob && (CombatNativeHelper.HasClinicalCareJob(pawn) || CombatNativeHelper.HasCareRetreat(pawn)))
                    return ApiResult.Fail("attack_patient_care_owned; use exact caregiver_retreat to suspend care");

                if (request.KillIncappedTarget)
                {
                    if (!request.MapId.HasValue || !pawn.Spawned || pawn.Map == null
                        || pawn.Map.uniqueID != request.MapId.Value || pawn.Faction != Faction.OfPlayer
                        || !pawn.IsColonistPlayerControlled || pawn.Dead || pawn.Downed
                        || pawn.InMentalState || (!pawn.Drafted && !request.RequestDraftForFinishing))
                        return ApiResult.Fail("finish_downed_actor_unavailable_or_map_changed");
                    Pawn victim = target.Thing as Pawn;
                    if (victim == null || victim == pawn || !victim.Spawned || victim.Map != pawn.Map
                        || victim.Dead || !victim.Downed || MentalSafetyHelper.Allied(victim)
                        || !victim.HostileTo(Faction.OfPlayer) || victim.Position.Fogged(pawn.Map))
                        return ApiResult.Fail("finish_downed_target_no_longer_eligible");
                    if (CombatNativeHelper.HasCareJob(pawn) || pawn.CurJobDef == JobDefOf.Ingest)
                        return ApiResult.Fail("finish_downed_protected_activity");
                    // Read native eligibility without invoking its order-producing delegate.
                    // This checks violence, melee verb, reach and faction/ideology constraints.
                    if (FloatMenuUtility.GetMeleeAttackAction(pawn, target, out string failReason, ignoreControlled: true) == null)
                        return ApiResult.Fail("finish_downed_native_unavailable: " + failReason);
                    if (pawn.Drafted && pawn.CurJobDef == JobDefOf.AttackMelee && pawn.CurJob.targetA.Thing == victim)
                    {
                        // JobIsSameAs ignores this flag: TryTakeOrderedJob would
                        // accept the new job while retaining the old false flag.
                        // Upgrade this already validated explicit target in place.
                        if (!pawn.CurJob.killIncappedTarget) pawn.CurJob.killIncappedTarget = true;
                        return ApiResult.Ok();
                    }
                    if (pawn.jobs?.jobQueue == null || pawn.jobs.jobQueue.Count != 0)
                        return ApiResult.Fail("finish_downed_later_queue_protected");
                }

                Thing equipTarget = null;
                bool equipWasForbidden = false;
                if (jobDef == JobDefOf.Equip)
                {
                    equipTarget = target.Thing;
                    if (!pawn.Spawned || pawn.Map == null || pawn.Faction != Faction.OfPlayer || !pawn.IsColonistPlayerControlled
                        || pawn.Dead || pawn.Downed || pawn.InMentalState || (request.MapId.HasValue && pawn.Map.uniqueID != request.MapId.Value))
                        return ApiResult.Fail("equip_pawn_unavailable_or_map_changed");
                    if (CombatNativeHelper.HasCareJob(pawn) || pawn.CurJobDef == JobDefOf.Ingest)
                        return ApiResult.Fail("equip_protected_activity");
                    if (pawn.equipment == null || !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
                        return ApiResult.Fail("equip_pawn_incapable_of_manipulation");
                    if (equipTarget == null || equipTarget.Map != pawn.Map || !equipTarget.Spawned
                        || equipTarget.TryGetComp<CompEquippable>() == null
                        || !EquipmentUtility.CanEquip(equipTarget, pawn, out string equipReason))
                        return ApiResult.Fail("equip_target_no_longer_compatible");
                    if (pawn.CurJobDef == JobDefOf.Equip && pawn.CurJob.targetA.Thing == equipTarget)
                        return new PawnJobInProgressResultDto{Success=true,Applied=false,InProgress=true,
                            Reason="equip_already_in_progress",PawnId=pawn.thingIDNumber,TargetThingId=equipTarget.thingIDNumber};
                    if (!pawn.CanReserveAndReach(equipTarget, PathEndMode.Touch, Danger.Some))
                        return ApiResult.Fail("equip_target_unreachable_or_reserved");
                    equipWasForbidden = equipTarget.IsForbidden(pawn);
                    if (equipWasForbidden && !request.AllowUnforbidEquip)
                        return ApiResult.Fail("equip_target_forbidden");
                }
                Job job;
                if (request.TargetThingIdB.HasValue)
                {
                    Thing thingB = FindSpawnedJobTarget(pawn.Map, request.TargetThingIdB.Value);
                    if (thingB == null)
                    {
                        return ApiResult.Fail($"Secondary target thing not found on the worker's map: {request.TargetThingIdB}");
                    }
                    job = JobMaker.MakeJob(jobDef, target, thingB);
                }
                else
                {
                    job = JobMaker.MakeJob(jobDef, target);
                }
                if (request.KillIncappedTarget) job.killIncappedTarget = true;
                // Ordered jobs need the same pickup counts as native workgivers.
                // JobMaker's default -1 reached Toils_Ingest/Rescue in the failed
                // run and logged invalid count warnings instead of a valid batch.
                if (jobDef == JobDefOf.Ingest)
                {
                    Thing food = target.Thing;
                    if (food == null || food.def.ingestible == null || !food.IngestibleNow)
                        return ApiResult.Fail("ingest_target_not_edible");
                    float nutrition = FoodUtility.GetNutrition(pawn, food, food.def);
                    job.count = FoodUtility.WillIngestStackCountOf(pawn, food.def, nutrition);
                    if (job.count <= 0) return ApiResult.Fail("ingest_no_food_required");
                }
                else if (jobDef == JobDefOf.Rescue)
                {
                    job.count = 1;
                }
                bool draftedHere = request.KillIncappedTarget && request.RequestDraftForFinishing && !pawn.Drafted;
                bool success = false;
                try
                {
                    if (draftedHere) pawn.drafter.Drafted = true;
                    if (equipWasForbidden) equipTarget.SetForbidden(false, false);
                    success = attackJob
                        ? MentalSafetyHelper.TakeDefenceOrder(pawn, job, request.Queue)
                        : pawn.jobs.TryTakeOrderedJob(job, requestQueueing: request.Queue);
                }
                finally
                {
                    if (!success && equipWasForbidden) equipTarget.SetForbidden(true, false);
                    if (!success && draftedHere) pawn.drafter.Drafted = false;
                }
                if (!success)
                {
                    return ApiResult.Fail($"Pawn {request.PawnId} could not accept job {request.JobDef}");
                }
                return ApiResult.Ok();
            }
            catch (Exception ex)
            {
                return ApiResult.Fail(ex.Message);
            }
        }

        private static Thing FindSpawnedJobTarget(Map map, int thingId)
        {
            if (map == null) return null;
            // Pawns are indexed in mapPawns, not always in listerThings.AllThings.
            Thing thing = map.listerThings.AllThings
                .FirstOrDefault(candidate => candidate.thingIDNumber == thingId);
            if (thing != null) return thing;
            Pawn targetPawn = PawnHelper.FindPawnById(thingId);
            return targetPawn != null && targetPawn.Spawned && targetPawn.Map == map
                ? targetPawn : null;
        }

        private static ApiResult AssignIngestJob(Pawn pawn, PawnJobRequestDto request)
        {
            var result = new PawnIngestResultDto { Success = true, Blocked = true,
                PawnId = request.PawnId, TargetThingId = request.TargetThingId };
            if (!pawn.Spawned || pawn.Map == null || pawn.Dead || pawn.Downed || pawn.Drafted
                || pawn.InMentalState || pawn.Faction != Faction.OfPlayer || !pawn.IsColonistPlayerControlled
                || (request.MapId.HasValue && request.MapId.Value != pawn.Map.uniqueID))
            { result.Reason = "ingest_actor_or_map_changed"; return result; }
            if (!request.TargetThingId.HasValue || request.TargetThingIdB.HasValue || request.TargetPosition != null)
            { result.Reason = "ingest_requires_exact_food_target"; return result; }
            if (pawn.CurJobDef == JobDefOf.Ingest)
            {
                bool same = pawn.CurJob.targetA.Thing?.thingIDNumber == request.TargetThingId.Value;
                result.InProgress = same; result.Blocked = !same;
                result.Reason = same ? "ingest_already_in_progress" : "ingest_other_food_in_progress";
                return result;
            }
            if (CombatNativeHelper.HasClinicalCareJob(pawn) || CombatNativeHelper.HasCareRetreat(pawn)
                || pawn.jobs.jobQueue.Any() || pawn.carryTracker?.CarriedThing is Pawn
                || pawn.CurJob?.playerForced == true)
            { result.Reason = "ingest_protected_current_activity"; return result; }
            Thing food = FindSpawnedJobTarget(pawn.Map, request.TargetThingId.Value);
            if (food == null || !food.Spawned || food.Destroyed || food.Map != pawn.Map)
            { result.Reason = "ingest_target_unavailable_current_state"; return result; }
            if (food.def.ingestible == null || food.def.IsDrug || !food.IngestibleNow
                || !pawn.RaceProps.CanEverEat(food.def) || !pawn.WillEat(food)
                || !(pawn.foodRestriction?.CurrentFoodPolicy?.Allows(food) ?? true)
                || food.IsForbidden(pawn) || food.Position.Fogged(pawn.Map))
            { result.Reason = "ingest_target_no_longer_edible_or_allowed"; return result; }
            float nutrition = FoodUtility.GetNutrition(pawn, food, food.def);
            int count = nutrition > 0f ? FoodUtility.WillIngestStackCountOf(pawn, food.def, nutrition) : 0;
            if (count <= 0)
            { result.Reason = "ingest_no_food_required"; return result; }
            if (!pawn.CanReserveAndReach(food, PathEndMode.ClosestTouch, Danger.Some))
            { result.Reason = "ingest_target_reserved_or_unreachable"; return result; }
            Job job = JobMaker.MakeJob(JobDefOf.Ingest, food);
            job.count = count;
            bool accepted = pawn.jobs.TryTakeOrderedJob(job);
            result.Applied = accepted && pawn.CurJobDef == JobDefOf.Ingest && pawn.CurJob.targetA.Thing == food;
            result.Blocked = !result.Applied;
            result.Reason = result.Applied ? "ingest_job_observed" : "ingest_job_not_observed";
            return result;
        }

        private static ApiResult<MedicalTendResultDto> TendRefusal(int patient,int? doctor,string reason,string detail)
            =>ApiResult<MedicalTendResultDto>.Ok(MedicalTendResultDto.Refused(patient,doctor,reason,detail));

        public ApiResult<MedicalTendResultDto> AssignTendJob(MedicalTendRequestDto request)
        {
            try
            {
                Pawn patient = PawnHelper.FindPawnById(request.PatientPawnId);
                if (patient == null)
                {
                    return TendRefusal(request.PatientPawnId,request.DoctorPawnId,"patient_missing",$"Patient pawn not found: {request.PatientPawnId}");
                }

                Pawn doctor;
                if (request.DoctorPawnId.HasValue)
                {
                    doctor = PawnHelper.FindPawnById(request.DoctorPawnId.Value);
                    if (doctor == null)
                    {
                        return TendRefusal(request.PatientPawnId,request.DoctorPawnId,"doctor_missing",$"Doctor pawn not found: {request.DoctorPawnId}");
                    }
                    if (doctor == patient)
                    {
                        if (!request.SelfTend || patient.Downed || patient.playerSettings == null)
                            return ApiResult<MedicalTendResultDto>.Fail("Self-tend requires a mobile colonist and an explicit self_tend request");
                    }
                }
                else
                {
                    // Find the best available doctor on the same map
                    doctor = patient.Map?.mapPawns.FreeColonists
                        .Where(p => p != patient && !p.Downed && !p.Dead)
                        .OrderByDescending(p => p.skills?.GetSkill(SkillDefOf.Medicine)?.Level ?? 0)
                        .FirstOrDefault();

                    if (doctor == null)
                    {
                        return TendRefusal(request.PatientPawnId,request.DoctorPawnId,"no_available_doctor","No available doctor found on the map");
                    }
                }

                if (patient.Dead || !patient.Spawned || doctor.Dead || doctor.Downed
                    || !doctor.Spawned || doctor.Map != patient.Map)
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"care_actor_or_patient_unavailable","Tending requires a living patient and a mobile doctor on the same map");
                if (doctor.skills?.GetSkill(SkillDefOf.Medicine)?.TotallyDisabled ?? true)
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"doctor_incapable","Selected doctor is incapable of medicine");
                if(CaregiverRecoveryHelper.Protected(doctor))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"caregiver_recovery_in_progress","Caregiver is in a finite completed-tend recovery window; current food/rest is preserved");
                bool releaseCombat = request.ReleaseCombatJobId.HasValue;
                if (releaseCombat && (request.SelfTend != (doctor == patient) || request.ReassignFromPatientId.HasValue || request.ReassignFromRescuePatientId.HasValue
                    || !CombatMedicalTransitionHelper.Ready(doctor, patient, request.ReleaseCombatJobId.Value, out var releaseTravel)))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"postcombat_binding_changed","Exact postcombat selected job, threat state or clinical route changed; no doctor released");
                if (doctor.InMentalState || doctor.Drafted && !releaseCombat || doctor.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)
                    || !doctor.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"doctor_not_controllable","Selected doctor is not currently controllable for treatment");
                bool reassign = request.ReassignFromPatientId.HasValue;
                bool rescueYield = request.ReassignFromRescuePatientId.HasValue;
                if (reassign && rescueYield)
                    return ApiResult<MedicalTendResultDto>.Fail("Only one exact current care binding may be supplied");
                // Repeating the exact assignment is readback, not a new job.
                // Keep medicine pickup and tend progress, including self-tending.
                if (!reassign && doctor.CurJobDef == JobDefOf.TendPatient
                    && doctor.CurJob.targetA.Thing == patient)
                    return ApiResult<MedicalTendResultDto>.Ok(new MedicalTendResultDto{Applied=false,InProgress=true,PatientPawnId=patient.thingIDNumber,DoctorPawnId=doctor.thingIDNumber,Reason="exact_tend_job_in_progress"});
                // A new assignment must not erase a later queued instruction
                // or interrupt carrying a patient, including a self-care yield.
                if (doctor.jobs.jobQueue.Any() && !(releaseCombat && CombatMedicalTransitionHelper.CanReleaseCombatQueue(doctor))
                    || doctor.carryTracker?.CarriedThing is Pawn)
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"doctor_queue_or_patient_carry","Selected doctor has a queued instruction or is carrying a patient");
                if (reassign)
                {
                    Pawn oldPatient = doctor.CurJob?.targetA.Thing as Pawn;
                    float rate = patient.health.hediffSet.BleedRateTotal;
                    if (doctor.CurJobDef != JobDefOf.TendPatient || oldPatient == null
                        || oldPatient.thingIDNumber != request.ReassignFromPatientId.Value || oldPatient == patient
                        || oldPatient.health.hediffSet.BleedRateTotal > 0f
                        || CareTriageHelper.DiseaseCareProtected(oldPatient)
                        || rate <= 0f)
                        return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"tend_binding_changed","Emergency reassignment requires the exact stable current tend patient and a different patient with active bleeding");
                }
                else if (rescueYield)
                {
                    // An urgent bleed can be tended before lifting this exact patient.
                    // Once carrying has begun, keep the transfer intact.
                    if (doctor.CurJobDef != JobDefOf.Rescue
                        || doctor.CurJob?.targetA.Thing != patient
                        || request.ReassignFromRescuePatientId.Value != patient.thingIDNumber
                        || doctor.carryTracker?.CarriedThing is Pawn
                        || patient.health.hediffSet.BleedRateTotal < 1.5f)
                        return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"rescue_binding_changed","Emergency tending requires the exact unstarted rescue of a critically bleeding patient");
                }
                else if (CombatNativeHelper.HasClinicalCareJob(doctor) || CombatNativeHelper.HasCareRetreat(doctor))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"doctor_providing_care","Selected doctor is already providing patient care");
                if (doctor != patient && (CombatNativeHelper.HasClinicalCareJob(patient)
                    || CombatNativeHelper.HasCareRetreat(patient) || CareTriageHelper.QueuedCare(patient)
                    || patient.carryTracker?.CarriedThing is Pawn))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"patient_providing_care","Patient is providing protected care; do not turn a working caregiver into another treatment target");
                if(CombatClinicalPerimeterHelper.ReceivingActualTend(doctor))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"doctor_receiving_care","Selected doctor is the actual patient of another active Tend; keep that treatment intact");
                if(CareReentryHelper.Blocked(doctor,patient))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"care_retreat_threat_persists","The exact prior care escape is complete but the same attacker still exposes this doctor or patient; reassess safety before a new tend");
                if (!doctor.CanReserveAndReach(patient, PathEndMode.Touch, Danger.Some))
                    return ApiResult<MedicalTendResultDto>.Ok(MedicalTendResultDto.Refused(patient.thingIDNumber,doctor.thingIDNumber));
                if (!(patient.health?.hediffSet?.hediffs?.Any(h => h.TendableNow()) ?? false))
                    return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"no_tendable_condition","Patient has no condition currently requiring tending");
                bool wasSelfTend = patient.playerSettings?.selfTend ?? false;
                bool success = false;
                bool wasDrafted = doctor.Drafted;
                try
                {
                    // This exact initial clinical intent was checked while the
                    // selected doctor was still drafted. No native tick elapses
                    // between release and the explicit ordinary tend assignment.
                    if (releaseCombat)
                    {
                        if(!CombatMedicalTransitionHelper.DropInactiveCombatQueue(doctor))
                            return TendRefusal(request.PatientPawnId,doctor.thingIDNumber,"postcombat_queue_changed","Later queued intent or threat changed; combat binding retained");
                        doctor.drafter.Drafted = false;
                    }
                    if (doctor == patient) patient.playerSettings.selfTend = true;
                    success = PawnHelper.AssignTendJob(doctor, patient, request.ReviewAfterTend);
                }
                finally
                {
                    if (doctor == patient && !success) patient.playerSettings.selfTend = wasSelfTend;
                    if (releaseCombat && !success && wasDrafted && !CombatNativeHelper.HasClinicalCareJob(doctor)
                        && !(doctor.carryTracker?.CarriedThing is Pawn)) doctor.drafter.Drafted = true;
                }
                if (!success)
                {
                    return ApiResult<MedicalTendResultDto>.Fail("Doctor could not accept tend job");
                }
                return ApiResult<MedicalTendResultDto>.Ok(new MedicalTendResultDto{Applied=true,PatientPawnId=patient.thingIDNumber,DoctorPawnId=doctor.thingIDNumber,Reason="native_tend_job_accepted"});
            }
            catch (Exception ex)
            {
                return ApiResult<MedicalTendResultDto>.Fail(ex.Message);
            }
        }

        public ApiResult AssignBedRest(MedicalBedRestRequestDto request)
        {
            try
            {
                Pawn patient = PawnHelper.FindPawnById(request.PatientPawnId);
                if (patient == null)
                {
                    return ApiResult.Fail($"Patient pawn not found: {request.PatientPawnId}");
                }

                if (!HealthAIUtility.ShouldSeekMedicalRest(patient))
                    return ApiResult.Fail("medical_rest_not_indicated");
                if (CombatNativeHelper.HasClinicalCareJob(patient) || CombatNativeHelper.HasCareRetreat(patient))
                    return ApiResult.Fail("patient_is_providing_care; recovery must wait for current care");
                if (patient.CurJobDef == JobDefOf.Ingest)
                    return ApiResult.Fail("patient_is_eating");

                Building_Bed bed = null;
                if (request.BedBuildingId.HasValue)
                {
                    Building building = BuildingHelper.FindBuildingByID(request.BedBuildingId.Value);
                    bed = building as Building_Bed;
                    if (bed == null)
                    {
                        return ApiResult.Fail($"Bed not found: {request.BedBuildingId}");
                    }
                }

                bool success = PawnHelper.AssignBedRest(patient, bed);
                if (!success)
                {
                    return ApiResult.Fail("Patient could not be assigned to bed rest");
                }
                return ApiResult.Ok();
            }
            catch (Exception ex)
            {
                return ApiResult.Fail(ex.Message);
            }
        }

        private static ApiResult<SleepingBedResultDto> SleepingBedRefusal(MedicalBedRestRequestDto request,string reason)
            =>ApiResult<SleepingBedResultDto>.Ok(new SleepingBedResultDto{Applied=false,Blocked=true,
                Reason=reason,PatientPawnId=request.PatientPawnId,BedBuildingId=request.BedBuildingId});

        public ApiResult<SleepingBedResultDto> AssignSleepingBed(MedicalBedRestRequestDto request)
        {
            try
            {
                Pawn pawn = PawnHelper.FindPawnById(request.PatientPawnId);
                Building_Bed bed = request.BedBuildingId.HasValue
                    ? BuildingHelper.FindBuildingByID(request.BedBuildingId.Value) as Building_Bed : null;
                if (pawn == null || bed == null || !pawn.Spawned || !bed.Spawned || pawn.Map != bed.Map
                    || pawn.Faction != Faction.OfPlayer || bed.Faction != Faction.OfPlayer
                    || bed.Medical || bed.ForPrisoners || pawn.Dead || pawn.Downed || pawn.Drafted || pawn.InMentalState)
                    return SleepingBedRefusal(request,"ordinary_sleeping_bed_or_actor_unavailable");
                if (CombatNativeHelper.HasClinicalCareJob(pawn) || CombatNativeHelper.HasCareRetreat(pawn)
                    || pawn.CurJobDef == JobDefOf.Ingest)
                    return SleepingBedRefusal(request,"sleep_assignment_would_interrupt_care_or_food");
                if (pawn.jobs.jobQueue.Any() || pawn.carryTracker?.CarriedThing is Pawn)
                    return SleepingBedRefusal(request,"sleep_assignment_would_interrupt_queue_or_carry");
                if (CaregiverRecoveryHelper.Protected(pawn))
                    return SleepingBedRefusal(request,"caregiver_recovery_in_progress");
                if (bed.OwnersForReading.Any(p => p != pawn)
                    || !RestUtility.CanUseBedEver(pawn, bed.def))
                    return SleepingBedRefusal(request,"sleeping_bed_owned_or_incompatible");
                if (pawn.CurJobDef == JobDefOf.LayDown && pawn.CurJob?.targetA.Thing == bed)
                {
                    bool assigned=pawn.ownership.OwnedBed==bed;
                    if(!assigned)pawn.ownership.ClaimBedIfNonMedical(bed);
                    return ApiResult<SleepingBedResultDto>.Ok(new SleepingBedResultDto{
                        Applied=!assigned && pawn.ownership.OwnedBed==bed,Assigned=pawn.ownership.OwnedBed==bed,
                        InProgress=true,Reason="exact_sleep_job_in_progress",PatientPawnId=pawn.thingIDNumber,BedBuildingId=bed.thingIDNumber});
                }
                if (!pawn.CanReserveAndReach(bed, PathEndMode.OnCell, Danger.Some)
                    || !ResilienceAutomationHelper.RoutineRouteSafe(pawn, bed))
                    return SleepingBedRefusal(request,"sleeping_bed_unreachable_or_unsafe");
                Job job = JobMaker.MakeJob(JobDefOf.LayDown, bed);
                job.restUntilHealed = false;
                if (!pawn.jobs.TryTakeOrderedJob(job)) return ApiResult<SleepingBedResultDto>.Fail("sleep_job_not_accepted");
                pawn.ownership.ClaimBedIfNonMedical(bed);
                return ApiResult<SleepingBedResultDto>.Ok(new SleepingBedResultDto{Applied=true,
                    Assigned=pawn.ownership.OwnedBed==bed,Reason="native_sleep_job_accepted",
                    PatientPawnId=pawn.thingIDNumber,BedBuildingId=bed.thingIDNumber});
            }
            catch (Exception ex) { return ApiResult<SleepingBedResultDto>.Fail(ex.ToString()); }
        }

        public ApiResult<MedicalFeedResultDto> AssignFeedJob(MedicalFeedRequestDto request)
        {
            var result = new MedicalFeedResultDto { PatientPawnId = request.PatientPawnId };
            try
            {
                Pawn patient = PawnHelper.FindPawnById(request.PatientPawnId);
                if (patient == null)
                {
                    return ApiResult<MedicalFeedResultDto>.Fail($"Patient pawn not found: {request.PatientPawnId}");
                }
                if (patient.Dead || !patient.Spawned || !FeedPatientUtility.ShouldBeFed(patient))
                {
                    result.Reason = "patient_not_available_in_bed";
                    return ApiResult<MedicalFeedResultDto>.Ok(result);
                }
                if (!FeedPatientUtility.IsHungry(patient))
                {
                    result.Reason = "patient_not_hungry";
                    return ApiResult<MedicalFeedResultDto>.Ok(result);
                }

                Pawn feeder = request.FeederPawnId.HasValue
                    ? PawnHelper.FindPawnById(request.FeederPawnId.Value)
                    : patient.Map?.mapPawns.FreeColonists
                        .Where(p => p != patient && !p.Downed && !p.Dead && !p.Drafted && !p.InMentalState
                                    && (patient.RaceProps.Animal
                                        ? !p.WorkTypeIsDisabled(WorkTypeDefOf.Handling) || !p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)
                                        : !p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)))
                        .OrderByDescending(p => p.skills?.GetSkill(SkillDefOf.Medicine)?.Level ?? 0)
                        .FirstOrDefault();
                result.FeederPawnId = feeder?.thingIDNumber;
                if (feeder == null || feeder == patient || feeder.Dead || feeder.Downed || feeder.Drafted
                    || feeder.InMentalState || !feeder.Spawned || feeder.Map != patient.Map
                    || (!patient.RaceProps.Animal && feeder.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))
                    || (patient.RaceProps.Animal && feeder.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)
                        && feeder.WorkTypeIsDisabled(WorkTypeDefOf.Handling)))
                {
                    result.Reason = "no_available_feeder";
                    return ApiResult<MedicalFeedResultDto>.Ok(result);
                }
                if (feeder.CurJobDef == JobDefOf.FeedPatient && feeder.CurJob.targetB.Thing == patient)
                {
                    result.Reason = "feeding_in_progress";
                    return ApiResult<MedicalFeedResultDto>.Ok(result);
                }
                bool scopedYield = CareTriageHelper.CanYield(feeder,patient,"feed",request.ExpectedCurrentJob,request.ExpectedCarePatientId,out _);
                if ((request.ExpectedCurrentJob != null || request.ExpectedCarePatientId.HasValue) && !scopedYield)
                { result.Reason="care_job_or_urgency_changed"; return ApiResult<MedicalFeedResultDto>.Ok(result); }
                if (!scopedYield && (feeder.CurJobDef == JobDefOf.TendPatient || feeder.CurJobDef == JobDefOf.Rescue
                    || feeder.CurJobDef == JobDefOf.FeedPatient))
                {
                    result.Reason = "feeder_providing_patient_care";
                    return ApiResult<MedicalFeedResultDto>.Ok(result);
                }

                Job job = ResilienceAutomationHelper.NativeJob(feeder,patient,"feed",
                    patient.RaceProps.Animal ? "DoctorFeedAnimals" : "DoctorFeedHumanlikes",
                    request.ExpectedCurrentJob,request.ExpectedCarePatientId);
                if (job == null && patient.RaceProps.Animal && !scopedYield)
                    job=ResilienceAutomationHelper.NativeJob(feeder,patient,"feed","HandlingFeedPatientAnimals");
                if (job == null)
                {
                    result.Reason = "no_eligible_food_or_patient_reserved";
                    return ApiResult<MedicalFeedResultDto>.Ok(result);
                }
                if (!feeder.jobs.TryTakeOrderedJob(job) || !CareTriageHelper.Matches(feeder,job,patient))
                {
                    feeder.jobs.jobQueue.RemoveAll(feeder,j=>j==job);
                    result.Reason = "feeder_could_not_accept_current_job";
                    return ApiResult<MedicalFeedResultDto>.Ok(result);
                }
                result.Applied = true;
                result.Reason = "feeding_job_assigned";
                result.FoodDef = job.targetA.Thing?.def.defName;
                return ApiResult<MedicalFeedResultDto>.Ok(result);
            }
            catch (Exception ex)
            {
                return ApiResult<MedicalFeedResultDto>.Fail(ex.Message);
            }
        }
    }
}
