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
- **The conditions section is ignored.** The sim writes its own on read-back, from the cloud layers and the surface temperature. `FG`, `BR`, `BLSN` and `DCFG` were dropped. See "Precipitation".
- Cloud turbulence `N` on `CU` and `ST` often comes back as `L` or `M`, and differs between identical sends. It stayed `N` on `CI`. `H` on a `CB` was kept.
- The top of a `CB` sent as `A` came back as `A`, and its turbulence sent as `N` came back as `H` or `S`.
- The variable-wind range is re-centred on the mean wind, keeping its width: `03007KT 340V060` read back `350V070`.
- Pressure reads back as whole hPa with the decimals dropped, not rounded: `A2988` (1011.85) gave `Q1011`, and `A2953` (1000.00) gave `Q0999`. Even so, `A2980` gave 1009.4 hPa ambient and `A2990` in global mode gave 1012.5, so the finer value is used.

## Precipitation

51 combinations at a test station 180 NM away, `QWXZ 000000Z 27010KT 5000NDV <conditions> 8ST020&ST000RNM<type>000N <temp> A2992`, at `05/03`, `00/-01` and `-05/-06`. From read-back only. What it looks like comes after.

- **The cloud layer alone decides it.** Leaving the conditions out gave the same result as sending them.

| Cloud type sent | Conditions read at 5 C and 0 C | At -5 C |
|---|---|---|
| `R` rain | `RA` | `FZRA` |
| `S` snow | `SN` | `SN` |
| `F` freezing rain | `SN`, and the cloud becomes `S` | `SN` |
| `H` hail | `RA`, and the cloud becomes `R` | `FZRA` |

- So send `R` for freezing rain, never `F`, which turns it into snow. Freezing rain reported at exactly 0 C shows as rain. Hail, ice pellets and drizzle can only be rain, and snow grains only snow.
- Thunder comes from the `CB`: with no conditions sent, a `CB` without precipitation read back `TS`, and one with moderate rain `TSRA`.

### What is drawn

Aircraft on the runway at KMIE, 23:05-23:25Z, global mode, `CloudQuality=4`. Pairs of captures moments apart, counting the pixels that moved on the ground.

- **Rain is drawn only if the lowest cloud layer has it.** `2CU031&CU000RNVN000N 6ST051&ST000RNVN000N 8ST064&ST000RNHR000N` read back `+RA`, with `AMBIENT PRECIP STATE` 4 and rate 3, but nothing fell: 0.01-0.08% moved, at 3,300 and 9,000 m visibility, and with rate `D` too.
- The same sky with the rain in the lowest layer instead: 4.5%. A single layer with rain, at 3,000 or 6,400 ft: 2-6%.
- Rain in all three layers is drawn as well (1.6 and 2.0%), and so is snow in two (4.5%). So we give it to the thickest layer and all below it.
- **Read-back does not show this.** It says `+RA` either way.
- Sent the way the engine does, a near-copy first, rain still falls (1.2-1.7%).
- `10000NDV` gave a clear sky with unlimited visibility and no exception. The encoder uses `KM` from 10 km up, so it never sends that.
- The sun shone through reported overcasts in these captures. That was the missing upper layers: see "Volumetric clouds".
- From the air, with volumetric clouds: see the climb under "Volumetric clouds". Not looked at: rain with legacy clouds.

## Real METARs

`probe airports`, 20:54Z, weather sent for the airports' own stations.

- The five nearest (KRND, KSAT, KSSF, KBAZ, KSKF) matched. All were clear and windy, so this covers wind, gusts, visibility, temperature and pressure only.
- Seventeen distant airports, chosen for rain, snow, thunder, freezing rain, fog, dust and smoke, matched too. The comparison allows for cloud turbulence, dropped pressure decimals and the sim writing its own conditions.
- At the aircraft, 1 NM from KRND (`31017G22KT`, 15 C, 1011.5 hPa): 313/17 and later 313/22 kt, 15.0 C, 1011.5 hPa. Gusts are the likely reason for the change in speed.

## Winds aloft at the aircraft

`probe aloft --lift`, 21:06-21:14Z: 20 airports around KRND, each with 18 or so `&A` wind and temperature layers from GFS, such as `251170KT&A10298NG` and `-41/-49&A10298`. The aircraft was frozen at each height.

- **Strings of 560-609 characters read back in full** at all 20 stations, including winds of 100 kt and more, sent as six digits.
- **Between layers the sim interpolates by height**, in wind and temperature. Settled values against GFS at the same height (sim first): 6,000 ft 32.5 and 32 kt; 10,000 ft 54.8 and 55; 18,000 ft 75.1 and 76; 24,000 ft 116.3 and 117; 30,000 ft 159.7 and 160; 35,000 ft 251/167 and 251/167.
- **After a jump in height, wind speed and temperature lag.** Direction was right at the first sample, 1 s later. Speed and temperature held an in-between value, usually for 2-3 s but in some cases for more than 6 s: at 24,000 ft, coming from 30,000, 127 kt was still shown after 6 s where 116 was right. Not measured in a normal climb.
- Moving the aircraft by `Initial Position` released its parking brake, and it rolled about 270 m before this was noticed. The brake was not read before the first lift; it had not moved for an hour, so it was presumably on. The probe now restores the brake and checks the position.

## How stations blend

From interpolated-weather requests, 21:15-21:50Z, `CloudQuality=4`: over the Gulf of Mexico, the Atlantic, Kansas City and Des Moines.

- **P3D blends only the three nearest stations in the same map tile, weighted by the inverse square of distance.** How it was found: `KMCI 090200KT` among calm stations, 28 points. Checked with a fresh prediction at Des Moines, `KDSM 090200KT`, 36 points: off by 3 kt of 200 on average, except one point where the sim gave 0 instead of 38. That data is in `tests/fixtures/sim`.
  - Two or four stations fit much worse (errors of 19 and 12 kt, against 7 for three).
