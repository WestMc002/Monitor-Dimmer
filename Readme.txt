MONITOR DIMMER 2
================

English manual. The German manual with the full version history is in
Liesmich.txt; the changes of each version are also in the release notes on
GitHub (github.com/WestMc002/Monitor-Dimmer/releases).

Current version: see the About window (click the version number). From 2.93
only major.minor is shown (e.g. 2.93); the full number with the date is in the
tooltip of the About window and under Properties > Details of the EXE.
Predecessor: Monitor Dimmer 1.3.2017.0120

Monitor Dimmer dims your monitors automatically while a game is running: each
profile holds brightness and contrast values per monitor (via DDC/CI) and a
list of games. When one of these programs is in the foreground, the profile is
applied; when you leave the game, the monitors are undimmed again.

Redevelopment of Monitor Dimmer 1.3 (2017) with extensions.
Data folder: all settings and logs are stored under
%LOCALAPPDATA%\Monitor Dimmer (Configurations with Default.xml, Sicherungen
(backups), Update.ini, Fenster.ini and "Beendete Programme - <configuration>.txt";
TraceLogs; UnhandledExceptions). Open it via the "General" page > Data folder
or Tools > "Open data folder".
Up to version 2.59 these folders were next to the EXE; the first start of a
newer version moves them there once (existing files at the new location are
never overwritten). All paths such as Configurations\... in this manual refer
to the data folder.
The existing configuration (Configurations\Default.xml) is still read. If it
is missing, the program creates a start configuration on the first start
(embedded from Resources\Default.xml).

Requirements: Windows 10/11 (.NET Framework 4.x is always present there).


LANGUAGE
--------
The user interface, menus, messages and notifications are available in German
and English. By default the Windows display language decides (German for
"de", otherwise English). To set it permanently: "General" page > Language in
the window ("Automatic", "Deutsch", "English"). The choice applies after
"Save" and is stored in the configuration
as <Language> ("Auto" for automatic, otherwise the code, e.g. "de" or "en";
older values such as "", "DE" or "EN" are still read). More languages are added when someone
contributes a translation; texts missing there appear in English. The manual opens in the selected language
(Liesmich.txt or Readme.txt).
Messages and results of actions (also "Test now" and the reasons from the
script check) appear in the selected language. The log (text file, written in
German), technical details ("Details") and the profile names from the
configuration stay German. The screenshots on GitHub
show the German interface.


BUILDING
--------
Double-click Erstellen.bat in the main folder. It:
- waits until "Monitor Dimmer.exe" has exited,
- counts the version up automatically: Major.Minor.Year.MonthDay, the minor
  version is the highest existing one (EXE and backup) + 1,
- creates Quellcode\VersionInfo.cs and first compiles all .cs files from
  Quellcode into "Monitor Dimmer.neu.exe"; on an error the previous EXE stays
  unchanged (see Erstellen.log),
- moves the previous EXE to Backup\Monitor Dimmer v<old version> if that
  folder does not exist yet, and puts the new one in its place,
- then backs up the complete project to Backup\Monitor Dimmer v<version>.
The logo (Resources\GS-Logo.png) and the icon are embedded into the EXE.
With the parameter /nopause the script ends without a key press.
Restoring an older version: exit Monitor Dimmer, copy "Monitor Dimmer.exe"
from the desired folder under Backup into the main folder and start it.
The configuration has its own backups (Configurations\Sicherungen).


FIRST START
-----------
1. Start "Monitor Dimmer.exe". For actions such as "Stop service", right-click
   and choose "Run as administrator".
2. Click the tray icon to open the window and check on the "Monitors" page
   which number (handle) belongs to which monitor, and adjust the profiles.
3. In the tray menu, switch on "Start with Windows" (or on the "General" page
   in the window and "Save"; starts with administrator rights).
   This creates a task "Monitor Dimmer" in the Task Scheduler (starts 15 s
   after sign-in, with administrator rights, without a UAC prompt). This only
   works if "Monitor Dimmer.exe" is in a protected folder, e.g.
   "C:\Program Files\Monitor Dimmer" (see "Administrator rights").


