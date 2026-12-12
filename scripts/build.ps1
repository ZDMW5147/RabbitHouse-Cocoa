param(
    [switch]$Verify,
    [switch]$MenuOnly,
    [string]$OutputName,
    [switch]$SharedDotNet,
    [switch]$CompressOnDisk
)
$ErrorActionPreference='Stop'
$cocoaRoot=Split-Path -Parent $PSScriptRoot
$cocoaVersion='0.2.20'
$cocoaQa=Join-Path $cocoaRoot "artifacts\qa\v$cocoaVersion"
$cocoaReleaseName="RabbitHouse-Cocoa-v$cocoaVersion"
$cocoaSelfContained='true'
if($SharedDotNet){
    $cocoaQa=Join-Path $cocoaQa 'shared-dotnet'
    $cocoaReleaseName+='-shared-dotnet'
    $cocoaSelfContained='false'
}
if(-not $PSBoundParameters.ContainsKey('OutputName')){$OutputName=$cocoaReleaseName}
$cocoaLocalDotnet=Join-Path $cocoaRoot '.tools\dotnet\dotnet.exe'
$cocoaDotnet=if(Test-Path -LiteralPath $cocoaLocalDotnet){$cocoaLocalDotnet}else{(Get-Command dotnet -ErrorAction Stop).Source}
$cocoaSdkVersion=& $cocoaDotnet --version
if($LASTEXITCODE -ne 0){throw '需要 .NET 10 SDK，请先安装后重试。'}
if([int]($cocoaSdkVersion.Split('.')[0]) -lt 10){throw '请安装 .NET 10 SDK：https://dotnet.microsoft.com/download/dotnet/10.0'}
$cocoaCompiler=(Get-Command gcc.exe -ErrorAction SilentlyContinue).Source
$cocoaResources=(Get-Command windres.exe -ErrorAction SilentlyContinue).Source
if(-not $cocoaCompiler -or -not $cocoaResources){throw '请将 MinGW-w64 x64 的 gcc.exe 和 windres.exe 加入 PATH。'}
$cocoaTarget=& $cocoaCompiler -dumpmachine
if($LASTEXITCODE -ne 0 -or $cocoaTarget -notlike 'x86_64-*mingw*'){throw '请使用以 Windows x64 为目标的 MinGW-w64。'}
$cocoaRelease=New-Item -ItemType Directory -Path (Join-Path $cocoaRoot 'release') -Force
if($cocoaRelease.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'release 目录需要位于工程内。'}
if([string]::IsNullOrWhiteSpace($OutputName) -or $OutputName -in '.', '..' -or
    $OutputName.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or $OutputName -ne $OutputName.TrimEnd(' ', '.')){
    throw 'OutputName 需要是 release 下的单个目录名。'
}
$cocoaOutput=Join-Path $cocoaRelease.FullName $OutputName
$cocoaStage=New-Item -ItemType Directory -Path (Join-Path $cocoaRelease.FullName ('.build-'+[guid]::NewGuid().ToString('N')))
$cocoaBundle=Join-Path $cocoaStage.FullName 'bundle'
$cocoaDesktop=Join-Path $cocoaBundle 'runtime'
$cocoaDocs=Join-Path $cocoaBundle 'docs'
$cocoaLauncher=Join-Path $cocoaBundle 'Cocoa.Desktop.exe'
$cocoaLauncherResources=Join-Path $cocoaStage.FullName 'launcher.o'
$cocoaSettings=Join-Path $cocoaStage.FullName 'settings'
$cocoaPrevious=Join-Path $cocoaStage.FullName 'previous'
$cocoaPublished=$false
Push-Location $cocoaRoot
try{
    if($Verify -and -not $MenuOnly){
        & $cocoaDotnet run --project 'tests\Cocoa.Tests\Cocoa.Tests.csproj' -- (Join-Path $cocoaQa 'core-tests.json')
        if($LASTEXITCODE -ne 0){throw '行为引擎测试失败。'}
    }
    & $cocoaDotnet publish 'src\Cocoa.Desktop\Cocoa.Desktop.csproj' -c Release -r win-x64 --self-contained $cocoaSelfContained -p:PublishSingleFile=false -p:CopyOutputSymbolsToPublishDirectory=false -o $cocoaDesktop --nologo -v minimal
    if($LASTEXITCODE -ne 0){throw '桌宠发布失败。'}
    & $cocoaDotnet publish 'src\Cocoa.Settings\Cocoa.Settings.csproj' -c Release -r win-x64 --self-contained $cocoaSelfContained -p:PublishSingleFile=false -p:CopyOutputSymbolsToPublishDirectory=false -o $cocoaSettings --nologo -v minimal
    if($LASTEXITCODE -ne 0){throw '设置界面发布失败。'}

    # Both executables use the same Windows Desktop runtime. Verify shared files before merging.
    foreach($file in Get-ChildItem -LiteralPath $cocoaSettings -File -Recurse){
        $relative=$file.FullName.Substring($cocoaSettings.Length+1)
        $destination=Join-Path $cocoaDesktop $relative
        if(Test-Path -LiteralPath $destination){
            $desktopHash=(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
            $settingsHash=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            if($desktopHash -ne $settingsHash){throw "两个程序的发布文件不一致：$relative"}
            continue
        }
        $parent=Split-Path -Parent $destination
        if(-not (Test-Path -LiteralPath $parent)){New-Item -ItemType Directory -Path $parent | Out-Null}
        Copy-Item -LiteralPath $file.FullName -Destination $destination
    }

    $cocoaVersionParts=$cocoaVersion.Split('.')
    & $cocoaResources -i 'src\Cocoa.Launcher\launcher.rc' -O coff -o $cocoaLauncherResources `
        --define "COCOA_MAJOR=$($cocoaVersionParts[0])" --define "COCOA_MINOR=$($cocoaVersionParts[1])" `
        --define "COCOA_PATCH=$($cocoaVersionParts[2])" --define "COCOA_VERSION=$cocoaVersion"
    if($LASTEXITCODE -ne 0){throw '启动程序图标编译失败。'}
    & $cocoaCompiler -O2 -Wall -Wextra -Werror -s -static -municode -mwindows 'src\Cocoa.Launcher\launcher.c' $cocoaLauncherResources -o $cocoaLauncher
    if($LASTEXITCODE -ne 0){throw '启动程序编译失败。'}

    if($Verify -and $MenuOnly){
        $cocoaMenuReport=Join-Path $cocoaQa 'windows-final'
        $cocoaMenuStarted=Get-Date
        $cocoaMenuProcess=Start-Process -FilePath $cocoaLauncher -ArgumentList ('--test-menu "'+$cocoaMenuReport+'"') -WindowStyle Hidden -PassThru
        if(-not $cocoaMenuProcess.WaitForExit(35000)){throw '右键菜单测试超时。'}
        $cocoaMenuResult=Join-Path $cocoaMenuReport 'windows-integration.json'
        if(-not (Test-Path -LiteralPath $cocoaMenuResult) -or (Get-Item -LiteralPath $cocoaMenuResult).LastWriteTime -lt $cocoaMenuStarted){
            $cocoaMenuError=Join-Path $cocoaMenuReport 'integration-error.txt'
            if(Test-Path -LiteralPath $cocoaMenuError){Get-Content -LiteralPath $cocoaMenuError}
            throw '右键菜单测试未生成新报告。'
        }
        $cocoaMenuChecks=(Get-Content -Raw -LiteralPath $cocoaMenuResult | ConvertFrom-Json).checks
        $cocoaMenuFailures=@($cocoaMenuChecks | Where-Object { -not $_.pass })
        if($cocoaMenuFailures.Count -gt 0){$cocoaMenuFailures;throw '右键菜单测试失败。'}
        Write-Output ("{0} 项右键菜单检查通过。" -f $cocoaMenuChecks.Count)
    }
    New-Item -ItemType Directory -Path $cocoaDocs | Out-Null
    Copy-Item -LiteralPath (Join-Path $cocoaRoot 'README.md') -Destination (Join-Path $cocoaDocs '使用说明.md')
    Copy-Item -LiteralPath (Join-Path $cocoaRoot 'docs\TESTING.md') -Destination (Join-Path $cocoaDocs '验证与限制.md')

    if($CompressOnDisk){
        $cocoaCompression=& compact.exe /C ("/S:$cocoaBundle") /EXE:LZX /Q '*'
        if($LASTEXITCODE -ne 0){$cocoaCompression;throw '发布目录的 NTFS 压缩失败。'}
        $cocoaCompression | Select-Object -Last 3
    }

    if(Test-Path -LiteralPath $cocoaOutput){
        $existing=Get-Item -LiteralPath $cocoaOutput -Force
        if(-not $existing.PSIsContainer -or $existing.Parent.FullName -ne $cocoaRelease.FullName -or
            ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw "无法替换发布目录：$cocoaOutput"
        }
        $existingRuntime=Join-Path $existing.FullName 'runtime'
        if(Test-Path -LiteralPath (Join-Path $existingRuntime 'Cocoa.Desktop.deps.json') -PathType Leaf){
            if((Get-Item -LiteralPath $existingRuntime).Attributes -band [IO.FileAttributes]::ReparsePoint){
                throw "无法替换发布运行库：$existingRuntime"
            }
        }elseif(Test-Path -LiteralPath (Join-Path $existing.FullName 'Cocoa.Desktop.deps.json') -PathType Leaf){
            $existingRuntime=$existing.FullName
        }else{
            throw "无法替换发布目录：$cocoaOutput"
        }
        foreach($profile in 'user-data', 'test-data'){
            $profilePath=Join-Path $existingRuntime $profile
            if(-not (Test-Path -LiteralPath $profilePath)){$profilePath=Join-Path $existing.FullName $profile}
            if(Test-Path -LiteralPath $profilePath){Copy-Item -LiteralPath $profilePath -Destination $cocoaDesktop -Recurse}
        }
        Move-Item -LiteralPath $existing.FullName -Destination $cocoaPrevious
    }
    try{
        if((Get-Item -LiteralPath $cocoaBundle).Parent.FullName -ne $cocoaStage.FullName){throw '发布暂存目录无效。'}
        Move-Item -LiteralPath $cocoaBundle -Destination $cocoaOutput
        $cocoaPublished=$true
    }catch{
        if(Test-Path -LiteralPath $cocoaPrevious){Move-Item -LiteralPath $cocoaPrevious -Destination $cocoaOutput}
        throw
    }
    Write-Output $cocoaOutput
}finally{
    Pop-Location
    if($cocoaPublished -or -not (Test-Path -LiteralPath $cocoaPrevious)){
        $cocoaStageItem=Get-Item -LiteralPath $cocoaStage.FullName
        if($cocoaStageItem.Parent.FullName -eq $cocoaRelease.FullName -and
            -not ($cocoaStageItem.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            Remove-Item -LiteralPath $cocoaStageItem.FullName -Recurse -Force
        }
    }
}
