using System.Linq;
using RimWorld;
using Verse;
namespace RIMAPI.Helpers
{
    public static class CombatMedicalFlightHelper
    {
        // A dead/despawned launcher's projectile still follows native impact
        // rules. Only gate a NEW postcombat transition; never stop existing
        // work or mutate the projectile. Unknown launchers are not safe proof.
        public static bool Blocking(Map map)
            =>map==null || map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<Projectile>()
                .Any(p=>p.Spawned && !p.Destroyed && p.Map==map && p.Launcher?.Faction!=Faction.OfPlayer);
    }
}
