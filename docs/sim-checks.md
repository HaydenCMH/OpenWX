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
- **Settings:** volumetric clouds on, other weather add-ons closed, no time acceleration (not supported until M4).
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
