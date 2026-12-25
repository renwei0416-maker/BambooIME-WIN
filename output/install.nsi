; BambooIME installation script
!include FileFunc.nsh
!include LogicLib.nsh
!include MUI2.nsh
!include x64.nsh
!include winVer.nsh

Unicode true

;--------------------------------
; General

!ifndef WEASEL_VERSION
!define WEASEL_VERSION 0.0.3
!endif

!ifndef WEASEL_BUILD
!define WEASEL_BUILD 0
!endif

!define REG_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\BambooIME"

; The name of the installer
Name "BambooIME 苍竹输入法 ${WEASEL_VERSION}"

; The file to write
OutFile "archives\BambooIME-${WEASEL_VERSION}-setup.exe"

VIProductVersion "${WEASEL_VERSION}.${WEASEL_BUILD}"
VIAddVersionKey /LANG=2052 "ProductName" "BambooIME 苍竹输入法"
VIAddVersionKey /LANG=2052 "Comments" "Powered by RIME | 中州韻輸入法引擎"
VIAddVersionKey /LANG=2052 "CompanyName" "BambooIME contributors"
VIAddVersionKey /LANG=2052 "LegalCopyright" "BambooIME contributors; based on Rime/Weasel, Copyleft RIME Developers"
VIAddVersionKey /LANG=2052 "FileDescription" "BambooIME 苍竹输入法 Windows 安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${WEASEL_VERSION}"

!define MUI_ICON ..\resource\weasel.ico
SetCompressor /SOLID lzma


; Request application privileges for Windows Vista
RequestExecutionLevel admin

;--------------------------------

; Pages

!insertmacro MUI_PAGE_LICENSE "LICENSE.txt"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TEXT "$(FINISHTEXT)"
!define MUI_FINISHPAGE_RUN "$INSTDIR\BambooSettings.exe"
!define MUI_FINISHPAGE_RUN_PARAMETERS "/wizard"
!define MUI_FINISHPAGE_RUN_TEXT "$(LNKFORWIZARD)"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

;--------------------------------

; Languages

!insertmacro MUI_LANGUAGE "TradChinese"
LangString DISPLAYNAME ${LANG_TRADCHINESE} "BambooIME 苍竹输入法"
LangString LNKFORMANUAL ${LANG_TRADCHINESE} "BambooIME 使用說明"
LangString LNKFORSETTING ${LANG_TRADCHINESE} "BambooIME 設定中心"
LangString LNKFORDEPLOY ${LANG_TRADCHINESE} "重新部署輸入法"
LangString LNKFORUSERFOLDER ${LANG_TRADCHINESE} "開啟當前方案資料夾"
LangString LNKFORUPDATER ${LANG_TRADCHINESE} "檢查更新"
LangString LNKFORUNINSTALL ${LANG_TRADCHINESE} "卸載 BambooIME"
LangString LNKFORWIZARD ${LANG_TRADCHINESE} "開啟設定精靈（輸入方式、編碼方式、輔助碼）"
LangString FINISHTEXT ${LANG_TRADCHINESE} "安裝完成。$\r$\n$\r$\n可勾選下方選項啟動設定精靈，依序選擇輸入方式、編碼方式與輔助碼。之後也可以從開始功能表開啟設定中心。"
LangString SYSTEMVERSIONNOTOK ${LANG_TRADCHINESE} "您的系统不被支持，最低系統要求:Windows 8.1!"

!insertmacro MUI_LANGUAGE "SimpChinese"
LangString DISPLAYNAME ${LANG_SIMPCHINESE} "BambooIME 苍竹输入法"
LangString LNKFORMANUAL ${LANG_SIMPCHINESE} "BambooIME 使用说明"
LangString LNKFORSETTING ${LANG_SIMPCHINESE} "BambooIME 设置中心"
LangString LNKFORDEPLOY ${LANG_SIMPCHINESE} "重新部署输入法"
LangString LNKFORUSERFOLDER ${LANG_SIMPCHINESE} "打开当前方案文件夹"
LangString LNKFORUPDATER ${LANG_SIMPCHINESE} "检查更新"
LangString LNKFORUNINSTALL ${LANG_SIMPCHINESE} "卸载 BambooIME"
LangString LNKFORWIZARD ${LANG_SIMPCHINESE} "打开设置向导（输入方式、编码方式、辅助码）"
LangString FINISHTEXT ${LANG_SIMPCHINESE} "安装完成。$\r$\n$\r$\n可勾选下方选项启动设置向导，依次选择输入方式、编码方式和辅助码。稍后也可以从开始菜单打开设置中心。"
LangString SYSTEMVERSIONNOTOK ${LANG_SIMPCHINESE} "您的系統不被支持，最低系统要求:Windows 8.1!"