- **Tiles are 7.5 degrees of longitude by 5.625 of latitude**, with edges at multiples of those. Stations beyond an edge do not count, however near: 100 km east of a station the wind was 147 kt, and at 102 km, across 90 W, it was `GLOB`'s calm. KMCI is not felt north of 39.375 N, 10 km away.
- In an ocean tile without stations, those of some tiles around it do count (seen up to 16 degrees away). Which ones was not worked out.
- With no station that counts, the weather is `GLOB` alone. The change is sudden.
- **The sim's own airports count even if nobody has set them, and then hold the `GLOB` weather.** 37 km from our `09050KT` station towards the unset KBIL, the wind was already down to 17 kt.
- P3D lacked 50 of the 126 stations around Des Moines that aviationweather.gov lists, nearly all small airports. Nearly all of its own are in that list, but only when those without a METAR are included.
- `GLOB` altitudes are above sea level, and so are its cloud bases. An unset airport 1,088 m up shows `GLOB` weather for 1,088 m, not its surface weather.
- Between layers, wind and temperature are linear with height. The surface wind reaches up to 304 m. Above the top layer the wind stays the same and the temperature falls about 6.5 C per km.
- A built-in airport can be set without creating it (KCLL, KDRT, KLBB), and can never be un-set: `RemoveStation` raises an exception and leaves it. Setting an ID the sim does not know raises `WEATHER_INVALID_METAR` and does no harm.

## How many layers a string can hold

`GLOB` in global mode, 21:54Z, 5 to 29 layers of each kind.

- **Temperatures: the surface and 19 layers.** With 20 layers the surface temperature reads back as `75/-95`, and the aircraft stands in 56 C.
- **Winds: the surface and 20 layers.** The rest are dropped. With 29 winds the visibility, clouds, temperature and pressure were lost as well (`Q1013`, 40 C at the aircraft).
- No exception is raised either way. The encoder refuses more than 19 of each.

## What an update costs

Longest frame after each action, `CloudQuality=4`, about 60 stations already set in the session, steady frames of 22-25 ms. Repeated two or more times unless marked (once).

| Action in custom mode | Longest frame |
|---|---|
| Set an existing station with a merge of 1 or 15 s, clouds changed or not | 25 ms, so nothing |
| Set an existing station without a merge | 470-510 ms |
| Set `GLOB`, merged or not (once each) | 470-490 ms |
| Create a station | 450 ms each |
| Remove a station | 1,300 ms each |
| Switch from global to custom mode (once) | 490 ms |

| Action in global mode | Longest frame |
|---|---|
| Switch to it from custom mode (once) | 37 ms |
| Set `GLOB`, merged or not, clouds changed or not | 22-55 ms |

- **So: always merge, create as few stations as possible, and never remove one in flight.** Removing nine at once, in the first test, left the sim not responding for more than 45 s before it recovered.
- In M0 nine unmerged updates together cost only 60-70 ms. The cost may grow with the number of stations set, or the session's age. Legacy clouds were not re-measured.
- **A merged update changes the weather at once** (wind, temperature, pressure, visibility), although the station's own read-back stays old or gets no answer. Check with interpolated requests instead.
- In global mode with volumetric clouds the sky is one distinct state behind, as in custom mode. Repeating the same string changes nothing, but any difference completes it, even in the wind only.

### The engine itself

`wxctl run`, aircraft parked at KRND, 21:55-21:57Z, volumetric clouds, 45 fps.

- Wind, temperature and pressure at the aircraft matched what was sent in both modes: 331/15, 13 C, 1011.5 hPa.
- `SingleField`: longest frame 122 ms at the start (71-75 ms the first time), then 25 ms.
- **Smoothing works in the sim.** A made-up METAR change at KRND, from `33015KT CLR 13/05 A2990` to `15025KT 5SM OVC040 25/15 A2955`, about 22:00Z: the wind took 40 s to turn, the fastest changes in 10 s were 11 kt, 2.0 C and 1.0 hPa, and no frame was longer than 70 ms in either mode after the start.
- `StationGrid`: one freeze of 1.2-2.1 s at the start, then 25 ms once set up. No synthetic station was needed there.
- **`StationGrid` works with legacy clouds, on the ground.** KPDC, 5.4.9.28482, 2026-12-24 19:35-19:38Z, app 0.5.2 switched to legacy, `CloudQuality=0` with Enhanced Atmospherics on. Ambient 270/16, -7.0 C, 1003.0 hPa and 6,445 m match `27016G21KT 4SM M07/M11 A2962`. Snow falls under a pale grey sky.
  - Interpolated weather at nine airports out to 75 NM has the clouds each one reports, blended with neighbours: KLSE `8ST035` (OVC029), KEFT `25025G33KT 6ST033 6ST040` (25026G34KT BKN023 BKN030). KPVB and KLNR have KPDC's wind, as the followers of the aircraft should.
  - Station read-back was stale throughout: KPDC gave `CLR` and KLSE P3D's default weather two minutes after the start. Again: never check with it.
- Not seen yet: `StationGrid` with legacy clouds in flight.

## Pause, slew and time acceleration

Aircraft parked at KRND, 22:05Z and 22:17Z, volumetric clouds, global mode. A second connection sent the key events.

