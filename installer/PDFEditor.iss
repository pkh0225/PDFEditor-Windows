; PDF 편집기 설치 프로그램. 직접 컴파일하지 말고 build.ps1로 만든다.
; 관리자 권한 없이 현재 사용자에게만 설치한다. 기본 PDF 앱은 Windows가 사용자만 바꿀 수 있게 하므로 설정 화면만 열어 준다.

#ifndef SourceDir
  #error build.ps1로 실행하세요.
#endif

#define AppName "PDF 편집기"
#define AppExe "PDFEditor.exe"
; 제품 버전 뒤에 붙는 커밋 번호(+339dfa1…)는 뺀다.
#define FullVersion GetStringFileInfo(SourceDir + "\" + AppExe, "ProductVersion") + "+"
#define AppVersion Copy(FullVersion, 1, Pos("+", FullVersion) - 1)
#define ProgId "PDFEditor.Document.pdf"
#define Url "https://github.com/pkh0225/PDFEditor-Windows"

[Setup]
; 업데이트할 때 같은 앱으로 알아보는 값이므로 바꾸지 않는다.
AppId={{7C2B0C0E-5B0D-4C55-9C43-3E1F6A2D8B71}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=pkh0225
AppPublisherURL={#Url}
AppSupportURL={#Url}/issues
AppUpdatesURL={#Url}/releases
VersionInfoVersion={#GetVersionNumbersString(SourceDir + "\" + AppExe)}
PrivilegesRequired=lowest
DefaultDirName={autopf}\PDFEditor
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
ChangesAssociations=yes
; 편집 중인 앱을 설치 프로그램이 닫지 않는다. 아래 코드에서 사용자가 직접 닫도록 안내한다.
CloseApplications=no
SetupIconFile=..\src\PDFEditor\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=PDFEditor-{#AppVersion}-x64-setup

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; PDF의 "연결 프로그램" 목록에 넣는다.
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueData: "PDF 문서"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueData: "{app}\{#AppExe},0"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""
; Windows 설정의 "기본 앱"에서 고를 수 있게 한다.
Root: HKA; Subkey: "Software\PDFEditor"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "Software\PDFEditor\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\PDFEditor\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "PDF 페이지와 주석을 편집합니다."
Root: HKA; Subkey: "Software\PDFEditor\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "{#ProgId}"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "PDFEditor"; ValueData: "Software\PDFEditor\Capabilities"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; registeredAppUser는 위의 RegisteredApplications에 등록한 이름이다. 이 값을 모르는 Windows에서는 기본 앱 목록이 열린다.
Filename: "ms-settings:defaultapps?registeredAppUser=PDFEditor"; Description: "PDF 기본 앱으로 설정 (Windows 설정 열기)"; Flags: shellexec nowait postinstall skipifsilent; Check: not IsDefaultPdfApp

[Code]
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function ProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): Boolean;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';
function AssocQueryString(Flags, Kind: Cardinal; Assoc, Extra, Output: String; var Size: Cardinal): Integer;
  external 'AssocQueryStringW@shlwapi.dll stdcall';

{ .pdf를 이미 이 앱으로 여는가. 그러면 설정 화면을 열지 묻지 않는다. }
function IsDefaultPdfApp: Boolean;
var
  Size: Cardinal;
  Name: String;
begin
  Size := 260;
  Name := StringOfChar(#0, Size);
  { 20은 ASSOCSTR_PROGID. 성공하면 Size는 끝의 널 문자까지 센 길이다. }
  Result := (AssocQueryString(0, 20, '.pdf', '', Name, Size) = 0) and (CompareText(Copy(Name, 1, Size - 1), '{#ProgId}') = 0);
end;

{ 앱이 켜져 있으면 파일을 바꿀 수 없고 저장하지 않은 편집을 잃을 수 있다. 이름은 SingleInstance.cs와 같아야 한다. }
function IsAppRunning: Boolean;
var
  Session: Cardinal;
begin
  Result := ProcessIdToSessionId(GetCurrentProcessId, Session)
    and CheckForMutexes('Local\PDFEditor.' + GetUserNameString + '.' + IntToStr(Session));
end;

function WaitForClose: Boolean;
begin
  Result := True;
  while Result and IsAppRunning do
    Result := SuppressibleMsgBox('{#AppName}가 켜져 있습니다.' + #13#10 + '편집한 내용을 저장하고 앱을 닫은 뒤 다시 시도를 눌러 주세요.',
      mbError, MB_RETRYCANCEL, IDCANCEL) = IDRETRY;
end;

function InitializeSetup: Boolean;
begin
  Result := WaitForClose;
end;

function InitializeUninstall: Boolean;
begin
  Result := WaitForClose;
end;
