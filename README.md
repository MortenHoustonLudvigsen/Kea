# Kea

Kea is a native Windows Gmail wrapper. It hosts the real Gmail website in WebView2. Google owns mail and sign-in. Kea owns the desktop chrome: multi-account isolation, tray, and later notifications, Markdown compose, and unpacked Chromium extensions.

## Requirements

- Windows 10 or later
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (Evergreen)

To build from source you also need the .NET 10 SDK (`net10.0-windows`). This repo pins SDK 10.0.302 via `global.json`.

## Run

```powershell
dotnet run --project src/Kea
```

Or build the solution:

```powershell
dotnet build Kea.sln
```

On first launch Kea creates a default account and opens Gmail. Each account uses an isolated WebView2 profile under `%LOCALAPPDATA%\Kea\Profiles\<accountId>`. Account metadata is stored in `%LOCALAPPDATA%\Kea\accounts.json`.

Closing the window hides Kea to the tray. Use the tray menu to open or exit.

## Coming next

Markdown compose, desktop notifications, and unpacked Chromium extension loading land in later phases. The Markdown button is present but inactive. Extensions currently opens a placeholder dialog.