- On subscribing, `Pause` and `Sim` each report their state at once.
- Data requested once a second comes once per real second, also when paused and at 4x. So silence means that the sim is busy or gone.
- `GLOB 000000Z 27020KT ...` set while paused is accepted. The aircraft still reads the old wind, and has the new one within 4 s of going on.
- Weather set while slewing, or at 4x, applies at once. `IS SLEW ACTIVE` and `SIMULATION RATE` report both correctly.
- `wxctl run` went through a 5 s pause, 4 s of slew and 4 s at 4x. When its process was killed and started again, it connected at once.
- 12 minutes of `wxctl run`, 22:19-22:31Z: weather at the aircraft as sent in every line. The program's memory went from 222 to 255 MB. In 150 full-size loads from local copies it levelled off near 250 MB, with 75 MB in use, so that is not a leak.
- Not seen yet: what loading a flight does to the weather mode and to stations we made, and what a crash of the sim looks like from outside.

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
- **Corrected below: only the lowest layer seemed to be drawn.** On the runway at KMIE, 23:25-23:40Z, global mode, `40KM`, each sky sent twice. Same result in both of two passes, judged by the light on the ground:

  | Layers | Seen |
  |---|---|
  | `8ST069`; `6ST057 8ST069`; `8ST018 2CU069`; `8ST069 1CI250` | overcast, ground in shade |
  | `2CU018 8ST069`; `2ST018 8ST069`; `2CU018 6ST057 8ST069` | sun, shadows, blue sky with the thin layer only |
  | `2CU018` | the same as the row above |

  **Wrong, as found on 2026-12-24:** the first of the two sends moved only the lowest layer, so the others were never redrawn. See the next point.

  Read-back lists every layer either way. So `SingleField` sends the ceiling as the lowest layer, with the cover of the thickest layer, and leaves out what is below it. `8ST057 8ST069` with rain, for `FEW009 BKN048 OVC060`, gave an overcast and falling rain. So did `8ST050` with a `CB` just above it.
- **Climb through that sky**, KMIE, 23:36-23:40Z, `wxctl run` live, `4950NDV 8ST057&ST000RNMR000N 8ST069&ST000RNMR000N`. The aircraft was held still and photographed at 15 heights. Heights are above the airport (937 ft); `ST057` is 4,760 ft above it.

  | Height, ft | Seen |
  |---|---|
  | 1,500 | runways through haze, no cloud at this level |
  | 3,500 and 4,300 | pale haze, dark cloud above |
  | 4,700 and 5,000 | going into cloud, haze still visible below |
  | 5,500 to 6,500 | cloud all round, rain still falling |
  | 8,000 and 10,000 | cloud all round, no rain seen |
  | 12,000, nose down | plain white: in the cloud or just above it, cannot tell |
  | 15,000 to 20,000 | above a solid white deck, blue sky |

  So the base is right. The tops are between 10,000 and 15,000 ft, a height P3D chose: see the next point. No gap showed between the two layers, so whether the second is drawn is unknown. Held still, so this says nothing about flicker or stutter in flight.
- **The cloud type sets how thick a layer is, and nothing we can send sets the tops.** KMIE, 2026-12-23, global mode, one layer of 8 oktas, aircraft held still at up to 9 heights per sky. Judged by `AMBIENT IN CLOUD`, plus pictures where noted.

  | Layer | Base, ft above the airport | Ends between, ft | So thickness, ft |
  |---|---|---|---|
  | `ST020` | 1,060 | 5,500 and 6,500 (pictures) | 4,400-5,400 |
  | `ST057` | 4,760 | 9,500 and 10,500 (both) | 4,700-5,700 |
  | `ST100` | 9,060 | 13,500 and 14,500 | 4,400-5,400 |
  | `CI057` | 4,760 | 8,500 and 11,500 (pictures; the reading said 11,500 and 12,500) | 3,700-6,700 |
  | `CU057` | 4,760 | 16,000 and 17,000 (in the picture from 17,500 the highest heaps are about level with the aircraft) | 11,200-12,200 |
  | `CB057` | 4,760 | 26,000 and 28,000 (pictures: in cloud at 17,500, above it at 30,000) | 21,200-23,200 |

  - Top shape `F`, `R` or `A` on `ST`, `F` or `R` on `CU`, and 5 instead of 8 oktas of `ST` made no difference at these heights.
  - `AMBIENT IN CLOUD` was 0 in all 16 `CLR` checks, but for `ST020` it stayed 1 up to 8,500 ft, where pictures show the deck well below. For `CI057` it also stayed 1 too long. So it can read too high, and the `ST100`, `CU` and `CB` figures, which rest on it, may be somewhat too large.
- **Thin `CU` is as tall as solid `CU`, and its base is drawn too high.** Same place and method, `40KM`, `2CU040` and `4CU040`, base 3,060 ft above the airport, pictures from 4,500, 7,000, 10,000, 13,000 and 16,000 ft with the aircraft level, one place and heading.
  - Tops: `2CU` still rises above the horizon from 13,000 ft and is level with it or just below from 16,000 ft. `4CU` is cloud all round at 13,000 ft and below the horizon from 16,000 ft. So both are 10,000-13,000 ft thick: towers, not fair-weather cloud. Top shape `F` gave the same pictures as `R`.
  - Base: from 4,500 ft the undersides of both are still overhead, 1,400 ft or more above the base we sent. From 7,000 ft the nearest `2CU` reaches a little below the horizon. `4ST040` had the aircraft in cloud at 4,500 ft.
  - `4ST040` is no substitute for `4CU`: from 10,000 ft it is a nearly solid deck.
  - `AMBIENT IN CLOUD` was 1 for `2CU` at 13,000 and 16,000 ft with the aircraft in clear air. Do not use it for thin cloud.
- **The `000` in a cloud group is a number, but not the tops.** `ST010`, `100`, `300` and `999` read back as `001`, `010`, `030` and `098`. Pictures from 8,500, 17,500 and 30,000 ft showed no change in the cloud. It may be the `fCloudDeviation` of the PDK's `CloudLayer`, which has a separate `fCloudTops`. We keep sending `000`.
- **P3D does store tops, only not in the weather string** (files and public pages read 2026-12-23, tried in the sim below). A stock-format weather theme (`.wtb`) holds what look like a base, a top and a deviation per cloud, for example 987, 2,754 and 30.48 m, in the order of the PDK's `CloudLayer`. The PDK's `IWeatherStationV430` can clear and add such layers. The public Active Sky P3D changelog (2022-01-10) says it sets a thickness per cloud type with volumetric clouds, and that they are drawn 30-100% thicker than asked.
- **Setting tops from inside P3D works, down to a limit.** `native/WxClouds` loaded in P3D 5.4.9.28482, KMIE, 2026-12-24 about 00:10-00:25Z, volumetric clouds, station `GLOB` in global mode.
  - What P3D stores for our strings, base to top: `CU` 10,000 ft, `CB` 20,000, `ST` 2,000, `CI` 1,640. A second layer cuts the first short: `8ST057 8ST069` stored 5,700-6,800 and 6,900-8,900 ft. Heights are above sea level. The `000` field is the deviation in tens of feet: `100` stored 1,000 ft.
  - Replacing the layers changed nothing else that was read back: wind groups were not compared, but visibility, pressure and the surface temperature stayed the same. It draws at once with the same near-copy trick. `ReloadWeather` is not needed.
  - `2CU` with base 4,000 ft: stored tops of 4,500, 5,500, 7,000 and 9,000 ft all gave the same picture, ending a little above 9,500 ft over the airport (10,440 ft above sea level). 14,000 ft gave the towers of the plain string. So nothing is drawn thinner than about 6,500 ft, perhaps a 2 km minimum. The same for tops sent as round or anvil.
  - After a `1CI391` was drawn, the sky above the next clouds stayed grey from the air, until a plain string or a flight without it. Seen in two runs, cause unknown.
  - No crash in three runs, about 60 replacements. That says little about long flights.