FEATURES
--------
- Schedule ("Schedule" page): during a period, e.g. 20:00 to 07:00, the
  monitors get the values of a profile instead of "undimmed" while idle. This
  applies while automatic mode is active and no game is running; the
  profile's actions do not run. "Disabled (undimmed)" in the menu cancels the
  schedule. In the configuration:
  <Schedule Enabled="true" Profile="..." From="20:00" To="07:00" />
- Smooth transition: the brightness changes in several steps instead of
  jumping. Can be switched off on the "General" page > Smooth transition
  (<SmoothTransition> in the configuration), e.g. if a monitor flickers or
  reacts slowly.
- Fixed monitor numbers: the handle number belongs to the monitor (model and
  connector), not to the order in which Windows lists the monitors. If a
  monitor is missing or Windows counts differently after a driver update, the
  others keep their numbers and still get the right values. The assignment is
  stored in Configurations\Monitore.ini; if the file is deleted, the program
  recreates it in the current order on the next start.
- If a monitor does not accept the values (DDC/CI off?), a notification
  appears in the notification area - once, until the monitor responds again.
- Game list: search box above the list (game name or path).
- One window for everything: Monitors, Game list, Actions, Schedule,
  Shortcuts and General are pages with navigation on the left. A click or
  double-click on the tray icon or "Settings …" in the tray menu opens the
  window (first with the game list, later with the page shown last). The
  About window stays a small window (click the version number).
  "General" page (cards General, Startup and background, Dimming, Display,
  Window, Updates, Backup and restore): Language, Start with Windows,
  Smooth transition, Row height of the lists, Restore default size, Check
  automatically, Update automatically, open backups and data folder. Switches only apply after
  "Save"; "Start with Windows" is only changed if it was switched on the page
  (the tray menu switches it immediately).
  The window starts centered on the screen where it was last (otherwise on
  the screen with the mouse pointer) and remembers its size and whether it
  was maximized (in Configurations\Fenster.ini, only on this PC).
  Lists: actions and shortcuts can be dragged to a new position with the
  mouse (like the arrow buttons, applies after "Save"); for shortcuts a click
  on the column header sorts the list (again: reverse). The row height
  (Very compact, Compact, Normal, Large) is also stored in Fenster.ini;
  "Very compact" shows long game lists without much scrolling.
  The navigation can be expanded and collapsed with ☰ and pinned with the
  pin (stored in Configurations\Fenster.ini). When not pinned, it also
  expands when the mouse rests on it briefly. At the bottom of the
  navigation, "Tools" opens a menu (About, Manual, Log, Backups,
  Configuration, program and data folder); "Exit" ends the program
  completely.
  "Save" and "Cancel" appear once at the bottom of the window and apply to
  all pages: switching pages discards nothing, the changes of all pages are
  collected and saved together. The status line to the left of the buttons
  shows the result: success messages disappear after 5 seconds, warnings and
  errors stay. Closing the window with unsaved changes or
  exiting the program asks first ("Discard the changes?"). After closing the
  window, the program keeps running in the notification area.
- Tray menu:
  * Same layout as in all programs of the author: name, version and status
    at the top (green = automatic mode, grey = fixed profile or paused,
    orange = actions with administrator rights not confirmed; "v2.93 → 2.94"
    when there is a new version), then "Settings …" (opens the window), mode
    and game, "Start with Windows" (the menu stays open when switching), at
    the bottom "Install update …" (only with a new version), "About Monitor
    Dimmer" and "Exit"
  * Modern menu in Windows 11 style (rounded corners, icons, status at the
    top, follows the light/dark Windows theme, shows the shortcuts)
  * Automatic mode or enforce a fixed profile (as before)
  * "Add <game>.exe to the game list": adds the last active program to a
    profile without editing the XML by hand
  * "Monitors" page: graphical overview (arrangement, brightness, contrast,
    values per profile). While the window is open, each monitor shows its
    handle number in large digits.
  * "Game list" page: all games per profile with icon and status
    (found/missing), add, remove, remove all missing, move to another
    profile, open folder; changes only take effect with "Save", "Cancel"
    discards them
  * "Find new / missing...": searches C:\Spiele including subfolders (also
    steamapps\common) in one pass:
    - missing programs are searched by file name (new path),
    - game folders without an entry are suggested as new games, with the
      likely main exe (installers, redistributables, anti-cheat etc. are
      sorted out, other exe files can be chosen from a drop-down list).
    The result appears in the main window; "Apply" or "Cancel" (or Esc)
    returns to the game list.
    New games are added to the currently selected profile. "Don't suggest
    again" remembers the folder in Default.xml under <IgnoredGameFolders>.
    Further search folders optionally in Default.xml:
      <GameSearchFolders>
        <Folder>C:\Spiele</Folder>
        <Folder>D:\Games</Folder>
      </GameSearchFolders>
  * The list is always saved sorted alphabetically, without duplicates and
    with uniform indentation. A backup is created first (see below).
  * Edit/reload configuration, open log
  * A click on the icon opens the window; pause on/off via the menu or a
    shortcut
