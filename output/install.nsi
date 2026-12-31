; BambooIME installation script
!include FileFunc.nsh
!include LogicLib.nsh
!include MUI2.nsh
!include x64.nsh
!include winVer.nsh
!include nsDialogs.nsh

Unicode true

;--------------------------------
; General

!ifndef WEASEL_VERSION
!define WEASEL_VERSION 0.0.6
!endif

!ifndef WEASEL_BUILD
!define WEASEL_BUILD 0
!endif

!define REG_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\BambooIME"

; n32: optional user data directory chosen on a custom page (empty = native default).
Var DataDirDialog
Var DataDirEdit
Var DataDirBrowse
Var DataDirPath
Var NeedsSetup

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
Page custom DataDirPage DataDirPageLeave
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TEXT "$(FINISHTEXT)"
!define MUI_FINISHPAGE_RUN "$INSTDIR\BambooSettings.exe"
!define MUI_FINISHPAGE_RUN_PARAMETERS "/wizard"
!define MUI_FINISHPAGE_RUN_TEXT "$(LNKFORWIZARD)"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_PAGE_CUSTOMFUNCTION_SHOW FinishPageShow
!insertmacro MUI_PAGE_FINISH
!undef MUI_PAGE_CUSTOMFUNCTION_SHOW

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

Function FinishPageShow
  ${If} $NeedsSetup == "1"
    ; No usable input scheme yet: pre-select the wizard, while still allowing
    ; the user to clear the checkbox. Valid installs keep the option opt-in.
    SendMessage $mui.FinishPage.Run ${BM_SETCHECK} ${BST_CHECKED} 0
  ${EndIf}
FunctionEnd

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
LangString INITFAILED ${LANG_TRADCHINESE} "BambooIME 使用者資料初始化未完成。請在設定中心檢查目前輸入方案與資料目錄；詳情已寫入日誌。"
LangString SYSTEMVERSIONNOTOK ${LANG_TRADCHINESE} "您的系统不被支持，最低系統要求:Windows 8.1!"
LangString DATADIR_TITLE ${LANG_TRADCHINESE} "選擇使用者資料目錄（選填）"
LangString DATADIR_SUBTITLE ${LANG_TRADCHINESE} "BambooIME 將詞庫、設定與方案儲存在這裡。"
LangString DATADIR_DESC ${LANG_TRADCHINESE} "不選擇時，請留空並按「下一步」，使用預設的使用者資料目錄。若要指定其他位置，請按「瀏覽」選擇一個已存在的資料夾。安裝程式不會自動偵測或搬移先前安裝的資料。"
LangString DATADIR_PROMPT ${LANG_TRADCHINESE} "使用者資料目錄："
LangString DATADIR_BROWSE ${LANG_TRADCHINESE} "瀏覽..."
LangString DATADIR_PICK ${LANG_TRADCHINESE} "選擇 BambooIME 使用者資料目錄"
LangString DATADIR_DEFAULT_PREFIX ${LANG_TRADCHINESE} "預設目錄（留空時使用）："
LangString DATADIR_INVALID ${LANG_TRADCHINESE} "請輸入完整的絕對路徑（例如 D:\BambooIME-Data），或留空使用預設目錄。"
LangString DATADIR_NOTFOUND ${LANG_TRADCHINESE} "所選的使用者資料目錄不存在。請建立資料夾後重新選擇，或留空使用預設目錄。"
LangString DATADIR_ROOT ${LANG_TRADCHINESE} "請勿將使用者資料目錄設為磁碟根目錄，請選擇其中的資料夾。"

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
LangString INITFAILED ${LANG_SIMPCHINESE} "BambooIME 用户数据初始化未完成。请在设置中心检查当前输入方案和数据目录；详情已写入日志。"
LangString SYSTEMVERSIONNOTOK ${LANG_SIMPCHINESE} "您的系統不被支持，最低系统要求:Windows 8.1!"
LangString DATADIR_TITLE ${LANG_SIMPCHINESE} "选择用户数据目录（可选）"
LangString DATADIR_SUBTITLE ${LANG_SIMPCHINESE} "BambooIME 将词库、配置和方案包保存在这里。"
LangString DATADIR_DESC ${LANG_SIMPCHINESE} "不选择时，请留空并点击“下一步”，使用默认的用户数据目录。若要指定其他位置，请点击“浏览”选择一个已存在的文件夹。安装程序不会自动探测或搬移以前安装的数据。"
LangString DATADIR_PROMPT ${LANG_SIMPCHINESE} "用户数据目录："
LangString DATADIR_BROWSE ${LANG_SIMPCHINESE} "浏览..."
LangString DATADIR_PICK ${LANG_SIMPCHINESE} "选择 BambooIME 用户数据目录"
LangString DATADIR_DEFAULT_PREFIX ${LANG_SIMPCHINESE} "默认目录（留空时使用）："
LangString DATADIR_INVALID ${LANG_SIMPCHINESE} "请输入完整的绝对路径（例如 D:\BambooIME-Data），或留空使用默认目录。"
LangString DATADIR_NOTFOUND ${LANG_SIMPCHINESE} "所选的用户数据目录不存在。请先创建文件夹再重新选择，或留空使用默认目录。"
LangString DATADIR_ROOT ${LANG_SIMPCHINESE} "请勿将用户数据目录设为磁盘根目录，请选择磁盘中的文件夹。"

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
LangString DATADIR_TITLE ${LANG_ENGLISH} "Choose a user data folder (optional)"
LangString DATADIR_SUBTITLE ${LANG_ENGLISH} "BambooIME stores dictionaries, settings and schemas here."
LangString DATADIR_DESC ${LANG_ENGLISH} "Leave this blank and click Next to use the default user data folder. To use another location, click Browse and select an existing folder. Setup does not detect or move data from earlier installations."
LangString DATADIR_PROMPT ${LANG_ENGLISH} "User data folder:"
LangString DATADIR_BROWSE ${LANG_ENGLISH} "Browse..."
LangString DATADIR_PICK ${LANG_ENGLISH} "Choose the BambooIME user data folder"
LangString DATADIR_DEFAULT_PREFIX ${LANG_ENGLISH} "Default (used when blank): "
LangString DATADIR_INVALID ${LANG_ENGLISH} "Enter a full absolute path (for example D:\BambooIME-Data), or leave this blank to use the default folder."
LangString DATADIR_NOTFOUND ${LANG_ENGLISH} "The selected user data folder does not exist. Create it and choose it again, or leave this blank to use the default folder."
LangString DATADIR_ROOT ${LANG_ENGLISH} "Do not use a drive root as the user data folder. Choose a folder on the drive instead."

