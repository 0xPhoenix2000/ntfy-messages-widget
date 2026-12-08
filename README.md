# Ntfy Messages â€“ Windows 11 widget for ntfy

A widget for the Windows 11 **Widgets board** (Win+W) showing the latest messages of one or more
[ntfy](https://ntfy.sh) topics, newest first: the topic, the title and the message itself.

> Unofficial: a personal project, not affiliated with the ntfy project.

- Choose how many messages to show (1 to 20). The small widget shows up to 2, the medium up to 4, the large all of them.
- Urgent (priority 5) messages are red, high (4) orange, low priority greyed out.
- Refreshes every minute and whenever the board opens; **Refresh** and **Settings** buttons.
- **Click a message** to open its page in the browser: the message's click link, else its first "view"
  action, else its attachment, else the topic in ntfy's web app (http/https links only).
- **Image and video attachments are previewed** (medium and large sizes, up to 6 per card). Videos show a
  frame with a play symbol; clicking opens them in the browser. Previews are small JPEGs made locally and
  cached for a week; the ntfy login is only ever sent to the ntfy server itself.

It reads the messages the server keeps in its cache with ntfy's JSON polling API
(`GET /<topic1,topic2>/json?poll=1&since=all`), so how far back it can see depends on the server's
cache duration (12 hours by default).

## Login

- **None:** public topics.
- **User name and password:** HTTP Basic authentication.
- **Access token** (`tk_â€¦`, created in the ntfy web app under Account â†’ Access tokens): Bearer authentication.

The password or token is stored encrypted with Windows DPAPI, readable only by your Windows account.

## Requirements

- Windows 11 on **ARM64** (change `win-arm64` / `arm64` in the project, manifest and script for x64)
- [.NET SDK 10](https://dotnet.microsoft.com/download)
- Windows App Runtime 1.8 (usually already installed)
- **Developer Mode** on: Settings â†’ System â†’ For developers

## Install

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy.ps1
```

This builds the app to `%USERPROFILE%\Apps\NtfyWidget` and registers it as a development package.
Run it from a normal PowerShell window. Re-run it after a code change: the widget is updated in place.

## Set up

1. Open **Ntfy Messages** from the Start menu (or press **Settings** on the widget).
2. Enter the server address, the topics (comma-separated), the number of messages and the login.
3. Click **Test**, then **Save**.
4. Press **Win+W** â†’ **+** â†’ **Ntfy Messages** â†’ **Pin**.

## Files

| File | Purpose |
|---|---|
| `Program.cs` | Entry point: COM server for the Widgets board, or the settings window |
| `WidgetProvider.cs` | `IWidgetProvider` implementation and Adaptive Card templates |
| `NtfyClient.cs` | Reads the messages from ntfy |
| `Media.cs` | Image and video previews |
| `SettingsForm.cs`, `Settings.cs` | Settings window and saved settings (secret encrypted with DPAPI) |
| `Package/AppxManifest.xml` | Package manifest (COM server + widget definition) |
| `deploy.ps1` | Build, generate icons, register the package |
