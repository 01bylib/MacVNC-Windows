# MacVNC 1.2.1 · Connect to a Mac from Windows

**English** · [Simplified Chinese](README.zh-CN.md)

**Nothing to install on the Mac. One portable EXE on Windows.** Turn on macOS Screen Sharing and sign in with your Mac account. MacVNC connects directly over your LAN without a separate host app, cloud relay or third-party account.

[Releases (Windows x64 EXE)](https://github.com/01bylib/MacVNC-Windows/releases) · [First connection](#first-connection) · [Build from source](#build-from-source) · [Design notes (Chinese)](docs/Design.md) · [Test results and SHA-256 (Chinese)](docs/Verification.md)

Requires Windows 10 or 11 x64 and .NET Framework 4.8 or a later 4.x runtime. Use a trusted LAN or managed VPN.

MacVNC 1.2.1 uses Simplified Chinese. This guide translates the controls into English and shows where to find them on the [original connection screen](docs/home.png).

![English guide to the Mac address, port, account, and connection controls](docs/connection-guide.en.png)

### Why might I see only 15–30 FPS?

MacVNC uses standard VNC (RFB) to receive screen changes from the built-in macOS Screen Sharing service. **15–30 FPS was observed while dragging windows in one setup.** Actual performance varies with Mac encoding speed, resolution, network conditions, Windows decoding and rendering. The [RFB update request](https://www.rfc-editor.org/rfc/rfc6143.html#section-7.5.3) has no parameter to force a server to send 60 frames per second.

Apple's High Performance screen sharing supports 30 or 60 FPS. [Apple requires](https://support.apple.com/en-us/guide/remote-desktop/apdf8e09f5a9/mac) **two Macs, both with Apple silicon and both running macOS Sonoma 14 or later**. This Windows client cannot use that mode directly. These requirements apply only to Apple's High Performance mode.

The **FPS counter** at the top left shows how often the client updates the displayed image. A single update can change just part of the screen or combine several changes. When the desktop is still, the last image stays visible and the counter can drop to zero. For smoother motion, try **Smooth** mode, a wired connection or a lower display resolution on the Mac.

## Build from source

Use Windows 10 or 11 (x64) with .NET Framework 4.8 or a later 4.x release. Open PowerShell in the project root and run these commands.

```powershell
.\build.ps1
.\dist\MacVNC-1.2.1.exe
```

The build script uses the C# compiler included with .NET Framework and produces a single executable. The repository excludes generated files in `dist`.

## First connection

1. On the Mac, install the latest security updates. Open **System Settings → General → Sharing**, turn on **Screen Sharing**, and click its info button. If you already use Remote Management, configure access there. macOS allows only one of these services at a time. See [Apple’s Screen Sharing guide](https://support.apple.com/guide/mac-help/turn-screen-sharing-on-or-off-mh11848/mac).
2. Under **Allow access for**, make sure your Mac account has permission. **You don’t need a separate VNC password for the default login mode.** Use your Mac login password and preferably your [short account name](https://support.apple.com/guide/mac-help/if-you-forgot-your-user-or-account-name-mh35548/mac).
3. On Windows, open `MacVNC-1.2.1.exe`. Click **Scan LAN** above **Mac address** to discover Macs with Screen Sharing enabled on your local network via mDNS, enter an IP address or hostname manually, or use **My Devices** to select a saved address. Leave **Port** at [TCP 5900](https://support.apple.com/guide/remote-desktop/tcp-and-udp-port-reference-apd0c903fec/mac) unless you use a custom port.
4. Fill in **Username** and **Login password** with your Mac credentials. Click the green **Connect** button at the bottom of the form.

**Connection security** — Mac account mode uses Apple Remote Desktop authentication (ARD, security type 30). It encrypts the login credentials. It does not verify the server’s identity or encrypt subsequent screen updates and keystrokes. Connect only to trusted devices over trusted networks. Prefer a VPN or a verified encrypted tunnel. Never expose port 5900 directly to the internet.

**Legacy VNC mode** — Choose **Use VNC password** at the upper right of the form only if the server already has a dedicated VNC password. This mode accepts 1–8 printable ASCII characters. Never enter your Mac login password in this mode. MacVNC won’t automatically retry with a different authentication method. See [Apple’s VNC security guidance](https://support.apple.com/guide/remote-desktop/apde0dd523e/mac).

## Display modes

Before connecting, open the menu between **Save address** and **View only**. The options below follow the order in the app. All four work with Mac account login. To change modes, disconnect and reconnect.

| Mode | When to use it |
| --- | --- |
| **1. Balanced** | Choose this for 32-bit color. It prefers lossless ZRLE and Zlib compression and renders the cursor locally. |
| **2. Smooth** (default) | Start here for faster response when dragging windows. RGB565 uses two bytes per raw pixel. The client prefers ZRLE compression and renders the cursor locally. Gradients may show slight banding. |
| **3. Compatible** | Try this if the screen is blank or colors look wrong. It uses 32-bit pixels with Hextile or Raw encoding and requests the next update after decoding the current one. |
| **4. Low bandwidth** (experimental) | Requests 8-bit BGR233 with 256 colors. Each raw pixel takes one byte. Compressed traffic varies, and photos and gradients lose detail. Switch back to Smooth if the server rejects this format or colors look wrong. |

Hover over the frame rate to see the encoding, decoded updates per second, and whether the server is pushing changes or answering incremental requests. The client enables [continuous updates](https://github.com/rfbproto/rfbproto/blob/master/rfbproto.rst#enablecontinuousupdates) only after the server confirms support. Compatible mode always uses requests.

## Session controls

| Task | How to do it |
| --- | --- |
| Discover Macs on LAN | Click **Scan LAN** above **Mac address** to send a one-shot mDNS query (`_rfb._tcp.local`) across active local network interfaces and pick a Mac directly. |
| Save a Mac | Select **Save address** below the password field. The app saves the address after the first frame arrives. Use **My Devices** to add, edit or remove entries. |
| View without controlling | Enable **View only** using the toggle to the right of the display menu or the toggle in the session toolbar. After turning it off, click the remote desktop to restore keyboard focus. |
| Sync text clipboard | Check **Clipboard** in the session toolbar to enable two-way text clipboard sync (off by default for privacy). |
| Send Mac system shortcuts | Click **⌘ Shortcuts** in the toolbar to send shortcuts normally intercepted by Windows (`⌘ Space`, `⌘ Tab`, `⌘ W`, `⌘ Q`, `⌘ ⇧ 4`, `⌃ ⌘ Q`, `⌥ ⌘ Esc`). |
| Adjust scrolling | Click the wheel speed button (initially **4×**) in the toolbar to cycle through 1×, 2×, 4×, 6× and 8×. Supports both vertical and horizontal scroll wheels (`WM_MOUSEHWHEEL`). Small deltas from precision wheels accumulate. Distance depends on the Mac app. |
| Copy and paste within macOS | Use left Ctrl+C and left Ctrl+V. Left Ctrl maps to Command by default. Right Ctrl remains Control. Clear **Ctrl → ⌘** in the toolbar to disable the mapping. |
| Use Option or type in Chinese | Alt maps to Option. The client assumes a US keyboard layout. For Chinese text, switch the input source on the Mac. |
| Switch display mode live | Click the mode menu (`Smooth ▾` / `Balanced ▾`) in the session toolbar to switch between Smooth, Balanced, Low bandwidth, and Compatible without re-entering your password. |
| Adjust scaling clarity | Defaults to fast bilinear scaling (**Smooth** / `LowQuality`). Click **Smooth** / **Sharp** in the toolbar to toggle high-quality text scaling (`HighQuality`), or click **Actual size** for 1:1 pixels. |
| Manage a session | F11 toggles full screen and keeps the toolbar visible. The red **Disconnect** button returns to the connection form. Esc cancels a pending connection. TCP KeepAlive helps detect silent disconnects. |

MacVNC stores device names, addresses, ports, and view-only preferences in `%LOCALAPPDATA%\MacVNC\devices.json`. Passwords are never saved there. Only when you explicitly check **Remember password** are credentials encrypted with Windows DPAPI (`CurrentUser` scope) into a separate local `devices.credentials.dat` file; unchecking or removing a device deletes its stored credential. Each window connects to one Mac at a time. Network discovery runs only when you click **Scan LAN**, and clipboard sync stays off unless you enable it in the toolbar.

## Troubleshooting

- **Choppy or split windows while dragging** — Start with **Smooth**. The client requests updates early and compares the regions received during the current drag to decide when to present them together. Drag a window for a few seconds, release it, then hover over the frame rate at the top left. The tooltip retains FPS, incoming bandwidth, receive and decode time, time waiting for related updates and the longest gap for the last drag in this session. Click Refresh if an artifact persists. See the [simulation results (Chinese)](docs/Verification.md).
- **Host not found** — Try the IP address of the active connection under **System Settings → Network** on the Mac. Hostnames depend on Windows name resolution. Enter the port in its own field.
- **Mac account rejected** — Check the destination, short account name, login password, and Screen Sharing access list. Both username and password have a limit of 63 UTF-8 bytes each. The client rejects longer values without truncating them.
- **ARD 30 unavailable** — Check that the address and port point to Apple Screen Sharing. Mac account login requires the server to offer security type 30. Never enter your system password in the legacy VNC field.
- **Connection interrupted** — Check that the Mac is awake, reachable, and still sharing its screen. The address stays in the form. Enter the password again to reconnect.
- **Lag at high resolutions** — Reconnect in **Smooth** mode, try a wired connection or lower the Mac’s display resolution. Scaling the image on Windows leaves the amount of network traffic unchanged.

## Development and testing

Open `MacVNC.csproj` in Visual Studio with the .NET Framework 4.8 Targeting Pack installed. The loopback tests require Node.js (tested with v24). The client itself has no Node.js dependency.

```powershell
.\build.ps1 -Test
```

This command builds the client and runs the tests. The test executable and WPF screenshots go in `build\`. To run tests while the client is open, use `.\build.ps1 -TestOnly`.

Run `.\build.ps1 -Benchmark` to test 1080p frame pacing with 120, 60 and 30 updates per second, plus tests with jitter and alternating 15 and 30 updates per second. It reports bitmap writes, update intervals and duplicate frame IDs. It also measures local decoding, bitmap writes and the timing of update requests. With Node.js installed, the benchmark also replays a compressed sample of the connection window at all three color depths. It never captures your desktop.

Use `.\build.ps1 -DragBenchmark` to simulate slow and reordered updates and measure the time from sending a synthetic pointer move to a consistent bitmap write.

The executable is unsigned. Compatibility across macOS versions still needs testing.
