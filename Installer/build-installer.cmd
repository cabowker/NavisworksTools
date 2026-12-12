@echo off
rem Builds and signs the App Store zip and the MSI into the dist folder.
rem Run "az login" first if you are not signed in. Unsigned test build: build-installer.cmd -p:Sign=false
cd /d "%~dp0.."
dotnet msbuild Installer\Package.proj -nologo -v:m %*
if errorlevel 1 (echo. & echo Build failed. & pause & exit /b 1)
echo.
echo Done. Output is in %cd%\dist
start "" "%cd%\dist"
pause
