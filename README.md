# Kea

Kea is a native Windows wrapper for Gmail and Google Calendar. It hosts the real Gmail and Google Calendar websites in WebView2. Google owns mail, calendars, and sign-in. Kea owns the desktop chrome: isolated multi-account profiles, tray behavior, notifications, Markdown compose, and Chromium extensions.

v1 covers email and calendar only. It does not include Docs, Sheets, Drive, Chat, Meet, or any other Kiwi or Google apps.

## Accounts

Use **Add account** in the header or in **Settings** to add a Gmail account or a website. A website is identified by its URL. Enter an HTTP or HTTPS address, or a domain such as `example.com`, which Kea opens over HTTPS. Selecting the website's avatar opens that website inside Kea, in its own browser profile. When a website account is selected, Home, Back, Forward, and Reload icons appear in the header to the right of the Kea icon. Home opens that website's saved address. Back, Forward, and Reload act on that website. Back and Forward stay disabled when they cannot be used. These icons are hidden for Gmail accounts.

Kea fetches each website's favicon and caches it for the website avatar in the header and in Settings. If the website has no available favicon, the avatar shows the first letter of its domain. For a website account, the color picker changes the Kea header and the fallback initial. Gmail accounts keep their Gmail avatars.

In **Settings**, use the up and down arrows beside an account to reorder Gmail and website accounts. Kea saves the order and uses it for the header avatars. Existing saved accounts continue to open as Gmail accounts.

## Requirements

- Windows 10 or later
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (Evergreen)

A published `Kea.exe` is self-contained and does not need a separate .NET install. The WebView2 Evergreen Runtime is still required.

To build from source you need the .NET 10 SDK (`net10.0-windows`). This repo pins SDK 10.0.302 via `global.json`. A framework-dependent `dotnet run` also needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Run

```powershell
dotnet run --project src/Kea
```

