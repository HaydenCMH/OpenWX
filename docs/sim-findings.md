# Sim findings

What Prepar3D was observed to do. This file outranks CLAUDE.md and the ESP docs on sim behaviour.
Record only observations: the P3D build, the exact string and the result.

All entries: Prepar3D v5 5.4.9.28482, 2026-12-23, parked at KRND (29.5154, -98.2803, ground 232 m),
from `wxctl probe`. "Read back" means the string from `WeatherRequestObservationAtStation`.

## Stations

- **A station sets and reads back, and `Q***` IDs work.** `QWXA` and a grid `QWXA`-`QWXI` were created, set, read and removed.
- **`WeatherCreateStation` altitude is in metres.** Sending 656 (200 m in feet) read back `&A656`; sending 232 read back `&A231`.
- Creating a station that exists raises `WEATHER_UNABLE_TO_CREATE_STATION`. Setting it afterwards works.
- **Neighbouring stations blend in.** With `QWXA` at the aircraft set to `27015KT`, ambient wind was 13.9 kt; with `09030KT`, 27.8 kt. Both are 93%. In global mode `18020KT` gave 19.9 kt. Inferred: the sim's own calm stations nearby supply the rest, so they must be set too.
- With nine probe stations clear, setting only the sim's own `KRND` to `8ST030` left the interpolated weather at the aircraft `CLR`.

## Strings

- **Negative temperatures: use a minus.** `-05/-10` and `M05/M10` both read back `-5/-10` at the surface, but in winds aloft `M` loses data: `@@@ 30 09 280 25 | 100 M05 290 40 | ...` kept only the first of five layers.
- **Both winds-aloft forms survive**, and the sim converts each to the other on read-back.
  - `@@@` altitudes are above sea level. `&A` altitudes, for wind and temperature, are above the station: `@@@ 30` (914 m) at a 656 m station read back `&A257`.
  - `@@@` also makes the sim invent light turbulence (`28025KT&A257LG`) and random dew points. `&A` keeps the turbulence and shear we send (`29040KT&A3000MM`), but needs separate `&A` temperature layers: without them every aloft temperature read back as the surface 15 C.
- Forty `@@@` layers survived (1,904 characters read back). Layers below the station elevation replaced the surface temperature (`15/05` became `13/03`), so do not send them.
- **An invalid string is not rejected.** `QWXA 000000Z THIS IS NOT WEATHER` raised no exception within 1 s and reset the station to `18000KT ... 100KM ... CLR 15/12 Q1013`. Our encoder is the only safeguard.
- Visibility takes `0800NDV` and `05000NDV`; they read back as `0800` and `5000`.
- The base of the first visibility layer is ignored: `&B0` came back as `&B-2156`, which is 1,500 m below sea level.
- `FG` was dropped (sent with `0800NDV`); `+TSRA` with a rain cloud was kept.
- Cloud turbulence `N` on `CU` and `ST` often comes back as `L` or `M`, and differs between identical sends. It stayed `N` on `CI`. `H` on a `CB` was kept.
- Pressure reads back as whole hPa, but `A2980` gave 1009.4 hPa ambient and `A2990` in global mode gave 1012.5, so the finer value is used.

## Changes over time

- **Wind, temperature and pressure step.** From `27015KT 15/05 A2980` to `09030KT 05/00 A3010`, ambient values had fully changed at the first sample, 1 s later. Our smoothing must do all the work.
- **Cloud merging (`Seconds` above 0) works with legacy clouds only.** See the two cloud sections. In both modes the station goes on reading back its old cloud (`CLR` or `3CU040`) while the interpolated weather already gives the new one, so do not use station read-back to check a merge.

## Volumetric clouds

Seen in window captures (about 20:30-20:45Z), nine stations 10 NM apart, aircraft at the middle one.
`Prepar3D.cfg` had `CloudQuality=4` and `EnhancedAtmospherics=1` when read before and after them, so these are volumetric clouds.