- **Text and tops can be set together, in one frame.** Second version of `native/WxClouds`, `SetMetarData` followed by our layers, P3D 5.4.9.28482, KMIE, 2026-12-24 00:24-00:28Z, volumetric clouds, `GLOB`.
  - `wxctl probe tops`: wind and pressure of the text arrived, and `2CU` stayed 4,000-7,000 ft after 3 s and after 30 wind changes. Longest frame 26 ms, median 22 ms, so no stutter.
  - No flicker: 36 pictures from 12,000 ft above the ground during 12 wind changes, one a second, all matched the sky before them. `4CU` stored 4,000-7,000 ft lay below the aircraft throughout, while the same cloud stored up to 14,000 ft enclosed it. Three pictures a second could miss a single odd frame.
  - The grey sky did not come back. After a `1CI390` with its top at 41,000 ft, the next clear sky and the next clouds both had blue above them.
  - Live weather from `wxctl run`: `8ST` with rain, stored about 6,400-11,400 ft above sea level. In cloud at 11,440 ft, blue sky starting to show at 12,440 ft, clear above at 13,940 ft. So it is drawn some 1,000-2,500 ft higher than stored.
- **Several layers are drawn, and each is one change behind by itself.** P3D 5.4.9.28482, KMIE, 2026-12-24, volumetric clouds, `GLOB`, set through `WxClouds`, aircraft held still, judged from pictures. Layers, stored base-top in feet: `2CU` 2,400-4,400, `8ST` 12,000-16,000, `6CI` 30,000-32,000.
  - Moving every layer by 100 ft in the first send draws them all: cumulus under a grey overcast from 500 ft, a white deck from 20,000 ft, with some cirrus above it. Moving only the lowest draws only the lowest. The order of the layers and moving them one at a time made no difference.
  - **P3D remembers each layer by its place in the list.** After three layers, `2CU` alone, sent twice or four times, was still drawn with the old overcast and cirrus. A clear sky hides them, but they return with the next cloud.
  - Something else in the same place replaces them. `2CU` plus `1CI` at 41,000-41,500 and `1CI` at 43,000-43,500 ft gave only the cumulus, in three tries, also after a clear sky. The fillers could not be seen.
  - Two identical layers are refused (`AddNewCloudToTower` or the count after it), and only part of the list is then set. Whether any overlap is refused was not tested; layers 100 ft apart are fine.
  - KMIE's `FEW015 SCT044 OVC055` as `2CU` 2,437-4,400, `4CU` 5,337-6,300 and `8ST` 6,437-11,360: broken-looking cloud under grey from 500 ft, in and among cloud at 4,000 ft, a white deck from 14,000 ft. The two lower layers could not be told apart.
