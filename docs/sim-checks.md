# Sim checks

Visual checks that need a person at the sim. Record results in sim-findings.md.

## M0-1: clouds with several stations — done 2026-12-23, see sim-findings.md

Run twice, once per cloud setting, on the same flight.

- **Location:** any airport in open terrain, daytime, parked on the runway. The outside view should show the horizon.
- **Settings:** close other weather add-ons. First run with volumetric clouds off, second with them on. Note whether Enhanced Atmospherics is on.
- **Command:** `wxctl probe clouds --label legacy`, then `wxctl probe clouds --label volumetric`. Keep the sim window in front and unpaused. Each run takes about 75 seconds.
- **Look for:** the top of the sim window names each step and what to watch. Note:
  1. Does the sky go clear, then solid overcast, then clear again? At once or gradually?
  2. Do clouds flicker or redraw when the same overcast is sent again, or when only the wind changes?
  3. Is the 15-second merge gradual, or a sudden swap?
  4. In the last step, looking west: is there cloud there with clear sky overhead?

Claude can capture the sim window, so this check needs the user only to switch the cloud setting, keep the window uncovered, and judge flicker.

## M3-1: live weather in flight, volumetric clouds — waiting for the user

- **Location:** any flight of 30 minutes or more with cloud about, in daylight. A climb to cruise and a descent show the most.
- **Settings:** volumetric clouds on, other weather add-ons closed.
- **Command:** `wxctl run`, once the flight has loaded. Leave it running and stop it with Ctrl+C.
- **Look for:**
  1. Does the sim ever stutter, apart from a moment at the start?
  2. Do wind or airspeed ever jump? The line printed each minute compares the wind felt with the wind sent.
  3. When the sky changes, in small steps at least 30 s apart, how does it look? Does an odd sky flash up for about a second?
  4. Do cloud base and cover match the METAR of the airport below?

## M3-2: live weather with legacy clouds — ground done, waiting for the user in flight

On the ground at KPDC it matched the reports on 2026-12-24, and airports around had their own weather. The cost of creating a station was only measured with volumetric ones.

- **Location:** first near several airports, then over an ocean at least 500 NM from land.
- **Settings:** volumetric clouds off.
- **Command:** `wxctl run --depiction StationGrid`.
- **Look for:** a freeze at the start, and over the ocean one about every 300 NM when a station is created. How long is it? Do clouds fade in, and differ from one airport to the next?

## M4-1: restarts and new flights — waiting for the user

The engine is built to come back by itself, but only stand-ins have tried it: Claude does not close the user's sim or load flights.

- **Location and settings:** any. Repeat step 2 with `--depiction StationGrid` if legacy clouds are used.
- **Command:** `wxctl run`, started before the sim. Leave it running throughout.
- **Do, and look for:**
  1. Start the sim and load a flight. The program says "Connected to Prepar3D", and the weather is set about 5 seconds after the flight has loaded.
  2. Load another flight, far away. It says "A flight was loaded", and the weather there is right within about 10 seconds. If it says "Something else set the sim's weather" and nothing more, that is a bug.
  3. Pick a weather theme in the sim. It says so, and leaves the theme alone.
  4. Quit the sim and start it again. It says "The sim has closed", and later connects again.
  5. End the sim from Task Manager. It notices within about 10 seconds.
  6. Fly at 4x. The wind may change by up to 4 kt a second, and nothing should stutter.

## Rain with legacy clouds — waiting for the user

With volumetric clouds this is done: rain and snow were seen to fall on the ground, and a climb through a raining overcast looked right, both on 2026-12-23.

- **Location:** an airport reporting rain under two or more cloud layers.
- **Command:** `wxctl run --depiction StationGrid`, with volumetric clouds off in P3D's graphics settings.
- **Done:** snow falls on the ground at KPDC under three layers, 2026-12-24.
- **Look for:** rain on the ground and while climbing between the layers, and none above the thickest one. Does a sky reported as overcast hide the sun?

## M5-1: a long flight with all cloud layers — waiting for the user

The rest was seen on 2026-12-24 at KMIE, with the aircraft held still: tops and all layers are drawn, no flicker, no stutter. See `docs/sim-findings.md`.

- **Settings:** volumetric clouds on, Enhanced Atmospherics as usual.
- **Command:** `wxctl run`, for a flight of an hour or more through changing weather, in some of it above FL200.
- **Look for:** no crash, and no message that the cloud add-on does not answer. Can you see the sky change, which it now does in small steps at least 30 s apart? Does it do so too often? Do old clouds stay where the weather reports none? Is there a visible edge at about 10,000 ft above the ground under high cloud, where the haze ends? Is the sky ever grey?