!insertmacro MUI_LANGUAGE "English"
LangString DISPLAYNAME ${LANG_ENGLISH} "BambooIME"
LangString LNKFORMANUAL ${LANG_ENGLISH} "BambooIME Manual"
LangString LNKFORSETTING ${LANG_ENGLISH} "BambooIME Settings"
LangString LNKFORDEPLOY ${LANG_ENGLISH} "Redeploy input method"
LangString LNKFORUSERFOLDER ${LANG_ENGLISH} "Open current profile folder"
LangString LNKFORUPDATER ${LANG_ENGLISH} "Check for updates"
LangString LNKFORUNINSTALL ${LANG_ENGLISH} "Uninstall BambooIME"
LangString LNKFORWIZARD ${LANG_ENGLISH} "Open the setup wizard (input method, encoding, auxiliary code)"
LangString FINISHTEXT ${LANG_ENGLISH} "Installation complete.$\r$\n$\r$\nTick the option below to open the setup wizard and choose your input method, encoding and auxiliary code. The Settings Center is also available from the Start menu later."
LangString SYSTEMVERSIONNOTOK ${LANG_ENGLISH} "Your system not supported, minimium system required: Windows 8.1!"

;--------------------------------

Function .onInit
  ; if not version >= 8.1, quit and MessageBox(if not silent)
  ${IfNot} ${AtLeastWin8.1}
    IfSilent toquit
    MessageBox MB_OK '$(SYSTEMVERSIONNOTOK)'
toquit:
    Quit
  ${EndIf}

  ; Read our own InstallDir value (32-bit registry view).
  ReadRegStr $R0 HKLM "Software\BambooIME" "InstallDir"
  StrCmp $R0 "" 0 skip
  ; Respect a /D=<dir> override; only pick a default when $INSTDIR is empty.
  StrCmp $INSTDIR "" 0 skip
  ; The default installation directory
  ; install x64 build for NativeARM64_WINDOWS11 and NativeAMD64_WINDOWS11
  ${If} ${AtLeastWin11} ; Windows 11 and above
    ${If} ${IsNativeARM64}
      StrCpy $INSTDIR "$PROGRAMFILES64\BambooIME"
    ${ElseIf} ${IsNativeAMD64}
      StrCpy $INSTDIR "$PROGRAMFILES64\BambooIME"
    ${Else}
      StrCpy $INSTDIR "$PROGRAMFILES\BambooIME"
    ${Endif}
  ; install x64 build for NativeAMD64_BELLOW_WINDOWS11
  ${Else} ; Windows 10 or bellow
    ${If} ${IsNativeAMD64}
      StrCpy $INSTDIR "$PROGRAMFILES64\BambooIME"
    ${Else}
      StrCpy $INSTDIR "$PROGRAMFILES\BambooIME"
    ${Endif}
  ${Endif}
skip:
FunctionEnd

; Registry key to check for directory (so if you install again, it will
; overwrite the old one automatically)
InstallDirRegKey HKLM "Software\BambooIME" "InstallDir"