;--------------------------------

; n32: optional user data folder page. An empty value means the native default
; (%APPDATA%\BambooIME); no previous installation or data folder is inspected.
Function DataDirPage
  !insertmacro MUI_HEADER_TEXT "$(DATADIR_TITLE)" "$(DATADIR_SUBTITLE)"
  nsDialogs::Create 1018
  Pop $DataDirDialog
  ${If} $DataDirDialog == error
    Abort
  ${EndIf}

  ${NSD_CreateLabel} 0 0 100% 42u "$(DATADIR_DESC)"
  Pop $0
  ${NSD_CreateLabel} 0 50u 100% 12u "$(DATADIR_PROMPT)"
  Pop $0
  ${NSD_CreateText} 0 64u -86u 14u "$DataDirPath"
  Pop $DataDirEdit
  ${NSD_CreateButton} -80u 63u 80u 15u "$(DATADIR_BROWSE)"
  Pop $DataDirBrowse
  ${NSD_OnClick} $DataDirBrowse DataDirBrowseClick
  StrCpy $0 "$(DATADIR_DEFAULT_PREFIX)$APPDATA\BambooIME"
  ${NSD_CreateLabel} 0 86u 100% 28u "$0"
  Pop $0

  nsDialogs::Show
FunctionEnd

Function DataDirBrowseClick
  ${NSD_GetText} $DataDirEdit $DataDirPath
  StrCpy $1 $DataDirPath
  ${If} $1 == ""
    StrCpy $1 "$APPDATA"
  ${EndIf}
  nsDialogs::SelectFolderDialog "$(DATADIR_PICK)" "$1"
  Pop $1
  ${If} $1 != "error"
    StrCpy $DataDirPath $1
    ${NSD_SetText} $DataDirEdit $DataDirPath
  ${EndIf}
FunctionEnd

Function DataDirPageLeave
  ${NSD_GetText} $DataDirEdit $DataDirPath
  ${If} $DataDirPath == ""
    Return
  ${EndIf}

  ; Accept only a full drive path (X:\...) or a UNC path (\\...).
  StrCpy $1 $DataDirPath 2
  StrCpy $2 $1 1 1
  ${If} $2 == ":"
    StrLen $3 $DataDirPath
    ${If} $3 < 4
      MessageBox MB_OK|MB_ICONEXCLAMATION "$(DATADIR_ROOT)"
      Abort
    ${EndIf}
    StrCpy $4 $DataDirPath 1 2
    ${If} $4 != "\"
      MessageBox MB_OK|MB_ICONEXCLAMATION "$(DATADIR_INVALID)"
      Abort
    ${EndIf}
  ${ElseIf} $1 != "\\"
    MessageBox MB_OK|MB_ICONEXCLAMATION "$(DATADIR_INVALID)"
    Abort
  ${EndIf}

  ; The folder picker only returns existing folders; typed paths must exist too.
  ${IfNot} ${FileExists} "$DataDirPath\*.*"
    MessageBox MB_OK|MB_ICONEXCLAMATION "$(DATADIR_NOTFOUND)"
    Abort
  ${EndIf}
