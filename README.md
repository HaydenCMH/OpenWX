# OpenWX for Prepar3D v5

OpenWX is a free and open-source live weather engine for P3Dv5. It uses real METARs, NOAA GFS winds aloft and SIGMETs. No accounts or API keys needed.

## Features

- Live surface wind, visibility, temperature, pressure, clouds and precipitation from METARs worldwide, with winds and temperatures aloft from NOAA's GFS
- Weather changes gradually, with no sudden jumps in flight
- Several layers of volumetric clouds at once, with estimated tops and an option for thinner clouds
- Support for legacy clouds
- Estimated turbulence from winds, clouds and SIGMETs
- Weather in areas without METARs is filled in from GFS
- Time sync that keeps the sim's clock on the current time based on aircraft position
- Auto-reconnects when P3D restarts

## Prerequisites 

- Lockheed Martin Prepar3D 5.4.9
- An internet connection

## Install

1. Download `OpenWXSetup.exe` from [Releases](https://github.com/HaydenCMH/OpenWX/releases)
2. Close P3D and run the installer
3. Start P3D, and allow the `OpenWX` add-on when it asks

## Notes

- With volumetric clouds, P3D shows one sky everywhere, so the weather follows your aircraft.
- For thinner clouds, OpenWX changes six values in P3D's `VolumetricClouds.cfg`. It keeps a backup, and you can turn this off in the app.

## Build

You need the .NET 10 SDK, the Visual Studio C++ tools with ATL, and the Prepar3D v5 SDK. Set `P3D_SDK` to the SDK's folder, then run:

```powershell
./build.ps1 -Installer
```

Close P3D, run `out/installer/OpenWXSetup.exe`, then start P3D.

## Disclosures

Weather data: NOAA/National Weather Service, changed to suit the sim. Not affiliated with, certified or endorsed by Lockheed Martin or NOAA. Prepar3D is a trademark of Lockheed Martin. 

AI was used heavily in the coding of this engine. All features were human tested and verified.

Code under the [MIT licence](LICENSE).
