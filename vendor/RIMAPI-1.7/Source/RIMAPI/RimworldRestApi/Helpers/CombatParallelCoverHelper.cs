using System;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RIMAPI.Helpers
{
    public static class CombatParallelCoverMath
    {
        public static bool Independent(int mover,int gun,int secondMover,int secondGun)
            =>mover>0 && gun>0 && secondMover>0 && secondGun>0
                && mover!=gun && secondMover!=secondGun
                && mover!=secondMover && mover!=secondGun && gun!=secondMover && gun!=secondGun;
    }

    public static partial class CombatControlHelper
    {
        // At most one additional PREPARATION, with four distinct actors. This
        // is not a second movement slot or cover credit. Actual departure still
        // uses the original current-job projectile wake and full route proof.
        private static bool SecondaryCohortRaw(FallbackCohort c)
        {
            var mover=c.PreparedMover;var gun=c.PreparedGun;var enemy=c.PreparedEnemy;
            if(mover==null || gun==null || enemy==null || mover==gun || mover.Map==null || gun.Map!=mover.Map
                || mover==c.PendingMover || mover==c.PendingGun || gun==c.PendingMover || gun==c.PendingGun
                || Find.TickManager.TicksGame>=c.PreparedUntil || !Threat(enemy)
                || !CohortLive(mover,out var live) || live!=c || !CohortOwned(gun)
                || !Plans.TryGetValue(mover.thingIDNumber,out var mp) || !Plans.TryGetValue(gun.thingIDNumber,out var gp)
                || c.Staged.Contains(mover) || !CohortStationary(mp,mover.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList())
                || !CohortStationary(gp,gun.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList())
                || TeamImmediateDanger(mover) || TeamImmediateDanger(gun)
                || CriticalRangedInjury(gun) || MedicalFunctionWarning(gun)
                || !CoverJobTargets(gun,enemy))return false;
            return true;
        }

        private static bool SecondaryCohortValid(FallbackCohort c)
            =>SecondaryCohortRaw(c) && CohortGunFreeFor(c.PreparedGun,c.PreparedMover,c.PreparedEnemy)
                && CohortCoverWindow(c.PreparedGun,c.PreparedEnemy,c.PreparedGun.Map.mapPawns.AllPawnsSpawned.Where(Threat).ToList());

        private static bool SecondaryCohortFreeFor(FallbackCohort c,Pawn gun,Pawn mover,Pawn enemy)
            =>!SecondaryCohortRaw(c) || gun!=c.PreparedGun && gun!=c.PreparedMover
                || gun==c.PreparedGun && mover==c.PreparedMover && enemy==c.PreparedEnemy;

        private static void ClearSecondaryCohort(FallbackCohort c)
        {c.PreparedMover=c.PreparedGun=c.PreparedEnemy=null;c.PreparedUntil=0;}

        private static void PromoteSecondaryCohort(FallbackCohort c)
        {
            if(PendingCohort(c))return;
            if(!SecondaryCohortValid(c)){ClearSecondaryCohort(c);return;}
            c.PendingMover=c.PreparedMover;c.PendingGun=c.PreparedGun;c.PendingEnemy=c.PreparedEnemy;c.PendingUntil=c.PreparedUntil;
            TeamEvent("independent_secondary_cover_promoted",c.PendingGun,c.PendingEnemy,c.PendingMover);
            ClearSecondaryCohort(c);
        }
    }
}
