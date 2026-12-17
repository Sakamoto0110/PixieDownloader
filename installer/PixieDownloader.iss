; Instalador do PixieDownloader (Inno Setup 6.6+). Quem compila é o scripts/release.ps1, com:
;   ISCC /DAppVersion=1.11.0 /DSourceDir=<pasta com PixieDownloader.exe, LICENSE e LEIA-ME.txt> /DOutputDir=<saída> /DLogo=<logo.png>
;
; Por usuário, de propósito (PrivilegesRequired=lowest → %LOCALAPPDATA%\Programs\PixieDownloader): o app grava tudo ao
; lado do .exe e o auto updater troca o próprio .exe ali, então a pasta precisa deixar escrever sem admin. O .exe é o
; mesmo do zip portátil — instalado, o app continua se atualizando pelo zip portátil; o Setup só serve pra primeira vez.
;
; O desinstalador só apaga o que o app cria, por nome, e NUNCA um arquivo de mídia, esteja na pasta que estiver (IsMedia):
; tem gente que guarda vídeo em tools\, ao lado do ffmpeg. Por isso nada de "Type: filesandordirs" nem DelTree numa pasta:
; pasta inteira sai pelo DeleteTree do [Code]. O que é do usuário (configurações, plugins, dados) só sai se ele disser.

#ifndef AppVersion
  #error Passe /DAppVersion=X.Y.Z (use scripts/release.ps1)
#endif
#ifndef SourceDir
  #error Passe /DSourceDir=<pasta do pacote> (use scripts/release.ps1)
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "PixieDownloader"
#define AppExe "PixieDownloader.exe"
#define AppUrl "https://github.com/Sakamoto0110/PixieDownloader"
; O mesmo GUID está em src/PixieDownloader/Updates/InstallRegistration.cs (um teste confere). Nunca mude: é por ele que
; o Windows sabe que um Setup novo é o mesmo programa.
#define AppGuid "6BC3878D-68BF-4A97-BFD5-FD68F115DA09"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Nekovih
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}

PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
; A checagem de pasta é a nossa (WhyNotInstallIn), que sabe o que é uma pasta do app.
DirExistsWarning=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; O mutex de instância única do App.xaml.cs: com o app aberto, o Setup e o desinstalador pedem pra fechar antes.
AppMutex=PixieDownloader.SingleInstance.v1

OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-v{#AppVersion}-win-x64-setup
SetupIconFile=..\src\PixieDownloader\Assets\logo.ico
#ifdef Logo
WizardSmallImageFile={#Logo}
WizardSmallImageFileDynamicDark={#Logo}
#endif
WizardStyle=modern dynamic
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Files]
; Um .exe mais novo que já está lá (o auto updater passou na frente deste Setup) fica; o da mesma versão é reposto se
; estiver diferente, pra reinstalar consertar um arquivo estragado.
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: replacesameversion
Source: "{#SourceDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\LEIA-ME.txt"; DestDir: "{app}"; Flags: ignoreversion

; Sem [Icons]: os atalhos são caixas na última tela, junto do "Iniciar o PixieDownloader" (ver "Atalhos" no [Code]).
[Run]
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; O .exe e os textos de novo por nome: se este Setup achou um .exe mais novo no lugar, não foi ele quem o gravou.
Type: files; Name: "{app}\{#AppExe}"
Type: files; Name: "{app}\{#AppExe}.old"
Type: files; Name: "{app}\LICENSE"
Type: files; Name: "{app}\LEIA-ME.txt"
Type: files; Name: "{app}\cache\thumbnails\*.jpg"
Type: files; Name: "{app}\cache\thumbnails\*.tmp"
Type: dirifempty; Name: "{app}\cache\thumbnails"
Type: dirifempty; Name: "{app}\cache"
Type: files; Name: "{app}\logs\session-*.log"
Type: files; Name: "{app}\logs\session-*.json"
Type: dirifempty; Name: "{app}\logs"
; tools\: só os programas que o app baixou. O resto que estiver ali não é nosso.
Type: files; Name: "{app}\tools\yt-dlp.exe"
Type: files; Name: "{app}\tools\yt-dlp.exe.download"
Type: files; Name: "{app}\tools\ffmpeg.exe"
Type: files; Name: "{app}\tools\ffprobe.exe"
Type: files; Name: "{app}\tools\ffplay.exe"
Type: files; Name: "{app}\tools\ffmpeg-download.zip"
Type: dirifempty; Name: "{app}\tools"
Type: dirifempty; Name: "{app}"

[Code]
{ Música, vídeo e GIF nunca são apagados, nem na pasta temporária, nem respondendo Sim. }
function IsMedia(const Name: String): Boolean;
var
  Ext: String;
begin
  Ext := Lowercase(ExtractFileExt(Name));
  Result := (Ext <> '') and
            (Pos(Ext + '|', '.mp3|.mp4|.m4a|.webm|.mkv|.mov|.avi|.gif|.wav|.flac|.aac|.ogg|.opus|') > 0);
end;

{ ───── Onde instalar ───── }

{ O que uma instalação desfeita deixa na pasta: as pastas do app (com mídia do usuário dentro, ou com os dados que ele
  quis manter) e mídia solta. }
function IsAppEntry(const Name: String): Boolean;
begin
  Result := (Pos('|' + Lowercase(Name) + '|', '|tools|plugins|data|local|logs|cache|') > 0)
            or (Copy(Name, 1, 2) = '.~') or IsMedia(Name);
end;

function HasForeignFiles(const Dir: String): Boolean;
var
  Found: TFindRec;
begin
  Result := False;
  if FindFirst(AddBackslash(Dir) + '*', Found) then
  try
    repeat
      if (Found.Name <> '.') and (Found.Name <> '..') and not IsAppEntry(Found.Name) then
        Result := True;
    until Result or not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

{ Cria e apaga uma subpasta na pasta (ou na mais próxima acima dela que exista): o app vai precisar escrever ali sempre. }
function CanWriteIn(Dir: String): Boolean;
var
  Parent, Probe: String;
begin
  Dir := RemoveBackslashUnlessRoot(Dir);
  while not DirExists(Dir) do
  begin
    Parent := ExtractFileDir(Dir);
    if (Parent = '') or (Parent = Dir) then
    begin
      Result := False;   { o disco não existe }
      Exit;
    end;
    Dir := Parent;
  end;
  Probe := AddBackslash(Dir) + '.~pixie-setup-' + GetDateTimeString('yyyymmddhhnnss', #0, #0);
  Result := CreateDir(Probe);
  if Result then
  begin
    Result := SaveStringToFile(Probe + '\teste', 'x', False);
    DelTree(Probe, True, True, True);
  end;
end;

{ Vazio = pode. Uma pasta com coisas de outra pessoa é recusada porque o app (e o desinstalador) trata como dele os
  nomes que usa ao lado do .exe: settings.json, plugins\, data\, logs\... }
function WhyNotInstallIn(const Dir: String): String;
begin
  Result := '';
  if not CanWriteIn(Dir) then
    Result := 'O PixieDownloader não consegue gravar em:' + #13#10 + Dir + #13#10#13#10 +
              'Ele guarda as configurações e se atualiza na própria pasta, sem pedir administrador. ' +
              'Escolha uma pasta sua, como a sugerida (Arquivos de Programas não serve).'
  else if HasForeignFiles(Dir)
       and not FileExists(AddBackslash(Dir) + '{#AppExe}')
       and not FileExists(AddBackslash(Dir) + 'settings.json') then
    Result := 'Esta pasta já tem outros arquivos:' + #13#10 + Dir + #13#10#13#10 +
              'Escolha uma pasta vazia ou nova, só para o PixieDownloader.';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Why: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Why := WhyNotInstallIn(WizardDirValue);
    if Why <> '' then
    begin
      SuppressibleMsgBox(Why, mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

{ De novo aqui porque numa instalação silenciosa (/DIR=...) ninguém passa pela página da pasta. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := WhyNotInstallIn(WizardDirValue);
end;

{ ───── Atalhos: duas caixas na última tela ───── }

{ A chave de "Aplicativos instalados". Guarda também onde os atalhos foram criados, pra desinstalar só os nossos: a
  versão portátil pode ter um atalho feito à mão com o mesmo nome. }
const
  InstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
  StartMenuValue = 'PixieStartMenuLink';
  DesktopValue = 'PixieDesktopLink';

var
  StartMenuBox, DesktopBox: TNewCheckBox;
  OldStartMenuLink, OldDesktopLink: String;

{ O atalho que uma instalação anterior criou, se ainda existe. }
function RecordedLink(const ValueName: String): String;
begin
  if not RegQueryStringValue(HKCU, InstallKey, ValueName, Result) or not FileExists(Result) then
    Result := '';
end;

function AddFinishBox(const Caption: String; const Checked: Boolean): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(WizardForm);
  Result.Parent := WizardForm.FinishedPage;
  Result.Caption := Caption;
  Result.Checked := Checked;
end;

procedure InitializeWizard;
var
  FirstTime: Boolean;
begin
  { Lido agora porque o Setup regrava a chave. Reinstalando, as caixas mostram o que já existe. }
  FirstTime := not RegKeyExists(HKCU, InstallKey);
  OldStartMenuLink := RecordedLink(StartMenuValue);
  OldDesktopLink := RecordedLink(DesktopValue);
  StartMenuBox := AddFinishBox('Adicionar ao Menu Iniciar', FirstTime or (OldStartMenuLink <> ''));
  DesktopBox := AddFinishBox('Criar atalho na área de trabalho', OldDesktopLink <> '');
end;

{ O Setup só sabe onde a lista do "Iniciar o PixieDownloader" fica quando mostra a página. }
procedure CurPageChanged(CurPageID: Integer);
var
  List: TNewCheckListBox;
begin
  if CurPageID <> wpFinished then
    Exit;
  List := WizardForm.RunList;
  List.Height := ScaleY(22);
  StartMenuBox.SetBounds(List.Left + ScaleX(4), List.Top + List.Height + ScaleY(4), List.Width - ScaleX(4), ScaleY(20));
  DesktopBox.SetBounds(StartMenuBox.Left, StartMenuBox.Top + StartMenuBox.Height + ScaleY(6), StartMenuBox.Width, StartMenuBox.Height);
end;

procedure ApplyLink(const Wanted: Boolean; const ValueName, Link, OldLink: String);
begin
  if Wanted then
  try
    CreateShellLink(Link, '', ExpandConstant('{app}\{#AppExe}'), '', ExpandConstant('{app}'), '', 0, SW_SHOWNORMAL);
    RegWriteStringValue(HKCU, InstallKey, ValueName, Link);
  except
    Log('atalho não criado: ' + GetExceptionMessage);
  end
  else if OldLink <> '' then
    DeleteFile(OldLink);
end;

{ ssDone = clicou em Concluir (ou o fim de uma instalação silenciosa, que fica com as caixas como nasceram). }
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssDone then
  begin
    ApplyLink(StartMenuBox.Checked, StartMenuValue, ExpandConstant('{userprograms}\{#AppName}.lnk'), OldStartMenuLink);
    ApplyLink(DesktopBox.Checked, DesktopValue, ExpandConstant('{userdesktop}\{#AppName}.lnk'), OldDesktopLink);
  end;
end;

{ ───── Desinstalar: o que é do usuário só sai se ele disser ───── }

{ A pasta e o que há nela, menos mídia: uma pasta com mídia dentro fica, só com a mídia. Se a pasta (ou uma dentro dela)
  é um link pra outro lugar, sai o link; o destino não é tocado. }
procedure DeleteTree(const Dir: String);
var
  Found: TFindRec;
  IsLink: Boolean;
begin
  if not FindFirst(Dir, Found) then
    Exit;
  IsLink := Found.Attributes and $400 <> 0;   { FILE_ATTRIBUTE_REPARSE_POINT }
  FindClose(Found);
  if not IsLink and FindFirst(Dir + '\*', Found) then
  try
    repeat
      if (Found.Name = '.') or (Found.Name = '..') then
        Continue;
      if Found.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
        DeleteTree(Dir + '\' + Found.Name)
      else if not IsMedia(Found.Name) then
        DelTree(Dir + '\' + Found.Name, False, True, False);   { um arquivo só; tira o somente-leitura, o DeleteFile não }
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
  RemoveDir(Dir);   { só sai se ficou vazia }
end;

{ Pastas que são só do app: a atualização baixada, os temporários de download e o VLC portátil da Library. }
procedure DeleteAppFolders;
var
  Found: TFindRec;
  App: String;
begin
  App := ExpandConstant('{app}\');
  DeleteTree(App + '.~update');
  DeleteTree(App + '.~downloads');
  DeleteTree(App + '.~gif-preview');
  DeleteTree(App + 'tools\vlc');
  if FindFirst(App + 'tools\.~vlc-*', Found) then
  try
    repeat
      if Found.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
        DeleteTree(App + 'tools\' + Found.Name);
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

function HasUserData: Boolean;
var
  App: String;
begin
  App := ExpandConstant('{app}\');
  Result := FileExists(App + 'settings.json') or FileExists(App + 'pending-downloads.txt')
         or DirExists(App + 'plugins') or DirExists(App + 'data') or DirExists(App + 'local');
end;

procedure DeleteUserData;
var
  App: String;
begin
  App := ExpandConstant('{app}\');
  DeleteFile(App + 'settings.json');
  DeleteFile(App + 'settings.json.bak');
  DeleteFile(App + 'settings.json.tmp');
  DeleteFile(App + 'pending-downloads.txt');
  DeleteFile(App + 'pending-downloads.txt.tmp');
  DeleteTree(App + 'plugins');
  DeleteTree(App + 'data');
  DeleteTree(App + 'local');
end;

{ usUninstall vem depois de o usuário confirmar a desinstalação e antes de qualquer arquivo sair. O padrão (Enter, ou
  /VERYSILENT /SUPPRESSMSGBOXES) é manter. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usUninstall then
    Exit;
  DeleteFile(RecordedLink(StartMenuValue));
  DeleteFile(RecordedLink(DesktopValue));
  DeleteAppFolders;
  if HasUserData then
    if SuppressibleMsgBox('Apagar também suas configurações, os plugins e os dados deles (biblioteca, cookies, fila pendente)?' + #13#10#13#10 +
                          'Se você pretende reinstalar, escolha Não: tudo volta como estava.' + #13#10 +
                          'Músicas e vídeos nunca são apagados, nem os que estiverem dentro da pasta do app.',
                          mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DeleteUserData;
end;
