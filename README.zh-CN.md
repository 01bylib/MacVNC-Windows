# MacVNC 0.2 · Windows 上的 Mac 远程桌面

[English](README.md) · **简体中文**

MacVNC 是一款用 C# 和 WPF 开发的 Windows 远程桌面客户端。开启 macOS 自带的屏幕共享后，就可以用 Mac 本机账户登录，在 Windows 上查看和操作远程桌面。

[从源码构建](#从源码构建) · [首次使用](#首次使用) · [界面与技术设计](docs/Design.md) · [验证记录与真机清单](docs/Verification.md)

**当前状态**　0.2 预览版已在真机上成功连接 Mac。当前画面帧率偏低，下一步将分别测量画面接收、解码和绘制的耗时。

![快速连接的 WPF 实际渲染](docs/home.png)

## 从源码构建

使用 Windows 10/11 x64 和 .NET Framework 4.8 或更高的 4.x 运行时。在项目根目录打开 PowerShell，运行以下命令。

```powershell
.\build.ps1
.\dist\MacVNC-0.2.exe
```

构建脚本调用系统自带的 C# 编译器，生成单文件客户端。仓库只跟踪源码、测试、文档和资源，`dist` 中的构建产物不随源码提交。

## 首次使用

1. 在已更新安全补丁的 Mac 上，打开「系统设置 → 通用 → 共享 → 屏幕共享」，点按信息按钮。若已使用「远程管理」，请在该项下设置。两项不能同时开启。参见 [Apple 屏幕共享设置](https://support.apple.com/zh-cn/guide/mac-help/mh11848/mac)。
2. 在屏幕共享的「允许访问」列表中确认你的 Mac 账户有权限。**默认账户模式无需设置 VNC 专用密码**。使用平时登录这台 Mac 的用户名和登录密码。推荐使用本机账户短名称，参见 [Apple 账户名称说明](https://support.apple.com/zh-cn/guide/mac-help/mh35548/mac)。
3. 在 Windows 10/11 x64、.NET Framework 4.8 或更高的 4.x 运行时上打开 `dist\MacVNC-0.2.exe`。填写 Mac 的 IP 地址或主机名，保持[默认 TCP 端口 5900](https://support.apple.com/zh-cn/guide/mac-help/mchl67d5398b/27/mac/27)，填写用户名与登录密码后点击「连接」。已有设备地址可直接从「我的设备」中选取。

**连接安全**　Mac 账户模式采用 Apple Remote Desktop 的 ARD 30 认证，仅对登录数据加密。该模式不能验证服务器身份，也不加密后续桌面和按键。仅在可信设备和网络间使用，优先通过受控 VPN 或已验证的加密隧道访问。切勿把 5900 映射到公网。

**兼容模式**　只有已经配置了独立 VNC 密码的服务器才需要点「改用 VNC 密码」。仅在此模式下使用 1 至 8 位可打印 ASCII 专用密码，切勿输入 Mac 系统密码。客户端不会自动降级或使用其他认证方式重试。参见 [Apple 对传统 VNC 的提醒](https://support.apple.com/zh-cn/guide/remote-desktop/apde0dd523e/mac)。

## 操作

| 目标 | 操作 |
| --- | --- |
| 保存常用 Mac | 勾选「保存设备地址」，收到首帧后自动保存。也可在「我的设备」中添加、编辑和移除设备 |
| 只看画面 | 在连接页或会话工具栏中开启「仅查看」。切回控制后点一下远程桌面可恢复键盘焦点 |
| 复制与粘贴 | 在 Mac 内按左 Ctrl+C 或左 Ctrl+V。左 Ctrl 默认映射到 Command，右 Ctrl 保留 Control。可在工具栏取消「Ctrl → ⌘」映射 |
| 使用 Option | 按 Alt。键位按美式布局处理，中文输入请在远端 Mac 上切换输入法 |
| 显示比例 | 默认等比适应，点击「原始大小」后可拖动滚动条查看像素细节 |
| 窗口管理 | F11 切换全屏，保留会话工具栏。「断开」返回表单。连接等待时按 Esc 可取消 |

保存的名称、地址、端口和查看偏好位于 `%LOCALAPPDATA%\MacVNC\devices.json`。用户名和密码不会写入文件。应用不扫描网络，不后台重连，也不同步 Windows 剪贴板。单个窗口同时连接一台 Mac。

## 常见问题

- **提示找不到主机**　优先使用 Mac「系统设置 → 网络」中当前网络接口的 IP 地址。主机名依赖 Windows 的名称解析能力。地址栏只填主机，端口单独填。
- **Mac 账户验证失败**　确认连接的是正确的 Mac。用该 Mac 的本地账户短名称和登录密码，检查共享的「允许访问」列表。账户名与密码各限 63 个 UTF-8 字节，超长输入会被拒绝，不会被截断。
- **未提供 ARD 30**　确认地址和端口对应 Apple 屏幕共享服务。若远端仅支持其他安全类型，本版不能用 Mac 账户接入。请勿将系统密码填进 VNC 专用密码框。
- **连接中断**　检查 Mac 是否休眠、网络是否可达、共享是否开启。当前版本保留目标地址，需手动重新输入密码。
- **高分辨率操作延迟**　使用有线网络或降低 Mac 端显示分辨率。本地缩放只改变显示效果，不改变网络传输量。

## 开发与测试

可用 Visual Studio 打开 `MacVNC.csproj`，建议安装 .NET Framework 4.8 Targeting Pack。回环协议测试需要 Node.js（已验证 v24），客户端本身无需 Node.js。

```powershell
.\build.ps1 -Test
```

该命令构建客户端并运行测试，测试程序和 WPF 界面渲染图保存在 `build\` 中。客户端运行期间可用 `.\build.ps1 -TestOnly` 单独运行测试。

当前构建未签名。跨版本兼容性和帧率基准仍待验证。
