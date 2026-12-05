# Set up or upgrade RimWorld Autopilot for Windows 1.7.5028 rev893

**In Autopilot 0.0.10, the setup assistant gets the required mods for you.** Your saves are not part of the installation.

## Windows installer

1. Close RimWorld and stop Laya and the observer. Run the [current Windows installer](https://github.com/Georgy-hook/rimworld-autopilot/releases/latest/download/RimWorld-Autopilot-Installer.exe) as the Windows user who plays the game. You can install over 0.0.8 or 0.0.9. Leave the configuration option selected on the last page, or open **Settings → Open setup assistant** later.
2. Select your actual game folder (in Steam: **RimWorld → Manage → Browse local files**). It contains `RimWorld.exe`. Use the same Windows account for any elevation prompt. Select **Install Autopilot**.
3. If the game needs changes, the assistant asks first. Review the listed mod directories and profile files, and choose **Yes** to proceed. **No** cancels this setup attempt. You do not need to download a ZIP, enable the mods by hand or move anything into `Mods`. Keep the backup path shown by setup.
4. After setup succeeds, launch RimWorld yourself. Load a copy of a compatible colony, then open the panel and select **Start Laya** when you want it to take control. Setup does not start the game or direct a colony.

**По-русски.** Закройте RimWorld и остановите Laya. Установите новую версию приложения, откройте **Настройки → Открыть помощник установки**, выберите папку с `RimWorld.exe` и нажмите **Установить Autopilot**. Помощник покажет, что изменится. Нажмите **Да**, если согласны: RIMAPI и Harmony будут подготовлены, проверены и установлены автоматически. Сохраните путь к резервной копии. Если всё уже правильно установлено, моды заново не скачиваются. После установки откройте игру обычным способом; лучше начать с копии сохранения.

## What gets installed

- **RIMAPI 1.12.0.1**, the ordinary Autopilot fork. The assistant uses the exact mod included in the app when available. Otherwise it downloads the same [pinned binary archive](https://github.com/Georgy-hook/rimworld-autopilot/releases/download/v0.0.9/RIMAPI-Autopilot-1.12.0.1-RW1.7.zip) (SHA-256 `b09c6373d012712e0435909ec228240a7d3745c0ff779fefeff8268194a2873b`). The 1.6 DLL and stock upstream RIMAPI are not substitutes.
- **Harmony for RimWorld 3.0.4.0** from the [maintainers' official release](https://github.com/pardeike/HarmonyRimWorld/releases/tag/v3.0.4.0). The ZIP's SHA-256 is `11915764d4546c487a897b014aff5669feaaa2dcb5d7ea917c46fc2a38d30d69`. Only the ten files needed for this 1.7 installation are selected, including the license. Harmony is not included in the Autopilot download.
- Only the required changes to `Mods/RIMAPI`, `Mods/Harmony` and the normal Windows profile's `Config/ModsConfig.xml` and `Config/Mod_RIMAPI_RIMAPI_Mod.xml`. RIMAPI is configured for loopback `127.0.0.1:8765` with caching off. Existing correct files are left alone. The Python environment and Laya model are separate; first-time model setup still needs internet access.

The supported game is **Windows RimWorld 1.7.5028 rev893**, with exactly Core, Royalty, Ideology, Biotech and Anomaly installed. The verified active order is Harmony → Core → Royalty → Ideology → Biotech → Anomaly → RIMAPI. Setup does not download DLC, disable unrelated mods, remove Workshop subscriptions, change Steam branches or convert saves. If an incompatible installation or a second copy of an active mod is reported, resolve the conflict yourself or keep your existing loadout. Do not grant broad write permissions to Steam.

## Source installation

In a user-writable source checkout with Python 3.10–3.12, run:

```powershell
$game = Read-Host 'RimWorld installation folder'
.\Install.ps1 -RimWorldPath "$game" -Device auto -InstallMods
```

`-InstallMods` explicitly approves the mod and profile changes for the selected game. Without it, setup reports any needed changes instead of making them; a ready 1.7 game needs no flag. For inspection only, `py -3.12 .\rimworld_installation.py --setup-check --validate "$game"` checks the **already installed** setup. A successful `--launch-check --running` additionally requires the selected game, ordinary profile and matching local listener. The 1.6 install branch is unchanged.

## Backup and recovery

Keep the backup path reported by setup. The Windows assistant uses `mod-backups` under the panel's data directory; the source command uses `mod-backups` under its application directory. Each dated backup contains `manifest.json` and `RESTORE.txt`. With the game and workers closed, follow those instructions to restore only the changed mod folders and configuration files from `original/`. A target recorded as previously absent should be absent again after undoing the change. Do not merge old and new folders, or remove saves or `Prefs.xml`. If setup reports an interrupted installation, inspect the reported backup before retrying. A mod backup is **not** a downgrade of RimWorld.

Setup recognizes the pinned current packages and known legacy packages, including the Windows installers' 0.0.8 and 0.0.9 RIMAPI payloads. It will not overwrite unknown or locally edited mod folders. Move such a folder to a backup outside the game yourself if you deliberately want to replace it, then reopen setup to review a new plan.

If a download or checksum check fails, setup stops before installing those packages; retry when the network is available. Do not replace the pinned URLs or bypass verification. For a deliberately offline, manual mod workflow only, `Prepare-RimWorld17.py --help` describes how to prepare the same two known ZIPs in a new folder. This is optional and not a prerequisite for normal installation.
