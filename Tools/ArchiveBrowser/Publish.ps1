param([Parameter(Mandatory)][string]$OutputDirectory,[Parameter(Mandatory)][string]$ZipPath,[switch]$NoRestore)
$ErrorActionPreference='Stop'
if((Test-Path -LiteralPath $OutputDirectory) -and @(Get-ChildItem -LiteralPath $OutputDirectory -Force).Count){throw 'Browser package directory must be empty'}
$program=Join-Path $OutputDirectory 'Program'
New-Item -ItemType Directory -Path $program,(Join-Path $OutputDirectory 'Data') -Force | Out-Null
& node (Join-Path $PSScriptRoot 'build-web.mjs')
if($LASTEXITCODE){throw 'Browser frontend build failed'}
$argsList=@('publish',(Join-Path $PSScriptRoot 'ArchiveBrowser.csproj'),'-c','Release','-r','win-x64','-p:Platform=x64','--self-contained','true','-p:PublishReadyToRun=false','-p:NuGetAudit=false','-o',$program)
if($NoRestore){$argsList+='--no-restore'}
& dotnet @argsList
if($LASTEXITCODE){throw 'Browser publish failed'}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /reference:System.Windows.Forms.dll /target:winexe /platform:x64 ('/win32icon:'+(Join-Path $PSScriptRoot 'Browser.ico')) ('/out:'+(Join-Path $OutputDirectory 'ArchiveBrowser.exe')) (Join-Path $PSScriptRoot 'Launcher.txt')
if($LASTEXITCODE){throw 'Browser launcher failed'}
$docs=Join-Path $OutputDirectory 'Documentation'
New-Item -ItemType Directory -Path $docs -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $docs
if(@(Get-ChildItem -LiteralPath (Join-Path $OutputDirectory 'Data') -Force).Count){throw 'Browser Data is not empty'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
if(Test-Path -LiteralPath $ZipPath){throw 'Browser ZIP already exists; select a new output name'}
[IO.Compression.ZipFile]::CreateFromDirectory($OutputDirectory,$ZipPath,[IO.Compression.CompressionLevel]::Fastest,$false)
[IO.File]::WriteAllText($ZipPath+'.sha256',(Get-FileHash -LiteralPath $ZipPath).Hash+'  '+[IO.Path]::GetFileName($ZipPath),[Text.Encoding]::ASCII)
