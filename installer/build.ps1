# 앱을 .NET 런타임과 함께 게시하고 설치 프로그램을 만든다. 결과는 artifacts\installer에 생긴다.
# 필요한 도구: .NET 10 SDK, Inno Setup 7 (https://jrsoftware.org/isdl.php)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$publish = Join-Path $root 'artifacts\publish'
$output = Join-Path $root 'artifacts\installer'

$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$iscc = @("$env:LOCALAPPDATA\Programs", $env:ProgramFiles) | ForEach-Object { Join-Path $_ 'Inno Setup 7\ISCC.exe' } |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 7을 찾을 수 없습니다.' }

# 예전에 게시한 파일이 설치 프로그램에 섞이지 않게 비운다.
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& $dotnet publish (Join-Path $root 'src\PDFEditor\PDFEditor.csproj') -c Release --self-contained true -o $publish `
    -p:SatelliteResourceLanguages=ko -p:DebugType=none --nologo -v q
if ($LASTEXITCODE -ne 0) { throw '앱을 게시하지 못했습니다.' }

# 앱과, 함께 배포하는 .NET 런타임과 PDFium의 라이선스를 넣는다.
# PDFium은 NuGet 패키지에 라이선스 파일이 없어, 배포처(bblanchon/pdfium-binaries)의 압축 파일에서 꺼내 둔 것을 쓴다.
$licenses = New-Item -ItemType Directory -Force (Join-Path $publish 'licenses')
$version = ((Get-Content (Join-Path $publish 'PDFEditor.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks |
    Where-Object name -eq 'Microsoft.NETCore.App').version
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$runtime = Join-Path $packages "microsoft.netcore.app.runtime.win-x64\$version"
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $licenses 'PDFEditor-LICENSE.txt')
Copy-Item (Join-Path $runtime 'LICENSE.TXT') (Join-Path $licenses 'dotnet-LICENSE.txt')
Copy-Item (Join-Path $runtime 'THIRD-PARTY-NOTICES.TXT') (Join-Path $licenses 'dotnet-THIRD-PARTY-NOTICES.txt')
Copy-Item (Join-Path $PSScriptRoot 'licenses\pdfium') $licenses -Recurse

& $iscc /Qp "/DSourceDir=$publish" "/DOutputDir=$output" (Join-Path $PSScriptRoot 'PDFEditor.iss')
if ($LASTEXITCODE -ne 0) { throw '설치 프로그램을 만들지 못했습니다.' }
Get-ChildItem $output -Filter *.exe | Select-Object Name, @{ Name = 'MB'; Expression = { [math]::Round($_.Length / 1MB, 1) } }
