using System;
using RIMAPI.Core;
using RIMAPI.Helpers;
using RIMAPI.Models;
using RimWorld;
using Verse;

namespace RIMAPI.Services
{
    public class GameStateService : IGameStateService
    {
        public ApiResult<GameStateDto> GetGameState()
        {
            try
            {
                return ApiResult<GameStateDto>.Ok(GamePlayHelper.GetGameStateDto());
            }
            catch (Exception ex)
            {
                LogApi.Error($"Error getting game state: {ex}");
                return ApiResult<GameStateDto>.Fail($"Failed to get game state: {ex.Message}");
            }
        }

        public ApiResult SetGameSpeed(int speed)
        {
            try
            {
                var requested = unchecked((TimeSpeed)speed);
                if ((int)requested != speed || !Enum.IsDefined(typeof(TimeSpeed), requested))
                    return ApiResult.ValidationFail($"game_speed_invalid: requested={speed}");

                var ticks = Find.TickManager;
                var before = ticks.CurTimeSpeed;
                if (before == requested)
                    return ApiResult.Ok();

                // The native setter may ignore input while the player lacks control.
                // Acknowledge the selected speed, not future tick advancement.
                ticks.CurTimeSpeed = requested;
                var observed = ticks.CurTimeSpeed;
                if (observed == requested)
                    return ApiResult.Ok();

                return ApiResult.Fail(
                    $"game_speed_not_applied: requested={speed}; before={(int)before}; observed={(int)observed}"
                );
            }
            catch (Exception ex)
            {
                return ApiResult.Fail($"game_speed_failed: requested={speed}; exception={ex.GetType().Name}");
            }
        }

        public ApiResult GoToMainMenu()
        {
            LongEventHandler.ExecuteWhenFinished(() => GenScene.GoToMainMenu());
            return ApiResult.Ok();
        }

        public ApiResult QuitGame()
        {
            LongEventHandler.ExecuteWhenFinished(() => Root.Shutdown());
            return ApiResult.Ok();
        }

        public ApiResult GameSave(GameSaveRequestDto body)
        {
            try
            {
                if (body == null) return ApiResult.ValidationFail("request body is required");
                if (Current.Game == null) return ApiResult.Fail("No active game is currently running.");
                if (GameDataSaveLoader.SavingIsTemporarilyDisabled) return ApiResult.Fail("Saving is temporarily disabled.");

                bool permadeath = Current.Game.Info.permadeathMode;
                if (!permadeath && string.IsNullOrWhiteSpace(body.FileName))
                    return ApiResult.ValidationFail("file_name is required");

                string saveName = permadeath
                    ? Current.Game.Info.permadeathModeUniqueName
                    : GenFile.SanitizedFileName(body.FileName);

                if (string.IsNullOrWhiteSpace(saveName)) return ApiResult.ValidationFail("file_name is required");

                LongEventHandler.ExecuteWhenFinished(() =>
                {
                    LongEventHandler.QueueLongEvent(() => GameDataSaveLoader.SaveGame(saveName), "SavingLongEvent", false, null);
                    Messages.Message("Game saved as: " + saveName, MessageTypeDefOf.SilentInput);
                });

                return ApiResult.Ok();
            }
            catch (Exception ex)
            {
                return ApiResult.Fail($"Failed to initialize game save: {ex.Message}");
            }
        }

        public ApiResult GameLoad(GameLoadRequestDto body)
        {
            try
            {
                if (body == null || string.IsNullOrWhiteSpace(body.FileName))
                    return ApiResult.ValidationFail("file_name is required");
                string filePath = GenFilePaths.FilePathForSavedGame(body.FileName);
                if (!System.IO.File.Exists(filePath)) return ApiResult.Fail($"Save file not found: {body.FileName}.rws");

                LongEventHandler.ExecuteWhenFinished(() =>
                {
                    if (!body.CheckVersion)
                    {
                        GameDataSaveLoader.LoadGame(body.FileName);
                    }
                    else if (body.SkipModMismatch)
                    {
                        PreLoadUtility.CheckVersionAndLoad(filePath, ScribeMetaHeaderUtility.ScribeHeaderMode.Map,
                            () => GameDataSaveLoader.LoadGame(body.FileName), skipOnMismatch: true);
                    }
                    else
                    {
                        GameDataSaveLoader.CheckVersionAndLoadGame(body.FileName);
                    }
                });

                return ApiResult.Ok();
            }
            catch (Exception ex)
            {
                return ApiResult.Fail($"Failed to load game: {ex.Message}");
            }
        }

        public ApiResult GameDevQuickStart()
        {
            try
            {
                LongEventHandler.QueueLongEvent(() =>
                {
                    Root_Play.SetupForQuickTestPlay();
                    PageUtility.InitGameStart();
                }, "GeneratingMap", true, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
                return ApiResult.Ok();
            }
            catch (Exception ex) { return ApiResult.Fail(ex.Message); }
        }

        public ApiResult GameStart(NewGameStartRequestDto request)
        {
            try
            {
                LongEventHandler.QueueLongEvent(() =>
                {
                    GamePlayHelper.InitGameFromConfiguration(request);
                    PageUtility.InitGameStart();
                }, "GeneratingMap", true, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
                return ApiResult.Ok();
            }
            catch (Exception ex) { return ApiResult.Fail(ex.Message); }
        }

        public ApiResult<GameSettingsDto> GetCurrentSettings()
        {
            return ApiResult<GameSettingsDto>.Ok(GamePlayHelper.GetCurrentSettings());
        }

        public ApiResult<bool> ToggleRunInBackground()
        {
            Prefs.RunInBackground = !Prefs.RunInBackground;
            Prefs.Save();
            return ApiResult<bool>.Ok(Prefs.RunInBackground);
        }

        public ApiResult<bool> GetRunInBackground()
        {
            return ApiResult<bool>.Ok(Prefs.RunInBackground);
        }
    }
}