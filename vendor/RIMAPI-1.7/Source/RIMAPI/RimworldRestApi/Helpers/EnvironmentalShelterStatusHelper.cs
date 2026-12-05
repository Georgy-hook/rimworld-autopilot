using System.Collections.Generic;
using System.Linq;
using RIMAPI.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static partial class EnvironmentalAreaHelper
    {
        // No simulated work, queue manipulation or path query on the passive
        // read. An explicit doctor ID requests one separate synchronous route.
        public static ApiResult<object> AreaStatus(int mapId, int pawnId, int areaId, int doctorId)
        {
            var map = MapHelper.GetMapByID(mapId);
            var pawn = map?.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == pawnId);
            if (!CanRestrict(pawn)) return ApiResult<object>.Fail("Spawned player pawn with allowed areas required.");

            var record = Record(pawn);
            var tracked = State.Records.FirstOrDefault(r => r.MapId == mapId && r.PawnId == pawnId && r.AreaId == areaId);
            var current = pawn.playerSettings.AreaRestrictionInPawnCurrentMap;
            var pending = pawn.pather?.curPathRequest;
            var queued = queuedPaths?.GetValue(map.pathFinder) as List<PathRequest>;
            var hazards = Hazards(pawn, record);
            var available = !Protected(pawn) && pawn.CurJobDef != JobDefOf.LayDown
                && pawn.jobs?.jobQueue.Count == 0 && pawn.CurJob?.playerForced != true;
            // Only a single visible cardinal step inside the existing Home
            // footprint; no route computation or promise of job acceptance.
            var step = GenAdj.CardinalDirections.Select(d => pawn.Position + d).Where(c => c.InBounds(map)
                && map.areaManager.Home[c] && c.Standable(map) && SafeCell(pawn, c, hazards, current)
                && !c.GetThingList(map).Any(t => t is Pawn)).Select(c => new { x = c.x, z = c.z }).FirstOrDefault();

            object care = null;
            if (doctorId >= 0)
            {
                var doctor = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == doctorId);
                bool eligible = doctor != null && doctor != pawn && doctor.IsColonistPlayerControlled && !doctor.Downed
                    && !doctor.Dead && !doctor.Drafted && !doctor.InMentalState && doctor.workSettings != null
                    && !doctor.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) && doctor.workSettings.GetPriority(WorkTypeDefOf.Doctor) > 0;
                care = new { doctor_id = doctorId, patient_id = pawnId, eligible,
                    safe_touch_path = eligible && PathSafe(doctor, pawn.Position, false, PathEndMode.Touch) };
            }
            return ApiResult<object>.Ok(new {
                map_id = mapId, pawn_id = pawnId, tick = Find.TickManager.TicksGame,
                x = pawn.Position.x, z = pawn.Position.z, current_area_id = current?.ID ?? -1,
                effective_area_id = PathUtility.GetAllowedArea(pawn)?.ID ?? -1,
                managed_area_id = record?.AreaId, previous_area_id = record?.PreviousAreaId,
                stage = (tracked ?? record)?.Stage.ToString(), watched_area_exists = map.areaManager.AllAreas.Any(a => a.ID == areaId),
                hazards, available, inside = current != null && current[pawn.Position], safe_step = step,
                job = pawn.CurJobDef?.defName, job_id = pawn.CurJob?.loadID, moving = pawn.pather?.Moving == true,
                found = pawn.pather?.curPath?.Found == true, queued = pending != null && queued?.Contains(pending) == true,
                request = pending == null ? null : new { area_id = pending.area?.ID ?? -1, ready = pending.ResultIsReady,
                    cancelled = pending.Cancelled, x = pending.Target.Cell.x, z = pending.Target.Cell.z }, care
            });
        }
    }
}
