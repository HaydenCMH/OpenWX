# Sim checks

Visual checks that need a person at the sim. Record results in sim-findings.md.

## M0-1: clouds with several stations — waiting on the user

Run twice, once per cloud setting, on the same flight.

- **Location:** any airport in open terrain, daytime, parked on the runway. The outside view should show the horizon.
- **Settings:** close other weather add-ons. First run with volumetric clouds off, second with them on. Note whether Enhanced Atmospherics is on.
- **Command:** `wxctl probe clouds --label legacy`, then `wxctl probe clouds --label volumetric`. Keep the sim window in front and unpaused. Each run takes about 3 minutes.
- **Look for:** the console prints what to look for at each 20-second step. Look west during "Overcast at the 3 western stations only". Note:
  1. Can you see overcast to the west and scattered cumulus overhead at the same time?
  2. Do clouds flicker, pop or redraw when the same strings are sent again, or when only the wind changes?
  3. Is the 60-second merge gradual, or a sudden swap?
