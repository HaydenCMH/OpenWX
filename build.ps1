# Builds the native bridge (when the P3D SDK is present) and the .NET solution.
param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'

$sdk = if ($env:P3D_SDK) { $env:P3D_SDK } else { 'D:\P3D\P3D-SDK' }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"

if (-not (Test-Path "$sdk\inc\SimConnect\SimConnect.h")) {
    Write-Warning "Skipping WxBridge: no Prepar3D SDK at '$sdk'. Set P3D_SDK to its folder. Sim commands will not work."
} else {
    $msbuild = if (Test-Path $vswhere) {
        & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
    }
    if (-not $msbuild) { throw 'WxBridge needs Visual Studio or Build Tools with the C++ x64 toolset.' }
    & $msbuild "$PSScriptRoot\native\WxBridge\WxBridge.vcxproj" /nologo /v:minimal "/p:Configuration=$Configuration" /p:Platform=x64
    if ($LASTEXITCODE) { throw 'WxBridge build failed.' }
}

dotnet build "$PSScriptRoot\P3DLiveWeather.slnx" --nologo -c $Configuration
if ($LASTEXITCODE) { throw 'Solution build failed.' }