A debug build can run beside the installed Kea. It uses its own instance lock and stores its data in `%LOCALAPPDATA%\Kea-Debug`.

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
Invoke-WebRequest -Uri 'https://github.com/MortenHoustonLudvigsen/Kea/releases/latest/download/Kea.exe' -OutFile $exe
Start-Process $exe
```

That downloads `Kea.exe` into `%LOCALAPPDATA%\Programs\Kea` and starts it.

## Install

Download `Kea.exe` from the [GitHub Releases](https://github.com/MortenHoustonLudvigsen/Kea/releases) page for this repository. Each release includes only `Kea.exe`.

Kea still needs the WebView2 Evergreen Runtime. If it is missing, install it from Microsoft before starting Kea.

Each push to `master` runs `.github/workflows/release.yml`. That workflow builds the self-contained win-x64 `Kea.exe`, gives it a new version, and publishes a GitHub Release with that file.

## Updates

Kea checks [GitHub Releases](https://github.com/MortenHoustonLudvigsen/Kea/releases) in the background when it starts, once an hour after that, and from **Check for updates** in Settings or the tray menu. If a newer release includes `Kea.exe`, Kea downloads that file in the background. Only after the download finishes does Kea offer to install it. The offer is the clickable footer text `Kea <version> is ready to install.` Clicking that offer installs the update. Kea does not ask in a dialog whether to update. The footer appears only while Kea has a status or message, including checking, downloading, ready to install, installing, up to date, update errors, and other Kea messages. It uses the same colored chrome as the Kea header, so it stays distinct from the Gmail page, and the message is centered on one line, clipped with an ellipsis if the footer is too narrow. Kea keeps one downloaded update. If you leave the offer unused, that file stays and Kea offers it again the next time Kea starts. A newer release replaces the old download. The downloaded file is deleted after a successful install. Installing closes Kea, replaces the running program file, and starts the new one. User data stays in `%LOCALAPPDATA%\Kea`. Leaving the offer unused leaves the current program in place. Installed copies read that feed without a GitHub login, so the repository and its releases need to be public.

On first launch Kea creates a default account and opens Gmail. The colored 48px header is the window title bar: drag it to move the window, and use minimize, maximize, and close on the right. The Kea icon sits on the left of the header and is the same mark as the application icon. Double-clicking that icon closes the window. Website Home, Back, Forward, and Reload icons sit immediately to the right of that Kea icon while a website account is selected. Unmaximized windows have rounded corners and no extra white border, and every edge and corner can be dragged to resize, including a few pixels just outside the frame. Maximized windows fit the work area, stay square, and have no extra border. A Fancy Zones snap uses square corners and no extra border. Kea opens on Gmail. Open Google Calendar from the Gmail calendar column with **Åbn på en ny fane**, which opens Calendar in a new Kea window. Account avatars, add account, and Settings sit on the right side of the header. Each avatar uses the round picture Gmail shows for that account, including the letter image Gmail creates when the account has no photo. Until that picture is available, the avatar shows the first letter of the account email. The tooltip stays the full email address. The add account button is a 28px dashed circle with a centered plus and a transparent background, spaced like the letter avatars. The header uses the selected account color. After sign-in, Kea reads the email address from Gmail or Calendar and uses that address as the account name. Settings has a left nav and a right pane: accounts listed by email, an account color picker, Markdown, remove account, Plugins & Extensions, check for updates, and the Kea version. Gmail and Calendar keep the appearance Google draws, except for the Reverse conversation option in Plugins & Extensions. Each account uses an isolated WebView2 profile under `%LOCALAPPDATA%\Kea\Profiles\<accountId>`, so cookies and sign-in stay separate. Mail and Calendar for the same account share that profile. After the selected account’s Gmail is open, Kea loads the other accounts in the background and keeps them loaded, so switching accounts does not wait for a new Gmail start. Each loaded account keeps its own WebView2 processes. Account metadata is stored in `%LOCALAPPDATA%\Kea\accounts.json`.

Sign-in stays on Google’s pages inside WebView2. Kea never sees the password. Kea uses the default WebView2/Edge user agent.

## Desktop behavior

Closing the window hides Kea to the tray. Use the tray menu to open or exit. A second launch restores the existing instance.

Kea remembers the window size, position, and maximized state, and it remembers one zoom level for every account. The tray icon and taskbar show the unread Gmail count. Installed copies start with Windows unless that option is turned off in Settings, and they add a Start menu shortcut. Settings, then General, has **Set Kea as default email app**. That opens the Windows Default apps page for Kea. Windows still requires you to choose Kea there. After Kea is the default, a `mailto:` link opens a Gmail compose on the selected account, including when Kea is already running. `webcal:` links and `.ics` files open Google Calendar. Zoom, window placement, the startup choice, and Reverse conversation are stored in `%LOCALAPPDATA%\Kea\settings.json`.

Gmail stays in the main account view, along with Google sign-in hops. Calendar from the Gmail calendar column opens in a new Kea window. A link that opens a new tab and stays on Gmail, Calendar, or Google sign-in opens a new Kea window on the same account profile. A Microsoft Teams meeting link opens in the Teams app when Teams is installed. If Teams is not installed, that meeting link opens in the default browser. Other `http(s)` links, including Docs, Drive, Chat, and Meet, open in the default browser.

Download links, including Gmail attachments, stay in Kea. Kea asks where to save the file, starting in the Downloads folder, and shows a Windows notification when the download finishes. Clicking that notification opens the saved file in File Explorer.

Kea grants WebView2 notification permission for Gmail and Calendar, then forwards those web notifications as native Windows toasts. Clicking a toast restores Kea and the account that produced it. A Calendar toast opens Calendar in a new Kea window.

## Markdown compose

The supported compose path is the built-in Markdown toggle, because WebView2 has no browser toolbar for extension buttons:

- **Toggle Markdown** in Settings
- Context-menu item on editable compose fields
- Hotkey `Alt+Shift+M`

Write Markdown in the Gmail compose body, then toggle. Kea converts it with Markdig and inlines CSS with PreMailer.Net so Gmail keeps the formatting. A fenced code block that names a language is syntax highlighted in the converted HTML. A fence with no language stays plain code. If some text is selected, only that text is toggled. If no text is selected, the whole email body is toggled and the Gmail signature is left unchanged. Toggle again to restore that same region to the original Markdown. Existing `blockquote` reply content is left alone. The three toggle entry points share this behavior.

## Reverse conversation

**Settings**, then **Plugins & Extensions**, has **Reverse conversation**. The switch is off by default. Hovering the **i** icon shows a tooltip: Shows the newest message at the top of a Gmail conversation. When the switch is on, an open Gmail conversation shows the newest message first. Kea does this with a stylesheet in each account’s Gmail view, including accounts loaded in the background. It does not move message nodes, and it does not change Calendar. Turning the switch updates already loaded mail views without a restart. Inbox order stays as Gmail draws it. Print stays in Gmail’s normal oldest-to-newest order.

## Extensions

**Settings**, then **Plugins & Extensions**, then **Manage extensions**, opens the extension list. Add a ZIP or CRX file you already have, or an unpacked folder that contains `manifest.json`, then enable, disable, or remove it. Kea unpacks ZIP and CRX files into `%LOCALAPPDATA%\Kea\Extensions`. The list is stored in `%LOCALAPPDATA%\Kea\extensions.json`. Enabled extensions load into every account profile.

WebView2 limits:

- No Chrome Web Store installs
- No extension toolbar or side panel
- Content scripts and many context-menu extensions can still run

Markdown Here can be loaded this way, but the built-in toggle remains the supported compose path. Keep an unpacked folder in place after you add it. ZIP and CRX installs keep their own copy in Kea's data folder.
