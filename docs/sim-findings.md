# Sim findings

What Prepar3D was observed to do. This file outranks CLAUDE.md and the ESP docs on sim behaviour.
Record only observations: the P3D build, the exact string and the result.

Target build: Prepar3D v5, `Prepar3D.exe` 5.4.9.28482.

## Observed

Nothing yet. No probe has run against the sim.

## Open questions for M0

| Question | Answered by |
|---|---|
| Does a station set and read back? | `probe strings`, "Basic surface weather" |
| Do `Q***` stations work? | `probe strings`, creates and uses `QWXA` |
| Negative temperatures: minus or `M`? | `probe strings`, the two "Negative temperature" cases |
| Which winds-aloft form survives, `@@@` or `&A`? | `probe strings`, the "Winds aloft" cases |
| How many winds-aloft layers survive? | `probe strings`, "Forty winds-aloft layers" |
| Visibility in metres: four digits plus `NDV`, or five digits? CLAUDE.md's `NNNNNDV` can be read either way. | `probe strings`, "Fog" and "Five-digit metres" |
| Is the altitude given to `WeatherCreateStation` in feet or metres? The header does not say. We send feet: a read-back of about 200 confirms it, about 656 means metres. | `probe strings`, "elevation read back" |
| Does the sim smooth a wind change at the aircraft or step it? | `probe strings`, "Wind at the aircraft" |
| Clouds with several stations, legacy and volumetric | `probe clouds`, plus eyes: see sim-checks.md |
| Does an update cause a visible redraw or stutter? | `probe clouds` frame gaps, plus eyes |