; The stuff to install
Section "BambooIME"

  SectionIn RO

  ; Write our own installation path into the registry (32-bit view).
  WriteRegStr HKLM "Software\BambooIME" "InstallDir" "$INSTDIR"

  ; Stop only the server stored in this installation directory.
  IfFileExists "$INSTDIR\WeaselServer.exe" 0 +2
  ExecWait '"$INSTDIR\WeaselServer.exe" /quit'
  ; The voice helper is owned by the server; make sure it released its exe.
  IfFileExists "$INSTDIR\BambooVoice.exe" 0 +2
  ExecWait '"$INSTDIR\BambooVoice.exe" /quit'

  SetOverwrite try
  ; Set output path to the installation directory.
  SetOutPath $INSTDIR

  File "LICENSE.txt"
  File /oname=README.txt "..\bamboo\README-win.txt"
  File /oname=THIRD-PARTY-NOTICES.txt "..\bamboo\THIRD-PARTY-NOTICES.txt"
  File "7-zip-license.txt"
  File "7z.dll"
  File "7z.exe"
  File "COPYING-curl.txt"
  File "curl.exe"
  File "curl-ca-bundle.crt"
  File "rime-install.bat"
  File "rime-install-config.bat"
  File "start_service.bat"
  File "stop_service.bat"
  File "weasel.dll"
  ${If} ${RunningX64}
    File "weaselx64.dll"
  ${EndIf}
  ${If} ${IsNativeARM64}
    File /nonfatal "weaselARM.dll"
    File /nonfatal "weaselARM64.dll"
    File /nonfatal "weaselARM64X.dll"
  ${EndIf}
  ; install x64 build for NativeARM64_WINDOWS11 and NativeAMD64_WINDOWS11
  ${If} ${AtLeastWin11} ; Windows 11 and above
    ${If} ${IsNativeARM64}
      File "WeaselDeployer.exe"
      File "WeaselServer.exe"
      File "rime.dll"
    ${ElseIf} ${IsNativeAMD64}
      File "WeaselDeployer.exe"
      File "WeaselServer.exe"
      File "rime.dll"
    ${Else}
      File "Win32\WeaselDeployer.exe"
      File "Win32\WeaselServer.exe"
      File "Win32\rime.dll"
    ${Endif}
  ; install x64 build for NativeAMD64_BELLOW_WINDOWS11
  ${Else} ; Windows 10 or bellow
    ${If} ${IsNativeAMD64}
      File "WeaselDeployer.exe"
      File "WeaselServer.exe"
      File "rime.dll"
    ${Else}
      File "Win32\WeaselDeployer.exe"
      File "Win32\WeaselServer.exe"
      File "Win32\rime.dll"
    ${Endif}
  ${Endif}

  File "WeaselSetup.exe"
  File "BambooSettings.exe"
  File "BambooVoice.exe"
  File "sherpa-onnx-c-api.dll"
  File "onnxruntime.dll"
  File "onnxruntime_providers_shared.dll"
  File "ochwpro.onnx"
  File "char_index.json"
  File "hanzi_pinyin.tsv"
  File "NOTICE-ochwpro.txt"
  File "LICENSE-ONNXRUNTIME.txt"
  File "ThirdPartyNotices-ONNXRUNTIME.txt"
  File "BambooPreview.dll"
  File "WeaselLanguageProfile.ps1"
  ; shared data files
  SetOutPath $INSTDIR\data
  File "data\*.yaml"
  File /nonfatal "data\*.txt"
  File /nonfatal "data\*.gram"
  ; opencc data files
  SetOutPath $INSTDIR\data\opencc
  File "data\opencc\*.json"
  File "data\opencc\*.ocd*"

  ; BambooIME built-in profile and paired light/dark themes.
  SetOutPath $INSTDIR\seed\profiles
  File /r "..\bamboo\seed\profiles\*.*"
  SetOutPath $INSTDIR\seed\themes
  File "..\output\seed\themes\*.yaml"

  SetOutPath $INSTDIR

  ; test /T flag for zh_TW locale
  StrCpy $R2 "/i"
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/S" $R1
  IfErrors +2 0
  StrCpy $R2 "/s"
  ${GetOptions} $R0 "/T" $R1
  IfErrors +2 0
  StrCpy $R2 "/t"

  System::Call 'kernel32::SetEnvironmentVariable(t "BAMBOOIME_INSTALLER", t "1")'
  ExecWait '"$INSTDIR\WeaselSetup.exe" $R2'
  System::Call 'kernel32::SetEnvironmentVariable(t "BAMBOOIME_INSTALLER", t "")'
  ExecWait '"$INSTDIR\WeaselServer.exe" /q'
  ExecWait '"$INSTDIR\BambooSettings.exe" /init' $R3
  IntCmp $R3 0 init_ok
  IfSilent init_ok
  MessageBox MB_ICONEXCLAMATION "BambooIME 用户数据初始化未完成（退出码 $R3）。请稍后在设置中心检查数据目录。"
  init_ok:

  ; Write the uninstall keys for Windows
  WriteRegStr HKLM "${REG_UNINST_KEY}" "DisplayName" "$(DISPLAYNAME)"
  WriteRegStr HKLM "${REG_UNINST_KEY}" "DisplayIcon" '"$INSTDIR\BambooSettings.exe"'
  WriteRegStr HKLM "${REG_UNINST_KEY}" "DisplayVersion" "${WEASEL_VERSION}.${WEASEL_BUILD}"
  WriteRegStr HKLM "${REG_UNINST_KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKLM "${REG_UNINST_KEY}" "Publisher" "BambooIME"
  WriteRegStr HKLM "${REG_UNINST_KEY}" "URLInfoAbout" "https://github.com/renwei0416-maker/BambooIME"
  WriteRegStr HKLM "${REG_UNINST_KEY}" "HelpLink" "https://github.com/renwei0416-maker/BambooIME"
  WriteRegDWORD HKLM "${REG_UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKLM "${REG_UNINST_KEY}" "NoRepair" 1
  WriteUninstaller "$INSTDIR\uninstall.exe"

  ; Always use a non-interactive deploy.  The legacy /install path opens the
  ; old Switcher/UIStyle dialogs on first run; BambooIME uses settings.exe
  ; /wizard from the optional finish-page checkbox instead.
  ExecWait "$INSTDIR\WeaselDeployer.exe /deploy"

  ; don't redirect on 64 bit system for auto run setting
  ${If} ${IsNativeARM64}
    SetRegView 64
  ${ElseIf} ${IsNativeAMD64}
    SetRegView 64
  ${Endif}
  ; Write autorun key
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Run" "BambooIMEServer" "$INSTDIR\WeaselServer.exe"
  ; Start the BambooIME server
  Exec "$INSTDIR\WeaselServer.exe"

