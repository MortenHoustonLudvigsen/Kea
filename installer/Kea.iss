#define MyAppName "Kea"
#define MyAppVersion "1.0.1"
#define MyAppPublisher "Kea"
#define MyAppExeName "Kea.exe"
#define MyAppId "{{8E6C2B41-7F3A-4D9E-9C18-6B4A1F0E7D52}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\Kea
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename=KeaSetup
SetupIconFile=Kea.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
MinVersion=10.0
ChangesAssociations=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "..\publish\win-x64\Kea.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  WebView2BootstrapperUrl = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';
  WebView2BootstrapperName = 'MicrosoftEdgeWebview2Setup.exe';
  WebView2DownloadPage = 'https://developer.microsoft.com/microsoft-edge/webview2/';

function WebView2Version: String;
begin
  Result := '';
  if RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Result) and (Result <> '') and (Result <> '0.0.0.0') then
    Exit;
  if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Result) and (Result <> '') and (Result <> '0.0.0.0') then
    Exit;
  if RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Result) and (Result <> '') and (Result <> '0.0.0.0') then
    Exit;
  Result := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  Bootstrapper: String;
  BootstrapperSize: Integer;
begin
  Result := '';
  if WebView2Version <> '' then
    Exit;

  if not WizardSilent then
    WizardForm.StatusLabel.Caption := 'Downloading the Microsoft Edge WebView2 Runtime...';
  try
    DownloadTemporaryFile(WebView2BootstrapperUrl, WebView2BootstrapperName, '', nil);
  except
    Result :=
      'Kea could not download the Microsoft Edge WebView2 Runtime installer.' + #13#10 + #13#10 +
      GetExceptionMessage + #13#10 + #13#10 +
      'Check the internet connection and run setup again, or install WebView2 from:' + #13#10 +
      WebView2DownloadPage;
    Exit;
  end;

  Bootstrapper := ExpandConstant('{tmp}\' + WebView2BootstrapperName);
  if (not FileExists(Bootstrapper)) or (not FileSize(Bootstrapper, BootstrapperSize)) or (BootstrapperSize <= 0) then
  begin
    Result :=
      'Kea downloaded the WebView2 Runtime installer, but the file is missing or empty.' + #13#10 + #13#10 +
      'Run setup again, or install WebView2 from:' + #13#10 +
      WebView2DownloadPage;
    Exit;
  end;

  if not WizardSilent then
    WizardForm.StatusLabel.Caption := 'Installing the Microsoft Edge WebView2 Runtime...';
  if not Exec(Bootstrapper, '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    Result :=
      'Kea could not start the Microsoft Edge WebView2 Runtime installer.' + #13#10 + #13#10 +
      'Install WebView2 from:' + #13#10 +
      WebView2DownloadPage;
    Exit;
  end;

  if WebView2Version = '' then
  begin
    Result :=
      'Kea could not install the Microsoft Edge WebView2 Runtime.' + #13#10 + #13#10 +
      'The WebView2 installer exited with code ' + IntToStr(ResultCode) + '.' + #13#10 + #13#10 +
      'Install WebView2 from:' + #13#10 +
      WebView2DownloadPage + #13#10 + #13#10 +
      'Then run Kea setup again.';
  end;
end;
