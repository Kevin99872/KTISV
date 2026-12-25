; KTISV 安裝檔(Inno Setup 6)
;
; 編譯前請先執行 publish.ps1 產生發佈輸出。
; 編譯:  "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\KTISV.iss
; 或直接跑:  installer\build-installer.ps1
;
; 產物:installer\Output\KTISV-Setup.exe

#define AppName "KTISV"
#define AppVersion "2.1.0"
#define AppPublisher "KTISV"
#define AppExeName "KTISV.exe"
#define PublishDir "..\KTISV\bin\Release\net10.0\win-x64\publish"
; 虛擬麥克風元件(driver\fetch-driver.ps1 抓的)。沒有也編得出安裝檔,只是少了那個選項
#define MicSetup "USBip-0.9.8.1-x64.exe"
#if FileExists(AddBackslash(SourcePath) + "..\driver\" + MicSetup)
  #define HasMic
#endif

[Setup]
AppId={{0BE1CED2-811A-4EA2-BE0F-AABA01FB356F}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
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
#ifdef HasMic
Name: "virtualmic"; Description: "安裝虛擬麥克風,讓 Discord 聽得到混音(會要求系統管理員權限,USB 裝置會斷線一兩秒)"; \
    GroupDescription: "Discord:"; Check: NeedsMic
#endif

[Files]
; 整個發佈資料夾(自包含,不需要目標電腦裝 .NET / Python)。
;
; 刻意用資料夾部署而非單一檔案打包:自解壓縮的單一 exe 在執行時會把內容
; 解到暫存目錄再載入,那正是惡意軟體加殼器的行為特徵,防毒的啟發式偵測
; 經常誤判 —— 輕則警告、重則直接隔離,使用者會說「程式打不開」。
; 既然是用安裝檔散布,單一檔案也沒有帶來任何好處。
Source: "{#PublishDir}\*"; DestDir: "{app}"; \
    Flags: ignoreversion recursesubdirs createallsubdirs

; 虛擬麥克風元件 usbip-win2(BSD-2-Clause,Microsoft 簽章)與安裝腳本。
;
; KTISV 本身維持 PrivilegesRequired=lowest,不跳 UAC。元件要動核心驅動,所以是
; 獨立的勾選項目,只有那一步單獨提權(見 [Code] 的 InstallMic);沒勾的人之後
; 也能從 App 的設定精靈安裝(Services\DriverInstaller.cs)。
;
; skipifsourcedoesntexist:沒跑過 driver\fetch-driver.ps1 時仍要編得出安裝檔。
; Excludes fetch-driver.ps1:那是建置時用的下載腳本,對使用者沒有用途。
Source: "..\driver\*"; DestDir: "{app}\driver"; \
    Excludes: "fetch-driver.ps1,*.part"; \
    Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

; 授權聲明跟著安裝檔走(驅動的授權檔在上面的 driver\* 裡)
Source: "..\NOTICE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\KTISV\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[InstallDelete]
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

// 已經裝過就不必再問;靜默安裝時沒有人能回應 UAC
function NeedsMic: Boolean;
begin
  Result := (not MicInstalled) and (not WizardSilent);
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

#ifdef HasMic
procedure InstallMic;
var
  ResultCode: Integer;
begin
  WizardForm.StatusLabel.Caption := '正在安裝虛擬麥克風元件,約需一分鐘…';
  ResultCode := RunDriverScript('');
  case ResultCode of
    0: MsgBox('虛擬麥克風裝好了。' + #13#10 + #13#10 +
              'KTISV 開著的時候,Discord 的輸入裝置請選「KTISV Virtual Mic」。',
              mbInformation, MB_OK);
    10: MsgBox('虛擬麥克風裝好了,但要重新開機才能用。' + #13#10 + #13#10 +
               '重開機後開啟 KTISV,Discord 的輸入裝置請選「KTISV Virtual Mic」。',
               mbInformation, MB_OK);
    -1: MsgBox('沒有安裝虛擬麥克風(未同意系統管理員權限)。' + #13#10 + #13#10 +
               'KTISV 仍然可以用耳機唱。之後可從「設定 → 設定虛擬麥克風」再安裝。',
               mbInformation, MB_OK);
  else
    MsgBox('虛擬麥克風沒有安裝成功(結束碼 ' + IntToStr(ResultCode) + ')。' + #13#10 + #13#10 +
           'KTISV 仍然可以用耳機唱。可從「設定 → 設定虛擬麥克風」再試一次,或改用 VB-CABLE。',
           mbError, MB_OK);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('virtualmic') then
    InstallMic;
end;
#endif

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