- Dark theme: the menu and all windows follow Windows automatically
  (Settings > Personalization > Colors). The menu follows the Windows mode,
  the windows follow the app mode. Applies from the next time a window opens.
- Versioned backups of the configuration: before every save from the
  program, at start and after every manual change, the state of Default.xml
  is copied to Configurations\Sicherungen, e.g.
  Default_2026-10-29_153012.xml. Identical states are not backed up twice,
  the newest 50 are kept. Open via the "General" page > Backups or Tools >
  "Open backups". To restore:
  copy the file to Configurations and rename it to Default.xml (it is
  reloaded automatically). An old Default.xml.bak is moved there once.
  Saving goes through a temporary file, so Default.xml is never half written.
- Colors like Windows 11: neutral greys (background #F3F3F3 or #202020, cards
  white or #2B2B2B), text, status colors green/red and corner radii (buttons
  4, cards 8 pixels) follow the Windows 11 guidelines.
- Accent color: the blue main button, the version number, the notification
  bar and the link in the footer use the Windows accent color (Settings >
  Personalization > Colors), in the same shades as Windows 11. With very light
  accent colors the button text becomes dark. Applies from the next time a
  window opens. Fixed blue instead of the accent color:
    <UseWindowsAccentColor>false</UseWindowsAccentColor>
- Wildcards in ProcessExecutableFilePath: * and ?
  e.g. C:\Spiele\Battlefield*\bf*.exe
  A file name only (e.g. bf6.exe) applies to any folder.
- Shortcuts: in the window on the "Shortcuts" page show, add, change and
  remove (just press the combination). They are stored in
  Configurations\Default.xml in the <Hotkeys> section and can also be changed
  there by hand. Changes apply immediately.
    <Hotkeys>
      <Hotkey Keys="Ctrl+Alt+F9"  Action="TogglePause" />
      <Hotkey Keys="Ctrl+Alt+F10" Action="AddForegroundProcess" Profile="Dimmed" />
      <Hotkey Keys="Ctrl+Alt+F11" Action="Reapply" />
    </Hotkeys>
  Keys: Ctrl, Alt, Shift, Win + one key (A-Z, 0-9, F1-F24, NumPad0-9, Pause,
  Insert, Home, End, PageUp, PageDown ...).
  Actions (name in the window / name in the XML):
    Toggle: disabled <-> automatic          TogglePause
    Toggle: profile <-> automatic           EnforceProfile (Profile="...")
    Enforce profile                         SetProfile (Profile="...")
    Switch to automatic                     Automatic
    Add active game to the list             AddForegroundProcess (Profile="...")
    Reapply profile                         Reapply
    Show monitors                           ShowMonitors
    Open game list                          ShowGameList
  In the "Shortcuts" window, the "?" or the mouse pointer over an entry
  explains exactly what each action does.
  If a combination is already used by another program, a notification
  appears and the entry is written to the log.
