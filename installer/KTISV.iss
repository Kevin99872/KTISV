; KTISV 安裝檔(Inno Setup 6)
;
; 編譯前請先執行 publish.ps1 產生發佈輸出。
; 編譯:  "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\KTISV.iss
; 或直接跑:  installer\build-installer.ps1
;
; 產物:installer\Output\KTISV-Setup.exe

#define AppName "KTISV"
#define AppVersion "2.2.1"
#define AppPublisher "KTISV"
#define AppExeName "KTISV.exe"
#define PublishDir "..\KTISV\bin\Release\net10.0\win-x64\publish"
[Setup]
AppId={{0BE1CED2-811A-4EA2-BE0F-AABA01FB356F}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
SetupIconFile=..\KTISV\Assets\ktisv.ico
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoDescription={#AppName} 安裝程式
; 裝到使用者自己的 AppData,而不是 Program Files。
;
; 這樣安裝完全不需要管理員權限 —— 不跳 UAC,也少掉一層系統層級的稽核。
; 未簽章的程式一旦要求提權,SmartScreen 與防毒的檢查會嚴格很多,
; 使用者看到的警告也更嚇人。
;
; KTISV 本來就只寫入 LocalAppData(設定、快取),沒有任何需要寫入
; Program Files 或 HKLM 的理由。
DefaultDirName={localappdata}\{#AppName}
DefaultGroupName={#AppName}
OutputDir=Output
OutputBaseFilename=KTISV-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExeName}
; build-installer.ps1 有拿到憑證時才會定義 Sign(並用 /Sktisv= 給簽章指令)
#ifdef Sign
SignTool=ktisv
SignedUninstaller=yes
#endif

[Languages]
Name: "chinesetrad"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "建立桌面捷徑"; GroupDescription: "附加工作:"
; 選用:只在自己電腦上唱的人用不到。已經裝過就不列出來
Name: "virtualmic"; Description: "安裝虛擬麥克風元件(要讓 Discord、OBS 收到聲音才需要,之後也能在 KTISV 裡安裝)"; \
    GroupDescription: "選用元件:"; Check: not MicInstalled

[Files]
; 整個發佈資料夾(自包含,不需要目標電腦裝 .NET / Python)。
;
; 刻意用資料夾部署而非單一檔案打包:自解壓縮的單一 exe 在執行時會把內容
; 解到暫存目錄再載入,那正是惡意軟體加殼器的行為特徵,防毒的啟發式偵測
; 經常誤判 —— 輕則警告、重則直接隔離,使用者會說「程式打不開」。
; 既然是用安裝檔散布,單一檔案也沒有帶來任何好處。
; driver 由下面那一條帶入,這裡排除,免得同一個元件安裝檔打包兩份。
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "\driver"; \
    Flags: ignoreversion recursesubdirs createallsubdirs

; 虛擬麥克風元件 usbip-win2(BSD-2-Clause,Microsoft 簽章)與安裝腳本,
; 打包前由 driver\fetch-driver.ps1 下載。
Source: "..\driver\*"; DestDir: "{app}\driver"; \
    Excludes: "fetch-driver.ps1,*.part,VBCABLE_Driver_Pack*.zip"; \
    Flags: ignoreversion recursesubdirs createallsubdirs

; 授權聲明跟著安裝檔走(驅動的授權檔在上面的 driver\* 裡)
Source: "..\NOTICE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\KTISV\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[InstallDelete]
; 2.2.0 附的 VB-CABLE 套件,改回 KTISV 自己的虛擬麥克風之後不再需要
Type: files; Name: "{app}\driver\VBCABLE_Driver_Pack*.zip"
Type: files; Name: "{app}\driver\install-vbcable.ps1"
; 2.0.0 附的舊驅動(Virtual Audio Driver)沒有 Microsoft 簽章,裝了也載不起來
Type: files; Name: "{app}\driver\VirtualAudioDriver.*"
Type: files; Name: "{app}\driver\nefconw.exe"
Type: files; Name: "{app}\driver\LICENSE-MS-PL.txt"
Type: files; Name: "{app}\driver\LICENSE-Virtual-Audio-Driver.txt"
Type: files; Name: "{app}\driver\LICENSE-nefcon.txt"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\移除 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "立即啟動 {#AppName}"; \
    Flags: nowait postinstall skipifsilent

; 沒有 [UninstallRun] —— 移除驅動要提權,而這個解除安裝程式是 lowest 權限。
; 改在 [Code] 裡問過使用者再單獨提權,見 CurUninstallStepChanged。

[Code]
function MicInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf64}\USBip\usbip.exe'));
end;

// 有勾選才裝;已經裝過就不必再裝;靜默安裝時沒有人能回應 UAC
function NeedsMic: Boolean;
begin
  Result := WizardIsTaskSelected('virtualmic') and (not MicInstalled) and (not WizardSilent);
end;

// 以系統管理員執行 install-driver.ps1,回傳它的結束碼(-1 = 使用者沒同意提權)
function RunDriverScript(ExtraArgs: String): Integer;
var
  ResultCode: Integer;
begin
  if ShellExec('runas', ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
               '-NoProfile -ExecutionPolicy Bypass -File "' +
               ExpandConstant('{app}\driver\install-driver.ps1') + '"' + ExtraArgs,
               '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := ResultCode
  else
    Result := -1;
end;

// 虛擬麥克風元件只要裝一次。KTISV 本身不提權,只有這一步跳 UAC。
// 沒裝也能用 KTISV,之後可以在設定精靈或「其他設定」裡安裝。
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if (CurStep <> ssPostInstall) or (not NeedsMic) then Exit;
  MsgBox('接下來會安裝虛擬麥克風元件(usbip-win2),讓 Discord 和 OBS 收得到 KTISV 的聲音。' + #13#10 + #13#10 +
         '請在 UAC 對話框按「是」。安裝時 USB 裝置(滑鼠、鍵盤、隨身碟)會斷線一兩秒,' + #13#10 +
         '請先停止複製檔案。', mbInformation, MB_OK);
  WizardForm.StatusLabel.Caption := '正在安裝虛擬麥克風元件,約需一分鐘…';
  ResultCode := RunDriverScript('');
  case ResultCode of
    0: MsgBox('虛擬麥克風裝好了。' + #13#10 + #13#10 +
              'KTISV 開著的時候,Discord 的輸入裝置請選「KTISV Virtual Mic」。',
              mbInformation, MB_OK);
    10: MsgBox('虛擬麥克風裝好了,但要重新開機才能用。' + #13#10 + #13#10 +
               '重開機後開啟 KTISV,Discord 的輸入裝置請選「KTISV Virtual Mic」。',
               mbInformation, MB_OK);
  else
    MsgBox('虛擬麥克風沒有裝成功(結束碼 ' + IntToStr(ResultCode) + ')。' + #13#10 + #13#10 +
           'KTISV 仍然可以使用。要讓 Discord 收到聲音時,再到「其他設定 → 設定虛擬麥克風」安裝。', mbError, MB_OK);
  end;
end;

// 解除安裝時問要不要一併移除元件:別的軟體可能也在用 USB/IP,而且移除要提權,
// 不該無聲進行。靜默解除安裝時保留。
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usUninstall) and (not UninstallSilent) and MicInstalled
     and FileExists(ExpandConstant('{app}\driver\install-driver.ps1')) then
  begin
    if MsgBox('要一併移除虛擬麥克風元件(usbip-win2)嗎?' + #13#10 + #13#10 +
              '若其他軟體也在用 USB/IP,請選「否」保留。' + #13#10 +
              '移除需要系統管理員權限,USB 裝置會斷線一兩秒。',
              mbConfirmation, MB_YESNO) = IDYES then
      // 失敗要讓使用者知道:腳本馬上就要跟著被刪掉了
      if RunDriverScript(' -Uninstall') <> 0 then
        MsgBox('虛擬麥克風元件沒有移除成功。' + #13#10 + #13#10 +
               '需要的話請到「設定 → 應用程式 → 已安裝的應用程式」移除 USBip。',
               mbError, MB_OK);
  end;
end;
