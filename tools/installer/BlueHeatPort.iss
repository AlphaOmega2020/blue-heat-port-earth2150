; Blue Heat Port installer (Inno Setup 6). tools\installer\build.ps1 exports the game first and passes the
; version and folders. The setup finds the player's Earth 2150 (GOG or Steam) and shows it for confirmation,
; installs the port in its own folder, remembers the original's folder for the game, and puts the port on the
; desktop and in the Start menu. It contains none of the original game's files.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\dist\BlueHeatPort"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist"
#endif
#define AppName "Blue Heat Port"
#define AppExe "BlueHeatPort.exe"
#define AppPublisher "Blue Heat Port contributors"

[Setup]
AppId={{5B1E6A2C-9F3D-4C7A-8E21-7D0B6F2A4C91}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
; Installs for the current user without an admin prompt; "all users" stays available in the dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=BlueHeatPort-Setup-{#AppVersion}
SetupIconFile=..\..\game\icon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardImageFile=wizard-image-100.bmp,wizard-image-125.bmp,wizard-image-150.bmp,wizard-image-200.bmp
WizardSmallImageFile=wizard-small-100.bmp,wizard-small-125.bmp,wizard-small-150.bmp,wizard-small-200.bmp
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "InfoBefore-en.txt"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"; InfoBeforeFile: "InfoBefore-de.txt"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"; InfoBeforeFile: "InfoBefore-fr.txt"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"; InfoBeforeFile: "InfoBefore-pl.txt"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"; InfoBeforeFile: "InfoBefore-ru.txt"

[CustomMessages]
en.GameDirTitle=Original game
en.GameDirDesc=Where is Earth 2150: Escape from the Blue Planet installed?
en.GameDirFound=Setup found your copy of the game here. Click Next if this is right, or choose another folder.
en.GameDirNotFound=Setup could not find the game on this PC. Choose the folder that contains Earth2150.exe (GOG: usually C:\Program Files (x86)\GOG Galaxy\Games\Earth 2150; Steam: …\steamapps\common\…). You can also leave this empty and choose the folder in the game later.
en.GameDirInvalid=This folder does not contain Earth 2150 (WDFiles\Meshes.wd is missing).%n%nContinue anyway? The game will then ask for the folder when it starts.
en.TaskDesktop=Create a &desktop icon
en.TaskGroupOptional=Optional:
en.TaskFfmpeg=Install &ffmpeg with winget, so the game can convert the original music and videos (internet connection required)
en.StatusFfmpeg=Installing ffmpeg…
en.RunGame=Start {#AppName} now
de.GameDirTitle=Originalspiel
de.GameDirDesc=Wo ist Earth 2150: Escape from the Blue Planet installiert?
de.GameDirFound=Das Setup hat Ihre Installation des Spiels hier gefunden. Klicken Sie auf „Weiter“, wenn das stimmt, oder wählen Sie einen anderen Ordner.
de.GameDirNotFound=Das Setup hat das Spiel auf diesem PC nicht gefunden. Bitte wählen Sie den Ordner, in dem Earth2150.exe liegt (GOG: meist C:\Program Files (x86)\GOG Galaxy\Games\Earth 2150; Steam: …\steamapps\common\…). Sie können das Feld auch leer lassen und den Ordner später im Spiel wählen.
de.GameDirInvalid=In diesem Ordner liegt kein Earth 2150 (WDFiles\Meshes.wd fehlt).%n%nTrotzdem fortfahren? Das Spiel fragt dann beim Start nach dem Ordner.
de.TaskDesktop=&Desktop-Symbol erstellen
de.TaskGroupOptional=Zusätzlich:
de.TaskFfmpeg=&ffmpeg mit winget installieren, damit das Spiel die Musik und die Videos des Originals umwandeln kann (Internetverbindung erforderlich)
de.StatusFfmpeg=ffmpeg wird installiert …
de.RunGame={#AppName} jetzt starten
fr.GameDirTitle=Jeu original
fr.GameDirDesc=Où Earth 2150: Escape from the Blue Planet est-il installé ?
fr.GameDirFound=Le programme d’installation a trouvé votre exemplaire du jeu ici. Cliquez sur « Suivant » si c’est le bon dossier, ou choisissez-en un autre.
fr.GameDirNotFound=Le programme d’installation n’a pas trouvé le jeu sur ce PC. Choisissez le dossier qui contient Earth2150.exe (GOG : généralement C:\Program Files (x86)\GOG Galaxy\Games\Earth 2150 ; Steam : …\steamapps\common\…). Vous pouvez aussi laisser ce champ vide et choisir le dossier plus tard dans le jeu.
fr.GameDirInvalid=Ce dossier ne contient pas Earth 2150 (WDFiles\Meshes.wd est absent).%n%nContinuer quand même ? Le jeu demandera alors le dossier au démarrage.
fr.TaskDesktop=Créer une icône sur le &bureau
fr.TaskGroupOptional=Facultatif :
fr.TaskFfmpeg=Installer &ffmpeg avec winget, pour que le jeu puisse convertir la musique et les vidéos originales (connexion Internet requise)
fr.StatusFfmpeg=Installation de ffmpeg…
fr.RunGame=Lancer {#AppName} maintenant
pl.GameDirTitle=Oryginalna gra
pl.GameDirDesc=Gdzie jest zainstalowana gra Earth 2150: Escape from the Blue Planet?
pl.GameDirFound=Instalator znalazł tutaj Twoją kopię gry. Kliknij „Dalej”, jeśli to właściwy folder, lub wybierz inny.
pl.GameDirNotFound=Instalator nie znalazł gry na tym komputerze. Wybierz folder, w którym znajduje się plik Earth2150.exe (GOG: zwykle C:\Program Files (x86)\GOG Galaxy\Games\Earth 2150; Steam: …\steamapps\common\…). Możesz też zostawić to pole puste i wybrać folder później w grze.
pl.GameDirInvalid=Ten folder nie zawiera gry Earth 2150 (brak pliku WDFiles\Meshes.wd).%n%nKontynuować mimo to? Gra zapyta wtedy o folder przy uruchomieniu.
pl.TaskDesktop=Utwórz ikonę na &pulpicie
pl.TaskGroupOptional=Opcjonalnie:
pl.TaskFfmpeg=Zainstaluj &ffmpeg za pomocą winget, aby gra mogła przekonwertować oryginalną muzykę i filmy (wymagane połączenie z internetem)
pl.StatusFfmpeg=Instalowanie ffmpeg…
pl.RunGame=Uruchom {#AppName}
ru.GameDirTitle=Оригинальная игра
ru.GameDirDesc=Где установлена игра Earth 2150: Escape from the Blue Planet?
ru.GameDirFound=Программа установки нашла здесь вашу копию игры. Нажмите «Далее», если это верно, или выберите другую папку.
ru.GameDirNotFound=Программа установки не нашла игру на этом компьютере. Выберите папку, в которой находится Earth2150.exe (GOG: обычно C:\Program Files (x86)\GOG Galaxy\Games\Earth 2150; Steam: …\steamapps\common\…). Можно также оставить поле пустым и выбрать папку позже в игре.
ru.GameDirInvalid=В этой папке нет Earth 2150 (отсутствует WDFiles\Meshes.wd).%n%nВсё равно продолжить? Тогда игра спросит папку при запуске.
ru.TaskDesktop=Создать значок на &рабочем столе
ru.TaskGroupOptional=Дополнительно:
ru.TaskFfmpeg=Установить &ffmpeg через winget, чтобы игра могла преобразовать оригинальную музыку и видео (требуется подключение к интернету)
ru.StatusFfmpeg=Установка ffmpeg…
ru.RunGame=Запустить {#AppName}

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "ffmpeg"; Description: "{cm:TaskFfmpeg}"; GroupDescription: "{cm:TaskGroupOptional}"; Check: NeedsFfmpeg

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
; The game reads this key (GameInstall.RegistryKey) when it looks for the original.
Root: HKCU; Subkey: "Software\Blue Heat Port"; Flags: uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\Blue Heat Port"; ValueType: string; ValueName: "GameDir"; ValueData: "{code:GetGameDir}"; Flags: uninsdeletevalue; Check: HasGameDir

[Run]
Filename: "{cmd}"; Parameters: "/C winget install --id Gyan.FFmpeg --exact --silent --accept-source-agreements --accept-package-agreements"; StatusMsg: "{cm:StatusFfmpeg}"; Flags: runhidden waituntilterminated; Tasks: ffmpeg
Filename: "{app}\{#AppExe}"; Description: "{cm:RunGame}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
var
  GameDirPage: TInputDirWizardPage;

{ A folder with the game's archives, whichever game of the trilogy. }
function HasGameData(const Dir: String): Boolean;
begin
  Result := (Trim(Dir) <> '') and FileExists(AddBackslash(Dir) + 'WDFiles\Meshes.wd');
end;

{ Earth 2150: Escape from the Blue Planet itself: the archives plus its executable (The Moon Project and
  Lost Souls, its neighbours in a Steam library, have the same archives under other executables). }
function IsGameDir(const Dir: String): Boolean;
begin
  Result := HasGameData(Dir) and FileExists(AddBackslash(Dir) + 'Earth2150.exe');
end;

{ The first candidate with the game's executable, else the first with the archives alone. }
function FirstGameDir(List: TStringList): String;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to List.Count - 1 do
    if IsGameDir(List[I]) then
    begin
      Result := RemoveBackslashUnlessRoot(List[I]);
      Exit;
    end;
  for I := 0 to List.Count - 1 do
    if HasGameData(List[I]) then
    begin
      Result := RemoveBackslashUnlessRoot(List[I]);
      Exit;
    end;
end;

{ The installation a chosen folder belongs to: itself, its parent (WDFiles was picked) or one of its subfolders. }
function ResolveGameDir(const Dir: String): String;
var
  List: TStringList;
  Rec: TFindRec;
begin
  Result := '';
  if Trim(Dir) = '' then
    Exit;
  List := TStringList.Create;
  try
    List.Add(RemoveBackslashUnlessRoot(Dir));
    List.Add(ExtractFileDir(RemoveBackslashUnlessRoot(Dir)));
    if FindFirst(AddBackslash(Dir) + '*', Rec) then
    try
      repeat
        if ((Rec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (Rec.Name <> '.') and (Rec.Name <> '..') then
          List.Add(AddBackslash(Dir) + Rec.Name);
      until not FindNext(Rec);
    finally
      FindClose(Rec);
    end;
    Result := FirstGameDir(List);
  finally
    List.Free;
  end;
end;

{ Steam: the folders named after the game in every library's steamapps\common, and their subfolders. }
procedure AddSteamCandidates(List: TStringList);
var
  Roots, Libraries: TStringList;
  Lines: TArrayOfString;
  Root, Vdf, Line, Common, Dir: String;
  I, J, Open, Close: Integer;
  Rec, Sub: TFindRec;
begin
  Roots := TStringList.Create;
  Libraries := TStringList.Create;
  try
    if RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', Root) then Roots.Add(Root);
    if RegQueryStringValue(HKLM32, 'SOFTWARE\Valve\Steam', 'InstallPath', Root) then Roots.Add(Root);
    if RegQueryStringValue(HKLM64, 'SOFTWARE\Valve\Steam', 'InstallPath', Root) then Roots.Add(Root);
    Roots.Add(ExpandConstant('{commonpf32}\Steam'));
    for I := 0 to Roots.Count - 1 do
    begin
      Root := Roots[I];
      StringChangeEx(Root, '/', '\', True);
      if DirExists(Root) then
      begin
        Libraries.Add(Root);
        Vdf := AddBackslash(Root) + 'steamapps\libraryfolders.vdf';
        if FileExists(Vdf) and LoadStringsFromFile(Vdf, Lines) then
          for J := 0 to GetArrayLength(Lines) - 1 do
          begin
            Line := Trim(Lines[J]);
            if Pos('"path"', Line) = 1 then
            begin
              Open := Pos('"', Copy(Line, 7, Length(Line))) + 6;
              Close := Pos('"', Copy(Line, Open + 1, Length(Line))) + Open;
              if (Open > 6) and (Close > Open) then
              begin
                Line := Copy(Line, Open + 1, Close - Open - 1);
                StringChangeEx(Line, '\\', '\', True);
                Libraries.Add(Line);
              end;
            end;
          end;
      end;
    end;
    for I := 0 to Libraries.Count - 1 do
    begin
      Common := AddBackslash(Libraries[I]) + 'steamapps\common';
      if FindFirst(Common + '\*Earth*2150*', Rec) then
      try
        repeat
          if (Rec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
          begin
            Dir := Common + '\' + Rec.Name;
            List.Add(Dir);
            if FindFirst(Dir + '\*', Sub) then
            try
              repeat
                if ((Sub.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (Sub.Name <> '.') and (Sub.Name <> '..') then
                  List.Add(Dir + '\' + Sub.Name);
              until not FindNext(Sub);
            finally
              FindClose(Sub);
            end;
          end;
        until not FindNext(Rec);
      finally
        FindClose(Rec);
      end;
    end;
  finally
    Roots.Free;
    Libraries.Free;
  end;
end;

{ Where the original game is, in the order the game itself looks: an earlier choice, the environment variable, the GOG
  registry key, the default GOG folders, then every Steam library. Empty when nothing fits. }
function DetectGameDir: String;
var
  Candidates: TStringList;
  Value: String;
begin
  Result := '';
  Candidates := TStringList.Create;
  try
    if RegQueryStringValue(HKCU, 'Software\Blue Heat Port', 'GameDir', Value) then Candidates.Add(Value);
    Candidates.Add(GetEnv('EARTH2150_DIR'));
    if RegQueryStringValue(HKLM32, 'SOFTWARE\GOG.com\Games\1207661853', 'path', Value) then Candidates.Add(Value);
    if RegQueryStringValue(HKLM64, 'SOFTWARE\GOG.com\Games\1207661853', 'path', Value) then Candidates.Add(Value);
    { Every language edition of the GOG release uses the same game id and folder (see GameInstall.Candidates). }
    Candidates.Add(ExpandConstant('{commonpf32}\GOG Galaxy\Games\Earth 2150'));
    Candidates.Add(ExpandConstant('{commonpf32}\GOG Galaxy\Games\Earth 2150 - Escape from the Blue Planet'));
    Candidates.Add('C:\GOG Games\Earth 2150');
    Candidates.Add('C:\GOG Games\Earth 2150 - Escape from the Blue Planet');
    AddSteamCandidates(Candidates);
    Result := FirstGameDir(Candidates);
  finally
    Candidates.Free;
  end;
end;

procedure InitializeWizard;
var
  Detected, SubCaption: String;
begin
  Detected := DetectGameDir;
  if Detected <> '' then
    SubCaption := CustomMessage('GameDirFound')
  else
    SubCaption := CustomMessage('GameDirNotFound');
  GameDirPage := CreateInputDirPage(wpSelectDir, CustomMessage('GameDirTitle'), CustomMessage('GameDirDesc'), SubCaption, False, '');
  GameDirPage.Add('');
  if Detected <> '' then
    GameDirPage.Values[0] := Detected
  else
    GameDirPage.Values[0] := ExpandConstant('{commonpf32}\GOG Galaxy\Games\Earth 2150');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Chosen, Resolved: String;
begin
  Result := True;
  if (GameDirPage <> nil) and (CurPageID = GameDirPage.ID) then
  begin
    Chosen := Trim(GameDirPage.Values[0]);
    Resolved := ResolveGameDir(Chosen);
    if Resolved <> '' then
      GameDirPage.Values[0] := Resolved
    else if Chosen <> '' then
      Result := MsgBox(CustomMessage('GameDirInvalid'), mbConfirmation, MB_YESNO) = IDYES;
  end;
end;

function GetGameDir(Param: String): String;
begin
  Result := '';
  if GameDirPage <> nil then
    Result := ResolveGameDir(Trim(GameDirPage.Values[0]));
end;

function HasGameDir: Boolean;
begin
  Result := GetGameDir('') <> '';
end;

{ The ffmpeg task is offered only when ffmpeg is missing and winget is there to install it. }
function NeedsFfmpeg: Boolean;
var
  Dirs: String;
begin
  Dirs := GetEnv('PATH') + ';' + ExpandConstant('{localappdata}\Microsoft\WinGet\Links');
  Result := (FileSearch('ffmpeg.exe', Dirs) = '') and (FileSearch('winget.exe', GetEnv('PATH')) <> '');
end;
