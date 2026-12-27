# Builds the native bridge and the cloud add-on (when the P3D SDK is present) and the .NET solution.
# -Installer also makes out\installer\P3DLiveWeatherSetup.exe, the one file that users need.
param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release', [switch]$Installer)
$ErrorActionPreference = 'Stop'

$sdk = if ($env:P3D_SDK) { $env:P3D_SDK } else { 'D:\P3D\P3D-SDK' }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"

if (-not (Test-Path "$sdk\inc\SimConnect\SimConnect.h")) {
    Write-Warning "Skipping WxBridge and WxClouds: no Prepar3D SDK at '$sdk'. Set P3D_SDK to its folder. Sim commands will not work."
} else {
    $msbuild = if (Test-Path $vswhere) {
        & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
    }
    if (-not $msbuild) { throw 'WxBridge and WxClouds need Visual Studio or Build Tools with the C++ x64 toolset.' }
    & $msbuild "$PSScriptRoot\native\WxBridge\WxBridge.vcxproj" /nologo /v:minimal "/p:Configuration=$Configuration" /p:Platform=x64
    if ($LASTEXITCODE) { throw 'WxBridge build failed.' }
    # It runs inside P3D, which is a release build, so this is one too.
    & $msbuild "$PSScriptRoot\native\WxClouds\WxClouds.vcxproj" /nologo /v:minimal /p:Configuration=Release /p:Platform=x64
    if ($LASTEXITCODE) { throw 'WxClouds build failed.' }
}

dotnet build "$PSScriptRoot\P3DLiveWeather.slnx" --nologo -c $Configuration
if ($LASTEXITCODE) { throw 'Solution build failed.' }

if ($Installer) {
    if ($Configuration -ne 'Release') { throw 'The installer is only made from a release build.' }
    foreach ($name in 'WxBridge.dll', 'WxClouds.dll') {
        if (-not (Test-Path "$PSScriptRoot\out\native\Release\$name")) { throw "The installer needs $name, which needs the Prepar3D SDK." }
    }
    $target = "$PSScriptRoot\out\installer"
    dotnet publish "$PSScriptRoot\src\Wx.Tray\Wx.Tray.csproj" --nologo -c Release -p:Installer=true -o "$target\files"
    if ($LASTEXITCODE) { throw 'Installer build failed.' }
    Copy-Item "$target\files\P3DLiveWeather.exe" "$target\P3DLiveWeatherSetup.exe" -Force
    Write-Output "Made $target\P3DLiveWeatherSetup.exe"
}
