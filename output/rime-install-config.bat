rem Location of download cache
rem set download_cache_dir=%TEMP%

rem Do not update packages; only download missing files.
rem CAUTION: may suffer from incomplete downloads.
rem set no_update=1

rem Location of Rime configuration manager and downloaded packages
rem set plum_dir=%APPDATA%\plum

rem Location of the active BambooIME schema directory
set key=HKEY_CURRENT_USER\SOFTWARE\BambooIME
set "rime_root="
set "rime_profile="
for /f "tokens=2*" %%a in ('reg query "%key%" /v "BambooRoot" 2^>nul') do set "rime_root=%%b"
for /f "tokens=2*" %%a in ('reg query "%key%" /v "BambooActiveProfile" 2^>nul') do set "rime_profile=%%b"
if not defined rime_root set "rime_root=%APPDATA%\BambooIME"
if not defined rime_profile set "rime_profile=wanxiang-base"
set "rime_dir=%rime_root%\%rime_profile%"

rem Disable /plum/ bash script; use batch installer only.
rem set use_plum=0