- **Where the setting lives:** the "Volumetric Clouds:" slider in P3D's graphics settings, saved as `CloudQuality` under `[WEATHER]` in `Prepar3D.cfg`. 0 is presumably off; not tested. It is separate from the Enhanced Atmospherics checkbox: the v5.2 release notes say that works with legacy clouds too. So the engine may be able to read the mode instead of asking.
- **P3D says itself that stations need legacy clouds.** Its weather screen's tooltip reads: "Select weather stations. Only supported when Volumetric Clouds are disabled."

- **The sky is drawn from the previous distinct cloud state.** The sim's data changes at once, but the picture is one change behind, however long you wait (watched for 14 s):
  - `CLR` then `8ST040`: sky stays clear, ground stays sunny. Then `CLR`: the overcast's shadow appears under a clear sky. Then `3CU040` after `8ST080`: the overcast is drawn, not the cumulus.
  - Sending the same strings again changes nothing. Nor does a wind-only change (`27010KT` to `27011KT`).
  - Changing the cloud base by 100 ft redraws, and shows the state before it, which looks right.
- A merge (5 s, watched for 20 s; 15 s, watched for 20 s) causes no redraw at all.
- **Workaround, confirmed:** send a near-copy, wait, then send the real sky. `8ST040` then `8ST041` works with gaps of 0.2, 0.5, 1 and 3 s, but not in the same burst. For a clear sky, `1CI390` then `CLR` works with 0.2, 0.5 and 1 s.
  - Side effect: the first send draws the state before it, so an unrelated sky can flash up for the length of the gap. Two redraws also cost more: longest frame 83-90 ms.
  - `probe clouds` uses this now. Captures every second showed the expected sky within 1-2 s of each change, and no visible change for a repeat, a wind-only update or a 15 s merge.
- **One sky everywhere, as far as seen:** with `8ST080` 10 NM ahead and `CLR` overhead, sent in two steps, no cloud was drawn ahead. With `8ST080` overhead and `CLR` ahead, the overcast reached the horizon. One heading only. The data stayed separate per station: the interpolated weather at the aircraft was `CLR` in the first case.
- Frame gaps, at a steady 22 ms median: longest 24 ms at baseline; 64-71 ms for most updates of nine stations without a merge, even with identical strings or only a wind change.
- What the user saw in `probe clouds` at 20:23Z, labelled legacy but probably volumetric, as the saved setting was 4 before and after: clear, instant solid overcast, instant clear, no flicker, no fade, clear at the end. That version sent each change once, so which step each picture belonged to is uncertain.

## Legacy clouds

`CloudQuality=0`, `EnhancedAtmospherics=1`, 20:41-20:44Z. Same place, station grid and capture method, one capture a second.

- **Every change draws at once, and the right one.** `CLR`, `8ST040`, `3CU040` and back were each correct in the first capture, 0.8 s after a single send. No near-copy is needed.
- **Merging fades properly.** `CLR` to `8ST040` with 10 s: the ground shadow came at once, cloud began to show after about 5 s and was complete by about 13 s. Longest frame in a 15 s merge: 25 ms, the same as no change.
- **Stations keep different skies.** With `8ST080` 10 NM ahead and `CLR` overhead, a thin line of cloud stood on the horizon ahead. The other way round, cloud overhead thinned out to clear sky ahead. Judged from stills on one heading.
- `8ST` is not solid: gaps of blue remain. `CLR` still shows faint cirrus streaks that never change; cause unknown, possibly the sky texture.
- Unmerged updates of nine stations: longest frame 59-61 ms, again even with identical strings or only a wind change.

## What M0 settled

| Question | Answer |
|---|---|
| Does a station set and read back? | Yes |
| Negative temperatures | Minus |
| Winds aloft | Both forms survive. Use `&A` with `&A` temperature layers: no invented turbulence |
| `Q***` stations | Work |
| Several stations, legacy clouds | Each keeps its own sky: `StationGrid` confirmed |
| Several stations, volumetric clouds | One sky, following the aircraft: `SingleField` confirmed. Send each cloud change twice |
| Visible redraw or stutter | One frame of about 60 ms per unmerged update (85-90 ms for a double send). Legacy merges cost nothing. The user saw no flicker on repeats |
