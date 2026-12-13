@echo off
setlocal
pushd "%~dp0Program\bin\Debug\net10.0" || exit /b 1
".\MintServer.exe" --native-login
set "entry_result=%errorlevel%"
if not "%entry_result%"=="0" pause
popd
exit /b %entry_result%