- **The grey sky was haze.** P3D fills the air with haze up to the lowest cloud in the string: `50KM` under `6CI300` read back `&B-1500&D10644`, which ends at 30,000 ft. It keeps a depth we send (`&D5000` read back the same), counted from 1,500 m below the station. The engine ends it 3,000 m above the ground under high cloud. The effect of that on the picture was not looked at.
- **The engine shows all layers of a live METAR.** `wxctl run`, KMIE, 2026-12-24 00:47Z, layers as in the point above with rain in all, 3 fillers from 60,000 ft: haze and rain at 500 ft, separate dark clouds above at 3,000 and beside the aircraft at 4,600 ft, solid cloud at 7,000 and 10,500 ft, blue sky over a white deck at 12,500 ft above the ground. The text held the ceiling only, which did no harm.
- **Four layers cost no more than one**, on the ground at KMIE with the wind changing every second: median 22.1 ms for both, longest frame 36.6 and 37.1 ms. If something limits the frame rate, a small cost would be hidden.
- **Rain still falls only if the lowest layer has it**, now with both layers drawn. `2CU` under `8ST`, heavy rain, five picture pairs over 13 s each: 0.62-0.89% of the runway moved with rain in both, 0.43-1.1% with rain in the `2CU` only, 0.04-0.26% with rain in the `8ST` only, 0.04-0.20% dry. Rain takes some seconds to build and to stop.
- **In flight, a new sky replaces the old one everywhere at once.** TFDi 717 from PHNL with `wxctl run`, 5.4.9.28482, 2026-12-24. At 17:46Z, 10,300 ft: `2CU` 2,507-4,208 ft and `4CU` 4,307-6,275 ft, and the picture showed a nearly solid deck close below the aircraft. At 17:47:30Z the nearest report became PHJR's `CLR`: the next picture, about half a minute later, showed no cloud at all, over Honolulu and the mountains too. So sky changes have to be small.
- **One okta less makes the same heaps smaller; they stay where they are.** 5.4.9.28482, 2026-12-24, held at 10,000 ft over PHLI, layer sent as 4,300-6,300 ft through the add-on, wind 5 kt. `4CU` to `1CU` one at a time, each as near copy, 1 s, real sky: nothing jumped, and sending the same sky again changed nothing. Pictures 1.5 s after each step, so a flicker shorter than that is not ruled out.
- **`ST` has no gaps, whatever its cover.** Same place: `8ST`, `7ST`, `6ST`, `5ST` and `4ST` all looked like overcast from 10,000 ft, and `8ST`, `6ST` and `5ST` did from 1,500 ft. So BKN sent as `ST` looks like OVC, and the step from `5ST` to `4CU` opens the whole sky at once.
- **`CU` gets gaps from about 5 oktas down.** Same place: `8CU` and `7CU` solid, `6CU` nearly so, `5CU` broken with ground in between, `4CU` more open. From below all of them show heaps where `ST` is plain grey. The price is height: with `7CU` and `8CU` the cloud reached the aircraft at 10,000 ft, 3,700 ft above the top we asked for.
- **`2CU` below `4CU` hides much of the ground** from above. `2CU` with `3CU`, and with `2CU`, are each clearly more open. One view only.
- **Heaps are drawn in height steps of about 625 m (2,050 ft), counted from sea level.** 5.4.9.28482, 2026-12-24, `CU` through the add-on, text `GLOB`, aircraft held at 9,000-15,000 ft, judged from the edges in some 100 pictures. Heights in feet.
  - The drawn bottom depends only on the step the stored base is in. Lihue, `5CU`: bases from 2,200 to 4,000 gave the same bottom, 4,300 to 6,000 the next, and 6,300 on the one after that. In between, at 4,100 and 8,200, it was partly moved. 4,200 still counted for the step below, so a base has to be 100-200 ft into a step.
  - Over Denver, ground 5,400 ft, bases of 8,400-9,600 gave one bottom, 8,000 and 10,400 others, as at Lihue. So the steps do not count from the ground.
  - The bottom is drawn near the middle of the step. Worked out from two camera heights, within some 300 ft: about 3,200 for 2,200 and for 4,200, 5,000 for 4,340, 7,300 for 6,470, 9,000-9,300 for 8,600. So a drawn base is up to about 1,000 ft off, and we cannot do better.
  - **The top counts from the stored base**, about 6,600 above it: 2,200 ended at 8,700-9,000 and 4,200 at 10,700-11,100, with the same bottom. So the lowest base in a step gives the lowest tops. The engine sends that (`VolumetricLayers.WithLowTops`), in the layers only: the text keeps the reported base.
  - A depth of 100 to 4,900 ft made no difference. From 5,100 to 5,500 it grew in places, and with 5,600 or more the aircraft at 9,000 was in cloud.
  - No effect on the tops: top shape flat, deviation of 500 and 3,000 ft, and a `1CI` or `1CU` layer 100 ft above it.
  - A stored base below the ground (4,300 over Denver) or at 200 ft (Lihue) gave no fog and the same bottom as the reported base. `AMBIENT IN CLOUD` and P3D's ATIS were not looked at.
  - `CI` with 5 or 7 oktas at 4,000 cannot be seen, so it is no thin broken layer.
- **The engine does this with a live report.** `wxctl run` at KHOP, `BKN035` at 558 ft, 18:35Z: the add-on got `5CU` 2,247-4,216 ft instead of 4,058 ft. At night, so the pictures show little; the same heights in daylight are those of the Lihue series above.
- **After a hold the TFDi 717 rolls off by itself**, parking brake set: 12.7, 20.8 and 38 kt, once after standing still for 10 s. Cause unknown. Leave it frozen, or let the user place it.
- **In that climb wind and temperature followed the string.** From 9,658 to 10,685 ft in 30 s: at most 0.04 kt, 0.8 degrees and 0.09 C between one second and the next. Pressure moved once by 0.33 hPa, which is the 0.01 inHg step of the `A` group.
- **`GLOB` temperatures run straight from sea level to the first layer**, whatever the ground does. KRND, 232 m, 5.4.9.28482, 2026-12-24 18:44Z: `09/-08 05/-09&A600` gave 7.5 C at the aircraft for a reported 9.3 C. The engine now bends the two layers around the ground to fit (`WeatherColumn.Through`). Seen working at KPDC, 201 m, 18:50Z: -7.0 C for a reported -7.1.
- **An overcast can look like a blue sky from below.** KPDC, 5.4.9.28482, 2026-12-24 18:50Z, daylight, tray app 0.5.1, `-SN SCT015 BKN023 OVC032`: `4CU` 2,159-2,861 ft, `5CU` 2,959-3,761 and `8ST` 3,859-21,248, snow in all. The picture looked like a clear blue sky with snow falling. With the contrast raised, cloud covered all of it. It is the thickness, see below.
- **A climb through that sky with the tray app live**, aircraft held at 11 heights from 1,600 to 30,000 ft, 18:55Z. Open below at 1,600 and 2,700 ft with cloud lower on one side, ground still visible at 3,500, solid with snow at 5,000.
  - **Inside the thick deck everything was deep blue** up to at least 9,000 ft, not grey, and pale grey at 15,000. The undersides were dark blue too. `8ST` of 2,000 ft at Lihue was pale grey from below, so the depth looked like the cause, and is:
  - **The thicker an overcast, the bluer P3D draws it, from below and inside.** One `8ST` from 3,859 ft with light snow, app stopped, live weather's own text, 18:58Z. Middle colour (R,G,B) of the sky from 1,600 ft, and inside at 5,500 ft:

    | Thickness | From below | Inside |
    |---|---|---|
    | 2,000 ft | 138,163,190 | 144,164,186 |
    | 5,000 ft | 141,166,191 | 146,166,187 |
    | 8,000 ft | 128,156,186 | 120,144,175 |
    | 12,000 ft | 102,138,177 | 80,114,159 |
    | 17,400 ft | 85,126,172 | 56,97,151 |

  - Snow makes no difference at 17,400 ft. Splitting that depth into three touching `8ST` hardly helps (90,130,174).
  - **A gap helps.** `8ST` 3,859-8,859 ft plus `8ST` 19,200-21,248 looks like the 5,000 ft one from below (141,165,191), with clear air between the decks at 14,500 ft. Three decks of 3,000, 1,500 and 1,548 ft were bluer (100,136,177).
  - At 24,500 ft both skies with a top deck asked to end at 21,248 ft were still solid white cloud, so that top was drawn over 3,000 ft too high.
  - One daylight, one place. Other sun heights are not tested.
