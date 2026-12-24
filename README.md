# Kea

Kea is a native Windows wrapper for Gmail and Google Calendar. It hosts the real Gmail and Google Calendar websites in WebView2. Google owns mail, calendars, and sign-in. Kea owns the desktop chrome: isolated multi-account profiles, tray behavior, notifications, Markdown compose, and unpacked Chromium extensions.

v1 covers email and calendar only. It does not include Docs, Sheets, Drive, Chat, Meet, or any other Kiwi or Google apps.

## Requirements

- Windows 10 or later
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (Evergreen)

A published `Kea.exe` is self-contained and does not need a separate .NET install. The WebView2 Evergreen Runtime is still required and is not bundled.

To build from source you need the .NET 10 SDK (`net10.0-windows`). This repo pins SDK 10.0.302 via `global.json`. A framework-dependent `dotnet run` also needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Run

```powershell
dotnet run --project src/Kea
```

Or build the solution:

```powershell
dotnet build Kea.sln
```

Publish a self-contained single-file win-x64 build:

```powershell
dotnet publish src/Kea/Kea.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

The shipped artifact is `publish/win-x64/Kea.exe`. User data stays in `%LOCALAPPDATA%\Kea`.

## Install

The normal Windows setup package is `KeaSetup.exe`. Download it from the [GitHub Releases](https://github.com/MortenHoustonLudvigsen/Kea/releases) page for this repository.

The installer is per-user. It copies `Kea.exe` to `%LOCALAPPDATA%\Programs\Kea`, adds a Start menu shortcut, and registers Kea in Apps and Features. Uninstall removes the program files and shortcuts. It leaves `%LOCALAPPDATA%\Kea` in place so accounts, profiles, and extension settings stay on disk.

Kea still needs the WebView2 Evergreen Runtime. The installer does not bundle that runtime. If WebView2 is missing, setup stops and says so.

Build the installer locally after publishing:

```powershell
dotnet publish src/Kea/Kea.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\Kea.iss
```

The compiled setup file is `dist/KeaSetup.exe`. Pushing a `v*` tag runs `.github/workflows/release.yml`, which publishes the same installer and attaches `KeaSetup.exe` to the matching GitHub Release.

## Updates

Kea checks [GitHub Releases](https://github.com/MortenHoustonLudvigsen/Kea/releases) at startup and from **Check for updates** in the left rail or tray menu. If a newer release includes `KeaSetup.exe`, Kea offers to download and start that installer. Installed copies read that feed without a GitHub login, so the repository and its releases need to be public.

On first launch Kea creates a default account and opens Gmail. Use **Mail** and **Calendar** in the left rail to switch between Gmail and Google Calendar for the selected account. Each account uses an isolated WebView2 profile under `%LOCALAPPDATA%\Kea\Profiles\<accountId>`, so cookies and sign-in stay separate. Mail and Calendar for the same account share that profile. Account metadata is stored in `%LOCALAPPDATA%\Kea\accounts.json`.

Sign-in stays on Google’s pages inside WebView2. Kea never sees the password. Kea uses the default WebView2/Edge user agent.

## Desktop behavior

Closing the window hides Kea to the tray. Use the tray menu to open or exit. A second launch restores the existing instance.

Gmail and Google Calendar stay in the account view, along with Google sign-in hops. Other `http(s)` links, including Docs, Drive, Chat, and Meet, open in the default browser.

Kea grants WebView2 notification permission for Gmail and Calendar, then forwards those web notifications as native Windows toasts. Clicking a toast restores Kea and the account that produced it.

## Markdown compose

The supported compose path is the built-in Markdown toggle, because WebView2 has no browser toolbar for extension buttons:

- **Markdown** in the left rail
- Context-menu item on editable compose fields
- Hotkey `Alt+Shift+M`

Write Markdown in the Gmail compose body, then toggle. Kea converts it with Markdig and inlines CSS with PreMailer.Net so Gmail keeps the formatting. Toggle again to restore the original Markdown. Existing `blockquote` reply content is left alone.

## Unpacked extensions

**Extensions** opens the unpacked-extension list. Add a folder that contains `manifest.json`, then enable, disable, or remove it. The folder list is stored in `%LOCALAPPDATA%\Kea\extensions.json`. Enabled extensions load into every account profile.

WebView2 limits:

- No Chrome Web Store installs
- No extension toolbar or side panel
- Content scripts and many context-menu extensions can still run

Markdown Here can be loaded this way, but the built-in toggle remains the supported compose path. Keep each unpacked folder in place after you add it.
