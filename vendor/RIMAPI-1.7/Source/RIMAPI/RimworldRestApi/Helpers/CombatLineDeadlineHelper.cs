using Verse;
using Verse.AI;
namespace RIMAPI.Helpers
{
    public static class CombatLineDeadlineMath
    {
        // Formation membership is not continuing covering fire. A full useful
        // volley may be retained only while the existing escape margin fits.
        // This requests the original checked retreat; it never proves a route.
        public static bool MustReview(bool formed,bool supported,float contact,float aim,float burst,
            float cooldown,float locked,bool warming,float escape)
            =>formed && !supported && !CombatInterceptMath.MedicVolleyThenEscape(
                contact,aim,burst,cooldown,locked,warming,escape);
    }
    public static partial class CombatControlHelper
    {
        private static bool TryDeadlineLineRetreat(Plan plan,Pawn enemy,bool deadline,out Job issued)
        {
            bool previous=urgentTeamTransition;
            try
            {
                urgentTeamTransition=previous || deadline;
                return TryRangedRetreat(plan.Pawn,enemy,plan.Anchor,out issued);
            }
            finally { urgentTeamTransition=previous; }
        }
    }
}