- **Flat cloud is drawn at least about 6,600 ft deep, like heaps.** Same place, 19:00-19:12Z, thin `8ST` decks, held at heights around the top:

  | Asked, ft | Still in cloud at | Clear at |
  |---|---|---|
  | 2,150-4,150 | 8,300 | 9,300 |
  | 3,900-5,900 | 10,300 (humps above) | 11,000 |
  | 16,248-18,248 | 22,000 (humps above) | 23,000 |
  | 19,248-21,248 | 25,000 | 26,000 |
  | 14,648-16,648 | 21,000 (humps above) | 22,000 |

  A deck asked to be deeper, 3,859-13,859, ended near 14,000 ft, so then the asked top counts.
- **Thin flat cloud above a deck lets light through and still looks solid from above.** Lower deck `8ST` 3,859 to about 8,800 ft, upper deck `ST` 14,648-16,648, all with light snow. Middle colour from below at 1,600 ft; one 5,000 ft deck alone gave 139,163,189 and one deck of 17,400 ft 84,126,172:

  | Above the lower deck | From below | In the climb |
  |---|---|---|
  | upper 8 oktas | 111,144,180 | clear gap at 12,500 ft |
  | upper 5 | 116,147,181 | not looked at |
  | upper 3 | 137,162,189 | clear gap at 12,500 ft |
  | upper 3, middle 3 at 9,250 | 113,145,180 | cloud nearly all the way |
  | upper 3, middle 2 | 130,157,186 | cloud, with slots of sky from 12,500 ft |
  | upper 3, middle 1 | 137,162,188 | clear gap |

  - A single deck of 17,400 ft stays blue at 6 and 4 oktas. At 2 it is pale but the ground shows through it.
  - For 12,000 ft of cloud, `8ST` with `3ST` at 9,259 gives 114,146,181 from below and 136,158,182 inside, against 102,138,177 and 80,114,159 as one deck.
  - So overcast deeper than 9,000 ft goes out as `8ST`, one or two `2ST`, and `3ST` with its base 6,600 ft below the real top (`VolumetricLayers.WithLight`). KPDC's sky with its heaps and without the middle deck was seen so: 129,159,188 from below, clear above at 22,000 ft. Two middle decks are not seen in P3D yet.
  - **The app's own sky was grey from the ground.** KPDC, 19:31Z, app 0.5.2, `4SM -SN SCT019 BKN024 OVC032`: `4CU` 2,247 ft, `5CU` 3,059, `8ST` 3,859, `2ST` 9,254, `3ST` 14,648. Part of the grey may be haze, as visibility was 4 miles and not 10 as before.
  - **Climbed through that sky with the app live**, aircraft held at 16 heights from 1,600 to 25,000 ft. Ground in sight to 3,500 ft, solid blue-grey at 4,500 and 5,500 (125,147,173 and 135,155,177), grey at 7,500, slots of sky at 12,500 and 14,500, white cloud at 17,000 and 19,000, clear above from 20,000.
  - **The top came out 1,300 to 2,300 ft low**: between 19,000 and 20,000 ft, for 21,300 from the model. So `ST` of 3 oktas ends about 5,000 ft above its base, not 6,600 as at 8 oktas. Left so: a higher top deck needs a second middle one, whose colour is not measured.
  - At 15,000 ft the engine had put in a `1CU` at 9,242 ft from the blended reports, which cut the `8ST` from 21,248 to 9,143 ft. Fixed since: `CloudTops` keeps such cloud inside the deck, and `SkySteps` lowers a top before it adds a layer below it. The pictures above 15,000 ft show the wrong sky: loose heaps, and clear above from 24,000.
- **P3D's own text for `GLOB` lists the add-on's layers, not those of our text.** There it read back `4CU021 5CU029 8ST038`, where we had sent `8CU030 8ST039`. So a base we lower may also reach P3D's ATIS.
- **P3D reports the aircraft before it runs add-ons.** After a flight load, our add-on first answered 26 s after the first report of the aircraft.
- **`WeatherRequestCloudState` is no use for measuring this.** It gave full cover from 0 to 8,500 ft for nearly every sky, `CLR` included.
- A merge (5 s, watched for 20 s; 15 s, watched for 20 s) causes no redraw at all.
- **Workaround, confirmed:** send a near-copy, wait, then send the real sky. `8ST040` then `8ST041` works with gaps of 0.2, 0.5, 1 and 3 s, but not in the same burst. For a clear sky, `1CI390` then `CLR` works with 0.2, 0.5 and 1 s.
  - Side effect: the first send draws the state before it, so an unrelated sky can flash up for the length of the gap. Two redraws also cost more: longest frame 83-90 ms.
  - `probe clouds` uses this now. Captures every second showed the expected sky within 1-2 s of each change, and no visible change for a repeat, a wind-only update or a 15 s merge.
- **One sky everywhere, as far as seen:** with `8ST080` 10 NM ahead and `CLR` overhead, sent in two steps, no cloud was drawn ahead. With `8ST080` overhead and `CLR` ahead, the overcast reached the horizon. One heading only. The data stayed separate per station: the interpolated weather at the aircraft was `CLR` in the first case.
- Frame gaps, at a steady 22 ms median: longest 24 ms at baseline; 64-71 ms for most updates of nine stations without a merge, even with identical strings or only a wind change.
- What the user saw in `probe clouds` at 20:23Z, labelled legacy but probably volumetric, as the saved setting was 4 before and after: clear, instant solid overcast, instant clear, no flicker, no fade, clear at the end. That version sent each change once, so which step each picture belonged to is uncertain.

### Thin layers, through VolumetricClouds.cfg

