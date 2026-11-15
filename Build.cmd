@echo off
setlocal
cd /d "%~dp0"
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework C# compiler was not found.
  exit /b 1
)
set "BINARY_ATLAS_STAGE=.build-%RANDOM%-%RANDOM%"
mkdir "%BINARY_ATLAS_STAGE%" || exit /b 1
"%CSC%" /nologo /target:winexe /platform:anycpu "/out:%BINARY_ATLAS_STAGE%\BinaryAtlas.exe" /win32icon:branding\BinaryAtlas.ico /resource:branding\BinaryAtlas.ico,BinaryAtlas.Icon /resource:branding\BinaryAtlas-logo.png,BinaryAtlas.Logo /resource:Guide.md,BinaryAtlas.Guide /resource:LICENSE,BinaryAtlas.License /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Data.dll /r:System.Net.Http.dll /r:System.Security.dll /r:System.Web.Extensions.dll BinaryAtlas.cs Workspace.cs Analyst.cs MemoryView.cs Settings.cs Workbench.cs GuideView.cs EvidenceSearch.cs ProjectComparison.cs AnalystOverview.cs
if errorlevel 1 goto failed
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$ErrorActionPreference='Stop'; $root=(Get-Location).Path; $next=Join-Path (Join-Path $root $env:BINARY_ATLAS_STAGE) 'BinaryAtlas.exe'; $current=Join-Path $root 'BinaryAtlas.exe'; if ([IO.File]::Exists($current)) { $archive=Join-Path $root 'Previous Versions'; [void][IO.Directory]::CreateDirectory($archive); $version=[IO.File]::GetLastWriteTimeUtc($current).ToString('yyyyMMdd-HHmmssZ'); $sha=[Security.Cryptography.SHA256]::Create(); $stream=[IO.File]::OpenRead($current); try { $hash=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').Substring(0,8) } finally { $stream.Dispose(); $sha.Dispose() }; $backup=Join-Path $archive ('BinaryAtlas-v'+$version+'-'+$hash+'.exe'); if ([IO.File]::Exists($backup)) { $backup=Join-Path $archive ('BinaryAtlas-v'+$version+'-'+$hash+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8)+'.exe') }; [IO.File]::Replace($next,$current,$backup); Write-Output ('Archived '+[IO.Path]::GetFileName($backup)) } else { [IO.File]::Move($next,$current) }"
if errorlevel 1 (
  echo Could not publish BinaryAtlas.exe. Close Binary Atlas before rebuilding.
  goto failed
)
rmdir "%BINARY_ATLAS_STAGE%"
echo Built BinaryAtlas.exe.
exit /b 0

:failed
if exist "%BINARY_ATLAS_STAGE%\BinaryAtlas.exe" del "%BINARY_ATLAS_STAGE%\BinaryAtlas.exe"
rmdir "%BINARY_ATLAS_STAGE%"
exit /b 1
