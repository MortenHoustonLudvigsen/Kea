# Kea

Kea is a native Windows wrapper for Gmail and Google Calendar. It hosts the real Gmail and Google Calendar websites in WebView2. Google owns mail, calendars, and sign-in. Kea owns the desktop chrome: isolated multi-account profiles, tray behavior, notifications, Markdown compose, and unpacked Chromium extensions.

v1 covers email and calendar only. It does not include Docs, Sheets, Drive, Chat, Meet, or any other Kiwi or Google apps.

## Requirements

- Windows 10 or later
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (Evergreen)

A published `Kea.exe` is self-contained and does not need a separate .NET install. The WebView2 Evergreen Runtime is still required. Setup installs it from Microsoft when it is missing. The runtime is not bundled in `KeaSetup.exe`.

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

## Command-line install

`Kea.exe` is a self-contained app. This path does not use an installer. The WebView2 Evergreen Runtime must already be installed. User data goes in `%LOCALAPPDATA%\Kea`.

In PowerShell:

```powershell
$dir = Join-Path $env:LOCALAPPDATA 'Programs\Kea'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$exe = Join-Path $dir 'Kea.exe'
Invoke-WebRequest -Uri 'https://github.com/MortenHoustonLudvigsen/Kea/releases/download/v1.0.3/Kea.exe' -OutFile $exe
Start-Process $exe
```

That downloads `Kea.exe` into `%LOCALAPPDATA%\Programs\Kea` and starts it.

## Install

Download `Kea.exe` from the [GitHub Releases](https://github.com/MortenHoustonLudvigsen/Kea/releases) page for this repository. An optional Windows setup package, `KeaSetup.exe`, is still built locally.

The installer is per-user. It copies `Kea.exe` to `%LOCALAPPDATA%\Programs\Kea`, adds a Start menu shortcut, and registers Kea in Apps and Features. Uninstall removes the program files and shortcuts. It leaves `%LOCALAPPDATA%\Kea` in place so accounts, profiles, and extension settings stay on disk.

Kea still needs the WebView2 Evergreen Runtime. The installer does not bundle that runtime. Setup checks the Microsoft Edge Update registry keys for an installed Evergreen Runtime. If the runtime is already present, setup leaves it in place. If it is missing, setup downloads and runs Microsoft's official Evergreen bootstrapper, then continues only if the runtime is present. If the download or install fails, setup stops with a message.

Build the installer locally after publishing:

```powershell
dotnet publish src/Kea/Kea.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\Kea.iss
```

The compiled setup file is `dist/KeaSetup.exe`. Pushing a `v*` tag runs `.github/workflows/release.yml`, which publishes the same installer and attaches `KeaSetup.exe` to the matching GitHub Release.

## Updates

Kea checks [GitHub Releases](https://github.com/MortenHoustonLudvigsen/Kea/releases) at startup and from **Check for updates** in Settings or the tray menu. If a newer release includes `Kea.exe`, Kea offers to download and install it. Installing downloads the new `Kea.exe`, closes Kea, replaces the running program file, and starts the new one. User data stays in `%LOCALAPPDATA%\Kea`. If you decline the offer, Kea leaves the current program in place. Installed copies read that feed without a GitHub login, so the repository and its releases need to be public.

On first launch Kea creates a default account and opens Gmail. The colored 48px header is the window title bar: drag it to move the window, and use minimize, maximize, and close on the right. Unmaximized windows have rounded corners and no extra white border. Maximized windows stay square. Use **Mail** and **Calendar** in the header to switch between Gmail and Google Calendar for the selected account. Account avatars, add account, and Settings sit on the right side of the header. Each avatar shows the first letter of that account email. The header uses the selected account color. After sign-in, Kea reads the email address from Gmail or Calendar and uses that address as the account name. Settings has a left nav and a right pane: accounts listed by email, an account color picker, Markdown, remove account, extensions, check for updates, and the Kea version. Gmail and Calendar keep the appearance Google draws. Each account uses an isolated WebView2 profile under `%LOCALAPPDATA%\Kea\Profiles\<accountId>`, so cookies and sign-in stay separate. Mail and Calendar for the same account share that profile. Account metadata is stored in `%LOCALAPPDATA%\Kea\accounts.json`.

Sign-in stays on Google’s pages inside WebView2. Kea never sees the password. Kea uses the default WebView2/Edge user agent.

## Desktop behavior

Closing the window hides Kea to the tray. Use the tray menu to open or exit. A second launch restores the existing instance.

Gmail and Google Calendar stay in the account view, along with Google sign-in hops. A link that opens a new tab and stays on Gmail, Calendar, or Google sign-in opens a new Kea window on the same account profile. Other `http(s)` links, including Docs, Drive, Chat, and Meet, open in the default browser.

Kea grants WebView2 notification permission for Gmail and Calendar, then forwards those web notifications as native Windows toasts. Clicking a toast restores Kea and the account that produced it.

## Markdown compose

The supported compose path is the built-in Markdown toggle, because WebView2 has no browser toolbar for extension buttons:

- **Toggle Markdown** in Settings
- Context-menu item on editable compose fields
- Hotkey `Alt+Shift+M`

Write Markdown in the Gmail compose body, then toggle. Kea converts it with Markdig and inlines CSS with PreMailer.Net so Gmail keeps the formatting. Toggle again to restore the original Markdown. Existing `blockquote` reply content is left alone.

## Unpacked extensions

**Settings**, then **Manage extensions**, opens the unpacked-extension list. Add a folder that contains `manifest.json`, then enable, disable, or remove it. The folder list is stored in `%LOCALAPPDATA%\Kea\extensions.json`. Enabled extensions load into every account profile.

WebView2 limits:

- No Chrome Web Store installs
- No extension toolbar or side panel
- Content scripts and many context-menu extensions can still run

Markdown Here can be loaded this way, but the built-in toggle remains the supported compose path. Keep each unpacked folder in place after you add it.