- Actions ("Actions" page in the window): what happens when a profile is
  activated and deactivated is put together in the window instead of in .bat
  scripts. Building blocks: stop/start program, stop/start service (waits at
  most 60 s), choose power plan, default audio device (without NirCmd),
  run/enable/disable task, wait, run command. Values can be chosen from lists
  (running programs, services, power plans, playback devices, your own
  tasks). "Test now" runs a list right away.
  "Restart stopped ones" (for "On deactivation"): restarts exactly the
  programs and services that were stopped "On activation" of this profile -
  only what was running before, with the original start parameters (e.g.
  --minimized). Until then, the list is kept in Configurations\
  "Beendete Programme - <configuration>.txt" and thus also survives a
  restart; entries older than 7 days are discarded, start parameters are
  stored encrypted (readable only for this user account) and not in the log.
  Store apps (e.g. Phone Link) are started by Windows itself.
  Programs are always started without administrator rights (as from the
  Start menu), even if Monitor Dimmer runs with administrator rights: then
  the Windows shell (Explorer) starts them, but only if it runs without
  administrator rights and in your own user account - otherwise an error
  message appears and the program does not start.
  Check: actions with an error are shown in red in the list (exe file
  missing, task or power plan does not exist), notices in yellow (service not
  present - will be skipped, audio device not connected right now). Programs
  on the network or behind a link (e.g. OneDrive) are shown in gray with
  "not checked". The mouse pointer over the entry shows the reason, the count
  is shown at the top.
  "Copy to" (also via right-click in the list): copy the selected action or
  the whole list to another profile or to all other profiles, always into
  the same list (activation or deactivation). Identical actions that already
  exist are not added twice.
  "Import scripts" converts the previous .bat scripts of all profiles into
  actions once; when saving, the <EventHandlers> entries are removed (the
  .bat files themselves are kept). As long as old scripts are still in use,
  an <EventHandler> can set the attribute SuccessExitCodes="0" (several
  separated by commas, e.g. "0,3010") to define which exit codes count as
  success. Any other exit code then counts as a failure; when resetting after
  exit, the step is repeated at the next start. Without the attribute every
  exit code counts as success, as before.
  Stored in Default.xml:
    <Actions>
      <OnApplied>
        <Action Type="PowerPlan" Value="8c5e7fda-..." />
        <Action Type="KillProcess" Value="gsyncit.exe" />
      </OnApplied>
      <OnUnapplied>
        <Action Type="StartProgram" Value="C:\...\gsyncit.exe" />
        <Action Type="AudioDevice" Value="Realtek Digital Output" />
      </OnUnapplied>
    </Actions>
  Stop program: first normally (like closing the window); if it does not
  respond after 5 s, it is terminated. Only programs of your own session and
  user account are stopped; if the action contains a full path (the
  drop-down list and "Browse" enter it), only the program with exactly this
  path. If it contains only a name (older actions, e.g. gsyncit.exe), all
  programs of that name in your own session - if they run from different
  folders, the action is skipped (the log says to choose the full path).
  Services that do not exist are skipped silently. Audio device waits up to
  60 s until the device is there (e.g. a VR headset being switched on). Power
  plan also understands SCHEME_MIN (high performance), SCHEME_BALANCED and
  SCHEME_MAX.
  Every action is written to the log with its result; a failed action does
  not stop the others.
- Game left but not ended (Alt+Tab, windowed mode, minimized): the monitors
  are undimmed, but the scripts (start programs, switch audio ...) only run
  when the game has really ended. Going back into the game only dims again,
  without running the scripts again. Meanwhile the tray tooltip shows
  "(game still running)". Switching manually (menu, shortcut) runs the
  scripts immediately. Old behavior (scripts on every switch) in Default.xml:
    <UndimScriptsOnGameExit>false</UndimScriptsOnGameExit>
- Delay when undimming (<UndimDelaySeconds>, default 3 s): a short Alt+Tab
  or an overlay does not trigger the scripts right away.
- The profile is applied again automatically when a monitor is switched on,
  the resolution changes or the PC wakes from standby.
- Scripts run one after another, never at the same time (waiting time at
  most 2 minutes).
- Changes to Default.xml are applied automatically. If the file is invalid,
  the previous settings stay active.
