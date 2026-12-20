; Windows installer for Aertonn (Broadcast, Pro, Rec, Tempo, Online and Import). Built by build.sh with:
;   makensis -DVERSION=<version> -DSRCDIR=<publish dir> -DOUTFILE=<setup.exe> installer.nsi
Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"

!define APPNAME "Aertonn Broadcast" ; the on-air program
!define OLDNAME "Radio Playout" ; shortcuts made by versions before the rename
!define OLDAPPNAME "Sintoniza Radio Broadcast system" ; an earlier playout name
!define EXENAME "AertonnBroadcast.exe"
!define OLDEXE "RadioPlayout" ; its executable before (.exe, .dll…)
!define RECNAME "Aertonn Rec" ; the recorder: its own exe and icon
!define RECEXE "AertonnRec.exe"
!define TEMPONAME "Aertonn Tempo" ; the studio clock: its own exe and icon
!define TEMPOEXE "AertonnTempo.exe"
!define ONLINENAME "Aertonn Online" ; the stream sender: its own exe and icon
!define ONLINEEXE "AertonnOnline.exe"
!define SCHEDNAME "Aertonn Production"
!define SCHEDEXE "AertonnProduction.exe"
!define IMPORTCLI "AertonnImport.exe"
!define OLDSCHEDNAME "Sintoniza Schedule" ; its names before
!define OLDSCHEDEXE "SintonizaSchedule.exe"
!define OLDPRODNAME "Sintoniza Production"
!define OLDPRODEXE "SintonizaProduction.exe"
!define IMPORTNAME "Aertonn Import"
!define IMPORTGUI "AertonnImportGui.exe"
!define PLAYLISTSNAME "Sintoniza Playlists" ; shortcuts of versions that had it apart (now in Aertonn Production)
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\RadioPlayout"

Name "${APPNAME}"
OutFile "${OUTFILE}"
InstallDir "$PROGRAMFILES64\Aertonn"
InstallDirRegKey HKLM "Software\RadioPlayout" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma

!define MUI_ICON "${__FILEDIR__}/../../src/Playout.App/Assets/icon.ico"
!define MUI_UNICON "${__FILEDIR__}/../../src/Playout.App/Assets/icon.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXENAME}"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro RemovePreviousSuiteShortcuts
  Delete "$SMPROGRAMS\Sintoniza Emi.lnk"
  Delete "$DESKTOP\Sintoniza Emi.lnk"
  Delete "$SMPROGRAMS\Sintoniza Pro.lnk"
  Delete "$DESKTOP\Sintoniza Pro.lnk"
  Delete "$SMPROGRAMS\Aertonn Pro.lnk"
  Delete "$DESKTOP\Aertonn Pro.lnk"
  Delete "$SMPROGRAMS\Sintoniza Rec.lnk"
  Delete "$DESKTOP\Sintoniza Rec.lnk"
  Delete "$SMPROGRAMS\Sintoniza Tempo.lnk"
  Delete "$DESKTOP\Sintoniza Tempo.lnk"
  Delete "$SMPROGRAMS\Sintoniza Online.lnk"
  Delete "$DESKTOP\Sintoniza Online.lnk"
  Delete "$SMPROGRAMS\Sintoniza Import.lnk"
  Delete "$DESKTOP\Sintoniza Import.lnk"
  Delete "$SMPROGRAMS\Sintoniza Manual (English).lnk"
  Delete "$SMPROGRAMS\Manual do Sintoniza (Português).lnk"
!macroend

!macro WaitForFile NAME
  ${If} ${FileExists} "$INSTDIR\${NAME}"
    ClearErrors
    FileOpen $0 "$INSTDIR\${NAME}" a
    IfErrors busy
    FileClose $0
  ${EndIf}
!macroend

!macro CloseApp EXE FLAGS RESTART
  nsExec::Exec 'taskkill /F ${FLAGS} /IM "${EXE}"'
  Pop $0
  !if "${RESTART}" != ""
    ${If} $0 == "0"
      StrCpy ${RESTART} 1
    ${EndIf}
  !endif
