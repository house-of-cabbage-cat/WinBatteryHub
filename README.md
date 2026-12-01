# WinBatteryHub

WinBatteryHub 是一个 Windows 托盘应用，用于集中查看连接到电脑的无线外设电量。项目使用 C#、WPF 和 Windows API，提供设备列表、低电量提醒、主题及设备显示设置。

这份文档面向接手项目的开发者和 agent。设备支持取决于硬件、固件和 Windows 暴露的数据；能够识别设备不等于能够读取准确电量。

## 环境与快速开始

- Windows 10 版本 19041 或更新版本；项目目标为 `net11.0-windows10.0.19041.0`。
- 安装 .NET 11 SDK；首次还原测试依赖需要访问 NuGet。
- 在仓库根目录使用 PowerShell：

```powershell
dotnet restore Tests\WinBatteryHub.Tests.csproj
dotnet build WinBatteryHub.csproj -c Release
dotnet test Tests\WinBatteryHub.Tests.csproj -c Release
dotnet run --project WinBatteryHub.csproj -c Release
```

应用启动后驻留系统托盘。硬件相关功能需要连接实际设备验证；自动测试通过不代表所有设备和固件都已验证。

## 项目结构

| 路径 | 职责 |
| --- | --- |
| `App.xaml.cs` | 应用启动、单实例、托盘与窗口生命周期，以及诊断入口 |
| `Models/` | 设备、电量状态和应用配置模型 |
| `Services/DeviceMonitorService.cs` | 调度 provider，合并设备观察值，处理隐藏设备、别名、过期读数和通知 |
| `Services/Providers/` | 蓝牙、手柄、HID 等设备发现与电量读取 |
| `Services/AppConfigManager.cs` | 配置读取、保存及开机启动项 |
| `UI/`、`Themes/` | 托盘、窗口和主题 |
| `Tests/` | MSTest 自动测试，包含模拟 provider 和设备数据解析测试 |
| `Driver/Vader4Battery/` | 独立的实验性 Vader 4 内核驱动项目，不属于普通应用构建 |

新增或调整设备支持时，先查看 `IHardwareBatteryProvider`、相关 provider 与 `DeviceMonitorService`，并为可重复的解析和合并行为补充测试。实时更新使用 `IRealtimeBatteryProvider`。注意设备标识、别名和连接方式变化，避免同一设备重复显示或将不同设备合并。

## 设备和已知限制

当前实现包含 WinRT 蓝牙、Windows 游戏手柄与 XInput、罗技 HID、无线键盘及 Ausdom G03 Pro 等 provider；具体可读字段取决于设备和连接方式。XInput 对部分手柄只能提供电量等级，而不是精确百分比。

### 飞智黑武士 4 Pro

- 当前代码尝试结合飞智空间站服务与 USB 描述符判断连接方式；空间站占用回复端口、服务不可用、设备数量或身份不明确时，数据可能不可用。不要为了读取数据而关闭、修改或影响飞智空间站的正常使用。
- 已有实机测试在当时的固件上验证了有线和接收器连接方式识别，包括同端口和换端口。两种连接都可能呈现 `045E:028E`；描述符差异是与固件有关的观察，不能推广到所有型号或固件。
- **接收器模式的真实电量仍未验证。** 不要将占位值、过期值或推测转换成百分比；无法可靠确认时保持未知。修改相关逻辑后，使用真实手柄分别验证有线、接收器、拔插和状态切换，并记录设备、固件及实际观察。
- `Driver/Vader4Battery` 是单独的实验性驱动代码，项目文件指定 x64、Windows SDK/WDK 10.0.26100.0、KMDF 1.33 和 `v145` 工具集，并关闭签名。普通应用构建不构建或安装驱动；当前手柄读取路径没有使用该驱动快照作为可信的实时电量来源。不要默认安装驱动或改变系统驱动配置。

## 配置和诊断

- 用户配置：`%APPDATA%\WinBatteryHub\config.json`。默认轮询 30 秒、低电量阈值 20%；配置加载时轮询间隔限制为 10–86400 秒。读取失败时使用默认值，并在后续保存时保留原文件备份。
- 开机启动设置使用当前用户的 `Software\Microsoft\Windows\CurrentVersion\Run` 注册表项，值名为 `WinBatteryHub`。
- 异常日志位于 `%APPDATA%\WinBatteryHub\crash.log` 或 `startup_error.log`。
- 启动参数 `--diag` 执行硬件诊断并将 `diag_output.txt` 写入应用输出目录；`--test-theme` 检查主题资源和窗口实例化，并写入 `theme_test_output.txt`。这两个模式运行后退出。诊断结果可能包含本机设备信息，分享前请检查内容。

```powershell
dotnet run --project WinBatteryHub.csproj -c Release -- --diag
dotnet run --project WinBatteryHub.csproj -c Release -- --test-theme
```

## 接手时的验证建议

1. 先查看 Git 状态和相关代码，保留已有改动；确认任务涉及的设备型号、固件和连接方式。
2. 对纯逻辑改动运行相关测试，必要时运行完整 Release 测试；涉及界面、通知、托盘或硬件时再做对应的 Windows 实机验证。
3. 区分已验证的事实与推测，尤其不要把模拟测试或设备识别结果当作真实电量验证。
4. 不提交 `bin/`、`obj/`、`.tmp/` 等生成或临时文件，也不要提交个人配置、诊断中的敏感信息或凭据。