- If Default.xml cannot be read at start (damaged, a different file or from a
  newer version), a message shows the path and the reason: "Start over"
  creates a new configuration (the old one is kept next to it as
  Default-alt-<date>.xml), "Continue without saving" runs with the initial
  configuration until the next start and does not change the file, "Exit" does
  not start.
- On exit, sign-out and after crashes the monitors are undimmed.
- The log is moved to Default.old.log at 5 MB.
- Footer in all windows with the GS logo (Resources\GS-Logo.png), name and
  website; a click opens www.westmc002.de.
- About window: click the blue version number at the top of a page or tray
  menu > "About Monitor Dimmer". Shows logo, version, developer,
  build date, color scheme and program folder, plus buttons for the manual
  (Liesmich.txt or Readme.txt) and the configuration backups.
- Own icon (Resources\MonitorDimmer.ico). A different tray icon (.ico in
  Resources) can be chosen via <CustomTrayIconFilePath>.
- Updates: shortly after every start, Monitor Dimmer silently checks whether
  GitHub has a newer version (github.com/WestMc002/Monitor-Dimmer); while the
  program is running, it checks again at most every 20 hours. Only the query
  is transmitted.
  If there is one, a notification appears once (clicking it starts the
  update), the tray menu shows "Install update ..." in bold at the bottom
  above "About", its header shows "v2.93 → 2.94", and
  the window shows a notification bar with "Update now", "Release page" and
  "Later".
  Installing: the program downloads the ZIP file, exits (the monitors are
  undimmed), replaces "Monitor Dimmer.exe", Liesmich.txt and Readme.txt and
  restarts. Configuration, game list and logs are kept. Readme.txt only
  arrives on the PC with the next update after 2.92, because the update
  script comes from the previous version. Without write access to the
  program folder, Windows asks for administrator rights.
  Only an update whose manifest is signed with the publisher's key is
  installed (Monitor-Dimmer-<version>.manifest in the release); the checksum
  of the ZIP comes only from this manifest. If Monitor Dimmer runs with
  administrator rights (autostart), the update works in a protected folder
  under %ProgramData% and starts Monitor Dimmer with administrator rights
  again afterwards. If an update is aborted, "Update now" first restores the
  previous version.
  The project folder (with Erstellen.bat) is not updated automatically; the
  release page opens there instead.
  About window > Updates: status with the date of the last check, button
  "Check now" ("Update" when there is a new version). If "Check
  automatically" is off, it shows "Automatic check off" (date of the last
  check in the tooltip). If a check is not possible, a short message is
  shown there; a click on "Details" shows the exact text.
  The switches "Check automatically" and "Update automatically" are on the
  "General" page > Updates from 2.93 (stored in Configurations\Update.ini,
  only on this PC).
