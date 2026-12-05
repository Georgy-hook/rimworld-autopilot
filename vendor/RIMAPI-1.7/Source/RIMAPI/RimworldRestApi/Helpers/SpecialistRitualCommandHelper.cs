using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RIMAPI.Helpers
{
    internal static class SpecialistRitualCommandHelper
    {
        internal static IEnumerable<Command> ForThing(Thing thing)
        {
            // Thing/Pawn.GetGizmos also builds selection, carried-item and
            // construction UI. Those unrelated gizmos can initialize Verse.Text
            // outside OnGUI and permanently poison its static initializer.
            // Read the native ritual providers directly, with the same per-thing
            // ideology merge and target predicates used by Thing.GetGizmos.
            var shown = new HashSet<RitualPatternDef>();
            if (ModsConfig.IdeologyActive && Faction.OfPlayer?.ideos != null)
                foreach (var ideo in Faction.OfPlayer.ideos.AllIdeos)
                    foreach (var ritual in ideo.PreceptsListForReading.OfType<Precept_Ritual>())
                    {
                        if ((ritual.def.mergeRitualGizmosFromAllIdeos && shown.Contains(ritual.sourcePattern))
                            || !ritual.ShouldShowGizmo(thing)) continue;
                        foreach (var command in ritual.GetGizmoFor(thing).OfType<Command_Ritual>())
                        {
                            yield return command;
                            shown.Add(ritual.sourcePattern);
                        }
                    }

            var psychic = thing.TryGetComp<CompPsychicRitualSpot>();
            if (psychic != null && psychic.GetPsychicRitual() == null)
                foreach (var command in psychic.CompGetGizmosExtra().OfType<Command>())
                    yield return command;
        }
    }
}