!macroend

!macro RemoveOldProgram PROGRAM
  Delete "$INSTDIR\${PROGRAM}.exe"
  Delete "$INSTDIR\${PROGRAM}.dll"
  Delete "$INSTDIR\${PROGRAM}.deps.json"
  Delete "$INSTDIR\${PROGRAM}.runtimeconfig.json"
!macroend

!macro RefreshAutostart KEY PROGRAM
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "${KEY}"
  ${If} $0 != ""
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "${KEY}" '"$INSTDIR\${PROGRAM}"'
  ${EndIf}
!macroend

Section "Install"
  SetShellVarContext all
  ; An in-app update starts this silently and then closes the app: its files come free in a few seconds (the app as
  ; it is now, or under a previous name). The Broadcast DLL is loaded by all the desktop apps.
  StrCpy $1 0
  StrCpy $3 0 ; Aertonn Rec was closed here: started again after
  StrCpy $4 0 ; Aertonn Broadcast was closed here: started again after
  StrCpy $5 0 ; Aertonn Tempo was closed here: started again after
  StrCpy $6 0 ; Aertonn Online was closed here: started again after (the station back on the internet)
  wait:
    !insertmacro WaitForFile "AertonnBroadcast.dll"
    !insertmacro WaitForFile "${EXENAME}"
    !insertmacro WaitForFile "${IMPORTCLI}"
    !insertmacro WaitForFile "${IMPORTGUI}"
    !insertmacro WaitForFile "SintonizaEmi.dll"
    !insertmacro WaitForFile "SintonizaEmi.exe"
    !insertmacro WaitForFile "radio-import.exe"
    !insertmacro WaitForFile "${OLDEXE}.exe"
    Goto ready
  busy:
    IntOp $1 $1 + 1
    ; After 5 s, whatever part of Aertonn is still open is closed, and again every half second until its files are free:
    ; Broadcast with the supervisor that starts it again after a crash (the same program: otherwise it would come straight
    ; back and the files would never be free), Import (also the same program), Pro, Rec, Tempo and Online. Broadcast, Rec,
    ; Tempo and Online are started again after the update.
    IntCmp $1 10 close notyet close
  close:
    !insertmacro CloseApp "${EXENAME}" "/T" $4
    !insertmacro CloseApp "SintonizaEmi.exe" "/T" $4
    !insertmacro CloseApp "${OLDEXE}.exe" "/T" $4
    !insertmacro CloseApp "${SCHEDEXE}" "" ""
    !insertmacro CloseApp "SintonizaPro.exe" "" ""
    !insertmacro CloseApp "${OLDSCHEDEXE}" "" ""
    !insertmacro CloseApp "${OLDPRODEXE}" "" ""
    !insertmacro CloseApp "${RECEXE}" "" $3
    !insertmacro CloseApp "SintonizaRec.exe" "" $3
    !insertmacro CloseApp "${TEMPOEXE}" "" $5
    !insertmacro CloseApp "SintonizaTempo.exe" "" $5
    !insertmacro CloseApp "${ONLINEEXE}" "" $6
    !insertmacro CloseApp "SintonizaOnline.exe" "" $6
    !insertmacro CloseApp "${IMPORTCLI}" "" ""
    !insertmacro CloseApp "${IMPORTGUI}" "" ""
    !insertmacro CloseApp "radio-import.exe" "" ""
  notyet:
    IntCmp $1 120 ready
    Sleep 500
    Goto wait
  ready:

  SetOutPath "$INSTDIR"
  File /r "${SRCDIR}/*.*"
  File "${__FILEDIR__}/../../src/Playout.App/Assets/schedule.ico"
  File "${__FILEDIR__}/../../src/Playout.App/Assets/import.ico"

  !insertmacro RemovePreviousSuiteShortcuts
  Delete "$SMPROGRAMS\${OLDNAME}.lnk"
  Delete "$DESKTOP\${OLDNAME}.lnk"
  ; Remove the old RadioPlayout executable and shortcuts.
  Delete "$SMPROGRAMS\${OLDAPPNAME}.lnk"
  Delete "$DESKTOP\${OLDAPPNAME}.lnk"
  !insertmacro RemoveOldProgram "${OLDEXE}"
  !insertmacro RemoveOldProgram "SintonizaEmi"
  !insertmacro RemoveOldProgram "SintonizaPro"
  !insertmacro RemoveOldProgram "SintonizaRec"
  !insertmacro RemoveOldProgram "SintonizaTempo"
  !insertmacro RemoveOldProgram "SintonizaOnline"
  !insertmacro RemoveOldProgram "radio-import"
  Delete "$INSTDIR\Sintoniza-Manual.pdf"
  Delete "$INSTDIR\Sintoniza-Manual-PT.pdf"
  ; Starting at login, set by an older version: now the new executable.
  !insertmacro RefreshAutostart "RadioPlayout" "${EXENAME}"
  !insertmacro RefreshAutostart "SintonizaRec" "${RECEXE}"
  !insertmacro RefreshAutostart "SintonizaTempo" "${TEMPOEXE}"
  !insertmacro RefreshAutostart "SintonizaOnline" "${ONLINEEXE}"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\${APPNAME}.lnk" "$INSTDIR\${EXENAME}"
  CreateShortcut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXENAME}"
  CreateShortcut "$SMPROGRAMS\${SCHEDNAME}.lnk" "$INSTDIR\${SCHEDEXE}"
  CreateShortcut "$DESKTOP\${SCHEDNAME}.lnk" "$INSTDIR\${SCHEDEXE}"
  CreateShortcut "$SMPROGRAMS\${RECNAME}.lnk" "$INSTDIR\${RECEXE}"
  CreateShortcut "$DESKTOP\${RECNAME}.lnk" "$INSTDIR\${RECEXE}"
  CreateShortcut "$SMPROGRAMS\${TEMPONAME}.lnk" "$INSTDIR\${TEMPOEXE}"
  CreateShortcut "$DESKTOP\${TEMPONAME}.lnk" "$INSTDIR\${TEMPOEXE}"
  CreateShortcut "$SMPROGRAMS\${ONLINENAME}.lnk" "$INSTDIR\${ONLINEEXE}"
  CreateShortcut "$DESKTOP\${ONLINENAME}.lnk" "$INSTDIR\${ONLINEEXE}"
  CreateShortcut "$SMPROGRAMS\${IMPORTNAME}.lnk" "$INSTDIR\${IMPORTGUI}"
  CreateShortcut "$DESKTOP\${IMPORTNAME}.lnk" "$INSTDIR\${IMPORTGUI}"
  ; The user manual (PDF), in English and in Portuguese.
  IfFileExists "$INSTDIR\Aertonn-Manual.pdf" 0 +2
    CreateShortcut "$SMPROGRAMS\Aertonn Manual (English).lnk" "$INSTDIR\Aertonn-Manual.pdf"
  IfFileExists "$INSTDIR\Aertonn-Manual-PT.pdf" 0 +2
    CreateShortcut "$SMPROGRAMS\Manual do Aertonn (Português).lnk" "$INSTDIR\Aertonn-Manual-PT.pdf"
  Delete "$SMPROGRAMS\${PLAYLISTSNAME}.lnk"
  Delete "$DESKTOP\${PLAYLISTSNAME}.lnk"
  Delete "$SMPROGRAMS\${OLDSCHEDNAME}.lnk"
  Delete "$DESKTOP\${OLDSCHEDNAME}.lnk"
  Delete "$INSTDIR\${OLDSCHEDEXE}"
  Delete "$SMPROGRAMS\${OLDPRODNAME}.lnk"
  Delete "$DESKTOP\${OLDPRODNAME}.lnk"
  Delete "$INSTDIR\${OLDPRODEXE}"

  WriteRegStr HKLM "Software\RadioPlayout" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\${EXENAME}"
  WriteRegStr HKLM "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "Publisher" "César Araújo"
  WriteRegStr HKLM "${UNINSTKEY}" "URLInfoAbout" "https://cesararaujo.net"
  WriteRegStr HKLM "${UNINSTKEY}" "HelpLink" "mailto:cesarsilvaaraujo@gmail.com"
  WriteRegStr HKLM "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoRepair" 1

  ; In-app update (/S /RESTART), or Broadcast was running and closed for the update: start the new version, so the
  ; station is on air again.
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/RESTART" $1
  IfErrors 0 restart
  StrCmp $4 "1" restart norestart
  restart:
    Exec '"$INSTDIR\${EXENAME}"'
  norestart:
  StrCmp $3 "1" 0 +2
  Exec '"$INSTDIR\${RECEXE}"'
  StrCmp $5 "1" 0 +2
  Exec '"$INSTDIR\${TEMPOEXE}"'
  StrCmp $6 "1" 0 +2
  Exec '"$INSTDIR\${ONLINEEXE}"'
