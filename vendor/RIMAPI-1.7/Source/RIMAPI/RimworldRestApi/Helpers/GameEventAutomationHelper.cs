using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RIMAPI.Core;
using RIMAPI.Models;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RIMAPI.Helpers
{
    public static class GameEventAutomationHelper
    {
        public static ApiResult<List<EventCatalogDto>> GetCatalog()
        {
            try
            {
                return ApiResult<List<EventCatalogDto>>.Ok(DefDatabase<IncidentDef>.AllDefsListForReading
                    .Select(def => new EventCatalogDto
                    {
                        DefName = def.defName,
                        Label = def.LabelCap,
                        Description = def.description,
                        Category = def.category?.defName,
                        Worker = def.workerClass?.Name,
                        GameCondition = def.gameCondition?.defName,
                        QuestScript = def.questScriptDef?.defName,
                        IsAnomalyIncident = def.IsAnomalyIncident,
                        Hidden = def.hidden,
                        EarliestDay = def.earliestDay,
                        MinimumPopulation = def.minPopulation,
                        Mod = def.modContentPack?.Name,
                        Tags = def.tags?.ToList() ?? new List<string>(),
                    })
                    .OrderBy(row => row.Category).ThenBy(row => row.Label).ToList());
            }
            catch (Exception ex)
            {
                return ApiResult<List<EventCatalogDto>>.Fail(ex.Message);
            }
        }

        public static ApiResult<EventContextDto> GetContext(int mapId)
        {
            try
            {
                Map map = MapHelper.GetMapByID(mapId);
                if (map == null) return ApiResult<EventContextDto>.Fail($"Map {mapId} not found.");
                var result = new EventContextDto
                {
                    MapId = map.uniqueID,
                    GameTick = Find.TickManager?.TicksGame ?? 0,
                    RecentIncidents = GameEventsHelper.GetIncidentsLog(map)
                        .Where(row => row.DaysSinceOccurred <= 1.25f).ToList(),
                    ActiveConditions = map.gameConditionManager.ActiveConditions.Select(condition => new ActiveConditionDto
                    {
                        Id = condition.uniqueID,
                        DefName = condition.def?.defName,
                        Label = condition.LabelCap,
                        Description = condition.Description,
                        StartedTick = condition.startTick,
                        TicksLeft = condition.TicksLeft,
                        Permanent = condition.Permanent,
                        ElectricityDisabled = condition.ElectricityDisabled,
                        TemperatureOffset = condition.def?.temperatureOffset ?? 0f,
                    }).ToList(),
                    Letters = Find.LetterStack.LettersListForReading
                        .Skip(Math.Max(0, Find.LetterStack.LettersListForReading.Count - 20))
                        .Select(letter => new EventLetterDto
                    {
                        Id = letter.ID,
                        Label = letter.Label,
                        Text = letter is ChoiceLetter choice ? choice.Text : null,
                        LetterDef = letter.def?.defName,
                        ArrivalTick = letter.arrivalTick,
                        QuestId = (letter as ChoiceLetter)?.quest?.id,
                        EnabledOptions = letter is ChoiceLetter choiceLetter
                            ? ReadLetterOptions(choiceLetter)
                            : new List<string>(),
                    }).ToList(),
                    KidnappedPawns = Find.WorldPawns.AllPawnsAlive
                        .Where(p => p != null && p.RaceProps?.Humanlike == true && KidnapUtility.IsKidnapped(p))
                        .Select(p => new KidnappedPawnDto
                        {
                            Id = p.thingIDNumber,
                            Name = p.Name?.ToStringShort ?? p.LabelShortCap,
                            Faction = p.Faction?.Name,
                            Health = p.health?.summaryHealth?.SummaryHealthPercent ?? 0f,
                            IsKidnapped = true,
                            Holder = p.ParentHolder?.GetType().Name,
                        }).ToList(),
                };
                // Historical quest parts can outlive their pawn/site targets.
                // Keep public letters and world observations independent.
                if (!ObservationBoundary.Read("quests", () => GameEventsHelper.GetQuestsDto(map),
                    quests => {
                        result.ActiveQuests = quests.ActiveQuests;
                        result.QuestReadStatus = quests.ReadStatus;
                        foreach (var error in quests.ReadErrors) result.ReadErrors[error.Key] = error.Value;
                    }, result.ReadErrors,
                    error => Log.ErrorOnce($"[RIMAPI] Quest collection failed: {error}", "RIMAPI.quest.collection".GetHashCode())))
                    result.QuestReadStatus = "unavailable";
                ApiResult<List<LiveTraderDto>> trade = LiveTradeAutomationHelper.GetOpportunities(mapId);
                if (trade.Success) result.TradeOpportunities = trade.Data;
                else result.ReadErrors["trade"] = string.Join("; ", trade.Errors);
                if (result.ReadErrors.Count > 0) result.ReadStatus = "partial";
                return ApiResult<EventContextDto>.Ok(result);
            }
            catch (Exception ex)
            {
                return ApiResult<EventContextDto>.Fail(ex.Message);
            }
        }

        private static List<string> ReadLetterOptions(ChoiceLetter letter)
        {
            try
            {
                var options = Traverse.Create(letter).Property("Choices").GetValue<IEnumerable<DiaOption>>();
                // A choice letter is not backed by Dialog_NodeTree. Only expose
                // entries with an actual action; a link-only/close entry cannot
                // be activated safely through the letter endpoint.
                return options?.Where(option => option != null && !option.disabled
                    && Traverse.Create(option).Field("action").GetValue<Action>() != null)
                    .Select(option => Traverse.Create(option).Field("text").GetValue<string>())
                    .Where(label => !string.IsNullOrWhiteSpace(label)).ToList() ?? new List<string>();
            }
            catch
            {
                return new List<string>();
            }
        }

        public static ApiResult ChooseLetterOption(LetterChoiceRequestDto request)
        {
            try
            {
                if (request == null || string.IsNullOrWhiteSpace(request.OptionLabel))
                    return ApiResult.Fail("Letter ID and option label are required.");
                var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>()
                    .SingleOrDefault(row => row.ID == request.LetterId);
                if (letter == null) return ApiResult.Fail("Choice letter is no longer present.");
                if (letter.quest != null && !letter.quest.EverAccepted)
                    return ApiResult.Fail("quest_offer_review_required_use_quest_accept");
                if (request.LetterText != null && letter.Text != request.LetterText)
                    return ApiResult.Fail("The choice letter changed before the option was selected.");
                var options = Traverse.Create(letter).Property("Choices").GetValue<IEnumerable<DiaOption>>()
                    ?.Where(option => option != null && !option.disabled
                        && Traverse.Create(option).Field("text").GetValue<string>() == request.OptionLabel).ToList();
                if (options == null || options.Count != 1)
                    return ApiResult.Fail("Requested enabled letter choice is no longer unique.");
                // DiaOption.Activate assumes an owning Dialog_NodeTree when resolveTree is set.
                // ChoiceLetter builds options without a dialog, so invoke its action directly.
                Action action = Traverse.Create(options[0]).Field("action").GetValue<Action>();
                if (action == null)
                    return ApiResult.Fail("Selected letter choice has no direct action.");
                action();
                return ApiResult.Ok();
            }
            catch (Exception ex)
            {
                Exception cause = ex.GetBaseException();
                Verse.Log.Error($"[RIMAPI] Letter choice failed: {ex}");
                return ApiResult.Fail($"Letter choice failed: {cause.GetType().Name}: {cause.Message}");
            }
        }

        public static ApiResult AcceptQuest(QuestActionRequestDto request)
        {
            try
            {
                if (request == null) return ApiResult.Fail("quest_request_required");
                Quest quest = Find.QuestManager.QuestsListForReading.FirstOrDefault(q => q.id == request.QuestId && !q.Historical && !q.hidden && !q.hiddenInUI);
                if (quest == null) return ApiResult.Fail("The selected active quest no longer exists.");
                if (quest.EverAccepted) return ApiResult.Ok();
                Pawn accepter = request.AccepterPawnId.HasValue ? PawnHelper.FindPawnById(request.AccepterPawnId.Value) : null;
                string error = QuestOfferHelper.Validate(quest, request, accepter);
                if (error != null) return ApiResult.Fail(error);
                QuestOfferHelper.SelectRewards(quest, request);
                // Reward selection may change the active requirement parts.
                if (!QuestUtility.CanAcceptQuest(quest).Accepted || (quest.RequiresAccepter
                    && (accepter == null || !QuestUtility.CanPawnAcceptQuest(accepter, quest))))
                    return ApiResult.Fail("quest_selected_reward_requirements_not_met");
                quest.Accept(accepter);
                return ApiResult.Ok();
            }
            catch (Exception ex)
            {
                Exception cause = ex.GetBaseException();
                Verse.Log.Error($"[RIMAPI] Quest acceptance failed: {ex}");
                return ApiResult.Fail($"Quest acceptance failed: {cause.GetType().Name}: {cause.Message}");
            }
        }

        public static QuestDto ToQuestDto(Quest quest)
        {
            return QuestOfferHelper.Describe(quest);
        }

        public static QuestDto BasicQuestDto(Quest quest)
        {
            // Materialize native getters before projecting labels/targets.
            // Nested mod callbacks cannot invalidate an enumerated scratch list.
            // Cleanup/discard leaves null pawn references in historical parts.
            // Native IncreasesPopulation dereferences them even for expired
            // offers. Historical metadata must not run live part callbacks.
            bool historical = quest.Historical;
            var factions = QuestPublicReadBoundary.Live(historical,
                () => quest.InvolvedFactions?.ToArray() ?? new Faction[0], new Faction[0]);
            var targets = QuestPublicReadBoundary.Live(historical,
                () => quest.QuestLookTargets?.ToArray() ?? new GlobalTargetInfo[0], new GlobalTargetInfo[0]);
            return new QuestDto
            {
                Id = quest.id,
                QuestDef = quest.root?.defName ?? "Unknown",
                Name = quest.name,
                Description = quest.description.ToString(),
                State = quest.State.ToString(),
                ExpiryHours = !quest.EverAccepted && quest.acceptanceExpireTick >= 0
                    ? (float?)(GameTypesHelper.TicksToDays(quest.TicksUntilExpiry) * 24) : null,
                HasOfferExpiry = !quest.EverAccepted && quest.acceptanceExpireTick >= 0,
                AcceptedHoursAgo = quest.EverAccepted ? (float?)(GameTypesHelper.TicksToDays(quest.TicksSinceAccepted) * 24) : null,
                Reward = QuestPublicReadBoundary.Live(historical,
                    () => GameEventsHelper.GetQuestRewardString(quest), new List<string>()),
                EverAccepted = quest.EverAccepted,
                RequiresAccepter = QuestPublicReadBoundary.Live(historical, () => quest.RequiresAccepter, false),
                IncreasesPopulation = QuestPublicReadBoundary.Live(historical, () => quest.IncreasesPopulation, false),
                Tags = quest.tags?.ToList() ?? new List<string>(),
                InvolvedFactions = quest.root?.hideInvolvedFactionsInfo == true ? new List<string>() :
                    factions.Select(f => f?.Name).Where(s => !string.IsNullOrEmpty(s)).ToList(),
                LookTargets = targets.Select(target =>
                {
                    WorldObject world = target.WorldObject;
                    Site site = world as Site;
                    return new QuestTargetDto
                    {
                        WorldObjectId = world?.ID,
                        ThingId = target.Thing?.thingIDNumber,
                        Tile = target.Tile.Valid ? (int?)target.Tile : null,
                        Label = world?.LabelCap ?? target.Thing?.LabelCap,
                        WorldObjectType = world?.GetType().Name,
                        EstimatedThreatPoints = site?.ActualThreatPoints ?? 0f,
                    };
                }).ToList(),
            };
        }
    }
}