- Update automatically (default: off, only together with "Check
  automatically"): if the automatic check finds a new version, it is
  installed without asking. Monitor Dimmer waits until there is nothing to
  do - no game running, monitors not dimmed, no unsaved changes and no dialog
  open - and otherwise tries again every 5 minutes. Afterwards it restarts by
  itself, in the notification area if the window was closed before. If the
  program is under "Program Files", Windows asks for administrator rights on
  every update.
- From the moment an update is confirmed (manually or automatically),
  Monitor Dimmer no longer starts new actions or scripts; a profile change
  then only sets the monitors, its actions are deferred. Running actions and
  scripts are awaited for up to 2 minutes and checked again right before the
  update. If they are still running, the update is postponed (automatically:
  new attempt after 5 minutes), and the deferred actions run afterwards.


ADMINISTRATOR RIGHTS
--------------------
Monitor Dimmer starts via the autostart task with administrator rights so
that actions such as "Stop service" run without prompting. The configuration,
however, is under %LOCALAPPDATA% and can be changed by any program. Therefore:
- Actions that are allowed to do more with administrator rights (stop
  program, stop/start service, restart stopped ones, run/enable/disable task,
  run command) and old .bat scripts only run with administrator rights once
  they are confirmed: when saving under "Actions", Monitor Dimmer stores a
  check value under HKLM\SOFTWARE\Monitor Dimmer (writable only with
  administrator rights; without them Windows asks once). Before that, a
  prompt shows all affected actions and old scripts in full (long lists in
  parts of 12, default "No"); exactly the state shown is confirmed. If a
  called file changes during the prompt, Monitor Dimmer asks again. Once
  confirmed, actions stay subject to confirmation even if they are later
  saved without administrator rights (Windows then asks for administrator
  rights when saving). If the configuration was changed outside Monitor
  Dimmer since then, these actions are skipped and a notification appears;
  it names what changed (the action settings or a called file; for this,
  Monitor Dimmer also stores shortened partial check values, no contents,
  from the first confirmation with 2.102). Clicking it opens "Actions" to
  check and save.
  The check value also covers the content of the files an action calls. If
  such a file cannot be read (e.g. locked, currently open for writing in
  another program or no access) or is too large for the check, nothing is
  confirmed: saving names the file, and the actions do not run with
  administrator rights.
- With administrator rights, commands and scripts only run from protected
  folders (owner and write access only for administrators, SYSTEM or
  TrustedInstaller), e.g. Windows or "Program Files". This applies to every
  file a command names. With administrator rights, PowerShell only runs with
  -NoProfile, "Run command" and old .bat scripts always run without the
  AutoRun of cmd.exe (cmd /d); another command prompt within the command also
  needs /d with administrator rights, and "start" with a .bat file is then
  not allowed.
  Monitor Dimmer does not read files on the network or behind a link (e.g.
  OneDrive) by itself; with administrator rights they count as not
  protected, and the action does not run.
  Scripts (.bat, .cmd, .ps1) that such an action calls are checked first:
  every start of PowerShell needs -NoProfile before the script argument
  (-Command, -File ...), every start of cmd needs /d before /c - at each
  call (directly, with & or a path, after if, after "for ... do" or with
  Start-Process, there only in -ArgumentList).
  "for /f ... in ('...')" (with usebackq also "in (`...`)") never runs with
  administrator rights: cmd starts the command in it internally without /d,
  i.e. with AutoRun. Files and strings in the in part are allowed - so write
  the output to a file first and read it with "for /f ... in (file)".
  FORFILES needs /C; the command after it is checked like a separate line
  (i.e. /C "cmd /d /c ..."), characters as 0xHH codes in it count as not
  checkable. .bat/.cmd are checked line by line (lines ending with ^
  together), .ps1 as a whole with the PowerShell parser of Windows, i.e. also
  calls across several lines. Mere mentions (Get-Process powershell,
  Write-Host "...", throw) do not count. If, however, a shell name is in a
  variable, in a call the check cannot classify reliably (e.g.
  Invoke-Expression, [Diagnostics.Process]::Start) or the content of a shell
  command, or if start options are only computed at run time, the action
  does not run with administrator rights; the message names the script and
  line. What a program (.exe) or a file loaded later starts internally cannot
  be checked this way - please only call such programs and scripts from
  protected folders and always use -NoProfile for your own PowerShell calls.
- Command texts and arguments of actions are not written to the log (only
  action type and target).
- With administrator rights, "Restart stopped ones" only starts services
  named by a confirmed "Stop service" action of the profile.
- Monitor Dimmer always opens programs and web pages without administrator
  rights, and also folders, the manual, the log and the configuration. If
  that is not possible, nothing is opened and the reason is shown.
- The autostart task only starts "Monitor Dimmer.exe" from a protected
  folder, e.g. "C:\Program Files\Monitor Dimmer". If it is somewhere else, a
  notification appears at start.
"Test now" under "Actions" runs the list without a check value (started by
hand). With administrator rights, it asks for each action that can use
administrator rights individually; the other checks (protected folders,
PowerShell, services for "Restart stopped ones") also apply in the test.


NOTE ON THE SCRIPTS
-------------------
OnAfterDimmingProfileApplied(VR).bat waits in a loop until the TeamViewer
service has stopped. Without administrator rights "net stop" fails and the
loop never ends. Monitor Dimmer then waits at most 2 minutes and continues,
but the hanging cmd.exe stays in the background. Therefore start the program
with administrator rights (the autostart task does this).
