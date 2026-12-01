# rFactor 2 Open-Meteo Weather Link (rF2OpenMeteoweather / rF2OpenMeteosender)

A plugin and sender app set that fetches past real weather (Open-Meteo archive data) and replays it as the weather (temperature, rain, cloud cover, wind) during rFactor 2 sessions.

## Installation

### 1. Build

- Sender app: run `build.bat` in the `rF2OpenMeteosender` folder to generate `publish\rF2OpenMeteosender.exe`.
  - This exe requires the **.NET 8 Desktop Runtime**. For PCs without the runtime, `build_full.bat` generates a self-contained build.
- Plugin: open `rF2 Example Plugin #7\VC11\InternalsPlugin.vcxproj` in Visual Studio 2022 and build **Release / x64** to generate `rF2OpenMeteoweather.dll`.

### 2. Place the files

Copy these three files into rFactor 2's `Bin64\Plugins` folder:

- `rF2OpenMeteoweather.dll` (plugin)
- `rF2OpenMeteosender.exe` (sender app)
- `rF2OpenMeteoweather.ini` (settings file)

### 3. First-run preparation

- Load the course you want weather for in rFactor 2 once with the target profile (needed to obtain the course coordinates).
- An internet connection is required to fetch the weather.

## Uninstallation

Delete the following files from the `Bin64\Plugins` folder:

- `rF2OpenMeteoweather.dll`
- `rF2OpenMeteosender.exe`
- `rF2OpenMeteoweather.ini` (if you also want to remove the settings)
- `rF2OpenMeteoweather.log` (if it has been generated)

Nothing is written to the registry or to other folders.

## Usage

1. Start rFactor 2 (the plugin is loaded).
2. Start `rF2OpenMeteosender.exe`.
3. Set the parameters as needed (values are saved automatically and restored on the next launch).
4. Press the button for how you want to choose the date. Coordinate lookup, weather fetching, and sending to rFactor 2 all run automatically.
   - **Manual**: uses the weather of the date selected in "Start date".
   - **Random**: picks the whole date at random (the chosen date is not shown on screen).
   - **Random year only**: keeps the month/day of "Start date" and randomizes only the year (the date is not shown on screen).
   - **From GDB**: uses the weather of the RaceDate (the track's default race date) written in the course's GDB.
   - **From GDB (random year)**: uses the month/day of RaceDate with a randomized year (the date is not shown on screen).
5. When "All processing is complete." is shown, you are done. You may close the app after sending. The weather keeps changing until rFactor 2 exits. If you send different weather again while driving, it switches to the new weather from the current in-game time.

Notes:

- Due to the Open-Meteo archive's limits, the date must be **at least 4 days before today**.
- The Practice / Qualify / Warmup start times are decided automatically. They are resolved in the order: profile (JSON) settings, then the course's GDB, then the in-use mod's rFm, then the defaults (Practice 13:00 / Qualify 13:00 / Warmup 9:30). There are no GUI fields for them.

## Parameter descriptions

### On-screen fields

| Field | Description |
|---|---|
| Start date | The date used in Manual mode. Also the month/day basis for Random year only. Must be at least 4 days before today. |
| UserData folder name | The profile folder name inside `rFactor 2\UserData`. Used to locate the profile JSON that provides the course coordinates and session start times. |
| Latitude / Longitude | The location to fetch weather for. Normally filled in automatically with the course coordinates; you can also type values manually. |
| Race start time | The Race session start time (HH:mm). The weather data advances starting from this time. |
| Time Scale | The in-game time progression multiplier. It must match the Time Scale setting in rFactor 2 itself, otherwise the weather progression will drift from the in-game clock. |
| Qualify start day | Which day of the weather data the Qualify session starts on (Day 1 / Day 2 / Day 3). |
| Warmup start day | Which day of the weather data the Warmup session starts on (Day 1 / Day 2 / Day 3). |
| Race start day | Which day of the weather data the Race session starts on (Day 1 / Day 2 / Day 3). TestDay / Practice always start on Day 1. |
| Log output | Whether the plugin writes its log (`rF2OpenMeteoweather.log`). Leaving it on is normally fine. |
| Exit the app after processing | When on, the app deletes the fetched CSV and exits without showing the completion message when processing finishes. |
| Rainfall for 100% (mm/h) | The precipitation amount at which the in-game rain reaches 100%. Lower values make even light rain fall heavily in game (default 20). |
| Weather update interval (sec) | How often the in-game weather target values switch (1 to 3600). Larger values make the weather change more slowly (default 1). |

### Settings file (rF2OpenMeteoweather.ini)

Values set on screen are saved to this file automatically. You can also edit it by hand (close both the app and the plugin/game before editing).

- `[rF2OpenMeteoweather]` section (all keys are in this single section)
  - `RainMmHForFullScale`: same as "Rainfall for 100% (mm/h)". Used as the initial value when the plugin starts.
  - `UserDataFolder`: UserData folder name
  - `RaceStartTime`: race start time
  - `TimeScale`: Time Scale (x1, x2, ...)
  - `QualifyDayOffset` / `WarmupDayOffset` / `RaceDayOffset`: each session's start day (0 = Day 1, 1 = Day 2, 2 = Day 3)
  - `UpdateIntervalSeconds`: weather update interval (seconds)
  - `LogEnabled`: log output (1 = on, 0 = off)
  - `CloseAfterRun`: exit the app after processing (1 = on, 0 = off)
  - `Language`: the sender app's display language (`ja` = Japanese, `en` = English). The change takes effect after restarting the app. For the Japanese readme, see `README.md`.