FunctionEnd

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

  ; The settings window runs from this directory and locks its exe.
  nsExec::ExecToLog '"$SYSDIR\taskkill.exe" /F /IM BambooSettings.exe'
  Pop $R4

  SetOverwrite on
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
  ; wenquxing built-in word packs (BWX1)
  SetOutPath $INSTDIR\data\wenquxing
  File "data\wenquxing\*.bwx"

  ; BambooIME built-in Bamboo_wanxiang snapshot and paired light/dark themes.
  SetOutPath $INSTDIR\seed\wanxiang
  File "..\bamboo\seed\wanxiang\*.zip"
  ; Built-in Wubi/Zhengma archives; only the input wizard extracts them to the user data directory.
  SetOutPath $INSTDIR\seed\input
  File "..\bamboo\seed\input\*.zip"
  SetOutPath $INSTDIR\seed\themes
  File "..\output\seed\themes\*.yaml"
  ; BambooIME 打字练习码表（与 Android 版同源，只读）
  SetOutPath $INSTDIR\bamboo\practice
  File /r "..\bamboo\practice\*.*"

  SetOutPath $INSTDIR

  ; test /T flag for zh_TW locale
  ; BAMBOOIME_INSTALLER tells WeaselSetup.exe /i that the installer already
  ; asked for the install/user data folders: it then skips its legacy
  ; "install options" dialog and picks the input language profile from the
  ; Windows display language when no previous profile is remembered.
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

  ; n32: apply the optional data folder before /init creates/initializes the root.
  ; A blank interactive page clears BambooRoot so the native default applies.
  ; Silent installs never show the page; keep any existing BambooRoot unchanged.
  IfSilent data_dir_done
  ${If} ${IsNativeARM64}
    SetRegView 64
  ${ElseIf} ${IsNativeAMD64}
    SetRegView 64
  ${EndIf}
  ${If} $DataDirPath == ""
    DeleteRegValue HKCU "Software\BambooIME" "BambooRoot"
  ${Else}
    WriteRegStr HKCU "Software\BambooIME" "BambooRoot" "$DataDirPath"
  ${EndIf}
  SetRegView 32
  data_dir_done:

  ExecWait '"$INSTDIR\WeaselServer.exe" /q'
  ; /init validates the active profile first and performs the only automatic deployment.
  ; Leave a failed init stopped: never run WeaselDeployer or start the server on a
  ; missing/invalid profile, otherwise Rime would seed stock defaults into it.
  ExecWait '"$INSTDIR\BambooSettings.exe" /init' $R3
  IntCmp $R3 0 init_ok init_failed init_failed
  init_failed:
    ; Exit 3 is the normal "no usable profile" state, not a broken install.
    ; Keep native files untouched and pre-select the setup wizard on the finish page.
    ${If} $R3 == 3
      StrCpy $NeedsSetup "1"
      Goto init_done
    ${EndIf}
    IfSilent init_done
    MessageBox MB_ICONEXCLAMATION "$(INITFAILED)"
    Goto init_done
  init_ok:
    ; /init has completed its deployment while the service was stopped. Start only
    ; now, without another deployment. This flag is inherited by the new process.
    System::Call 'kernel32::SetEnvironmentVariable(t "BAMBOOIME_SKIP_AUTO_DEPLOY", t "1")'
    Exec '"$INSTDIR\WeaselServer.exe"'
    System::Call 'kernel32::SetEnvironmentVariable(t "BAMBOOIME_SKIP_AUTO_DEPLOY", t "")'
  init_done:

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

  ; don't redirect on 64 bit system for auto run setting
  ${If} ${IsNativeARM64}
    SetRegView 64
  ${ElseIf} ${IsNativeAMD64}
    SetRegView 64
  ${Endif}
  ; Write autorun key
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Run" "BambooIMEServer" "$INSTDIR\WeaselServer.exe"

  ; The TSF text service loads the UI DLL into every program using the input
  ; method. Restart those programs so the new build is active right away.
  ${If} $R2 == "/s"
    ExecWait '"$INSTDIR\WeaselSetup.exe" /restart-hosts /silent'
  ${Else}
    ExecWait '"$INSTDIR\WeaselSetup.exe" /restart-hosts'
  ${EndIf}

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

  ; Remove the per-user update-check task and downloaded update cache (never the user data root).
  ExecWait 'schtasks.exe /Delete /F /TN "BambooIME Update Check"'
  RMDir /r "$LOCALAPPDATA\BambooIME\updates"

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
