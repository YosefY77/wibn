Wibn backup before the menu reorganization (2027-01-01)

To go back, copy these files back into D:\WinPlus\WinPlus.App\ (same folders), then
DELETE these new files:
  WinPlus.App\MainWindow.Tabs.cs
  WinPlus.App\FindWindow.cs
  WinPlus.App\Widgets\IslandPage.cs
  WinPlus.App\Taskbar\EdgeTrigger.cs
and build again:
  cd D:\WinPlus; powershell -ExecutionPolicy Bypass -File .\build.ps1
