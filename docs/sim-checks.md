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
  3. When the sky changes, at most every 10 minutes, how does it look? Does an odd sky flash up for about a second?
  4. Do cloud base and cover match the METAR of the airport below?

## M3-2: live weather with legacy clouds — waiting for the user

Nothing in `StationGrid` has been seen with legacy clouds, and the cost of creating a station was only measured with volumetric ones.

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
- **Look for:** rain on the ground and while climbing between the layers, and none above the thickest one. Does a sky reported as overcast hide the sun?

## M5-1: cloud tops set by default — waiting for the new add-on in P3D

Tops are estimated and sent with the rest of the weather in one go. Only stand-ins have tried that: the earlier trial set clouds alone, through an older version of the add-on.

- **Before:** close P3D, copy `WxClouds.dll` and `add-on.xml` from `out/addon/P3D Live Weather/` over the installed ones, start P3D, load a flight.
- **Settings:** volumetric clouds on, Enhanced Atmospherics as usual.
- **Commands:** `wxctl probe tops`, then `wxctl run` for a flight of an hour or more.
- **Look for:**
  1. The probe passes. If "tops are still ours after 3 s" fails, P3D applies the text later than the clouds, and the two must be sent apart.
  2. `wxctl run` says "Setting the height of cloud tops."
  3. While the wind changes every second, the clouds do not flicker between two heights, and nothing stutters. P3D draws one state behind, so it may show the text's own tops.
  4. A climb through a deck: does it end near the top that `wxctl plan` gives?
  5. The sky above clouds is not grey, after clear weather most of all: clear skies are sent after a thin high cloud, which left a grey sky in the trial.