The app now uses this, see `CloudCut` and `VolumetricLayers.ForCut`.

5.4.9.28482, 2026-12-27, PHLI by day, layers through the add-on from 4,301 ft, aircraft held at 5 to 9 heights per sky, judged from pictures. So depths are within some 500-1,000 ft. P3D keeps this file in `%APPDATA%\Lockheed Martin\Prepar3D v5`, explains its settings in it, and has a section per cloud type. We changed it with P3D closed and started P3D again each time. **P3D does not read it again while it runs**, not even when a new sky is sent. A flight reload was not tried.

- **Edges and the drawing grid do not set the least depth.** `fractal_amplitude`, `edge_worley_noise` and `base_noise_factor` 0, `diffusivity` 0.1 and `render_grid_z_km_*` 0.05: smoother, blockier cloud, but `8ST` and `5CU` of 1,000 ft still ended about 7,000 ft above their base.
- **Cutting the upper part does.** `distribution_base_layer = 0.1`, `distribution_transition = 0.1`, `upper_density = 0.0` (P3D has 0.5, 0.25, and 0.25 for `ST` or 0.75 for `CU`). Then the asked depth sets the drawn one:

  | Asked, ft | `8ST` ends above its base | `5CU` main tops |
  |---|---|---|
  | 1,000-6,000 | hardly any cloud | a few low puffs |
  | 7,000 | 2,500 at most, solid | about 2,500, with gaps |
  | 9,000 | about 3,500 | about 3,500 (seen as `5CB` with the same cut) |
  | 12,000 | about 5,000 | about 5,000, some towers above |
  | 25,000 | about 7,000, with huge blocks on top | about 8,000, towers past 16,000 |

- `upper_density = 0` alone took only 500-1,000 ft off `5CU`.
- **Cut `ST` hardly shows gaps:** `7ST` and `6ST` of 7,000 ft were solid, `5ST` had a few slots. `2CU` and `4CU` stayed few and scattered.
- **Layers whose asked depths overlap** stayed apart with bases 5,000 ft apart (`3CU` below `8ST`, `8ST` 12,000 deep with another 8,000 ft up). At 2,500 ft apart, `2CU` and `4CU` merged into a few tall clouds and the cover of the upper one was lost.
- **A milder cut suits heaped cloud.** `distribution_base_layer = 0.3`, `distribution_transition = 0.2`, `upper_density = 0.1`, tried under `CB`: `5CB` of 1,000, 3,000 and 5,000 ft all had main tops about 5,000 ft above the base, some towers higher. So the asked depth does not count here. `2CB` and `4CB` with bases 2,500 ft apart both stayed, with full cover on top. Not tried under `CU`.
- **No setting gave thin flat cloud with natural gaps.** With the strong cut, `worley_scale` 4 instead of 0.5 opened gaps in `5ST`, and 2 a few, but both left tall blobs above the layer, even at 8 oktas. `persistence` 0.5 with `base_noise_factor` 0.25 left 5 and 6 oktas almost solid, without blobs.
- **Less density does not cure the blue of deep overcast.** With `max_density_gm3 = 0.3`, uncut `8ST` of 12,000 ft was grey-blue from below and 25,000 ft deep blue. With the strong cut as well, 12,000 ft was a lighter grey. A thin cut overcast of that density still looked solid.
- Frame rate, aircraft held 3,500 ft above the base: 45 fps and 22 ms a frame in clear sky, `8ST`, `5CB` and `5CU` alike, with two trial files, while the graphics card was about half busy. So clouds were not what limited it here. P3D's own file was not measured.
- **Rain falls with the cut.** `8ST` cut, on the ground: 11% of the picture moved between two moments in moderate rain and 17% in heavy, against 0.3-1.1% dry.
- **Where the base is in its step** decides whether a cut `ST` is there at all. `8ST` asked for 7,000 ft, base at ten places within one 625 m step: on the step and 0.1 above it solid, at 0.2 gone, at 0.3 and 0.4 with large holes, from 0.5 on solid again. When bases were sent 0.1 above a step, a deck over `2CU` still had holes. Exactly on the step it had none. So the app moves the base up to the next step.
  - More depth closes the holes too (`8ST` 0.2 above a step, asked for 10,700 ft), but leaves tall lumps on top.
  - The move does not change where the cloud begins. For a base of 600 ft, sent as 600 and as 2,051 ft, the aircraft was below the cloud at 1,100 ft and in it at 1,700 ft both times. A base of 110 ft put it in dark cloud at 1,100 ft.
- **Deep overcast as cut decks:** `8ST`, one or two of `5ST` drawn 2,500 ft deep, and `8ST` on top, all on steps. 9,000 and 18,000 ft were grey from below, closed between the decks and flat on top. Middle decks of 2 oktas showed blue sky, and ones drawn 5,000 ft deep, or all of 8 oktas, turned bluish. 7,000 ft as two `8ST` was solid as well.
- **Several cut decks exactly on their steps turn the sky below them blue.** KTYS, 2026-12-27, 17:07-17:40Z, low winter sun, light rain, aircraft held at 4,800 ft below a deck based at 6,152 ft. Mean red, green, blue overhead:

  | Decks above the heaps | Colour |
  |---|---|
  | one `8ST` | 150,169,190 |
  | with a second at 24,606 ft, of 8 or 5 oktas | 94,122,160 |
  | with two of `5ST` between them as well (what the app sent) | 68,102,149 |
  | the same, all decks but the lowest 200 ft higher | 140,161,184 |

  - The heaps below made no difference (74,107,152 without them), and a thinner lowest deck hardly any.
  - 200 ft above the step the upper decks are still there: closed between 6,500 and 24,000 ft but for thin slots at the horizon, and a flat solid top from 30,000 ft. So `VolumetricLayers.ForCut` sends them so. Through `wxctl run`: 145,166,187 from 1,600 to 6,500 ft.
  - Colours settle within 2 s of a change. When comparing, use the same offsets for both skies: the near copy, 100 ft higher, can have another colour than the real one.
  - After each move of the aircraft P3D's loading box covers the window for about 3 s, and pictures fail.
