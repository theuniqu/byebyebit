; ByeByeBit — установщик (Inno Setup 6).
; Сборка:  ISCC.exe installer\ByeByeBit.iss   (или build.ps1 — он соберёт и exe, и установщик)
; Результат: dist\ByeByeBit_Setup_<версия>.exe

#define AppName "ByeByeBit"
#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#define AppExe "ByeByeBit.exe"

[Setup]
AppId={{6B1E4C2A-8F3D-4E57-9B0A-2C7D5E1F9A34}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppComments=Удаление программ, игр и лаунчеров под чистую — с защитой сохранений
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=..\Assets\byebyebit.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir=..\dist
OutputBaseFilename=ByeByeBit_Setup_{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
; Тёмный стильный мастер в цветах приложения
WizardStyle=modern dark hidebevels
WizardBackColor=#111216
WizardSizePercent=110
WizardImageFile=images\side_0.bmp,images\side_1.bmp,images\side_2.bmp,images\side_3.bmp,images\side_4.bmp,images\side_5.bmp,images\side_6.bmp
WizardSmallImageFile=images\small_0.bmp,images\small_1.bmp,images\small_2.bmp,images\small_3.bmp,images\small_4.bmp,images\small_5.bmp,images\small_6.bmp
WizardImageStretch=yes
DisableWelcomePage=no
; ByeByeBit закрывается в PrepareToInstall (см. [Code]) — Restart Manager для WPF-окна ненадёжен
CloseApplications=no
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
russian.WelcomeLabel1=Привет! Это ByeByeBit
russian.WelcomeLabel2=Сношу программы, игры и лаунчеры под чистую: штатный деинсталлятор, потом поиск хвостов в AppData, кэше, реестре и ярлыках.%n%nСохранения игр по умолчанию не трогаю, а перед удалением всегда показываю список с галочками.
russian.ClickNext=Нажми «Далее», чтобы установить {#AppName} {#AppVersion}, или «Отмена», чтобы выйти.
russian.FinishedHeadingLabel=Готово, ByeByeBit на месте
russian.FinishedLabelNoIcons=ByeByeBit установлен. Можно провожать лишние программы.
russian.FinishedLabel=ByeByeBit установлен. Запускай с ярлыка — для первого раза советую «Тестовый прогон».

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на Рабочем столе"; GroupDescription: "Ярлыки:"

[Files]
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
; библиотеки отрисовки Avalonia/Skia (NativeAOT не встраивает нативные DLL в exe)
Source: "..\publish\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Запустить {#AppName}"; Flags: nowait postinstall skipifsilent shellexec
; после тихого автообновления — сразу снова запустить программу
Filename: "{app}\{#AppExe}"; Flags: nowait shellexec; Check: WizardSilent

[Code]
// Перед копированием файлов закрываем все запущенные копии ByeByeBit:
// при автообновлении старая версия уже выходит сама, а лишние окна завершаем принудительно.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Sleep(1500);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(700);
  Result := '';
end;

function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := True;
end;
