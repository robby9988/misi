Unicode true
RequestExecutionLevel user
!include "x64.nsh"
Name "Misi Native (x64)"
Icon "${OUTPUT}\publish\Assets\Brand\Misi.ico"
UninstallIcon "${OUTPUT}\publish\Assets\Brand\Misi.ico"
OutFile "${OUTPUT}\Misi-Native-x64-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\MisiNative"
SetCompressor zlib
Page directory
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

Section
  ${IfNot} ${RunningX64}
    Abort "Windows x64 required."
  ${EndIf}
  ${DisableX64FSRedirection}
  IfFileExists "$SYSDIR\tar.exe" hasTar
    ${EnableX64FSRedirection}
    Abort "Windows tar.exe is required. Repair the Windows installation and try again."
  hasTar:
  ${EnableX64FSRedirection}
  IfFileExists "$INSTDIR\*.*" 0 +2
    Abort "Choose a new installation directory."
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  SetCompress off
  File "${OUTPUT}\payload.zip"
  SetCompress auto
  SetOutPath "$INSTDIR"
  ${DisableX64FSRedirection}
  ClearErrors
  ExecWait '"$SYSDIR\tar.exe" -xf "$PLUGINSDIR\payload.zip" -C "$INSTDIR"' $0
  IfErrors 0 +2
    StrCpy $0 -1
  ${EnableX64FSRedirection}
  StrCmp $0 0 +2
    Abort "Cannot extract WinUI and Desktop runtime."
  SetOutPath "$INSTDIR\host-bridge"
  File "..\host-bridge\launcher.mjs"
  SetOutPath "$INSTDIR"
  WriteRegStr HKCU "Software\Classes\misi" "" "URL:Misi Protocol"
  WriteRegStr HKCU "Software\Classes\misi" "URL Protocol" ""
  WriteRegStr HKCU "Software\Classes\misi\DefaultIcon" "" '"$INSTDIR\Misi.Native.App.exe",0'
  WriteRegStr HKCU "Software\Classes\misi\shell\open\command" "" '"$INSTDIR\Misi.Native.App.exe" "%1"'
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  IfErrors 0 +2
    Abort "Installation incomplete."
SectionEnd

Section "Uninstall"
  IfFileExists "$INSTDIR\Misi.Native.App.exe" 0 missing
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "${OUTPUT}\remove.txt"
  FileOpen $0 "$PLUGINSDIR\remove.txt" r
  IfErrors missing
  read:
    ClearErrors
    FileReadUTF16LE $0 $1
    IfErrors finished
    StrCpy $2 $1 1
    StrCpy $3 $1 -2 1
    StrCmp $2 "D" directory
    Delete "$INSTDIR\$3"
    Goto read
  directory:
    RMDir "$INSTDIR\$3"
    Goto read
  finished:
  FileClose $0
  Delete "$INSTDIR\host-bridge\launcher.mjs"
  RMDir "$INSTDIR\host-bridge"
  ReadRegStr $4 HKCU "Software\Classes\misi\shell\open\command" ""
  StrCmp $4 '"$INSTDIR\Misi.Native.App.exe" "%1"' 0 skipProtocolRemove
    DeleteRegKey HKCU "Software\Classes\misi"
  skipProtocolRemove:
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Goto done
  missing:
    Abort "Misi Native installation not found."
  done:
SectionEnd