SectionEnd

Section "Uninstall"
  SetShellVarContext all
  !insertmacro RemovePreviousSuiteShortcuts
  ; All Aertonn programs closed first (Broadcast with its supervisor, Import, Pro, Rec, Tempo, Online), or its files would stay behind.
  nsExec::Exec 'taskkill /F /T /IM ${EXENAME}'
  Pop $0
  nsExec::Exec 'taskkill /F /IM ${SCHEDEXE}'
  Pop $0
  nsExec::Exec 'taskkill /F /IM ${RECEXE}'
  Pop $0
  nsExec::Exec 'taskkill /F /IM ${TEMPOEXE}'
  Pop $0
  nsExec::Exec 'taskkill /F /IM ${ONLINEEXE}'
  Pop $0
  !insertmacro CloseApp "${IMPORTCLI}" "" ""
  !insertmacro CloseApp "${IMPORTGUI}" "" ""
  Sleep 1000
  Delete "$SMPROGRAMS\${APPNAME}.lnk"
  Delete "$DESKTOP\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${SCHEDNAME}.lnk"
  Delete "$DESKTOP\${SCHEDNAME}.lnk"
  Delete "$SMPROGRAMS\${RECNAME}.lnk"
  Delete "$DESKTOP\${RECNAME}.lnk"
  Delete "$SMPROGRAMS\${TEMPONAME}.lnk"
  Delete "$DESKTOP\${TEMPONAME}.lnk"
  Delete "$SMPROGRAMS\${ONLINENAME}.lnk"
  Delete "$DESKTOP\${ONLINENAME}.lnk"
  Delete "$SMPROGRAMS\${OLDAPPNAME}.lnk"
  Delete "$DESKTOP\${OLDAPPNAME}.lnk"
  Delete "$SMPROGRAMS\${IMPORTNAME}.lnk"
  Delete "$DESKTOP\${IMPORTNAME}.lnk"
  Delete "$SMPROGRAMS\${PLAYLISTSNAME}.lnk"
  Delete "$DESKTOP\${PLAYLISTSNAME}.lnk"
  Delete "$SMPROGRAMS\${OLDSCHEDNAME}.lnk"
  Delete "$DESKTOP\${OLDSCHEDNAME}.lnk"
  Delete "$SMPROGRAMS\${OLDPRODNAME}.lnk"
  Delete "$DESKTOP\${OLDPRODNAME}.lnk"
  Delete "$SMPROGRAMS\Aertonn Manual (English).lnk"
  Delete "$SMPROGRAMS\Manual do Aertonn (Português).lnk"
  RMDir /r "$INSTDIR"
  DeleteRegKey HKLM "${UNINSTKEY}"
  DeleteRegKey HKLM "Software\RadioPlayout"
  ; Settings in %APPDATA%\Aertonn are left in place.
SectionEnd
