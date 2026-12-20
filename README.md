# MacVNC 0.4.3 · Direct LAN Remote Desktop for Mac on Windows

**English** · [简体中文](README.zh-CN.md)

MacVNC is a Windows remote desktop client built specifically for **direct Local Area Network (LAN)** connections to a Mac. It requires **no third-party server installed on macOS**—it talks directly to macOS’s built-in **Screen Sharing (`screensharingd`)** service over your local network with no cloud relay and no third-party account.

[LAN Focus & How It Works](#lan-focus--how-it-works) · [Build from source](#build-from-source) · [First connection](#first-connection) · [Design notes (Chinese)](docs/Design.md) · [Test results (Chinese)](docs/Verification.md)

![MacVNC connection window with address, username, and password fields](docs/home.png)

## LAN Focus & How It Works

### 1. Designed for Direct LAN Connections
- **Direct local TCP connection**: Connects directly from Windows to your Mac over **TCP port 5900** on the same LAN (or inside a trusted VPN / encrypted tunnel). There is **no cloud server, no relay, and no telemetry**—display and input traffic stay inside your local network.
- **Recommended network**: Use **wired Ethernet or 5 GHz Wi-Fi** for best responsiveness (2.4 GHz Wi-Fi can bottleneck high-DPI Retina window dragging).
- **Security boundary**: Never expose port 5900 directly to the public internet. While ARD login credentials are encrypted, standard RFB screen and input streams are unencrypted; use a VPN or SSH tunnel outside a trusted LAN.

### 2. What It Is Built On
| Layer | Implementation |
| --- | --- |
| **Mac Host Side** | Connects directly to macOS’s built-in **Screen Sharing / Remote Management daemon (`screensharingd`)** — zero software to install on the Mac. |
| **Protocol** | Pure custom **RFB (VNC) client** (RFC 6143), supporting RFB 3.3 / 3.7 / 3.8 and Apple’s `RFB 003.889` handshake. |
| **Authentication** | Implements **Apple Remote Desktop (ARD, security type 30)** native Mac account login using Windows **CNG (`bcrypt.dll`)** ephemeral Diffie-Hellman key agreement + MD5 + AES, plus optional legacy VNC password auth (type 2). |
| **Encoding & Drag Optimizations** | Defaults to **Smooth mode (16-bit RGB565)** alongside 32-bit BGR32; prioritizes **ZRLE** ahead of Zlib, Hextile, CopyRect, and Raw; supports `DesktopSize (-223)`, native local `Cursor (-239)`, `CompressionLevel (-255)`, `ContinuousUpdates (-313)`, split-band drag coalescing, adaptive request pipelining, and post-drag targeted cleanup refreshes. |
| **Windows Client Stack** | **C# + .NET Framework 4.8 + native WPF**, compiled via Windows’ built-in `csc.exe` into a **single standalone EXE** (no Electron, no browser engine, no external DLLs). Uses dirty-region `WriteableBitmap` updates and Windows high-resolution waitable timers for **60 Hz or 30 Hz** output scheduling. |

> **Note**: macOS exposes standard RFB rectangle compression (not Apple’s proprietary UDP hardware video stream) to non-Apple clients, so real-world frame rate depends on LAN bandwidth and Mac-side encoding speed. Default **Smooth** (16-bit) mode keeps payload size and drag latency low.

## Build from source

Use Windows 10 or 11 (x64) with .NET Framework 4.8 or a later 4.x release. Open PowerShell in the project root and run these commands.

```powershell
.\build.ps1
.\dist\MacVNC-0.4.3.exe
```

The build script uses the C# compiler included with .NET Framework and produces a single executable. The repository excludes generated files in `dist`.

## First connection

The app currently uses Simplified Chinese. The steps below include the labels you’ll see on screen.

1. On the Mac, install the latest security updates. Open **System Settings → General → Sharing**, turn on **Screen Sharing**, and click its info button. If you already use Remote Management, configure access there. macOS allows only one of these services at a time. See [Apple’s Screen Sharing guide](https://support.apple.com/guide/mac-help/turn-screen-sharing-on-or-off-mh11848/mac).
2. Under **Allow access for**, make sure your Mac account has permission. **You don’t need a separate VNC password for the default login mode.** Use your Mac login password and preferably your [short account name](https://support.apple.com/guide/mac-help/if-you-forgot-your-user-or-account-name-mh35548/mac).
3. On Windows, open `dist\MacVNC-0.4.3.exe`. Enter the Mac’s IP address or hostname in **Mac 地址**, or select a saved address under **我的设备** (My Devices). Leave **端口** (Port) at [TCP 5900](https://support.apple.com/guide/remote-desktop/tcp-and-udp-port-reference-apd0c903fec/mac) unless you use a custom port. Enter your username in **用户名** and password in **登录密码**, then click **连接** (Connect).

**Connection security** — Mac account mode uses Apple Remote Desktop authentication (ARD, security type 30). It encrypts the login credentials. It does not verify the server’s identity or encrypt subsequent screen updates and keystrokes. Connect only to trusted devices over trusted networks. Prefer a VPN or a verified encrypted tunnel. Never expose port 5900 directly to the internet.

**Legacy VNC mode** — Choose **改用 VNC 密码** (Use VNC password) only for a server that already has a dedicated VNC password. This mode accepts 1–8 printable ASCII characters. Never enter your Mac login password in this mode. MacVNC won’t automatically retry with a different authentication method. See [Apple’s VNC security guidance](https://support.apple.com/guide/remote-desktop/apde0dd523e/mac).

## Display modes

Choose a mode between **保存设备地址** and **仅查看** before connecting. Disconnect to change modes. All four modes work with Mac account login.

| Mode | When to use it |
| --- | --- |
| **流畅** (Smooth, default) | Default mode for faster response and smoother dragging. Uses RGB565 (2 bytes per raw pixel instead of 4) and prefers ZRLE compression with local cursor rendering. Color gradients can show slight banding. |
| **均衡** (Balanced) | For full 32-bit color. Prefers ZRLE and Zlib lossless compression with local cursor rendering. |
| **兼容** (Compatible) | If you see a blank screen or incorrect colors, reconnect with the legacy Hextile/Raw encoding list and 32-bit pixels. This mode requests the next update after decoding the current one. |
| **省流** (Low bandwidth, experimental) | Requests 8-bit BGR233. Each raw pixel takes one byte. The 256-color palette reduces color accuracy, especially in photos and gradients. Compressed traffic varies. Reconnect in Smooth mode if the server rejects this format or displays incorrect colors. |

### Fixed output and new frames

Click **60 Hz** in the session toolbar to switch between a fixed 60 Hz cadence (default) and 30 Hz. A reading of **60 Hz · 新画面 22 FPS** means the client scheduled about 60 display slots in one second and wrote about 22 new pictures. It reused the last bitmap for the remaining slots. New frames can drop to zero on a static desktop. Minimizing the window pauses output.

The client briefly holds up to two pictures to smooth bursts. Waiting for the next slot typically adds about half a frame of delay. The counter measures the client's schedule. Physical display refresh and the rate at which the Mac sends updates can differ.

Hover over the frame rate to see the encoding, decoded updates per second, and whether the server is pushing changes or answering incremental requests. The client enables [continuous updates](https://github.com/rfbproto/rfbproto/blob/master/rfbproto.rst#enablecontinuousupdates) only after the server confirms support. Compatible mode always uses requests.

If the decoded rate stays below 60 during continuous motion, try **流畅** (Smooth) or reduce the Mac’s resolution. Actual performance depends on the Mac, network, Windows decoding and rendering, and the monitor. A client-side target cannot guarantee 60 distinct remote frames per second.

## Session controls

| Task | How to do it |
| --- | --- |
| Save a Mac | Select **保存设备地址** to save the address after the first frame arrives. You can also add, edit, and remove entries under **我的设备**. |
| View without controlling | Enable **仅查看** (View only) before connecting or in the session toolbar. After turning it off, click the remote desktop to restore keyboard focus. |
| Adjust scrolling | Click **滚轮 4×** to cycle through 1×, 2×, 4×, 6× and 8×. Each wheel notch sends four scroll steps by default. Small deltas from precision wheels accumulate. Distance depends on the Mac app. |
| Copy and paste within macOS | Use left Ctrl+C and left Ctrl+V. Left Ctrl maps to Command by default. Right Ctrl remains Control. Clear **Ctrl → ⌘** in the toolbar to disable the mapping. |
| Use Option or type in Chinese | Alt maps to Option. The client assumes a US keyboard layout. For Chinese text, switch the input source on the Mac. |
| Adjust the display | The desktop fits the window by default. Click **原始大小** (Actual size) to view individual pixels and scroll around the desktop. |
| Manage a session | F11 toggles full screen and keeps the toolbar visible. **断开** (Disconnect) returns to the connection form. Esc cancels a pending connection. |

MacVNC stores device names, addresses, ports, and view-only preferences in `%LOCALAPPDATA%\MacVNC\devices.json`. It never saves usernames or passwords to that file. Each window connects to one Mac at a time. The client does not scan the network, reconnect in the background, or sync the Windows clipboard.

## Troubleshooting

- **Choppy or split windows while dragging** — Start with **流畅** (Smooth). The client requests updates early and compares the regions received during the current drag to decide when to present them together. Drag a window for a few seconds, release it, then hover over the frame rate at the top left. The tooltip retains FPS, incoming bandwidth, receive and decode time, time waiting for related updates and the longest gap for the last drag in this session. Click Refresh if an artifact persists. See the [simulation results](docs/Verification.md).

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

Run `.\build.ps1 -Benchmark` to test 1080p frame pacing with 120, 60 and 30 updates per second, plus tests with jitter and alternating 15 and 30 updates per second. It reports output timing and new bitmap writes separately. It also measures local decoding, bitmap writes and the timing of update requests. With Node.js installed, the benchmark also replays a compressed sample of the connection window at all three color depths. It never captures your desktop.

Use `.\build.ps1 -DragBenchmark` to simulate slow and reordered updates and measure the time from sending a synthetic pointer move to a consistent bitmap write.

The preview build is unsigned. Compatibility across macOS versions still needs testing.