## M5-2: tray app and installer — partly done, waiting on the user

**Seen on 2026-12-24 with 0.5.0:** it installs, starts, waits for P3D and connects by itself. The window, the Start menu entry and the installed apps entry are right, and the add-on file was replaced. At KRND under a clear sky, wind, pressure and visibility matched the METAR. With 0.5.1 at KPDC, clouds and snow arrived and there was no false alarm. Not yet tried: uninstalling, and the "Then" list below.

- **Before:** no `wxctl run`, P3D closed. Open `out/installer/P3DLiveWeatherSetup.exe` from File Explorer and choose Install. Not from a Claude session: Windows would then keep the files and the apps entry private to Claude.
- **Look for:** the app starts, and is in the Start menu and in the list of installed apps with its icon. The window has a dark title bar, buttons light up in orange, and the icon's menu is dark. Its window says it waits for Prepar3D. With P3D and a flight loaded it turns green, shows the nearest report and says the cloud add-on works.
- **Then:** stop and start the weather, switch the cloud setting and back, close the window and open it from the icon, start the app twice, close P3D and start it again, exit.
- **Setup again:** with P3D running, "Update or repair" with the same version works. Uninstall with P3D open says to close it. Uninstall once from setup and once from Windows' list of installed apps. Afterwards the shortcut, the entry, the app and the add-on folder are gone, and settings are still there.

## M5-7: the sim's clock on real time — nothing seen in P3D yet

- **Not known:** whether P3D takes the `ZULU_*_SET` events and `CLOCK_SECONDS_ZERO` as named, whether it reports `ZULU YEAR`, `ZULU DAY OF YEAR` and `ZULU TIME`, and how long it stops when the time changes.
- **Before:** load a flight at another time of day and another date, live weather on. Then tick "Keep P3D on the real time" in the app.
- **Look for:** within about 15 s the date and time are right in UTC, and the local time is right for the place, also in a time zone other than the PC's. The log says so once or twice, not again and again. How long does the picture stop? Are the light and season right?
- **Then:** pause for two minutes and go on: it catches up. Fly at 4x: it stays out of the way until back at 1x. Untick it and set another time: it stays.

## M5-6: icing and turbulence — nothing seen in P3D yet

- **Not known:** how rough each level feels, whether ice forms on the aircraft, and whether P3D keeps `&D304MG` on the surface wind. P3D also adds turbulence of its own in heaped cloud.
- **First, parked (Claude can do this):** read back a string with each turbulence level at the surface and aloft and each icing level in a cloud, then hold the aircraft in each and measure how it moves and whether its ice sensors rise.
- **Then, in flight:** `wxctl plan --lat .. --lon .. --alt ..` names any SIGMET there and gives the levels. Fly through one, and through cloud between 0 and -15 C with anti-ice off.
- **Look for:** is moderate bearable for minutes, also with the autopilot on? Does it come and go gradually? Is calm air calm? Does ice build up in cold cloud, and none outside it? Do the clouds flicker when only their icing changes?

## M5-5: grey overcast — stills done, waiting on the user in flight

- **Done:** measured at KPDC on 2026-12-24 (see "Thin flat cloud above a deck" in sim-findings.md), and climbed through with app 0.5.2 live, in steps: grey, cloud most of the way, clear above from 20,000 ft.
- **Where:** a climb through a thick overcast, best with rain or snow, volumetric clouds, daylight. App 0.5.2 or later.
- **Look for:** is the overcast grey from the ground? Is it cloud nearly all the way up, with some slots of sky? Does it end near the top that `wxctl plan` gives? Does anything flicker or jump on the way, which stills cannot show? Is the sky still right near sunset, and at night?

## M5-4: lower tops for heaped cloud — stills done, waiting on the user in flight

- **Done:** measured on 2026-12-24 (see "height steps" in sim-findings.md). The lowest base in a step takes up to 2,000 ft off the tops.
- **Where:** a normal flight through few, scattered or broken cloud, volumetric clouds, daylight.
- **Look for:** does the cloud start within about 1,000 ft of the reported base? Does P3D's own ATIS still give the reported base? Any fog or icing below the cloud?

## M5-3: small changes of the sky in flight — stills done, waiting on the user in flight

- **Done:** stills at PHLI on 2026-12-24. Heaps shrink in place (see sim-findings.md). `ST` looks solid at any cover.
- **Where:** a normal flight past airports with different skies. Volumetric clouds, daylight.
- **Look for:** can you see the steps, at least 30 s apart, or a flicker at each? Does the sky open or close all at once when it passes from broken to scattered?
