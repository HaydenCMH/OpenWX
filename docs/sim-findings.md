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
- **Cloud merging (`Seconds` above 0) does not work as documented.** The stations never take the new cloud, while the interpolated weather reports it within 3 s:
  - `CLR` to `8ST040` with 10 s: at 3, 8 and 14 s the station read `CLR` and the interpolated weather `8ST047`.
  - `3CU040` to `8ST040` with 10 s: the same, with the station staying at `3CU040`.
  - `CLR` to `8ST030` with 15 s, legacy clouds: the user saw the sky stay clear for the whole 20 s step.
  - With 0 s, the station, the interpolated weather and the sky all change at once.

## Clouds

- Different skies at different stations hold in the sim's data: with `8ST030` at the three western stations (30 NM away) and `CLR` elsewhere, the west read back overcast and the aircraft's interpolated weather was `CLR`.
- Frame gaps, at a steady 22 ms median: baseline longest 24 ms; 24-71 ms over the steps that set all nine stations without a merge: 64-71 ms in five of them, **including identical strings and a wind-only change**; 24-25 ms in the first clear sky and in overcast to the west only; 34 ms for the 60 s merge. Single run, cloud setting not confirmed.

- **Legacy clouds, seen by the user (20:23Z):** `CLR` to `8ST030` and back, with 0 s, is instant. Sending the same overcast again, or changing only the wind, shows no flicker or redraw, although the longest frame was 65 ms.
- The user saw no cloud with `8ST030` at the western stations only. This does not show that mixed skies fail: at 30 NM that cloud is about 1 degree above the horizon.

## Still open for M0

- Can neighbouring stations show different skies at once? `probe clouds` now uses 10 NM and an 8,000 ft base so the answer is visible.
- Everything above with volumetric clouds.
