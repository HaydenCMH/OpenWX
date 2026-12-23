# Sim checks

Visual checks that need a person at the sim. Record results in sim-findings.md.

## M0-1: clouds with several stations — volumetric done; legacy waiting on the user to turn the Volumetric Clouds slider off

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
