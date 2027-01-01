<p align="center"><img src="assets/Into.png" width="96" height="96" alt="Into"></p>

# Into Translate

*Any language. One selection.*

Select a word or passage in a Windows app to translate it with your own OpenAI API key. Save an English word to your Eudic study list directly from the floating toolbar. Eudic handles synchronization across devices.

[使用说明](使用说明.md) · [Language settings](界面预览/翻译语言.png) · [Light theme](界面预览/设置-浅色.png) · [Dark theme](界面预览/设置-深色.png)

![Floating toolbar](界面预览/划词工具栏.png)

![Offline translation preview](离线预览.png)

## Get started

From a source checkout, run `.\src\Build.ps1` in PowerShell at the repository root to build `Into.exe`. The program stores credentials in your Windows user profile. Keep personal keys and authorization details out of source files.

1. Launch `Into.exe` on Windows x64 with .NET Framework 4.8 or later. The executable includes the icon and all UI resources.
2. Use **预览浮窗** to try the toolbar offline. Preview mode makes no network requests.
3. Choose the translation direction, enter your own credentials for the services you want, and save. Translation is manual by default. Enabling automatic translation sends selections to OpenAI and may incur API charges.
4. Select text, then click the translate button or press **Ctrl + Alt + T**. Press **Ctrl + Alt + Q** to open the toolbar for text you have copied. Press **Esc** to dismiss the popup.

The interface is in Simplified Chinese. Screenshots use sample settings. Launching Into a second time opens settings. To close the app completely, choose **退出 Into** from the tray menu.

## Build locally

The project directory is `into-translate`. The build uses the C# compiler included with the Windows .NET Framework. Close any running copy of Into before replacing its executable.

```powershell
.\src\Build.ps1
.\src\Build.ps1 -Test
.\src\Build.ps1 -RebuildIcon
```

The test suite uses disposable profiles and mock network responses. The icon exporter builds `assets/Into.ico` and `assets/Into.png` from the vector paths in `assets/Into.svg`. The exporter supports the SVG subset used by this icon.

Settings and pending bookmarks stay in the current Windows user's encrypted profile, outside this directory. During an upgrade, exit the previous client first. Into checks the old profile locally before moving it. An existing Into profile always takes precedence.