SectionEnd

; Optional section (can be disabled by the user)
Section "Start Menu Shortcuts"
  SetShellVarContext all
  CreateDirectory "$SMPROGRAMS\$(DISPLAYNAME)"
  CreateShortCut "$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORMANUAL).lnk" "$INSTDIR\README.txt"
  CreateShortCut "$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORSETTING).lnk" "$INSTDIR\BambooSettings.exe" "" "$INSTDIR\BambooSettings.exe" 0
  CreateShortCut "$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORDEPLOY).lnk" "$INSTDIR\WeaselDeployer.exe" "/deploy" "$INSTDIR\BambooSettings.exe" 0
  CreateShortCut "$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORUSERFOLDER).lnk" "$INSTDIR\WeaselServer.exe" "/userdir" "$INSTDIR\BambooSettings.exe" 0
  CreateShortCut "$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORUPDATER).lnk" "$INSTDIR\BambooSettings.exe" "/check-update" "$INSTDIR\BambooSettings.exe" 0
  CreateShortCut "$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORUNINSTALL).lnk" "$INSTDIR\uninstall.exe" "" "$INSTDIR\uninstall.exe" 0

SectionEnd

;--------------------------------

; Uninstaller

Section "Uninstall"

  ExecWait '"$INSTDIR\WeaselServer.exe" /quit'
  IfFileExists "$INSTDIR\BambooVoice.exe" 0 +2
  ExecWait '"$INSTDIR\BambooVoice.exe" /quit'

  ExecWait '"$INSTDIR\WeaselSetup.exe" /u'

  ; Remove only BambooIME's own registry keys and autostart value.
  DeleteRegKey HKLM "Software\BambooIME"
  DeleteRegKey HKLM "${REG_UNINST_KEY}"
  ; don't redirect on 64 bit system for auto run setting
  ${If} ${IsNativeARM64}
    SetRegView 64
  ${ElseIf} ${IsNativeAMD64}
    SetRegView 64
  ${Endif}
  DeleteRegValue HKLM "Software\Microsoft\Windows\CurrentVersion\Run" "BambooIMEServer"
  SetRegView 32

  ; Remove files and uninstaller
  SetOutPath $TEMP
  RMDir /r "$INSTDIR\seed"
  RMDir /r "$INSTDIR\data"
  Delete  "$INSTDIR\*.*"
  RMDir  "$INSTDIR"
  SetShellVarContext all
  Delete  "$SMPROGRAMS\$(DISPLAYNAME)\*.*"
  RMDir  "$SMPROGRAMS\$(DISPLAYNAME)"

  ; Prompt reboot
  SetRebootFlag true

SectionEnd
