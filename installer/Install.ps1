# Shared installer for OpenAxis SOLIDWORKS. Windows PowerShell 5.1, x64.
# The user mode never requests elevation or writes HKLM.
param(
    [ValidateSet('Admin','User')][string]$Mode='Admin',
    [ValidateSet('Install','Uninstall','Load')][string]$Action='Install',
    [string]$ApiPath=''
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$version=(Get-Content -LiteralPath (Join-Path $root 'version.txt') -Raw).Trim()
$guid='{B95C0D9F-8D61-4C4D-8590-D250AB69A0AD}'
$progId='OpenAxis.SolidWorks.Addin'
$dllName='OpenAxis.SolidWorks.dll'
$machineDiscovery="HKLM:\SOFTWARE\SolidWorks\Addins\$guid"
$machineCom="HKLM:\SOFTWARE\Classes\CLSID\$guid\InprocServer32"
$userCom="HKCU:\Software\Classes\CLSID\$guid"
$userProg="HKCU:\Software\Classes\$progId"
$userDiscovery="HKCU:\Software\SolidWorks\Addins\$guid"
$userStartup="HKCU:\Software\SolidWorks\AddInsStartup\$guid"
$settingsDir=Join-Path $env:APPDATA 'OpenAxis'
$regasm=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
$installRoot=if($Mode -eq 'Admin'){Join-Path $env:ProgramFiles 'OpenAxis-SolidWorks'}else{Join-Path $env:LOCALAPPDATA 'OpenAxis-SolidWorks'}
$installDir=Join-Path $installRoot $version
$installedDll=Join-Path $installDir $dllName
$payload=Join-Path $root 'payload'
$project=Join-Path $root 'src\OpenAxis.SolidWorks\OpenAxis.SolidWorks.csproj'
$cache=Join-Path $settingsDir 'installer-api-path.txt'
$log=Join-Path $env:TEMP "OpenAxis-$($Mode.ToLower())-installer.log"
$transcript=$false
$admin=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
function Require-ClosedSW {
    if(Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue){throw 'Close all SOLIDWORKS windows before installing or uninstalling, then retry.'}
}
function RegAsm-Run([string]$Dll,[string[]]$Options) {
    & $regasm $Dll @Options | Out-Host
    if($LASTEXITCODE -ne 0){throw "RegAsm failed (exit $LASTEXITCODE): $Dll"}
}
function Test-Api([string]$Path) {
    if(-not $Path){return $false}
    foreach($name in 'sldworks','swconst','swpublished','swcommands'){
        if(-not (Test-Path -LiteralPath (Join-Path $Path "SolidWorks.Interop.$name.dll") -PathType Leaf)){return $false}
    }
    return $true
}
function Find-Api {
    if($ApiPath){
        if(-not (Test-Api $ApiPath)){throw "Invalid API folder: $ApiPath"}
        return (Resolve-Path -LiteralPath $ApiPath).Path
    }
    $candidates=New-Object 'System.Collections.Generic.List[string]'
    function Add-Candidate([string]$p){
        if(-not $p){return}
        try {
            foreach($q in @($p,([IO.Path]::Combine($p,'api\redist')),([IO.Path]::Combine($p,'SOLIDWORKS\api\redist')))){
                if(Test-Api $q){$full=(Resolve-Path -LiteralPath $q).Path; if(-not $candidates.Contains($full)){$candidates.Add($full)}}
            }
        } catch { Write-Verbose "Skipping inaccessible path: $p" }
    }
    if(Test-Path -LiteralPath $cache){Add-Candidate ((Get-Content -LiteralPath $cache -Raw).Trim())}
    # Registry install locations / App Paths, independent of drive letter.
    foreach($registry in @('HKLM:\SOFTWARE\SolidWorks','HKLM:\SOFTWARE\Dassault Systemes','HKCU:\SOFTWARE\SolidWorks')){
        if(Test-Path $registry){
            foreach($key in (Get-ChildItem $registry -ErrorAction SilentlyContinue)){
                foreach($kp in @($key.PSPath,($key.PSPath+'\Setup'))){
                    if(Test-Path $kp){
                        $item=Get-ItemProperty $kp -ErrorAction SilentlyContinue
                        foreach($prop in $item.PSObject.Properties){
                            if($prop.Name -notlike 'PS*' -and $prop.Value -is [string] -and $prop.Value -match '^[A-Za-z]:\\'){
                                Add-Candidate $prop.Value
                            }
                        }
                    }
                }
            }
        }
    }
    $appPath='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\SLDWORKS.exe'
    if(Test-Path $appPath){$exe=(Get-Item $appPath).GetValue('');if($exe){Add-Candidate (Split-Path -Parent $exe)}}
    # Common layouts on all accessible filesystem drives, including custom Programs folders.
    foreach($drive in Get-PSDrive -PSProvider FileSystem){
        foreach($relative in @('Program Files\SOLIDWORKS Corp\SOLIDWORKS','Programs\SOLIDWORKS\SOLIDWORKS','SOLIDWORKS\SOLIDWORKS','SOLIDWORKS Corp\SOLIDWORKS')){
            Add-Candidate (Join-Path $drive.Root $relative)
        }
        foreach($parent in @('Program Files\Dassault Systemes','Programs\Dassault Systemes')){
            $dir=Join-Path $drive.Root $parent
            if(Test-Path -LiteralPath $dir){foreach($sw in Get-ChildItem -LiteralPath $dir -Directory -ErrorAction SilentlyContinue | Where-Object Name -like 'SOLIDWORKS*'){Add-Candidate $sw.FullName}}
        }
    }
    if($candidates.Count -eq 1){Write-Host "Detected API: $($candidates[0])";return $candidates[0]}
    if($candidates.Count -gt 1){
        Write-Host 'Multiple SOLIDWORKS API installations found:'
        for($i=0;$i -lt $candidates.Count;$i++){Write-Host "  $($i+1). $($candidates[$i])"}
        $choice=Read-Host 'Enter number or paste another API folder'
        $idx=0
        if([int]::TryParse($choice,[ref]$idx) -and $idx -ge 1 -and $idx -le $candidates.Count){return $candidates[$idx-1]}
        $manual=$choice.Trim('"')
    }else{
        Write-Host 'No valid API folder was detected.'
        $manual=(Read-Host 'Paste the SOLIDWORKS api\redist folder').Trim('"')
    }
    if(-not (Test-Api $manual)){throw "API folder does not contain all four interop DLLs: $manual"}
    return (Resolve-Path -LiteralPath $manual).Path
}
function Get-Payload {
    $file=Join-Path $payload $dllName
    if($Mode -eq 'User' -and (Test-Path -LiteralPath $file)){
        $actual=[Reflection.AssemblyName]::GetAssemblyName($file).Version
        if($actual.ToString(3) -ne $version){throw "Payload version $actual does not match package $version. Rebuild on the home PC."}
        Write-Host "Using prebuilt same-version payload (no SDK required): $file"
        return $file
    }
    $dotnet=Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if(-not $dotnet){throw 'The .NET 8+ SDK is required to build. On a company PC use the same-version DLL from the home installer payload folder instead.'}
    $sdk=& $dotnet.Source --list-sdks
    if(-not ($sdk | Where-Object {$_ -match '^(?:[89]|[1-9][0-9]+)\.'})){throw 'No .NET 8 or later SDK found. Install an approved SDK or use the prebuilt payload.'}
    $api=Find-Api
    Write-Host "Building $version against: $api"
    & $dotnet.Source build $project -c Release "-p:SolidWorksApiPath=$api" | Out-Host
    if($LASTEXITCODE -ne 0){throw 'Build failed; no registration or installed DLL was changed.'}
    $built=Join-Path $root "src\OpenAxis.SolidWorks\bin\Release\$dllName"
    if(-not (Test-Path -LiteralPath $built -PathType Leaf)){throw "Build output missing: $built"}
    $actual=[Reflection.AssemblyName]::GetAssemblyName($built).Version
    if($actual.ToString(3) -ne $version){throw "Build output is not version $version"}
    New-Item -ItemType Directory -Force -Path $payload,$settingsDir | Out-Null
    Copy-Item -LiteralPath $built -Destination $file -Force
    Set-Content -LiteralPath $cache -Value $api
    return $file
}
function Get-MachineDll {
    if(Test-Path $machineCom){
        $code=(Get-Item $machineCom).GetValue('CodeBase')
        if($code){try{return ([uri]$code).LocalPath}catch{return $null}}
    }
    return $null
}
function Get-UserDll {
    if(Test-Path "$userCom\InprocServer32"){
        $code=(Get-Item "$userCom\InprocServer32").GetValue('CodeBase')
        if($code){try{return ([uri]$code).LocalPath}catch{return $null}}
    }
    return $null
}
function Remove-UserRegistration {
    $keys=@($userCom,$userProg,$userDiscovery)
    if(-not (Test-Path $machineDiscovery)){$keys+=$userStartup}
    foreach($key in $keys){
        if(Test-Path $key){Remove-Item -LiteralPath $key -Recurse -Force}
    }
}
function Register-User([string]$Dll) {
    # RegAsm /regfile emits COM metadata without running custom HKLM callbacks.
    # Restrict the rewrite to this add-in's own CLSID and ProgID.
    $temp=Join-Path $env:TEMP ("OpenAxis-"+[guid]::NewGuid().ToString()+".reg")
    try {
        RegAsm-Run $Dll @('/codebase',"/regfile:$temp")
        $raw=Get-Content -LiteralPath $temp -Raw
        $matches=[regex]::Matches($raw,'(?im)^\[([^\]]+)\]\s*$')
        if($matches.Count -eq 0){throw 'RegAsm generated no registry keys.'}
        $allowed1="HKEY_CLASSES_ROOT\CLSID\$guid"
        $allowed2="HKEY_CLASSES_ROOT\$progId"
        foreach($m in $matches){
            $k=$m.Groups[1].Value
            if(-not ($k -eq $allowed1 -or $k.StartsWith($allowed1+'\',[StringComparison]::OrdinalIgnoreCase) -or $k -eq $allowed2 -or $k.StartsWith($allowed2+'\',[StringComparison]::OrdinalIgnoreCase))){
                throw "Unexpected registry entry in generated file: $k"
            }
        }
        $rewritten=$raw -replace '(?im)^\[HKEY_CLASSES_ROOT\\','[HKEY_CURRENT_USER\Software\Classes\'
        $rewritten=$rewritten -replace '(?im)^REGEDIT4\s*$',"Windows Registry Editor Version 5.00`r`n"
        Set-Content -LiteralPath $temp -Value $rewritten -Encoding Unicode
        & reg.exe import $temp /reg:64 | Out-Host
        if($LASTEXITCODE -ne 0){throw 'Per-user COM registration failed.'}
        # Optional per-user discovery; many SOLIDWORKS versions ignore it.
        $discovery=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Software\SolidWorks\Addins\$guid")
        try {
            $discovery.SetValue('',0,[Microsoft.Win32.RegistryValueKind]::DWord)
            $discovery.SetValue('Title','OpenAxis')
            $discovery.SetValue('Description','Rotatrix / OpenAxis spatial-input navigation')
        } finally {$discovery.Dispose()}
        $startup=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Software\SolidWorks\AddInsStartup\$guid")
        try {$startup.SetValue('',1,[Microsoft.Win32.RegistryValueKind]::DWord)} finally {$startup.Dispose()}
    } finally {Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue}
}
try {
    if(-not [Environment]::Is64BitProcess){throw 'Use 64-bit Windows PowerShell (SOLIDWORKS is 64-bit).'}
    if($Mode -eq 'Admin' -and -not $admin){
        throw 'Right-click INSTALL-ADMIN.cmd (or UNINSTALL-ADMIN.cmd) and choose Run as administrator.'
    }
    if($Mode -eq 'User' -and $admin){Write-Host 'Per-user mode: no machine-wide registration will be changed.'}
    Start-Transcript -Path $log -Force | Out-Null; $transcript=$true
    Write-Host "OpenAxis SOLIDWORKS $version | $Mode | $Action"
    if($Action -eq 'Load'){
        if($Mode -ne 'User'){throw 'Manual load is for the per-user installation only.'}
        if(-not (Test-Path -LiteralPath $installedDll)){throw 'Run INSTALL-PER-USER.cmd first.'}
        if(Test-Path $machineDiscovery){throw 'Machine-wide OpenAxis exists. Use Tools > Add-Ins; ask IT before changing it.'}
        $sw=[Runtime.InteropServices.Marshal]::GetActiveObject('SldWorks.Application')
        $status=$sw.LoadAddIn($installedDll)
        Write-Host "SOLIDWORKS LoadAddIn status: $status"
        if($status -notin @(0,2)){throw 'SOLIDWORKS did not confirm load. This version may require machine-wide discovery. Ask IT for one-time administrator installation.'}
        Write-Host 'Load requested successfully. Verify the OpenAxis toolbar and log handshake in SOLIDWORKS.'
    }elseif($Action -eq 'Uninstall'){
        Require-ClosedSW
        if($Mode -eq 'User'){
            Remove-UserRegistration
        }else{
            $old=Get-MachineDll
            if($old -and (Test-Path -LiteralPath $old)){RegAsm-Run $old @('/unregister')}
            elseif(Test-Path $machineDiscovery){throw 'Registered DLL is missing. Run the admin installer to repair registration, then uninstall.'}
        }
        Write-Host 'Unregistered. Installed build files and user settings are retained for repair or rollback.'
    }else{
        Require-ClosedSW
        if(-not (Test-Path -LiteralPath $regasm)){throw '64-bit .NET Framework RegAsm.exe is missing.'}
        if($Mode -eq 'User' -and ((Test-Path $machineDiscovery) -or (Test-Path $machineCom))){throw 'A machine-wide OpenAxis is already registered. Do not shadow it with a user installation; ask IT to enable or update it.'}
        if($Mode -eq 'Admin' -and (Test-Path $userCom)){throw 'A per-user OpenAxis is registered. Remove that registration using UNINSTALL-PER-USER.cmd in the original user account before the admin installation.'}
        $source=Get-Payload
        New-Item -ItemType Directory -Force -Path $installDir | Out-Null
        $backup=$null
        if(Test-Path -LiteralPath $installedDll){
            $backup=Join-Path $installDir ($dllName+'.previous')
            Copy-Item -LiteralPath $installedDll -Destination $backup -Force
        }
        $old=if($Mode -eq 'Admin'){Get-MachineDll}else{Get-UserDll}
        $oldExisted=$old -and (Test-Path -LiteralPath $old)
        if($oldExisted){
            $oldVersion=[Reflection.AssemblyName]::GetAssemblyName($old).Version
            if($oldVersion -gt [version]($version+'.0')){throw "Installed version $oldVersion is newer; downgrade is not automatic."}
        }
        $oldRemoved=$false
        $newCopied=$false
        try {
            if($Mode -eq 'Admin' -and $oldExisted){$oldRemoved=$true;RegAsm-Run $old @('/unregister')}
            if($Mode -eq 'User'){Remove-UserRegistration}
            Copy-Item -LiteralPath $source -Destination $installedDll -Force
            $newCopied=$true
            if($Mode -eq 'Admin'){
                RegAsm-Run $installedDll @('/codebase')
                if(-not (Test-Path $machineDiscovery)){throw 'SOLIDWORKS discovery entry was not created.'}
            }else{
                Register-User $installedDll
            }
        }catch{
            $failure=$_
            Write-Warning 'Installation failed. Attempting to restore the previous registration.'
            try {
                if($Mode -eq 'Admin' -and $newCopied -and (Test-Path -LiteralPath $installedDll)){try{RegAsm-Run $installedDll @('/unregister')}catch{Write-Warning 'New registration cleanup failed.'}}
                if($Mode -eq 'User'){Remove-UserRegistration}
                if($backup){Copy-Item -LiteralPath $backup -Destination $installedDll -Force}
                if($Mode -eq 'Admin' -and $oldRemoved -and (Test-Path -LiteralPath $old)){RegAsm-Run $old @('/codebase')}
                if($Mode -eq 'User' -and $oldExisted -and (Test-Path -LiteralPath $old)){Register-User $old}
            }catch{Write-Warning "Rollback needs manual repair: $_"}
            throw $failure
        }
        Write-Host "Installed DLL: $installedDll"
        if($Mode -eq 'Admin'){
            Write-Host 'SUCCESS. Start Rotatrix and SOLIDWORKS, then check Tools > Add-Ins > OpenAxis.'
            Write-Host "Transfer the payload folder with this release to another approved PC if building there is not possible."
        }else{
            Write-Host 'Per-user registration created (not a confirmed SOLIDWORKS load).'
            Write-Host 'Open SOLIDWORKS normally, then run LOAD-PER-USER.cmd. If loading fails, ask IT to run the admin installer.'
        }
    }
    Write-Host "Installer log: $log"
    exit 0
}catch{
    Write-Host "ERROR: $_" -ForegroundColor Red
    Write-Host "Installer log: $log"
    exit 1
}finally{if($transcript){Stop-Transcript | Out-Null}}
