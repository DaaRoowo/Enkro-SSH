# Enkro SSH

[**Download Enkro SSH v1.1.2 for Windows (.zip)**](https://github.com/DaaRoowo/Enkro-SSH/releases/download/v1.1.2/Enkro-SSH-Windows.1.1.2.zip)

Enkro SSH is a free Windows desktop app for managing SSH connections. Save multiple servers in one place, schedule recurring connections, and open an interactive terminal for any saved server with one click.

It is designed for people who manage VPS instances, home servers, or other machines they access over SSH.

## Features

- **Saved servers** — store multiple SSH addresses and give each server a custom name.
- **Scheduled connections** — choose one or two days each month for each server.
- **Missed connections** — retry a missed scheduled connection after the app resumes or starts again.
- **Connection status** — see the next scheduled connection, the last attempt, and its result.
- **Interactive terminal** — start an SSH session using your saved credentials.
- **Host key verification** — review the server fingerprint when adding a server. Later connections use the verified key.
- **Background operation** — keep the app running in the Windows notification area and optionally start it automatically at sign-in.
- **Themes** — choose light, dark, or follow the Windows app theme.

## Download and install

Download the installer ZIP from [Releases](https://github.com/DaaRoowo/Enkro-SSH/releases).

1. Extract the ZIP to a folder.
2. Open the extracted folder and run `run.exe`.
3. Read and accept the terms, then click **Zainstaluj** (Install).
4. Choose whether Enkro SSH should start automatically when you sign in to Windows.
5. Open **Enkro SSH** from the Start menu.

The installer runs for your current Windows account and does not require administrator privileges. The current installer is unsigned, so Windows SmartScreen may show an unrecognized-app warning.

## Add your first server

1. Click **Dodaj serwer** (Add server).
2. Enter an SSH address in the form `username@host:port`, for example `admin@example.com:22`.
3. Enter the SSH password. You can also give the server a custom display name.
4. Choose one or two days of the month for automatic connections. The default days are the **12th and 25th**.
5. Click **Zapisz i połącz** (Save and connect).
6. Compare the displayed SSH host key fingerprint with a fingerprint from your provider or an already trusted server session. Confirm it only if they match.
7. Check the result in the server list. **Połączenie udane** means the connection succeeded.

To rename a saved server, right-click its row and choose **Zmień nazwę** (Rename).

## How scheduling works

Enkro SSH schedules connections for **12:00 noon in your local Windows time** on the days you choose. During a scheduled connection, it signs in over SSH, runs `uptime`, waits 15 seconds, and disconnects.

If the app was offline at the scheduled time, it checks for missed connections when it starts or resumes. A failed scheduled connection can be retried after 30 minutes. Connection errors appear in the server list and can trigger a Windows notification.

When the computer is fully powered off, the connection waits until Windows starts, you sign in, and Enkro SSH is running. Whether the app can wake a sleeping computer depends on Windows power settings and hardware support.

Closing the main window keeps the app running in the notification area. To stop it, right-click its icon near the clock and choose **Zakończ monitorowanie** (Stop monitoring).

## Open a terminal or test a connection

- **Otwórz terminal** (Open terminal) opens an interactive SSH session for the selected server. Type `exit` when you are done.
- **Sprawdź połączenie** (Test connection) runs the same short connection check used by the scheduler. Use it after adding a server or changing its password.

## Credentials and server identity

Saved passwords are encrypted locally by Windows for your user account. Release packages contain no saved server configuration or credentials.

If a server's host key changes, Enkro SSH rejects the connection. Verify the new fingerprint with your hosting provider or another trusted source before saving it again. A server reinstall can legitimately change its host key.

## Troubleshooting

| Problem | What to check |
|---|---|
| The connection times out | Verify the hostname, SSH port, and whether the server is reachable from your network. |
| The password is rejected | Check your login and current SSH password. If the provider requires a password change on first login, complete it before saving the new password in Enkro SSH. |
| A scheduled connection did not run | Check that Enkro SSH is running and review the last attempt and result in the server list. |
| There is no window after signing in | With autostart enabled, the app starts in the notification area. Open it from the icon near the clock or from the Start menu. |
| The host key does not match | Verify the fingerprint through a trusted source before updating the saved connection. |

## Project files

| File | Purpose |
|---|---|
| `EnkroSSH.cs` | Windows desktop application, connection scheduling, and SSH integration |
| `EnkroSSH.Setup.cs` | Graphical Windows installer |
| `Warunki.txt` | Terms shown by the installer |
| `Instrukcja.txt` | Installation instructions included in the release ZIP |
| `PuTTY-LICENCE.txt` | License notice for the bundled PuTTY Plink client |

The Windows app is written in C# using Windows Forms. It uses PuTTY Plink for SSH connections.

## Build from source

On a 64-bit Windows machine, place PuTTY Plink 0.85 (`plink.exe`) from the
[official PuTTY release](https://www.chiark.greenend.org.uk/~sgtatham/putty/releases/0.85.html)
in the repository folder. Run `.\Build-Windows.ps1` from PowerShell. The script
compiles the application and installer with the Windows .NET Framework
compiler and creates the installer ZIP in `dist/`.

## Report a problem

Open an issue and include:

- Your Enkro SSH version and Windows version.
- What you did, what you expected, and what happened.
- The exact error message or a screenshot, if available.
- Whether the problem occurred during installation, a scheduled connection, or an interactive session.

Remove passwords, private SSH keys, and any server details you want to keep private before posting.

## License

The Enkro SSH source code is available under the [MIT License](LICENSE).
PuTTY Plink is distributed under its own license. See `PuTTY-LICENCE.txt`
for the bundled notice.
