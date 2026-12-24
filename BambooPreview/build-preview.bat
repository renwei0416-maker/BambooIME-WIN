@echo off
setlocal
rem Build the real Weasel candidate-window renderer used by BambooSettings.
rem The DLL links the freshly built Release x64 WeaselUI.lib; no fake GDI preview.
pushd "%~dp0.."
where cl >nul 2>nul
if errorlevel 1 (
  if exist "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
)
where cl >nul 2>nul
if errorlevel 1 (
  echo Error: cl.exe was not found; install the Visual Studio C++ build tools.
  popd
  exit /b 1
)
if not exist msbuild\Release\x64\WeaselUI.lib (
  echo Error: msbuild\Release\x64\WeaselUI.lib is missing; build WeaselUI first.
  popd
  exit /b 1
)
cl /nologo /LD /std:c++17 /utf-8 /EHsc /O2 /DNDEBUG /DWIN32 /D_LIB ^
  /Iinclude /I..\..\deps\boost\boost_1_84_0 ^
  /Fe:output\BambooPreview.dll /Fo:msbuild\Release\x64\BambooPreview.obj ^
  BambooPreview\BambooPreview.cpp msbuild\Release\x64\WeaselUI.lib ^
  d2d1.lib dwrite.lib d3d11.lib dcomp.lib dxgi.lib shcore.lib ^
  windowscodecs.lib ole32.lib user32.lib gdi32.lib advapi32.lib
if errorlevel 1 (
  popd
  exit /b 1
)
popd
exit /b 0
