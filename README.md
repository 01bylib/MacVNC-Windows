# MacVNC 0.4 · Control your Mac from Windows

**English** · [简体中文](README.zh-CN.md)

MacVNC is a Windows remote desktop client built with C# and WPF. It connects to the Screen Sharing service built into macOS. Sign in with your Mac username and password to view or control the desktop.

[Build from source](#build-from-source) · [First connection](#first-connection) · [Design notes (Chinese)](docs/Design.md) · [Test results (Chinese)](docs/Verification.md)

**What’s new in 0.4** — All display modes now target **60 FPS**. The client evens out small variations in arrival times and combines pending updates. In a [local 1080p test](docs/Verification.md), 60 incoming updates per second yielded 60.00 bitmap writes per second. A physical Mac has yet to be tested with 0.4.

![MacVNC connection window with address, username, and password fields](docs/home.png)

## Build from source

Use Windows 10 or 11 (x64) with .NET Framework 4.8 or a later 4.x release. Open PowerShell in the project root and run these commands.

```powershell
.\build.ps1
.\dist\MacVNC-0.4.exe
```

The build script uses the C# compiler included with .NET Framework and produces a single executable. The repository excludes generated files in `dist`.

## First connection

The app currently uses Simplified Chinese. The steps below include the labels you’ll see on screen.

1. On the Mac, install the latest security updates. Open **System Settings → General → Sharing**, turn on **Screen Sharing**, and click its info button. If you already use Remote Management, configure access there. macOS allows only one of these services at a time. See [Apple’s Screen Sharing guide](https://support.apple.com/guide/mac-help/turn-screen-sharing-on-or-off-mh11848/mac).
2. Under **Allow access for**, make sure your Mac account has permission. **You don’t need a separate VNC password for the default login mode.** Use your Mac login password and preferably your [short account name](https://support.apple.com/guide/mac-help/if-you-forgot-your-user-or-account-name-mh35548/mac).
3. On Windows, open `dist\MacVNC-0.4.exe`. Enter the Mac’s IP address or hostname in **Mac 地址**, or select a saved address under **我的设备** (My Devices). Leave **端口** (Port) at [TCP 5900](https://support.apple.com/guide/remote-desktop/tcp-and-udp-port-reference-apd0c903fec/mac) unless you use a custom port. Enter your username in **用户名** and password in **登录密码**, then click **连接** (Connect).

**Connection security** — Mac account mode uses Apple Remote Desktop authentication (ARD, security type 30). It encrypts the login credentials. It does not verify the server’s identity or encrypt subsequent screen updates and keystrokes. Connect only to trusted devices over trusted networks. Prefer a VPN or a verified encrypted tunnel. Never expose port 5900 directly to the internet.

**Legacy VNC mode** — Choose **改用 VNC 密码** (Use VNC password) only for a server that already has a dedicated VNC password. This mode accepts 1–8 printable ASCII characters. Never enter your Mac login password in this mode. MacVNC won’t automatically retry with a different authentication method. See [Apple’s VNC security guidance](https://support.apple.com/guide/remote-desktop/apde0dd523e/mac).

## Display modes

Choose a mode between **保存设备地址** and **仅查看** before connecting. Disconnect to change modes. All three work with Mac account login.

| Mode | When to use it |
| --- | --- |
| **流畅** (Smooth, default) | Default mode for faster response and smoother dragging. Uses RGB565 (2 bytes per raw pixel instead of 4) and prefers ZRLE compression with local cursor rendering. Color gradients can show slight banding. |
| **均衡** (Balanced) | For full 32-bit color. Prefers ZRLE and Zlib lossless compression with local cursor rendering. |
| **兼容** (Compatible) | If you see a blank screen or incorrect colors, reconnect with the legacy Hextile/Raw encoding list and 32-bit pixels. This mode requests the next update after decoding the current one. |

### Reading the frame rate

The toolbar shows **actual / target FPS**, the active encoding, and the incoming data rate. For example, **48/60 FPS · ZRLE** means the client submitted about 48 updates per second to WPF using ZRLE. The target is 60. A static desktop can show zero. The client keeps the last image on screen without counting it again.

Hover over the resolution to see the encoding, decoded updates per second, and whether the server is pushing changes or answering incremental requests. The client enables [continuous updates](https://github.com/rfbproto/rfbproto/blob/master/rfbproto.rst#enablecontinuousupdates) only after the server confirms support. Compatible mode always uses requests.

If the decoded rate stays below 60 during continuous motion, try **流畅** (Smooth) or reduce the Mac’s resolution. Actual performance depends on the Mac, network, Windows decoding and rendering, and the monitor. A client-side target cannot guarantee 60 distinct remote frames per second.

## Session controls

| Task | How to do it |
| --- | --- |
| Save a Mac | Select **保存设备地址** to save the address after the first frame arrives. You can also add, edit, and remove entries under **我的设备**. |
| View without controlling | Enable **仅查看** (View only) before connecting or in the session toolbar. After turning it off, click the remote desktop to restore keyboard focus. |
| Copy and paste within macOS | Use left Ctrl+C and left Ctrl+V. Left Ctrl maps to Command by default. Right Ctrl remains Control. Clear **Ctrl → ⌘** in the toolbar to disable the mapping. |
| Use Option or type in Chinese | Alt maps to Option. The client assumes a US keyboard layout. For Chinese text, switch the input source on the Mac. |
| Adjust the display | The desktop fits the window by default. Click **原始大小** (Actual size) to view individual pixels and scroll around the desktop. |
| Manage a session | F11 toggles full screen and keeps the toolbar visible. **断开** (Disconnect) returns to the connection form. Esc cancels a pending connection. |

MacVNC stores device names, addresses, ports, and view-only preferences in `%LOCALAPPDATA%\MacVNC\devices.json`. It never saves usernames or passwords to that file. Each window connects to one Mac at a time. The client does not scan the network, reconnect in the background, or sync the Windows clipboard.

## Troubleshooting

- **Host not found** — Try the IP address of the active connection under **System Settings → Network** on the Mac. Hostnames depend on Windows name resolution. Enter the port in its own field.
- **Mac account rejected** — Check the destination, short account name, login password, and Screen Sharing access list. Both username and password have a limit of 63 UTF-8 bytes each. The client rejects longer values without truncating them.
- **ARD 30 unavailable** — Check that the address and port point to Apple Screen Sharing. Mac account login requires the server to offer security type 30. Never enter your system password in the legacy VNC field.
- **Connection interrupted** — Check that the Mac is awake, reachable, and still sharing its screen. The address stays in the form. Enter the password again to reconnect.
- **Lag at high resolutions** — Reconnect in **流畅** (Smooth) mode, try a wired connection or lower the Mac’s display resolution. Scaling the image on Windows leaves the amount of network traffic unchanged.

## Development and testing

Open `MacVNC.csproj` in Visual Studio with the .NET Framework 4.8 Targeting Pack installed. The loopback tests require Node.js (tested with v24). The client itself has no Node.js dependency.

```powershell
.\build.ps1 -Test
```

This command builds the client and runs the tests. The test executable and WPF screenshots go in `build\`. To run tests while the client is open, use `.\build.ps1 -TestOnly`.

Run `.\build.ps1 -Benchmark` to test 1080p frame pacing with 120, 60 and 30 updates per second, including a 60 Hz test with network jitter. It also measures local decoding, bitmap writes and the timing of update requests. With Node.js installed, the benchmark also replays a compressed sample of the connection window at both color depths. It never captures your desktop.

The preview build is unsigned. Compatibility across macOS versions still needs testing.