- **The milder cut under `CU`:** `5CU` had real gaps, with main tops about 5,000-5,500 ft above the base. `4CU` of 12,000 ft stayed tall. `2CU` and `4CU` 2,500 ft apart stayed separate.
- **A test must set global mode itself.** After a restart P3D was in weather mode 0. Then the add-on's layers show, but the text does nothing: no rain, haze or temperature, and no error. Some of the cloud pictures here were taken that way. The main ones were repeated in global mode and looked the same, apart from the haze.
- Not measured: other light.
- The public [changelog of Active Sky](https://hifisimtech.com/asp3d/) says that it controls this file too unless told not to, and that volumetric clouds come out 30 to 100% thicker than asked. It names no least depth.

## Legacy clouds

`CloudQuality=0`, `EnhancedAtmospherics=1`, 20:41-20:44Z. Same place, station grid and capture method, one capture a second.

- **Every change draws at once, and the right one.** `CLR`, `8ST040`, `3CU040` and back were each correct in the first capture, 0.8 s after a single send. No near-copy is needed.
- **Merging fades properly.** `CLR` to `8ST040` with 10 s: the ground shadow came at once, cloud began to show after about 5 s and was complete by about 13 s. Longest frame in a 15 s merge: 25 ms, the same as no change.
- **Stations keep different skies.** With `8ST080` 10 NM ahead and `CLR` overhead, a thin line of cloud stood on the horizon ahead. The other way round, cloud overhead thinned out to clear sky ahead. Judged from stills on one heading.
- `8ST` is not solid: gaps of blue remain. `CLR` still shows faint cirrus streaks that never change; cause unknown, possibly the sky texture.
- Unmerged updates of nine stations: longest frame 59-61 ms, again even with identical strings or only a wind change.

## Date and time

P3D 5.4.9, parked at KRND, 2026-12-24, 20:00-20:12Z.

- `ZULU_YEAR_SET`, `ZULU_DAY_SET` (day of the year), `ZULU_HOURS_SET` and `ZULU_MINUTES_SET` do what their names say, and `CLOCK_SECONDS_ZERO` goes back to the start of the minute. `ZULU YEAR`, `ZULU DAY OF YEAR` and `ZULU TIME` report the result.
- P3D works out the local time, daylight saving included: the zone read 6 h in December and 5 h in July.
- **Minutes and seconds cost nothing:** no frame gap over 200 ms in 6 tries. An hour or a day stops the sim three times, for about 1.2 s together. The year alone cost nothing.
- **A jump between day and night or between seasons can stop it for much longer**, at once or some 10 s later: 7.6 s, 14.9 s, and once more than 6 s.
- The engine took it from 04:06Z on 21 June to the right time on 24 December in one correction. A sim 41 s behind was put right at the full minute, with no frame longer than 26 ms, and then agreed to the second.

## Turbulence and icing

Same session, `GLOB`, volumetric clouds, F-35A.

- **All five turbulence levels read back as sent**, on the surface wind (`27025KT&D304MG`) and aloft (`27030KT&A1000MG`). Without `&D` the surface wind reads back `&D304NG`, so 304 m is P3D's own depth.
- **A parked aircraft feels none of it.** `AMBIENT WIND` in all axes and `G FORCE` did not vary at all in 8 s at any level, even `S`. It has to be measured in flight.
- Icing `S` and `N` in `8ST002&ST000FLVN000S` read back as sent.

**In flight** (surface and aloft at the same level, `270/30`, 5 s each, every frame read). Standard deviation of `G FORCE`, less its slow changes, then the highest peak:

| Level | Commander 114, 130-170 kt | F-35A, 280-350 kt |
|---|---|---|
| `N` | 0.0001, 0.001 | 0.0001, 0.001 |
| `L` | 0.011-0.013, 0.03 | 0.003-0.004, 0.01 |
| `M` | 0.013-0.023, 0.07 | 0.003, 0.015 |
| `H` | 0.041-0.047, 0.14 | 0.008-0.012, 0.04 |
| `S` | 0.055-0.076, 0.22 | 0.020-0.022, 0.08 |

- **The levels are much weaker than their names.** Pilots call it light up to about 0.5 g and moderate up to 1 g. So we send one level higher than the name: moderate as `H`.
- It rolls the aircraft too: hands off, the F-35 banked up to 14 degrees in `S`. Two runs at one level differ by half. Shear (`G M S I`), wind speed (5 to 99 kt) and airspeed made no difference beyond that.
- `AMBIENT WIND Y` stays 0 in all of it, so it cannot be used to measure turbulence.
- **A wind layer's turbulence reaches about halfway to its neighbours.** With `S` at 3000 m only, and layers at 2000 and 4000 m, it was felt from about 3,500 down to 2,450 m above the field.
- In cloud (`8CU080&CU000FHVN000N`) it works the same. Heaped cloud shakes a little even with `N` (0.011-0.015).
- **The add-on's `AddNewCloudToTower` drops a cloud's turbulence, icing and top shape without an error.** Sent as 4, 4 and round, `GetCloudAtIndex` gave 0, 0 and flat; after the same cloud as text it gave 4, 4 and round. The PDK has no other call that takes them. So with volumetric clouds, clouds' turbulence goes into the wind layers at their heights.
- **No ice ever formed.** `STRUCTURAL ICE PCT` and `PITOT ICE PCT` stayed 0 with icing `S` stored and `AMBIENT IN CLOUD` 1: F-35A 60 s at -8 C and 40 s in rain at -3 C, Commander 114 45 s at -8 C with its de-icing and pitot heat off, then held still at 4x in a `CB` with rain at -5 C (20 s, 80 s of sim time) and in `ST` at -10 C. What P3D does with icing, if anything, is not known.
- With the real program over KRND on 25 December 2026, 03Z: roll moved at 0.2-0.4 deg/s at 35,500 ft, where it sent `H`, and at 0.01 at 20,000 ft, where it sent `N`.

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
